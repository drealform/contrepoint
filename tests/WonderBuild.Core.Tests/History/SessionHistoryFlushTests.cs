using System.Reflection;
using WonderBuild.Core.History;
using WonderBuild.Core.Llm;
using WonderBuild.Core.Models;

namespace WonderBuild.Core.Tests.History;

public sealed class SessionHistoryFlushTests
{
    [Fact]
    public async Task A_change_whose_save_failed_is_saved_by_the_next_flush()
    {
        var store = new EphemeralInMemorySessionRepository();
        var repo = FailingRepository.Wrap(store);
        var service = WithoutDebouncedSaves(repo);
        await service.InitializeAsync();
        var task = await service.BeginTaskAsync(new TaskStartInfo(
            Guid.NewGuid(), "prompt", null, null, null, null, null, PromptType.Task, DateTime.UtcNow));
        await service.UpdateGraphSnapshotAsync(task.Id, new TaskGraphSnapshot() with { RawAgentResponse = "kept after a failed save" });

        // A lifecycle step flushes first; this flush cannot write the task.
        ((FailingRepository)(object)repo).FailNext = nameof(ISessionRepository.SaveTaskAsync);
        await service.RenameSessionAsync(service.ActiveSession!.Id, "the flush before this fails");
        Assert.DoesNotContain("kept after a failed save", (await store.GetTaskAsync(task.Id))!.GraphJson ?? string.Empty);

        await service.RenameSessionAsync(service.ActiveSession!.Id, "the flush before this retries");
        Assert.Contains("kept after a failed save", (await store.GetTaskAsync(task.Id))!.GraphJson);
    }

    [Fact]
    public async Task A_run_is_saved_with_eighty_characters_of_its_first_line_for_a_title()
    {
        var service = WithoutDebouncedSaves(new EphemeralInMemorySessionRepository());
        await service.InitializeAsync();
        string line = "Show the scope in the terminal's status line and let me change it with a command";
        Assert.Equal(80, line.Length);

        Assert.Equal(line, (await service.BeginTaskAsync(NewTask(line + "\nmore"))).Title);
        Assert.Equal(line + "...", (await service.BeginTaskAsync(NewTask(line + " please"))).Title);
    }

    [Theory]
    [InlineData(false)] // the next flush saves the first task's change
    [InlineData(true)]  // switching back first shows the change, and it is saved after
    public async Task A_change_whose_save_failed_during_a_task_switch_is_kept_for_its_own_task(bool switchBackFirst)
    {
        var store = new EphemeralInMemorySessionRepository();
        var repo = FailingRepository.Wrap(store);
        var service = WithoutDebouncedSaves(repo);
        await service.InitializeAsync();
        var first = await service.BeginTaskAsync(NewTask("first"));
        var second = await service.BeginTaskAsync(NewTask("second"));

        await service.SwitchTaskAsync(first.Id);
        await service.UpdateGraphSnapshotAsync(first.Id, new TaskGraphSnapshot() with { RawAgentResponse = "the first task edit" });

        // The switch flushes the first task first; that save fails, and the switch still goes ahead.
        ((FailingRepository)(object)repo).FailNext = nameof(ISessionRepository.SaveTaskAsync);
        await service.SwitchTaskAsync(second.Id);
        Assert.Equal(second.Id, service.ActiveTask!.Id);
        Assert.DoesNotContain("the first task edit", (await store.GetTaskAsync(first.Id))!.GraphJson ?? string.Empty);

        if (switchBackFirst)
        {
            await service.SwitchTaskAsync(first.Id);
            Assert.Equal("the first task edit", service.ActiveGraphSnapshot?.RawAgentResponse);
        }

        await service.RenameSessionAsync(service.ActiveSession!.Id, "a later flush");
        Assert.Contains("the first task edit", (await store.GetTaskAsync(first.Id))!.GraphJson);
        Assert.DoesNotContain("the first task edit", (await store.GetTaskAsync(second.Id))!.GraphJson ?? string.Empty);
    }

