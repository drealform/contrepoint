using System.ComponentModel;
using Microsoft.Extensions.DependencyInjection;
using WonderBuild.Core.History;
using WonderBuild.Core.Models;
using WonderBuild.Presentation.Abstractions;
using WonderBuild.Presentation.Services;
using WonderBuild.Presentation.Staging.ViewModels.Components;
using WonderBuild.Presentation.ViewModels.Components;

namespace WonderBuild.Presentation.Tests.Services;

/// <summary>
/// Delete All Tasks runs on a worker (SessionHistoryViewModel's command, Task.Run): the staging area it clears is bound
/// to the UI, so the clear must go through the UI dispatcher. On WPF a clear off the UI thread threw, the tasks were
/// deleted but their tabs stayed and "Failed to delete all tasks" was logged.
/// </summary>
[Collection("SystemHealthTelemetryTests")]
public sealed class DeleteAllTasksDispatchTests
{
    /// <summary>Runs work on the calling thread, like the default double, and knows whether a call is inside it.</summary>
    private sealed class TrackingUiDispatcher : IUiDispatcher
    {
        [ThreadStatic] private static int _depth;

        public static bool IsDispatching => _depth > 0;

        public void Invoke(Action action) => Run(() => { action(); return true; });
        public T Invoke<T>(Func<T> callback) => Run(callback);
        public Task InvokeAsync(Action action) { Invoke(action); return Task.CompletedTask; }
        public Task<T> InvokeAsync<T>(Func<T> callback) => Task.FromResult(Run(callback));

        private static T Run<T>(Func<T> callback)
        {
            _depth++;
            try { return callback(); }
            finally { _depth--; }
        }
    }

    [Fact]
    public async Task Deleting_all_tasks_from_a_worker_clears_the_staging_area_through_the_ui_dispatcher()
    {
        var repository = new EphemeralInMemorySessionRepository();
        var services = PresentationHost.Create(s =>
        {
            s.AddSingleton<ISessionRepository>(repository);
            s.AddSingleton<IUiDispatcher, TrackingUiDispatcher>();
        });
        var sessionId = Guid.NewGuid();
        var task = new TaskRecord
        {
            Id = Guid.NewGuid(),
            SessionId = sessionId,
            Sequence = 1,
            UserPrompt = "Shown task",
            PromptType = "Task",
            Status = TaskRunStatus.Completed,
            StartedAtUtc = DateTime.UtcNow,
            GraphJson = ChangeSetJson("s1")
        };
        await repository.SaveTaskAsync(task);
        await repository.SaveSessionAsync(new SessionRecord(sessionId, "Delete all", null, null, DateTime.UtcNow, DateTime.UtcNow,
            1, task.Id, 2, SessionTokenTotals.Empty, SessionContextState.Empty));
        await repository.SetCurrentSessionIdAsync(sessionId);
        await services.GetRequiredService<SessionHistoryViewModel>().InitializeAsync();

        var staging = services.GetRequiredService<StagingAreaCoordinatorViewModel>();
        Assert.Equal("s1", Assert.Single(staging.OrderedMutationQueue).Id);
        // What the views follow: the shown queue's change, the session state and the view model's properties.
        var offDispatcher = new List<string?>();
        void Record(string? what)
        {
            if (!TrackingUiDispatcher.IsDispatching) lock (offDispatcher) offDispatcher.Add(what);
        }
        PropertyChangedEventHandler onProperty = (_, e) => Record(e.PropertyName);
        Action onQueue = () => Record(nameof(staging.OnMutationQueueStateChanged));
        Action<IStagingRunTarget> onSession = _ => Record(nameof(staging.SessionStateChanged));
        staging.PropertyChanged += onProperty;
        staging.OnMutationQueueStateChanged += onQueue;
        staging.SessionStateChanged += onSession;
        try
        {
            var coordinator = services.GetRequiredService<TaskSnapshotCoordinator>();
            await Task.Run(() => coordinator.DeleteAllTasksAsync(sessionId));
        }
        finally
        {
            staging.PropertyChanged -= onProperty;
            staging.OnMutationQueueStateChanged -= onQueue;
            staging.SessionStateChanged -= onSession;
        }

        Assert.Empty(staging.OrderedMutationQueue);
        Assert.Empty(offDispatcher);
    }

    private static string ChangeSetJson(string changeId)
    {
        var plan = new ChangeSet("Moderate", "notes", false, string.Empty, Array.Empty<PlanChallenge>(), Array.Empty<PlanAlternative>(),
            new[] { new MutationTarget(changeId, $"src/{changeId}.cs", "d", "Run", MutationAction.ReplaceBlock, "void Run()") });
        return TaskSnapshotSerializer.Serialize(new TaskGraphSnapshot(
            plan, $"Answer {changeId}", null, Array.Empty<string>(), false, Array.Empty<MutationOverlay>(), new[] { ScopedMutationId.Direct(changeId) }));
    }
}
