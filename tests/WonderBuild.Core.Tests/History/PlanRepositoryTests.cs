using LiteDB;
using WonderBuild.Core.History;
using WonderBuild.Core.Llm;
using WonderBuild.Persistence.LiteDb;

namespace WonderBuild.Core.Tests.History;

public sealed class PlanRepositoryTests : IDisposable
{
    private readonly string _dbPath = Path.Combine(Path.GetTempPath(), $"WB_PlanTest_{Guid.NewGuid():N}.db");
    private readonly List<ISessionRepository> _opened = new();

    public void Dispose()
    {
        foreach (var repo in _opened)
        {
            repo.Dispose();
        }

        try
        {
            if (File.Exists(_dbPath)) File.Delete(_dbPath);
        }
        catch
        {
        }
    }

    public static TheoryData<string> Stores => new() { "litedb", "memory" };

    private ISessionRepository Open(string store)
    {
        ISessionRepository repo = store == "litedb"
            ? LiteDbSessionRepository.OpenOrCreate(_dbPath)
            : new EphemeralInMemorySessionRepository("test");
        Assert.False(store == "litedb" && repo.IsEphemeralFallback, repo.FallbackReason);
        _opened.Add(repo);
        return repo;
    }

    private static PlanRecord NewPlan(Guid sessionId, DateTime createdAtUtc, string goal = "Split the coordinator")
    {
        var first = new PlannedTask(Guid.NewGuid(), 0, "Extract the runner", "Flash", "Medium", null, false,
            new[] { "src/A.cs" }, null, PlanTaskStatus.Applied, Guid.NewGuid());
        var second = new PlannedTask(Guid.NewGuid(), 1, "Move history saving", null, null, new[] { first.Id }, true,
            new[] { "src/B.cs", "src/C.cs" }, new[] { "src/B.cs", "src/D.cs" }, PlanTaskStatus.Paused, null);
        return new PlanRecord(Guid.NewGuid(), sessionId, goal, createdAtUtc, createdAtUtc, "Pro", "High", true, new[] { first, second });
    }

    private static TaskRecord NewTask(Guid sessionId, int sequence, Guid? planId) =>
        new TaskRecord() with
        {
            Id = Guid.NewGuid(),
            SessionId = sessionId,
            Sequence = sequence,
            Title = $"Task {sequence}",
            UserPrompt = $"Prompt as sent {sequence}",
            PlanId = planId
        };

    [Theory]
    [MemberData(nameof(Stores))]
    public async Task A_saved_plan_keeps_the_graph_direction_the_user_picked(string store)
    {
        var repo = Open(store);
        var plan = NewPlan(Guid.NewGuid(), new DateTime(2026, 11, 10, 9, 0, 0, DateTimeKind.Utc));
        var picked = plan with { GraphLayoutOrientation = "TopDown" };

        await repo.SavePlanAsync(plan);
        Assert.Null((await repo.GetPlanAsync(plan.Id))!.GraphLayoutOrientation); // none picked: the view chooses

        await repo.SavePlanAsync(picked);
        Assert.Equal("TopDown", (await repo.GetPlanAsync(plan.Id))!.GraphLayoutOrientation);
        Assert.Equal("TopDown", (await repo.ListPlansAsync(plan.SessionId)).Single().GraphLayoutOrientation);

        await repo.SavePlanAsync(plan);
        Assert.Null((await repo.GetPlanAsync(plan.Id))!.GraphLayoutOrientation); // cleared again
    }

    /// <summary>Saves through the real LiteDB store, closes it, and lets <paramref name="strip"/> edit the raw document so it looks like one written before a field existed.</summary>
    private async Task SaveThenStripRawAsync(Func<ISessionRepository, Task> save, string collection, Guid id, Action<BsonDocument> strip)
    {
        var repo = Open("litedb");
        await save(repo);
        repo.Dispose();
        _opened.Remove(repo);

        using var raw = new LiteDatabase(_dbPath);
        var docs = raw.GetCollection(collection);
        var doc = docs.FindById(id);
        strip(doc);
        docs.Update(doc);
    }

