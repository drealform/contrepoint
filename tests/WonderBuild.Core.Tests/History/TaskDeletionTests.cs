using WonderBuild.Core.History;
using WonderBuild.Core.Llm;
using WonderBuild.Core.Models;
using WonderBuild.Persistence.LiteDb;
using FailingRepository = WonderBuild.Core.Tests.History.SessionHistoryFlushTests.FailingRepository;

namespace WonderBuild.Core.Tests.History;

/// <summary>What deleting a task, a session's tasks or a session frees and resets, in both stores and in the service.</summary>
public sealed class TaskDeletionTests : IDisposable
{
    private readonly string _dbPath = Path.Combine(Path.GetTempPath(), $"WB_DeleteTest_{Guid.NewGuid():N}.db");
    private readonly List<ISessionRepository> _opened = new();

    public void Dispose()
    {
        foreach (var repo in _opened) repo.Dispose();
        try
        {
            if (File.Exists(_dbPath)) File.Delete(_dbPath);
        }
        catch
        {
        }
    }

    public static TheoryData<string> Stores => new() { "litedb", "memory" };

    /// <summary>Each store with each way a task is deleted: the task alone, all of its session's tasks, its session.</summary>
    public static TheoryData<string, string> StoresAndDeletes
    {
        get
        {
            var data = new TheoryData<string, string>();
            foreach (var store in new[] { "litedb", "memory" })
            {
                foreach (var delete in new[] { "task", "all tasks", "session" }) data.Add(store, delete);
            }

            return data;
        }
    }

    private ISessionRepository Open(string store)
    {
        ISessionRepository repo = store == "litedb"
            ? LiteDbSessionRepository.OpenOrCreate(_dbPath)
            : new EphemeralInMemorySessionRepository("test");
        Assert.False(store == "litedb" && repo.IsEphemeralFallback, repo.FallbackReason);
        _opened.Add(repo);
        return repo;
    }

    private static SessionRecord NewSession(int nextSequence = 1, JournalCompaction? compaction = null) =>
        new(Guid.NewGuid(), "Session", null, null, DateTime.UtcNow, DateTime.UtcNow, 0, null, nextSequence,
            SessionTokenTotals.Empty, SessionContextState.Empty, JournalCompaction: compaction);

    private static TaskRecord NewTask(Guid sessionId, int sequence, params string[] blobHashes) =>
        new TaskRecord() with
        {
            Id = Guid.NewGuid(),
            SessionId = sessionId,
            Sequence = sequence,
            Title = $"Task {sequence}",
            UserPrompt = $"Prompt {sequence}",
            Attachments = blobHashes
                .Select((hash, i) => new TaskAttachmentRecord($"file{i}.png", "image/png", AttachmentKind.Image, 3, hash, 300))
                .ToList()
        };

    private static Task DeleteAsync(ISessionRepository repo, string delete, TaskRecord task) => delete switch
    {
        "task" => repo.DeleteTaskAsync(task.Id),
        "all tasks" => repo.DeleteAllTasksAsync(task.SessionId),
        "session" => repo.DeleteSessionAsync(task.SessionId),
        _ => throw new ArgumentOutOfRangeException(nameof(delete))
    };

    [Theory]
    [MemberData(nameof(StoresAndDeletes))]
    public async Task Deleting_a_task_frees_its_attachment_blobs(string store, string delete)
    {
        var repo = Open(store);
        var session = NewSession();
        await repo.SaveSessionAsync(session);
        string first = await repo.SaveBlobAsync("first attachment");
        string second = await repo.SaveBlobAsync("second attachment");
        // An attachment whose content was never saved has no hash; it has nothing to free.
        var task = NewTask(session.Id, 1, first, second, string.Empty);
        await repo.SaveTaskAsync(task);

        await DeleteAsync(repo, delete, task);

        Assert.Null(await repo.GetTaskAsync(task.Id));
        Assert.Null(await repo.GetBlobAsync(first));
        Assert.Null(await repo.GetBlobAsync(second));
    }