    [Theory]
    [InlineData(false)] // the completed task is the active one
    [InlineData(true)]  // another task was opened while it ran
    public async Task A_completion_whose_save_failed_is_saved_by_the_next_flush(bool completedWhileAnotherIsActive)
    {
        var store = new EphemeralInMemorySessionRepository();
        var repo = FailingRepository.Wrap(store);
        var service = WithoutDebouncedSaves(repo);
        await service.InitializeAsync();
        var run = await service.BeginTaskAsync(NewTask("run"));
        if (completedWhileAnotherIsActive)
        {
            await service.BeginTaskAsync(NewTask("opened meanwhile"));
        }

        ((FailingRepository)(object)repo).FailNext = nameof(ISessionRepository.SaveTaskAsync);
        await service.CompleteTaskAsync(Completed(run.Id), null, null, null);
        Assert.Equal(TaskRunStatus.Running, (await store.GetTaskAsync(run.Id))!.Status);

        await service.RenameSessionAsync(service.ActiveSession!.Id, "a later flush");
        Assert.Equal(TaskRunStatus.Completed, (await store.GetTaskAsync(run.Id))!.Status);
    }

    [Fact]
    public async Task A_task_start_whose_save_failed_leaves_the_task_and_session_as_they_were()
    {
        var store = new EphemeralInMemorySessionRepository();
        var repo = FailingRepository.Wrap(store);
        var service = WithoutDebouncedSaves(repo);
        await service.InitializeAsync();
        var first = await service.BeginTaskAsync(NewTask("first"));
        var before = service.ActiveSession!;
        int changes = 0;
        service.ActiveTaskChanged += _ => changes++;
        service.ActiveSessionChanged += _ => changes++;

        ((FailingRepository)(object)repo).FailNext = nameof(ISessionRepository.SaveTaskAndSessionAsync);
        await Assert.ThrowsAsync<IOException>(() => service.BeginTaskAsync(NewTask("second")));

        Assert.Equal(first.Id, service.ActiveTask!.Id);
        Assert.Equal((before.TaskCount, before.LatestTaskId, before.NextSequence),
            (service.ActiveSession!.TaskCount, service.ActiveSession.LatestTaskId, service.ActiveSession.NextSequence));
        Assert.Equal(new[] { first.Id }, (await store.ListTasksAsync(before.Id)).Select(t => t.Id));
        Assert.Equal(0, changes);

        // The next start takes the sequence the failed one did not use.
        var second = await service.BeginTaskAsync(NewTask("second, again"));
        Assert.Equal(before.NextSequence, second.Sequence);
        Assert.Equal(before.TaskCount + 1, (await store.GetSessionAsync(before.Id))!.TaskCount);
    }

    [Fact]
    public async Task Deleting_all_tasks_of_a_parked_session_is_not_undone_by_its_retry()
    {
        var store = new EphemeralInMemorySessionRepository();
        var repo = FailingRepository.Wrap(store);
        var failing = (FailingRepository)(object)repo;
        var service = WithoutDebouncedSaves(repo);
        await service.InitializeAsync();
        var first = service.ActiveSession!;
        var run = await service.BeginTaskAsync(NewTask("run"));
        failing.FailNext = nameof(ISessionRepository.SaveSessionAsync);
        await service.CompleteTaskAsync(Completed(run.Id), null, null, null);

        // Leaving the session cannot save its totals, so they are parked; the flush before the delete fails too.
        failing.FailNext = nameof(ISessionRepository.SaveSessionAsync);
        await service.CreateNewSessionAsync("second");
        failing.FailNext = nameof(ISessionRepository.SaveSessionAsync);
        await service.DeleteAllTasksAsync(first.Id);

        await service.RenameSessionAsync(service.ActiveSession!.Id, "a later flush");
        var stored = (await store.GetSessionAsync(first.Id))!;
        Assert.Equal(0, stored.TaskCount);
        Assert.Null(stored.LatestTaskId);
    }