    [Fact]
    public async Task A_plan_saved_before_received_predecessors_existed_still_loads()
    {
        var plan = NewPlan(Guid.NewGuid(), DateTime.UtcNow);
        await SaveThenStripRawAsync(r => r.SavePlanAsync(plan), "plans", plan.Id, doc =>
        {
            foreach (var task in doc["Tasks"].AsArray)
            {
                task.AsDocument.Remove("ReceivedPredecessors");
                task.AsDocument.Remove("StaleReason");
            }
        });

        var loaded = await Open("litedb").GetPlanAsync(plan.Id);

        Assert.NotNull(loaded);
        Assert.Equal(plan.Tasks.Select(t => t.Id), loaded!.Tasks.Select(t => t.Id));
        Assert.All(loaded.Tasks, t => Assert.Null(t.ReceivedPredecessors));
    }
    [Theory]
    [MemberData(nameof(Stores))]
    public async Task A_saved_plan_reads_back_with_every_field(string store)
    {
        var repo = Open(store);
        var basePlan = NewPlan(Guid.NewGuid(), new DateTime(2026, 11, 10, 9, 0, 0, DateTimeKind.Utc));
        var needed = basePlan.Tasks[0].Id;
        var received = new PredecessorFingerprint("task-hash", new[]
        {
            new ReceivedPredecessorChange(needed, ScopedMutationId.DirectScope, "m1", "Pending", "hash-1", "src/A.cs", "Foo"),
            new ReceivedPredecessorChange(needed, "alt-1", "m2", "Applied", "hash-2")
        });
        var plan = basePlan with
        {
            ChallengeLevel = "High",
            Approach = "Core first, then the coordinator.",
            Challenges = new[] { new PlanRootChallenge("Alternative", "Use MemoryCache.", "Minor") },
            State = PlanState.Corrected,
            RevisedFromPlanId = Guid.NewGuid(),
            PlanningTaskId = Guid.NewGuid(),
            Tasks = new[]
            {
                basePlan.Tasks[0] with { Title = "Runner", ChallengeLevel = "Low", Warnings = new[] { "'x.cs' is new" }, DraftId = "t1", NewFiles = new[] { "src/x.cs" } },
                basePlan.Tasks[1] with
                {
                    ReceivedPredecessors = received,
                    StaleReason = "Task 1's change Foo changed.",
                    StartRequest = new PlanTaskStartRequest("Use a lock.", Guid.NewGuid(), WithoutEarlierChanges: true)
                }
            }
        };

        await repo.SavePlanAsync(plan);
        var loaded = await repo.GetPlanAsync(plan.Id);

        Assert.NotNull(loaded);
        Assert.Equal((plan.SessionId, plan.Goal, plan.DefaultProfileName, plan.DefaultReasoningLevel, plan.LargeOutlineConfirmed),
            (loaded!.SessionId, loaded.Goal, loaded.DefaultProfileName, loaded.DefaultReasoningLevel, loaded.LargeOutlineConfirmed));
        Assert.Equal((plan.ChallengeLevel, plan.Approach, plan.State, plan.RevisedFromPlanId, plan.PlanningTaskId),
            (loaded.ChallengeLevel, loaded.Approach, loaded.State, loaded.RevisedFromPlanId, loaded.PlanningTaskId));
        Assert.Equal(plan.Challenges, loaded.Challenges);
        Assert.Equal(plan.Tasks.Count, loaded.Tasks.Count);
        for (int i = 0; i < plan.Tasks.Count; i++)
        {
            var (expected, actual) = (plan.Tasks[i], loaded.Tasks[i]);
            Assert.Equal((expected.Id, expected.Order, expected.Prompt, expected.ProfileName, expected.ReasoningLevel,
                    expected.CanRunInParallel, expected.Status, expected.TaskRecordId, expected.Title, expected.ChallengeLevel, expected.DraftId, expected.StaleReason),
                (actual.Id, actual.Order, actual.Prompt, actual.ProfileName, actual.ReasoningLevel,
                    actual.CanRunInParallel, actual.Status, actual.TaskRecordId, actual.Title, actual.ChallengeLevel, actual.DraftId, actual.StaleReason));
            Assert.Equal(expected.DependsOn ?? Array.Empty<Guid>(), actual.DependsOn ?? Array.Empty<Guid>());
            Assert.Equal(expected.ExpectedFiles ?? Array.Empty<string>(), actual.ExpectedFiles ?? Array.Empty<string>());
            Assert.Equal(expected.ActualFiles ?? Array.Empty<string>(), actual.ActualFiles ?? Array.Empty<string>());
            Assert.Equal(expected.Warnings ?? Array.Empty<string>(), actual.Warnings ?? Array.Empty<string>());
            Assert.Equal(expected.NewFiles ?? Array.Empty<string>(), actual.NewFiles ?? Array.Empty<string>());
        }

        Assert.Null(loaded.Tasks[0].ReceivedPredecessors);
        Assert.Null(loaded.Tasks[0].StartRequest);
        Assert.Equal(plan.Tasks[1].StartRequest, loaded.Tasks[1].StartRequest);
        var read = loaded.Tasks[1].ReceivedPredecessors!;
        Assert.Equal("task-hash", read.Hash);
        Assert.Equal(received.Changes, read.Changes);
    }
    [Theory]
    [MemberData(nameof(Stores))]
    public async Task The_planning_call_is_not_listed_among_the_plan_tasks(string store)
    {
        var repo = Open(store);
        var session = Guid.NewGuid();
        var planId = Guid.NewGuid();
        await repo.SaveTaskAsync(NewTask(session, 1, planId) with { PromptType = "Plan" });
        await repo.SaveTaskAsync(NewTask(session, 2, planId) with { PromptType = "Task" });

        var tasks = await repo.ListPlanTasksAsync(planId);

        Assert.Equal(new[] { 2 }, tasks.Select(t => t.Sequence));
    }