    [Theory]
    [MemberData(nameof(StoresAndDeletes))]
    public async Task An_attachment_two_tasks_share_stays_until_both_are_deleted(string store, string delete)
    {
        var repo = Open(store);
        var sessionA = NewSession();
        var sessionB = NewSession();
        await repo.SaveSessionAsync(sessionA);
        await repo.SaveSessionAsync(sessionB);
        // Each task saved its attachment on its own; the same bytes give the same hash.
        string hash = await repo.SaveBlobAsync("the same picture");
        Assert.Equal(hash, await repo.SaveBlobAsync("the same picture"));
        var taskA = NewTask(sessionA.Id, 1, hash);
        var taskB = NewTask(sessionB.Id, 1, hash);
        await repo.SaveTaskAsync(taskA);
        await repo.SaveTaskAsync(taskB);

        await DeleteAsync(repo, delete, taskA);
        Assert.Equal("the same picture", await repo.GetBlobAsync(hash));

        await DeleteAsync(repo, delete, taskB);
        Assert.Null(await repo.GetBlobAsync(hash));
    }

    [Theory]
    [MemberData(nameof(Stores))]
    public async Task Two_tasks_of_one_session_sharing_an_attachment_free_it_with_the_session(string store)
    {
        var repo = Open(store);
        var session = NewSession();
        await repo.SaveSessionAsync(session);
        string hash = await repo.SaveBlobAsync("the same picture");
        await repo.SaveBlobAsync("the same picture");
        var first = NewTask(session.Id, 1, hash);
        var second = NewTask(session.Id, 2, hash);
        await repo.SaveTaskAsync(first);
        await repo.SaveTaskAsync(second);

        await repo.DeleteTaskAsync(first.Id);
        Assert.Equal("the same picture", await repo.GetBlobAsync(hash));

        await repo.DeleteAllTasksAsync(session.Id);
        Assert.Null(await repo.GetBlobAsync(hash));
    }

    [Theory]
    [MemberData(nameof(Stores))]
    public async Task Clearing_a_sessions_tasks_clears_its_stored_journal_summary(string store)
    {
        var repo = Open(store);
        var session = NewSession(compaction: new JournalCompaction("Earlier runs", new[] { Guid.NewGuid() }, DateTime.UtcNow));
        await repo.SaveSessionAsync(session);
        var task = NewTask(session.Id, 1);
        await repo.SaveTaskAsync(task);
        await repo.SaveSessionAsync(session with { TaskCount = 1, LatestTaskId = task.Id, NextSequence = 2 });

        await repo.DeleteAllTasksAsync(session.Id);

        var stored = (await repo.GetSessionAsync(session.Id))!;
        Assert.Null(stored.JournalCompaction);
        Assert.Equal(0, stored.TaskCount);
        Assert.Equal(1, stored.NextSequence);
    }

    [Theory]
    [MemberData(nameof(Stores))]
    public async Task Clearing_a_session_without_tasks_still_removes_its_plans_and_resets_it(string store)
    {
        var repo = Open(store);
        IPlanRepository plans = repo;
        // Its tasks were deleted one by one earlier; its plan and its journal summary are still there.
        var session = NewSession(nextSequence: 4, compaction: new JournalCompaction("Earlier runs", new[] { Guid.NewGuid() }, DateTime.UtcNow));
        await repo.SaveSessionAsync(session);
        var plan = new PlanRecord(Guid.NewGuid(), session.Id, "Split the coordinator", DateTime.UtcNow, DateTime.UtcNow,
            "Pro", "High", true, Array.Empty<PlannedTask>());
        await plans.SavePlanAsync(plan);

        await repo.DeleteAllTasksAsync(session.Id);

        Assert.Empty(await plans.ListPlansAsync(session.Id));
        var stored = (await repo.GetSessionAsync(session.Id))!;
        Assert.Equal(1, stored.NextSequence);
        Assert.Null(stored.LatestTaskId);
        Assert.Null(stored.JournalCompaction);
    }

    // --- The service: deleting drops only the deleted task's unsaved changes ---

    [Fact]
    public async Task Clearing_the_active_sessions_tasks_keeps_its_unsaved_token_totals()
    {
        var store = new EphemeralInMemorySessionRepository();
        var repo = FailingRepository.Wrap(store);
        var service = WithoutDebouncedSaves(repo);
        await service.InitializeAsync();
        var session = service.ActiveSession!;
        var run = await service.BeginTaskAsync(NewRun("run"));
        ((FailingRepository)(object)repo).FailNext = nameof(ISessionRepository.SaveSessionAsync);
        await service.CompleteTaskAsync(Completed(run.Id), null, null, null);
        Assert.Equal(0, (await store.GetSessionAsync(session.Id))!.Tokens.InputTokens); // the totals are not saved yet

        await service.DeleteAllTasksAsync(session.Id);
        await service.CreateNewSessionAsync("next"); // leaving the session saves what it still has unsaved

        var stored = (await store.GetSessionAsync(session.Id))!;
        Assert.Equal(100, stored.Tokens.InputTokens);
        Assert.Equal(0, stored.TaskCount);
    }

