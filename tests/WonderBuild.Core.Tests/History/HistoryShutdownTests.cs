using System.Reflection;
using WonderBuild.Core.History;
using WonderBuild.Core.Llm;
using WonderBuild.Core.Models;
using WonderBuild.Persistence.LiteDb;

namespace WonderBuild.Core.Tests.History;

/// <summary>Closing history at app exit while a write may still be running.</summary>
public sealed class HistoryShutdownTests : IDisposable
{
    private readonly string _dbPath = Path.Combine(Path.GetTempPath(), $"WB_Shutdown_{Guid.NewGuid():N}.db");

    public void Dispose()
    {
        foreach (var file in Directory.GetFiles(Path.GetDirectoryName(_dbPath)!, Path.GetFileNameWithoutExtension(_dbPath) + "*"))
        {
            try { File.Delete(file); } catch (IOException) { }
        }
    }

    [Fact]
    public async Task Closing_while_a_write_is_running_leaves_the_store_open_for_it()
    {
        var store = new EphemeralInMemorySessionRepository();
        var repo = GatedRepository.Wrap(store);
        var gated = (GatedRepository)(object)repo;
        var service = new SessionHistoryService(repo);
        await service.InitializeAsync();

        gated.Hold(nameof(ISessionRepository.SaveSessionAsync));
        var rename = service.RenameSessionAsync(service.ActiveSession!.Id, "written while the app closes");
        await gated.Reached.WaitAsync(TimeSpan.FromSeconds(30));

        await service.DisposeAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(30));
        Assert.False(gated.WasDisposed);

        gated.Release();
        await rename.WaitAsync(TimeSpan.FromSeconds(30));
        Assert.Equal("written while the app closes", (await store.GetSessionAsync(service.ActiveSession!.Id))!.Title);
    }

    [Fact]
    public async Task Closing_with_nothing_running_saves_pending_changes_and_closes_the_store()
    {
        var store = new EphemeralInMemorySessionRepository();
        var repo = GatedRepository.Wrap(store);
        var service = new SessionHistoryService(repo);
        await service.InitializeAsync();
        var task = await service.BeginTaskAsync(new TaskStartInfo(
            Guid.NewGuid(), "prompt", null, null, null, null, null, PromptType.Task, DateTime.UtcNow));
        await service.UpdateGraphSnapshotAsync(task.Id, new TaskGraphSnapshot() with { RawAgentResponse = "saved at exit" });

        await service.DisposeAsync();

        Assert.True(((GatedRepository)(object)repo).WasDisposed);
        Assert.Contains("saved at exit", (await store.GetTaskAsync(task.Id))!.GraphJson);
    }

    [Fact]
    public async Task A_task_start_is_stored_with_its_sessions_count_in_one_write()
    {
        Guid sessionId, taskId;
        using (var repository = LiteDbSessionRepository.OpenOrCreate(_dbPath))
        {
            var service = new SessionHistoryService(repository);
            await service.InitializeAsync();
            var task = await service.BeginTaskAsync(new TaskStartInfo(
                Guid.NewGuid(), "stored together", null, null, null, null, null, PromptType.Task, DateTime.UtcNow));
            (sessionId, taskId) = (task.SessionId, task.Id);
            await service.DisposeAsync();
        }

        using var reopened = LiteDbSessionRepository.OpenOrCreate(_dbPath);
        var session = (await reopened.GetSessionAsync(sessionId))!;
        Assert.Equal(1, session.TaskCount);
        Assert.Equal(taskId, session.LatestTaskId);
        Assert.Equal("stored together", (await reopened.GetTaskAsync(taskId))!.UserPrompt);
    }

    [Fact]
    public async Task The_database_is_not_closed_under_an_operation_that_holds_it()
    {
        var repository = (LiteDbSessionRepository)LiteDbSessionRepository.OpenOrCreate(_dbPath);
        var gate = (DatabaseGate)typeof(LiteDbSessionRepository)
            .GetField("_gate", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(repository)!;
        using var started = new ManualResetEventSlim();
        using var finish = new ManualResetEventSlim();
        var running = Task.Run(() => gate.RunAsync(() => { started.Set(); finish.Wait(); }, default));
        started.Wait(); // an operation is running

        repository.Dispose();
        finish.Set();
        await running;

        Assert.Empty(await repository.ListSessionsAsync()); // still open for the operation
        repository.Dispose(); // nothing running now: it closes
        await Assert.ThrowsAnyAsync<ObjectDisposedException>(() => repository.ListSessionsAsync());
    }

    /// <summary>Passes every call to the wrapped repository; a held method waits until <see cref="Release"/>.</summary>
    public class GatedRepository : DispatchProxy
    {
        private ISessionRepository _inner = null!;
        private string? _held;
        private readonly TaskCompletionSource _reached = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly TaskCompletionSource _released = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public bool WasDisposed { get; private set; }
        public Task Reached => _reached.Task;

        public static ISessionRepository Wrap(ISessionRepository inner)
        {
            var proxy = Create<ISessionRepository, GatedRepository>();
            ((GatedRepository)(object)proxy)._inner = inner;
            return proxy;
        }

        public void Hold(string method) => _held = method;
        public void Release() => _released.TrySetResult();

        protected override object? Invoke(MethodInfo? targetMethod, object?[]? args)
        {
            if (targetMethod!.Name is nameof(IDisposable.Dispose) or nameof(IAsyncDisposable.DisposeAsync)) WasDisposed = true;
            if (targetMethod.Name == _held)
            {
                _held = null;
                _reached.TrySetResult();
                return HeldAsync(targetMethod, args);
            }

            return targetMethod.Invoke(_inner, args);
        }

        private async Task HeldAsync(MethodInfo method, object?[]? args)
        {
            await _released.Task;
            await (Task)method.Invoke(_inner, args)!;
        }
    }
}