    [Theory]
    [MemberData(nameof(Stores))]
    public async Task Plans_are_listed_per_session_newest_first_and_saving_again_updates(string store)
    {
        var repo = Open(store);
        var session = Guid.NewGuid();
        var older = NewPlan(session, new DateTime(2026, 11, 9, 0, 0, 0, DateTimeKind.Utc), "older");
        var newer = NewPlan(session, new DateTime(2026, 11, 10, 0, 0, 0, DateTimeKind.Utc), "newer");
        await repo.SavePlanAsync(older);
        await repo.SavePlanAsync(newer);
        await repo.SavePlanAsync(NewPlan(Guid.NewGuid(), DateTime.UtcNow, "other session"));

        await repo.SavePlanAsync(older with { Goal = "older, edited" });

        var plans = await repo.ListPlansAsync(session);
        Assert.Equal(new[] { "newer", "older, edited" }, plans.Select(p => p.Goal));
    }

    [Theory]
    [MemberData(nameof(Stores))]
    public async Task A_plan_lists_its_task_records_in_run_order_and_headers_carry_the_plan(string store)
    {
        var repo = Open(store);
        IPlanRepository plans = repo;
        var session = Guid.NewGuid();
        var plan = NewPlan(session, DateTime.UtcNow);
        await plans.SavePlanAsync(plan);
        await repo.SaveTaskAsync(NewTask(session, 2, plan.Id));
        await repo.SaveTaskAsync(NewTask(session, 1, plan.Id));
        await repo.SaveTaskAsync(NewTask(session, 3, null));

        var planTasks = await plans.ListPlanTasksAsync(plan.Id);
        var headers = await repo.ListTaskHeadersAsync(session);

        Assert.Equal(new[] { 1, 2 }, planTasks.Select(t => t.Sequence));
        Assert.Equal(new Guid?[] { plan.Id, plan.Id, null }, headers.OrderBy(h => h.Sequence).Select(h => h.PlanId));
    }