    [Fact]
    public async Task Deleting_the_active_task_keeps_the_sessions_unsaved_token_totals()
    {
        var store = new EphemeralInMemorySessionRepository();
        var repo = FailingRepository.Wrap(store);
        var failing = (FailingRepository)(object)repo;
        var service = WithoutDebouncedSaves(repo);
        await service.InitializeAsync();
        var session = service.ActiveSession!;
        var run = await service.BeginTaskAsync(NewRun("run"));
        failing.FailNext = nameof(ISessionRepository.SaveSessionAsync);
        await service.CompleteTaskAsync(Completed(run.Id), null, null, null);

        // The task is deleted, but the session cannot be saved after it: the delete still completes.
        failing.FailNext = nameof(ISessionRepository.SaveSessionAsync);
        await service.DeleteTaskAsync(run.Id);
        Assert.Null(await store.GetTaskAsync(run.Id));

        await service.CreateNewSessionAsync("next");
        var stored = (await store.GetSessionAsync(session.Id))!;
        Assert.Equal(100, stored.Tokens.InputTokens);
        Assert.Equal(0, stored.TaskCount);
    }

    [Fact]
    public async Task A_session_save_that_fails_after_a_task_delete_is_saved_by_the_next_flush()
    {
        var store = new EphemeralInMemorySessionRepository();
        var repo = FailingRepository.Wrap(store);
        var failing = (FailingRepository)(object)repo;
        var service = WithoutDebouncedSaves(repo);
        await service.InitializeAsync();
        var session = service.ActiveSession!;
        var earlier = await service.BeginTaskAsync(NewRun("earlier"));
        var run = await service.BeginTaskAsync(NewRun("run"));
        Assert.Equal(2, (await store.GetSessionAsync(session.Id))!.TaskCount);

        failing.FailNext = nameof(ISessionRepository.SaveSessionAsync);
        await service.DeleteTaskAsync(run.Id);

        // The service already shows the session without the task; the store has it once history flushes.
        Assert.Equal((1, earlier.Id), (service.ActiveSession!.TaskCount, service.ActiveSession.LatestTaskId));
        Assert.Equal(earlier.Id, service.ActiveTask?.Id);
        Assert.Equal(2, (await store.GetSessionAsync(session.Id))!.TaskCount);

        await service.DisposeAsync();
        var stored = (await store.GetSessionAsync(session.Id))!;
        Assert.Equal((1, earlier.Id, 2), (stored.TaskCount, stored.LatestTaskId, stored.NextSequence));
    }

    [Fact]
    public async Task Deleting_the_active_task_with_an_unsaved_change_does_not_bring_it_back()
    {
        var store = new EphemeralInMemorySessionRepository();
        var service = WithoutDebouncedSaves(store);
        await service.InitializeAsync();
        var earlier = await service.BeginTaskAsync(NewRun("earlier"));
        var run = await service.BeginTaskAsync(NewRun("run"));
        await service.UpdateGraphSnapshotAsync(run.Id, new TaskGraphSnapshot() with { RawAgentResponse = "unsaved edit" });

        await service.DeleteTaskAsync(run.Id);
        Assert.Equal(earlier.Id, service.ActiveTask?.Id);
        await service.CreateNewSessionAsync("next");

        Assert.Null(await store.GetTaskAsync(run.Id));
        Assert.DoesNotContain("unsaved edit", (await store.GetTaskAsync(earlier.Id))!.GraphJson ?? string.Empty);
    }

    private static SessionHistoryService WithoutDebouncedSaves(ISessionRepository repo) =>
        new(repo, retainedFullContextTaskCount: 2, retentionPruner: null, debounceMs: (int)TimeSpan.FromMinutes(10).TotalMilliseconds);

    private static TaskStartInfo NewRun(string prompt) =>
        new(Guid.NewGuid(), prompt, null, null, null, null, null, PromptType.Task, DateTime.UtcNow);

    private static TaskCompletionInfo Completed(Guid taskId) =>
        new(taskId, TaskRunStatus.Completed, DateTime.UtcNow, TimeSpan.FromSeconds(1), new TokenUsageInfo(100, 20), "done");
}