    [Fact]
    public async Task A_graph_update_racing_a_task_switch_lands_on_its_own_task()
    {
        const int Rounds = 300;
        int lost = 0;
        for (int round = 0; round < Rounds; round++)
        {
            var store = new EphemeralInMemorySessionRepository();
            var service = new SessionHistoryService(store);
            await service.InitializeAsync();
            var first = await service.BeginTaskAsync(NewTask("first"));
            var second = await service.BeginTaskAsync(NewTask("second"));
            await service.SwitchTaskAsync(first.Id);

            using var start = new ManualResetEventSlim();
            var update = Task.Run(async () => { start.Wait(); await service.UpdateGraphSnapshotAsync(first.Id, new TaskGraphSnapshot() with { RawAgentResponse = "the first task edit" }); });
            var switchTask = Task.Run(async () => { start.Wait(); await service.SwitchTaskAsync(second.Id); });
            start.Set();
            await Task.WhenAll(update, switchTask);

            await service.RenameSessionAsync(service.ActiveSession!.Id, "a later flush");
            if (!((await store.GetTaskAsync(first.Id))!.GraphJson ?? string.Empty).Contains("the first task edit")) lost++;
            await service.DisposeAsync();
        }

        Assert.Equal(0, lost);
    }

    [Fact]
    public async Task A_session_switch_that_fails_leaves_the_session_and_its_task_as_they_were()
    {
        var store = new EphemeralInMemorySessionRepository();
        var repo = FailingRepository.Wrap(store);
        var service = WithoutDebouncedSaves(repo);
        await service.InitializeAsync();
        var first = service.ActiveSession!;
        var task = await service.BeginTaskAsync(NewTask("first session's task"));
        var second = await service.CreateNewSessionAsync("second");
        await service.SwitchSessionAsync(first.Id);

        ((FailingRepository)(object)repo).FailNext = nameof(ISessionRepository.SetCurrentSessionIdAsync);
        await Assert.ThrowsAsync<IOException>(() => service.SwitchSessionAsync(second.Id));

        Assert.Equal(first.Id, service.ActiveSession!.Id);
        Assert.Equal(task.Id, service.ActiveTask?.Id);
    }

    // INVARIANT: these tests arm FailNext for the next lifecycle flush; a debounced save running in between (750 ms in
    // the app) would take the failure instead, so it is pushed out of every test's reach.
    [Fact]
    public async Task The_first_save_that_fails_is_reported_and_the_next_ones_are_not()
    {
        var repo = FailingRepository.Wrap(new EphemeralInMemorySessionRepository());
        var service = WithoutDebouncedSaves(repo);
        await service.InitializeAsync();
        var task = await service.BeginTaskAsync(NewTask("run"));
        var reported = new List<string>();
        service.SaveFailed += error => reported.Add(error.Message);

        for (int i = 0; i < 2; i++)
        {
            await service.UpdateGraphSnapshotAsync(task.Id, new TaskGraphSnapshot() with { RawAgentResponse = $"edit {i}" });
            ((FailingRepository)(object)repo).FailNext = nameof(ISessionRepository.SaveTaskAsync);
            await service.RenameSessionAsync(service.ActiveSession!.Id, $"flush {i}");
        }

        Assert.Equal(["The store is busy."], reported);
    }

    private static SessionHistoryService WithoutDebouncedSaves(ISessionRepository repo) =>
        new(repo, retainedFullContextTaskCount: 2, retentionPruner: null, debounceMs: (int)TimeSpan.FromMinutes(10).TotalMilliseconds);

    private static TaskCompletionInfo Completed(Guid taskId) =>
        new(taskId, TaskRunStatus.Completed, DateTime.UtcNow, TimeSpan.FromSeconds(1), null, "done");

    private static TaskStartInfo NewTask(string prompt) =>
        new(Guid.NewGuid(), prompt, null, null, null, null, null, PromptType.Task, DateTime.UtcNow);

    /// <summary>Passes every call to the wrapped repository, except that the next call of <see cref="FailNext"/> fails once.</summary>
    public class FailingRepository : DispatchProxy
    {
        private ISessionRepository _inner = null!;

        public string? FailNext { get; set; }

        public static ISessionRepository Wrap(ISessionRepository inner)
        {
            var proxy = Create<ISessionRepository, FailingRepository>();
            ((FailingRepository)(object)proxy)._inner = inner;
            return proxy;
        }

        protected override object? Invoke(MethodInfo? targetMethod, object?[]? args)
        {
            if (targetMethod!.Name == FailNext)
            {
                FailNext = null;
                return Task.FromException(new IOException("The store is busy."));
            }

            return targetMethod.Invoke(_inner, args);
        }
    }
}