    [Theory]
    [MemberData(nameof(Stores))]
    public async Task Deleting_a_plan_keeps_its_tasks_as_standalone(string store)
    {
        var repo = Open(store);
        IPlanRepository plans = repo;
        var session = Guid.NewGuid();
        var plan = NewPlan(session, DateTime.UtcNow);
        var task = NewTask(session, 1, plan.Id);
        await plans.SavePlanAsync(plan);
        await repo.SaveTaskAsync(task);

        await plans.DeletePlanAsync(plan.Id);

        Assert.Null(await plans.GetPlanAsync(plan.Id));
        var kept = await repo.GetTaskAsync(task.Id);
        Assert.NotNull(kept);
        Assert.Null(kept!.PlanId);
    }

    [Theory]
    [MemberData(nameof(Stores))]
    public async Task Deleting_a_session_or_clearing_its_tasks_removes_its_plans(string store)
    {
        var repo = Open(store);
        IPlanRepository plans = repo;
        var cleared = Guid.NewGuid();
        var deleted = Guid.NewGuid();
        var survivor = NewPlan(Guid.NewGuid(), DateTime.UtcNow);
        await plans.SavePlanAsync(NewPlan(cleared, DateTime.UtcNow));
        await plans.SavePlanAsync(NewPlan(deleted, DateTime.UtcNow));
        await plans.SavePlanAsync(survivor);
        await repo.SaveTaskAsync(NewTask(cleared, 1, null));

        await repo.DeleteAllTasksAsync(cleared);
        await repo.DeleteSessionAsync(deleted);

        Assert.Empty(await plans.ListPlansAsync(cleared));
        Assert.Empty(await plans.ListPlansAsync(deleted));
        Assert.NotNull(await plans.GetPlanAsync(survivor.Id));
    }

    [Fact]
    public async Task A_task_saved_before_plans_existed_reads_as_standalone()
    {
        var session = Guid.NewGuid();
        var task = NewTask(session, 1, null);
        await SaveThenStripRawAsync(r => r.SaveTaskAsync(task), "tasks", task.Id,
            doc => Assert.True(doc.Remove("PlanId") || !doc.ContainsKey("PlanId")));

        var reopened = Open("litedb");
        var loaded = await reopened.GetTaskAsync(task.Id);
        var header = Assert.Single(await reopened.ListTaskHeadersAsync(session));

        Assert.NotNull(loaded);
        Assert.Null(loaded!.PlanId);
        Assert.Equal(task.UserPrompt, loaded.UserPrompt);
        Assert.Null(header.PlanId);
    }

    [Theory]
    [MemberData(nameof(Stores))]
    public async Task The_task_pipeline_flag_reaches_the_record_and_the_header(string store)
    {
        var repo = Open(store);
        var session = Guid.NewGuid();
        // A Bug run that completed without a change set (no challenge level) is still a Bug.
        var task = NewTask(session, 1, null) with { PromptType = "Bug", RanTaskPipeline = true, Status = TaskRunStatus.Completed, ChallengeLevel = null };
        await repo.SaveTaskAsync(task);

        var header = Assert.Single(await repo.ListTaskHeadersAsync(session));
        Assert.True((await repo.GetTaskAsync(task.Id))!.RanTaskPipeline);
        Assert.True(header.RanTaskPipeline);
        Assert.Equal(PromptType.Bug, RecordedPromptType.Of(header));
    }

    [Fact]
    public async Task A_bug_saved_before_the_task_pipeline_flag_existed_reads_as_a_consultation()
    {
        var session = Guid.NewGuid();
        var task = NewTask(session, 1, null) with { PromptType = "Bug", RanTaskPipeline = true };
        await SaveThenStripRawAsync(r => r.SaveTaskAsync(task), "tasks", task.Id,
            doc => Assert.True(doc.Remove("RanTaskPipeline")));

        var reopened = Open("litedb");
        var loaded = await reopened.GetTaskAsync(task.Id);
        var header = Assert.Single(await reopened.ListTaskHeadersAsync(session));

        Assert.Equal(PromptType.Ask, RecordedPromptType.Of(loaded!));
        Assert.Equal(PromptType.Ask, RecordedPromptType.Of(header));
    }
}
