using WonderBuild.Core.History;
using WonderBuild.Core.Plans;
using WonderBuild.Core.Orchestration.Schemas;
using WonderBuild.Core.Orchestration.Tasks;
using WonderBuild.Presentation.Services;
using WonderBuild.Presentation.Staging.Services;
using WonderBuild.Presentation.ViewModels.Components;

namespace WonderBuild.Presentation.Tests.Services;

public sealed class PlanCoordinatorTests : IDisposable
{
    private readonly EphemeralInMemorySessionRepository _store = new("test");
    private readonly FakeEngine _engine = new();
    private readonly FakeExecutor _executor;
    private readonly FakeDelta _delta = new();
    private readonly RecordingCompletionCheck _completed;
    private readonly PlanCoordinator _plans;
    private readonly Guid _session = Guid.NewGuid();

    // The "start plan tasks before apply" setting: off unless a test turns it on (chaining, decision 41).
    private bool _chained;

    public PlanCoordinatorTests()
    {
        _executor = new FakeExecutor(_engine);
        _completed = new RecordingCompletionCheck(new PredecessorDriftCheck(new TestSnapshots(this)));
        _delta.Snapshots = SnapshotOf;
        _plans = new PlanCoordinator(_store, _executor, _executor, _executor, _delta, new PlanChainingSetting(() => _chained), _completed);
    }

    public void Dispose() => _plans.Dispose();

    /// <summary>Settling runs the next task in the background (from the engine event); waits until that work, and what it started, has ended.</summary>
    private Task Idle() => _plans.WhenIdleAsync().WaitAsync(TimeSpan.FromSeconds(30));

    private static PlannedTask Task(int order, string prompt, params PlannedTask[] dependsOn) => PlanTestData.Task(order, prompt, needs: dependsOn);

    private PlanRecord Plan(params PlannedTask[] tasks) => PlanTestData.Plan(tasks, sessionId: _session, profile: "PlanProfile", reasoning: "Medium");

    private PlannedTask Current(PlannedTask task) => _plans.ActivePlan!.Tasks.Single(t => t.Id == task.Id);

    // The change set each task's run holds now, by the task's prompt (what the delta and the drift check read); none unless a test sets it.
    private readonly Dictionary<string, TaskGraphSnapshot> _changeSets = new();

    private TaskGraphSnapshot? SnapshotOf(Guid run) =>
        _executor.TaskIds.IndexOf(run) is var i and >= 0 && _changeSets.TryGetValue(FakeExecutor.Key(_executor.Runs[i].Prompt), out var snapshot) ? snapshot : null;

    private sealed class TestSnapshots(PlanCoordinatorTests owner) : IPredecessorSnapshots
    {
        public Task<TaskGraphSnapshot?> LoadAsync(Guid run, CancellationToken ct = default) => System.Threading.Tasks.Task.FromResult(owner.SnapshotOf(run));
    }

    [Fact]
    public async Task Each_task_runs_after_the_previous_one_is_settled()
    {
        var first = Task(0, "first");
        var second = Task(1, "second", first);
        _executor.Stages(first.Prompt, "src/A.cs", "src/B.cs");

        await _plans.StartAsync(Plan(first, second));

        Assert.Equal(new[] { "first" }, _executor.Ran);
        Assert.Equal(PlanTaskStatus.Staged, Current(first).Status);
        Assert.Equal(new[] { "src/A.cs", "src/B.cs" }, Current(first).ActualFiles);
        Assert.Equal(PlanTaskStatus.Pending, Current(second).Status);

        _engine.Set(0, MutationLifecycleState.Applied);
        Assert.Equal(new[] { "first" }, _executor.Ran); // one change still open
        _engine.Set(1, MutationLifecycleState.Discarded);
        await Idle();

        Assert.Equal(PlanTaskStatus.Applied, Current(first).Status);
        Assert.Equal(new[] { "first", "second" }, _executor.Ran);
        Assert.Equal(PlanTaskStatus.Applied, Current(second).Status); // it had nothing to apply
        Assert.False(PlanRunState.IsResumable((await _store.GetPlanAsync(_plans.ActivePlan!.Id))!));
    }

    [Fact]
    public async Task New_errors_hold_the_plan_until_a_fix_releases_it()
    {
        var first = Task(0, "first");
        var second = Task(1, "second", first);
        _executor.Stages(first.Prompt, "src/A.cs");
        var check = new FakeErrorCheck("2 new error(s) after its changes were applied: ...");
        _plans.ErrorCheck = check;

        await _plans.StartAsync(Plan(first, second));
        _engine.Set(0, MutationLifecycleState.Applied);
        await Idle();

        Assert.Equal(_executor.TaskIds[0], check.Checked.Single());
        Assert.True(Current(first).HoldsForErrors);
        Assert.Contains("2 new error(s) after its changes were applied: ...", Current(first).Warnings!);
        Assert.Equal(new[] { "first" }, _executor.Ran); // the plan waits

        await _plans.ReleaseErrorHoldAsync(_plans.ActivePlan!.Id, _executor.TaskIds[0]);

        Assert.False(Current(first).HoldsForErrors);
        Assert.Equal(new[] { "first", "second" }, _executor.Ran);
    }

    [Fact]
    public async Task Continuing_goes_on_past_new_errors()
    {
        var first = Task(0, "first");
        var second = Task(1, "second");
        _executor.Stages(first.Prompt, "src/A.cs");
        _plans.ErrorCheck = new FakeErrorCheck("1 new error(s)");
        await _plans.StartAsync(Plan(first, second));
        _engine.Set(0, MutationLifecycleState.Applied);
        await Idle();
        Assert.Equal(new[] { "first" }, _executor.Ran);

        await _plans.ResumeAsync(_plans.ActivePlan!.Id);

        Assert.Equal(new[] { "first", "second" }, _executor.Ran);
        Assert.Contains("1 new error(s)", Current(first).Warnings!); // the errors stay noted on the task
    }

    [Fact]
    public async Task The_last_task_notes_new_errors_without_holding()
    {
        var only = Task(0, "only");
        _executor.Stages(only.Prompt, "src/A.cs");
        _plans.ErrorCheck = new FakeErrorCheck("1 new error(s)");

        await _plans.StartAsync(Plan(only));
        _engine.Set(0, MutationLifecycleState.Applied);
        await Idle();

        Assert.False(Current(only).HoldsForErrors);
        Assert.Contains("1 new error(s)", Current(only).Warnings!);
    }

    [Fact]
    public async Task A_clean_check_lets_the_plan_go_on()
    {
        var first = Task(0, "first");
        var second = Task(1, "second");
        _executor.Stages(first.Prompt, "src/A.cs");
        _plans.ErrorCheck = new FakeErrorCheck(null);

        await _plans.StartAsync(Plan(first, second));
        _engine.Set(0, MutationLifecycleState.Applied);
        await Idle();

        Assert.Equal(new[] { "first", "second" }, _executor.Ran);
        Assert.Null(Current(first).Warnings);
    }

    /// <summary>A plan store whose saves fail while <see cref="FailSaves"/> is set.</summary>
    private sealed class FailingPlanRepository(IPlanRepository inner) : IPlanRepository
    {
        public bool FailSaves { get; set; }

        public Task<PlanRecord?> GetPlanAsync(Guid id, CancellationToken ct = default) => inner.GetPlanAsync(id, ct);
        public Task<IReadOnlyList<PlanRecord>> ListPlansAsync(Guid sessionId, CancellationToken ct = default) => inner.ListPlansAsync(sessionId, ct);
        public Task SavePlanAsync(PlanRecord plan, CancellationToken ct = default) =>
            FailSaves ? throw new System.IO.IOException("The plan could not be saved.") : inner.SavePlanAsync(plan, ct);
        public Task SavePlansAsync(IReadOnlyList<PlanRecord> plans, CancellationToken ct = default) => inner.SavePlansAsync(plans, ct);
        public Task DeletePlanAsync(Guid planId, CancellationToken ct = default) => inner.DeletePlanAsync(planId, ct);
        public Task<IReadOnlyList<TaskRecord>> ListPlanTasksAsync(Guid planId, CancellationToken ct = default) => inner.ListPlanTasksAsync(planId, ct);
    }

    [Fact]
    public async Task A_revision_whose_run_a_restart_cut_off_is_used_when_Continue_runs_the_task_again()
    {
        // As a restart leaves it: the revised task was generating, with what was asked of the run still on it.
        var cutOff = Task(0, "A") with
        {
            Status = PlanTaskStatus.Generating,
            StartRequest = new PlanTaskStartRequest("Use a lock.", Guid.NewGuid(), WithoutEarlierChanges: false)
        };
        var saved = Plan(cutOff) with { State = PlanState.Approved };
        await _store.SavePlanAsync(saved);

        await _plans.ResumeAsync(saved.Id);
        await _plans.WhenIdleAsync().WaitAsync(TimeSpan.FromSeconds(30));

        Assert.Equal(ChangeSetRevisionPrompt.Compose("A", "Use a lock."), Assert.Single(_executor.Ran));
        var done = (await _store.GetPlanAsync(saved.Id))!.Tasks.Single();
        Assert.NotEqual(PlanTaskStatus.Pending, done.Status);
        Assert.Null(done.StartRequest); // used up by the run that took it
    }

    [Fact]
    public async Task A_settle_whose_save_fails_does_not_leave_the_plan_waiting_for_an_error_check()
    {
        var store = new FailingPlanRepository(_store);
        using var plans = new PlanCoordinator(store, _executor, _executor, _executor, _delta, new PlanChainingSetting(() => _chained), _completed);
        plans.ErrorCheck = new FakeErrorCheck(null);
        var staged = Task(0, "staged") with { Status = PlanTaskStatus.Staged, TaskRecordId = Guid.NewGuid() };
        var next = Task(1, "next");
        var saved = Plan(staged, next) with { State = PlanState.Approved };
        await _store.SavePlanAsync(saved);
        await plans.ResumeAsync(saved.Id);

        store.FailSaves = true;
        await Assert.ThrowsAsync<System.IO.IOException>(() => plans.SettleTaskAsync(staged.Id, applied: true));

        // No check runs for a settle that was never saved, so nothing may wait for one.
        Assert.False(plans.IsCheckingForErrors(saved.Id));

        store.FailSaves = false;
        await plans.SettleTaskAsync(staged.Id, applied: true);
        await plans.WhenIdleAsync().WaitAsync(TimeSpan.FromSeconds(30));

        Assert.Equal(PlanTaskStatus.Applied, plans.ActivePlan!.Tasks.Single(t => t.Id == staged.Id).Status);
        Assert.Equal(new[] { "next" }, _executor.Ran);
    }

    private sealed class FakeErrorCheck(string? errors) : IPlanErrorCheck
    {
        public List<Guid> Checked { get; } = new();

        public Task<string?> NewErrorsAfterApplyAsync(Guid planId, Guid taskRecordId)
        {
            Checked.Add(taskRecordId);
            return System.Threading.Tasks.Task.FromResult(errors);
        }
    }

    [Fact]
    public async Task A_task_runs_on_its_own_profile_or_the_plans_and_is_linked_to_its_run()
    {
        var own = Task(0, "own") with { ProfileName = "TaskProfile", ReasoningLevel = "High" };
        var inherits = Task(1, "inherits");

        await _plans.StartAsync(Plan(own, inherits));

        Assert.Equal(("TaskProfile", "High"), (_executor.Runs[0].ProfileName, _executor.Runs[0].ReasoningLevel));
        Assert.Equal(("PlanProfile", "Medium"), (_executor.Runs[1].ProfileName, _executor.Runs[1].ReasoningLevel));
        Assert.All(_executor.Runs, r => Assert.Equal(_plans.ActivePlan!.Id, r.PlanId));
        Assert.Equal(_executor.TaskIds[0], Current(own).TaskRecordId);
    }

    [Fact]
    public async Task Rejecting_a_task_pauses_its_dependents_until_the_user_decides()
    {
        var first = Task(0, "first");
        var dependent = Task(1, "dependent", first);
        var independent = Task(2, "independent");
        _executor.Stages(first.Prompt, "src/A.cs");

        await _plans.StartAsync(Plan(first, dependent, independent));
        _engine.Set(0, MutationLifecycleState.Discarded);
        await Idle();

        Assert.Equal(PlanTaskStatus.Rejected, Current(first).Status);
        Assert.Equal(PlanTaskStatus.Paused, Current(dependent).Status);
        Assert.Equal(new[] { "first", "independent" }, _executor.Ran);

        await _plans.ResolvePausedAsync(dependent.Id, regenerate: true);

        Assert.Equal(new[] { "first", "independent", "dependent" }, _executor.Ran);
        Assert.Empty(Current(dependent).DependsOn!);
        Assert.Equal(PlanTaskStatus.Applied, Current(dependent).Status);
    }

    [Fact]
    public async Task A_paused_task_can_be_dropped()
    {
        var first = Task(0, "first");
        var dependent = Task(1, "dependent", first);
        _executor.Stages(first.Prompt, "src/A.cs");
        await _plans.StartAsync(Plan(first, dependent));
        _engine.Set(0, MutationLifecycleState.Discarded);
        await Idle();

        await _plans.ResolvePausedAsync(dependent.Id, regenerate: false);

        Assert.Equal(PlanTaskStatus.Dropped, Current(dependent).Status);
        Assert.Equal(new[] { "first" }, _executor.Ran);
    }

    [Fact]
    public async Task Dropping_a_paused_task_pauses_the_tasks_that_need_it()
    {
        var first = Task(0, "first");
        var second = Task(1, "second", first);
        var third = Task(2, "third", second);
        _executor.Stages(first.Prompt, "src/A.cs");
        await _plans.StartAsync(Plan(first, second, third));
        _engine.Set(0, MutationLifecycleState.Discarded);
        await Idle();

        await _plans.ResolvePausedAsync(second.Id, regenerate: false);

        Assert.Equal(PlanTaskStatus.Dropped, Current(second).Status);
        Assert.Equal(PlanTaskStatus.Paused, Current(third).Status); // not left pending on a task that never runs

        await _plans.ResolvePausedAsync(third.Id, regenerate: true);

        Assert.Empty(Current(third).DependsOn!);
        Assert.Equal(new[] { "first", "third" }, _executor.Ran);
        Assert.Equal(PlanTaskStatus.Applied, Current(third).Status);
    }

    [Fact]
    public async Task Regenerating_keeps_a_need_on_a_stopped_task_and_removes_the_ones_on_rejected_or_dropped_tasks()
    {
        var rejected = Task(0, "rejected") with { Status = PlanTaskStatus.Rejected };
        var stopped = Task(1, "stopped") with { Status = PlanTaskStatus.Cancelled };
        var dropped = Task(2, "dropped") with { Status = PlanTaskStatus.Dropped };
        var paused = Task(3, "paused", rejected, stopped, dropped) with { Status = PlanTaskStatus.Paused };
        var saved = Plan(rejected, stopped, dropped, paused) with { State = PlanState.Approved };
        await _store.SavePlanAsync(saved);
        await _plans.ActivateAsync(saved.Id);

        await _plans.ResolvePausedAsync(paused.Id, regenerate: true);

        Assert.Equal(new[] { stopped.Id }, Current(paused).DependsOn);
        Assert.Equal(PlanTaskStatus.Pending, Current(paused).Status); // it waits for the stopped task to be retried
        Assert.Empty(_executor.Ran);
    }

    [Fact]
    public async Task Returning_to_a_staged_tasks_run_with_every_change_final_settles_it()
    {
        var first = Task(0, "first");
        var second = Task(1, "second", first);
        _executor.Stages(first.Prompt, "src/A.cs");
        await _plans.StartAsync(Plan(first, second));
        var firstRun = _executor.TaskIds.Single();

        // Its change was applied while another run held the staging area: history keeps the state, no event counted.
        _executor.ShowOtherRun();
        _executor.SavesState(firstRun, MutationLifecycleState.Applied);
        await Idle();
        Assert.Equal(PlanTaskStatus.Staged, Current(first).Status);

        // The user goes back to the task's tab: history restores its run with every change already final.
        _executor.ShowRun(firstRun);
        await Idle();

        Assert.Equal(PlanTaskStatus.Applied, Current(first).Status);
        Assert.Equal(new[] { "first", "second" }, _executor.Ran);
    }

    [Fact]
    public async Task Another_tasks_changes_never_settle_the_staged_task()
    {
        var first = Task(0, "first");
        var second = Task(1, "second", first);
        _executor.Stages(first.Prompt, "src/A.cs");
        await _plans.StartAsync(Plan(first, second));
        var firstRun = _executor.TaskIds.Single();

        // A typed prompt (or another history tab) takes the staging area over, and all of its changes are applied.
        _executor.StagedRunId = Guid.NewGuid();
        _engine.Load("src/Other.cs");
        _engine.Set(0, MutationLifecycleState.Applied);
        await Idle();

        Assert.Equal(PlanTaskStatus.Staged, Current(first).Status);
        Assert.Equal(new[] { "first" }, _executor.Ran);

        // The task's own tab is reopened: its changes are back, and applying them settles it.
        _executor.StagedRunId = firstRun;
        _engine.Load("src/A.cs");
        _engine.Set(0, MutationLifecycleState.Applied);
        await Idle();

        Assert.Equal(PlanTaskStatus.Applied, Current(first).Status);
        Assert.Equal(new[] { "first", "second" }, _executor.Ran);
    }

    [Fact]
    public async Task Rejecting_a_task_rejects_its_open_changes_and_pauses_what_needs_it()
    {
        var first = Task(0, "first");
        var second = Task(1, "second", first);
        _executor.Stages(first.Prompt, "src/A.cs", "src/B.cs");
        await _plans.StartAsync(Plan(first, second));

        await _plans.RejectTaskAsync(first.Id);
        await Idle();

        Assert.All(_engine.Items, i => Assert.Equal(MutationLifecycleState.Discarded, i.State));
        Assert.Equal(PlanTaskStatus.Rejected, Current(first).Status);
        Assert.Equal(PlanTaskStatus.Paused, Current(second).Status);
    }

    [Fact]
    public async Task Rejecting_a_task_keeps_what_was_applied_and_settles_it_as_applied()
    {
        var first = Task(0, "first");
        _executor.Stages(first.Prompt, "src/A.cs", "src/B.cs");
        await _plans.StartAsync(Plan(first));
        _engine.Set(0, MutationLifecycleState.Applied);

        await _plans.RejectTaskAsync(first.Id);
        await Idle();

        Assert.Equal(MutationLifecycleState.Applied, _engine.Items[0].State);
        Assert.Equal(PlanTaskStatus.Applied, Current(first).Status);
    }

    [Fact]
    public async Task Rejecting_a_task_whose_run_is_not_staged_puts_its_run_back_first()
    {
        var first = Task(0, "first");
        _executor.Stages(first.Prompt, "src/A.cs");
        await _plans.StartAsync(Plan(first));
        var firstRun = _executor.TaskIds.Single();
        _executor.ShowOtherRun(); // another history tab holds the staging area

        await _plans.RejectTaskAsync(first.Id);
        await Idle();

        Assert.Equal(new[] { firstRun }, _executor.StagedPlanRuns);
        Assert.Equal(PlanTaskStatus.Rejected, Current(first).Status);
    }

    [Fact]
    public async Task Reopening_a_rejected_task_stages_its_changes_again_and_its_dependents_wait_for_it()
    {
        var first = Task(0, "first");
        var second = Task(1, "second", first);
        var third = Task(2, "third", second);
        _executor.Stages(first.Prompt, "src/A.cs");
        await _plans.StartAsync(Plan(first, second, third));
        var firstRun = _executor.TaskIds.Single();
        await _plans.RejectTaskAsync(first.Id);
        await Idle();
        Assert.Equal(PlanTaskStatus.Paused, Current(third).Status); // paused through second (decision 45)
        _executor.ShowOtherRun(); // the user looked at another tab meanwhile

        await _plans.ReopenTaskAsync(first.Id);

        Assert.Equal(PlanTaskStatus.Staged, Current(first).Status);
        Assert.Equal(PlanTaskStatus.Pending, Current(second).Status);
        Assert.Equal(PlanTaskStatus.Pending, Current(third).Status);
        Assert.Equal(firstRun, _executor.StagedRunId);
        Assert.All(_engine.Items, i => Assert.Equal(MutationLifecycleState.Ready, i.State));

        // Applying its changes now settles it as usual, and the task that needs it runs.
        _engine.Set(0, MutationLifecycleState.Applied);
        await Idle();
        Assert.Equal(PlanTaskStatus.Applied, Current(first).Status);
        Assert.Equal(new[] { "first", "second", "third" }, _executor.Ran);
    }

    [Fact]
    public async Task A_rejected_task_is_not_reopened_while_another_task_holds_the_staging_area()
    {
        var first = Task(0, "first");
        var independent = Task(1, "independent");
        _executor.Stages(first.Prompt, "src/A.cs");
        _executor.Stages(independent.Prompt, "src/B.cs");
        await _plans.StartAsync(Plan(first, independent));
        await _plans.RejectTaskAsync(first.Id);
        await Idle();
        Assert.Equal(PlanTaskStatus.Staged, Current(independent).Status); // the plan went on

        await Assert.ThrowsAsync<InvalidOperationException>(() => _plans.ReopenTaskAsync(first.Id));

        Assert.Equal(PlanTaskStatus.Rejected, Current(first).Status);
        Assert.Empty(_executor.StagedPlanRuns); // refused before touching the staging area
    }

    [Fact]
    public async Task Revising_a_staged_tasks_change_set_runs_that_task_again_with_the_note()
    {
        var first = Task(0, "first");
        var second = Task(1, "second", first);
        _executor.Stages(first.Prompt, "src/A.cs");
        _executor.Stages(ChangeSetRevisionPrompt.Compose("first", "Use a lock."), "src/A.cs"); // the revised run has changes too
        await _plans.StartAsync(Plan(first, second));
        var firstRun = _executor.TaskIds.Single();

        bool handled = await _plans.ReviseStagedRunAsync(firstRun, "Use a lock.");

        Assert.True(handled);
        Assert.Equal(new[] { "first", ChangeSetRevisionPrompt.Compose("first", "Use a lock.") }, _executor.Ran);
        Assert.Equal(PlanTaskStatus.Staged, Current(first).Status); // staged again, with the new run's changes
        Assert.Equal(_executor.TaskIds[1], Current(first).TaskRecordId);
        Assert.Equal(PlanTaskStatus.Pending, Current(second).Status);
    }

    // Chained, the next task is often generating while the user reviews this one. Revise then set the task Pending and
    // returned, the note was dropped, and the task later ran again from its plain prompt.
    [Fact]
    public async Task A_revision_asked_for_while_another_task_generates_runs_with_its_note_when_that_task_ends()
    {
        _chained = true;
        DeltaNamesNeedsNotOnDisk();
        var a = Task(0, "A");
        var b = Task(1, "B", a);
        string revisedA = ChangeSetRevisionPrompt.Compose("A", "Use a lock.");
        _executor.Stages("A", "src/A.cs");
        _executor.Stages(WithDelta("B", "A"), "src/B.cs");
        _executor.Stages(revisedA, "src/A.cs");
        var (bGenerating, releaseB) = _executor.HoldsUntilReleased(WithDelta("B", "A"));
        var started = _plans.StartAsync(Plan(a, b));
        await bGenerating;
        var aRun = _executor.TaskIds[0];

        Assert.True(await _plans.ReviseStagedRunAsync(aRun, "Use a lock.")); // B is generating: A cannot start yet
        Assert.Equal(new[] { "A", WithDelta("B", "A") }, _executor.Ran);

        releaseB.SetResult();
        await started;
        await Idle();

        Assert.Contains(revisedA, _executor.Ran);
        Assert.DoesNotContain("A", _executor.Ran.Skip(1)); // never again from its plain prompt
    }

    [Fact]
    public async Task Chained_a_revision_asked_while_another_task_generates_keeps_its_note_until_the_task_runs()
    {
        _chained = true;
        var a = Task(0, "A");
        var b = Task(1, "B", a);
        var plan = Plan(a, b);
        _executor.Stages("A", "src/A.cs");
        _executor.Stages(ChangeSetRevisionPrompt.Compose("A", "Use a lock."), "src/A.cs");
        _executor.BlocksUntilCancelled("B");
        var running = _plans.StartAsync(plan);
        await _executor.Blocked.WaitAsync(TimeSpan.FromSeconds(30)); // A staged, B generating on it
        Assert.Equal(PlanTaskStatus.Staged, Current(a).Status);

        // Asked while B generates: A waits, Pending, for a loop to start it, with the request saved on it.
        Assert.True(await _plans.ReviseStagedRunAsync(_executor.TaskIds[0], "Use a lock."));
        Assert.Equal(PlanTaskStatus.Pending, Current(a).Status);
        var stored = (await _store.GetPlanAsync(plan.Id))!.Tasks.Single(t => t.Id == a.Id);
        Assert.Equal("Use a lock.", stored.StartRequest?.RevisionNote);

        _plans.CancelRunningTask(plan.Id, b.Id);
        await running.WaitAsync(TimeSpan.FromSeconds(30));
        _executor.StopsBlocking("B");
        await _plans.RetryTaskAsync(b.Id); // the next loop starts A first: B needs it
        await Idle();

        Assert.Equal(ChangeSetRevisionPrompt.Compose("A", "Use a lock."), _executor.Ran.ElementAt(2));
        Assert.Equal(PlanTaskStatus.Staged, Current(a).Status);
        Assert.Null(Current(a).StartRequest); // used up by the run that took it
    }

    [Fact]
    public async Task A_run_that_is_not_the_plans_staged_task_is_not_revised_by_the_plan()
    {
        var first = Task(0, "first");
        _executor.Stages(first.Prompt, "src/A.cs");
        await _plans.StartAsync(Plan(first));

        Assert.False(await _plans.ReviseStagedRunAsync(Guid.NewGuid(), "Use a lock.")); // a typed prompt's run, say
        Assert.Equal(new[] { "first" }, _executor.Ran);
    }

    [Fact]
    public async Task A_task_action_on_a_saved_plan_applies_before_anything_else_runs()
    {
        var failed = Task(0, "failed") with { Status = PlanTaskStatus.Failed };
        var independent = Task(1, "independent");
        var saved = Plan(failed, independent) with { State = PlanState.Approved };
        await _store.SavePlanAsync(saved);

        await _plans.ActivateAsync(saved.Id);

        Assert.Equal(saved.Id, _plans.ActivePlan!.Id);
        Assert.Empty(_executor.Ran); // making it active runs nothing

        await _plans.RetryTaskAsync(failed.Id);

        Assert.Equal(new[] { "failed", "independent" }, _executor.Ran); // the retried task first, in plan order
    }

    [Theory]
    [InlineData(null, "TopDown")]
    [InlineData("LeftToRight", null)] // cleared
    public async Task The_graph_direction_of_a_saved_plan_is_saved_alone(string? before, string? after)
    {
        var applied = Task(0, "applied") with { Status = PlanTaskStatus.Applied, Warnings = new[] { "noted" } };
        var failed = Task(1, "failed") with { Status = PlanTaskStatus.Failed };
        var saved = Plan(applied, failed) with { State = PlanState.Approved, GraphLayoutOrientation = before };
        await _store.SavePlanAsync(saved);
        var announced = new List<PlanRecord>();
        _plans.PlanChanged += announced.Add;

        await _plans.SetGraphLayoutOrientationAsync(saved.Id, after);

        var stored = (await _store.GetPlanAsync(saved.Id))!;
        Assert.Equal(after, stored.GraphLayoutOrientation);
        Assert.Equal(saved with { GraphLayoutOrientation = after }, stored);
        Assert.Equal(new[] { PlanTaskStatus.Applied, PlanTaskStatus.Failed }, stored.Tasks.Select(t => t.Status));
        Assert.Equal(saved.UpdatedAtUtc, stored.UpdatedAtUtc);
        Assert.Empty(announced);
        Assert.Null(_plans.ActivePlan);
    }

    [Fact]
    public async Task An_equal_graph_direction_or_an_unknown_plan_saves_nothing()
    {
        var saved = Plan(Task(0, "only")) with { State = PlanState.Approved, GraphLayoutOrientation = "TopDown" };
        await _store.SavePlanAsync(saved);
        var announced = new List<PlanRecord>();
        _plans.PlanChanged += announced.Add;

        await _plans.SetGraphLayoutOrientationAsync(saved.Id, "TopDown");
        await _plans.SetGraphLayoutOrientationAsync(Guid.NewGuid(), "TopDown");

        Assert.Same(saved, await _store.GetPlanAsync(saved.Id)); // the store keeps the very record it was given
        Assert.Empty(announced);
    }

    [Fact]
    public async Task The_graph_direction_of_the_active_plan_is_kept_by_its_later_saves()
    {
        var first = Task(0, "first");
        var second = Task(1, "second", first);
        var saved = Plan(first, second) with { State = PlanState.Approved, GraphLayoutOrientation = "LeftToRight" };
        await _store.SavePlanAsync(saved);
        await _plans.ActivateAsync(saved.Id);
        Assert.Equal("LeftToRight", _plans.ActivePlan!.GraphLayoutOrientation); // a direction saved before is kept on activation
        var announced = new List<PlanRecord>();
        _plans.PlanChanged += announced.Add;

        await _plans.SetGraphLayoutOrientationAsync(saved.Id, "TopDown");

        Assert.Equal("TopDown", _plans.ActivePlan!.GraphLayoutOrientation);
        Assert.Equal("TopDown", (await _store.GetPlanAsync(saved.Id))!.GraphLayoutOrientation);
        Assert.Empty(announced);

        await _plans.ResumeAsync(saved.Id); // a task-state save

        Assert.Equal(new[] { "first", "second" }, _executor.Ran);
        Assert.NotEmpty(announced);
        Assert.All(announced, p => Assert.Equal("TopDown", p.GraphLayoutOrientation));
        Assert.Equal("TopDown", (await _store.GetPlanAsync(saved.Id))!.GraphLayoutOrientation);
    }

    [Fact]
    public async Task The_bookmark_of_a_saved_plan_is_saved_alone_and_kept_by_the_active_plans_later_saves()
    {
        var first = Task(0, "first");
        var saved = Plan(first, Task(1, "second", first)) with { State = PlanState.Approved };
        await _store.SavePlanAsync(saved);
        await _plans.ActivateAsync(saved.Id);
        var bookmark = PlanChangeBookmark.For(first.Id, ScopedMutationId.Direct("m1"));
        var announced = new List<PlanRecord>();
        _plans.PlanChanged += announced.Add;

        await _plans.SetBookmarkedChangeAsync(saved.Id, bookmark);

        Assert.Equal(bookmark, _plans.ActivePlan!.BookmarkedChange);
        Assert.Equal(bookmark, (await _store.GetPlanAsync(saved.Id))!.BookmarkedChange);
        Assert.Empty(announced);

        await _plans.ResumeAsync(saved.Id); // a task-state save

        Assert.NotEmpty(announced);
        Assert.All(announced, p => Assert.Equal(bookmark, p.BookmarkedChange));

        await _plans.SetBookmarkedChangeAsync(saved.Id, null);
        Assert.Null((await _store.GetPlanAsync(saved.Id))!.BookmarkedChange);
    }

    [Fact]
    public async Task A_plan_retired_after_the_caller_read_it_cannot_be_approved_from_the_stale_copy()
    {
        var draft = Plan(Task(0, "first"));
        await _store.SavePlanAsync(draft);
        await _plans.RetireAsync(draft); // a revision replaced it meanwhile

        await Assert.ThrowsAsync<InvalidOperationException>(() => _plans.StartAsync(draft)); // still a Draft in the caller's hands

        Assert.Equal(PlanState.Corrected, (await _store.GetPlanAsync(draft.Id))!.State);
        Assert.Empty(_executor.Ran);
    }

    [Fact]
    public async Task Retiring_a_plan_for_its_revision_saves_both_together()
    {
        var previous = Plan(Task(0, "first"));
        await _store.SavePlanAsync(previous);
        var revision = Plan(Task(0, "first, revised"));

        await _plans.RetireAsync(previous, revision);

        Assert.Equal(PlanState.Corrected, (await _store.GetPlanAsync(previous.Id))!.State);
        Assert.Equal(revision.Id, (await _store.GetPlanAsync(revision.Id))!.Id);
    }

    [Fact]
    public async Task Retiring_a_plan_announces_it_as_corrected()
    {
        var draft = Plan(Task(0, "first"));
        await _store.SavePlanAsync(draft);
        var announced = new List<PlanRecord>();
        _plans.PlanChanged += announced.Add;

        await _plans.RetireAsync(draft);

        Assert.Equal((draft.Id, PlanState.Corrected), (announced.Single().Id, announced.Single().State));
        Assert.Equal(PlanState.Corrected, (await _store.GetPlanAsync(draft.Id))!.State);
    }

    [Fact]
    public async Task A_change_handler_may_call_back_into_the_coordinator()
    {
        var first = Task(0, "first");
        var second = Task(1, "second", first);
        _executor.Stages(first.Prompt, "src/A.cs");
        bool? calledBack = null;
        bool calling = false;
        _plans.PlanChanged += plan =>
        {
            if (calling || plan.Tasks[0].TaskRecordId is not { } run) return;
            calling = true; // the warning it adds is a change too, announced to this handler again

            // Waiting here would never end if the change were announced while the coordinator still held its gate.
            calledBack = _plans.AddTaskWarningAsync(plan.Id, run, "noted by a handler").Wait(TimeSpan.FromSeconds(30));
        };

        await _plans.StartAsync(Plan(first, second));

        Assert.True(calledBack);
        Assert.Contains("noted by a handler", Current(first).Warnings!);
    }

    [Fact]
    public async Task Changes_are_announced_in_the_order_they_were_saved()
    {
        var first = Task(0, "first");
        var second = Task(1, "second", first);
        var seen = new List<string>();
        _plans.PlanChanged += plan => seen.Add(string.Join(",", plan.Tasks.Select(t => t.Status)));

        await _plans.StartAsync(Plan(first, second)); // neither task has changes: each is applied at once

        Assert.Equal(new[]
        {
            "Pending,Pending", "Generating,Pending", "Applied,Pending", "Applied,Generating", "Applied,Applied", "Applied,Applied"
        }, seen);
        Assert.Equal(_plans.ActivePlan!.UpdatedAtUtc, (await _store.GetPlanAsync(_plans.ActivePlan.Id))!.UpdatedAtUtc);
    }

    [Fact]
    public async Task A_failed_task_stops_the_plan_until_it_is_retried()
    {
        var first = Task(0, "first");
        var second = Task(1, "second", first);
        _executor.Fails(first.Prompt);

        await _plans.StartAsync(Plan(first, second));

        Assert.Equal(PlanTaskStatus.Failed, Current(first).Status);
        Assert.Equal(PlanTaskStatus.Pending, Current(second).Status);
        Assert.Equal(new[] { "first" }, _executor.Ran);
        Assert.True(PlanRunState.IsResumable(_plans.ActivePlan!));

        _executor.Succeeds(first.Prompt);
        await _plans.RetryTaskAsync(first.Id);

        Assert.Equal(new[] { "first", "first", "second" }, _executor.Ran);
        Assert.All(_plans.ActivePlan!.Tasks, t => Assert.Equal(PlanTaskStatus.Applied, t.Status));
    }

    [Fact]
    public async Task The_large_outline_question_is_asked_once_per_plan()
    {
        _executor.HitsLargeOutline = true;

        await _plans.StartAsync(Plan(Task(0, "first"), Task(1, "second")));

        Assert.Equal(1, _executor.ConfirmationsAsked);
        Assert.True(_plans.ActivePlan!.LargeOutlineConfirmed);
        Assert.Equal(new[] { "first", "second" }, _executor.Ran);
    }

    [Fact]
    public async Task A_saved_plan_resumes_and_restarts_the_task_that_was_generating()
    {
        var done = Task(0, "done") with { Status = PlanTaskStatus.Applied };
        var interrupted = Task(1, "interrupted") with { Status = PlanTaskStatus.Generating };
        var saved = Plan(done, interrupted) with { State = PlanState.Approved };
        await _store.SavePlanAsync(saved);

        var resumable = await _plans.FindPlanToShowAsync(_session);
        await _plans.ResumeAsync(resumable!.Id);

        Assert.Equal(saved.Id, resumable.Id);
        Assert.Equal(new[] { "interrupted" }, _executor.Ran);
        Assert.Equal(PlanTaskStatus.Applied, Current(interrupted).Status);
    }

    [Fact]
    public async Task Making_a_saved_plan_active_for_a_task_action_keeps_its_error_hold()
    {
        var held = Task(0, "held") with { Status = PlanTaskStatus.Applied, HoldsForErrors = true };
        var next = Task(1, "next");
        var saved = Plan(held, next) with { State = PlanState.Approved };
        await _store.SavePlanAsync(saved);

        await _plans.ActivateAsync(saved.Id);

        Assert.True(Current(held).HoldsForErrors);
        Assert.Empty(_executor.Ran); // the plan still waits on the new errors

        await _plans.ResumeAsync(saved.Id); // the user's Continue

        Assert.False(Current(held).HoldsForErrors);
        Assert.Equal(new[] { "next" }, _executor.Ran);
    }

    [Fact]
    public async Task A_task_left_staged_by_a_previous_run_waits_until_it_is_settled_by_hand()
    {
        var staged = Task(0, "staged") with { Status = PlanTaskStatus.Staged };
        var next = Task(1, "next");
        var saved = Plan(staged, next) with { State = PlanState.Approved };
        await _store.SavePlanAsync(saved);
        await _plans.ResumeAsync(saved.Id);

        _engine.Load("src/Other.cs"); // the engine holds some other task's changes
        _engine.Set(0, MutationLifecycleState.Applied);
        await Idle();
        Assert.Empty(_executor.Ran);

        await _plans.SettleTaskAsync(staged.Id, applied: true);

        Assert.Equal(PlanTaskStatus.Applied, Current(staged).Status);
        Assert.Equal(new[] { "next" }, _executor.Ran);
    }

    [Fact]
    public async Task Cancelling_the_plan_stops_the_running_task_and_cancels_the_rest()
    {
        var first = Task(0, "first");
        var second = Task(1, "second");
        _executor.BlocksUntilCancelled(first.Prompt);

        var running = _plans.StartAsync(Plan(first, second));
        await _executor.Started;
        await _plans.CancelPlanAsync();
        await running;

        var stored = (await _store.GetPlanAsync(_executor.Runs[0].PlanId))!;
        Assert.True(_executor.CancelCalled);
        Assert.Null(_plans.ActivePlan);
        Assert.All(stored.Tasks, t => Assert.Equal(PlanTaskStatus.Cancelled, t.Status));
        Assert.Equal(new[] { "first" }, _executor.Ran);
        Assert.False(PlanRunState.IsResumable(stored));
    }

    [Fact]
    public async Task A_run_that_throws_is_recorded_as_failed_and_can_be_retried()
    {
        var first = Task(0, "first");
        var second = Task(1, "second");
        _executor.Throws(first.Prompt);
        Exception? faulted = null;
        _plans.Faulted += ex => faulted = ex;

        await _plans.StartAsync(Plan(first, second));

        var failed = Current(first);
        Assert.Equal(PlanTaskStatus.Failed, failed.Status);
        Assert.Contains(failed.Warnings!, w => w.Contains("the run broke before it began"));
        Assert.False(_plans.IsRunning(_plans.ActivePlan!.Id, first.Id));
        Assert.Equal(PlanTaskStatus.Pending, Current(second).Status);
        Assert.IsType<InvalidOperationException>(faulted);

        _executor.NoLongerThrows(first.Prompt);
        await _plans.RetryTaskAsync(first.Id);
        Assert.NotEqual(PlanTaskStatus.Failed, Current(first).Status);
    }

    [Fact]
    public async Task Stop_cancels_only_the_task_the_plan_is_running()
    {
        var first = Task(0, "first");
        var second = Task(1, "second");
        _executor.BlocksUntilCancelled(first.Prompt);

        var running = _plans.StartAsync(Plan(first, second));
        await _executor.Started;
        var run = _executor.Runs[0];

        _plans.CancelRunningTask(run.PlanId, second.Id);
        _plans.CancelRunningTask(Guid.NewGuid(), run.PlannedTaskId);
        Assert.False(_executor.CancelCalled);
        Assert.True(_plans.IsRunning(run.PlanId, run.PlannedTaskId));

        _plans.CancelRunningTask(run.PlanId, run.PlannedTaskId);
        await running;

        Assert.True(_executor.CancelCalled);
        Assert.False(_plans.IsRunning(run.PlanId, run.PlannedTaskId));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Cancellation_during_predecessor_loading_never_dispatches_the_task(bool cancelEntirePlan)
    {
        var task = Task(0, "first");
        var plan = Plan(task);
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var resume = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        CancellationToken preparationToken = default;
        _delta.BeforeCompose = async ct =>
        {
            preparationToken = ct;
            entered.SetResult();
            await resume.Task; // The read completes even if the dependency does not honor cancellation.
        };

        var starting = _plans.StartAsync(plan);
        await entered.Task.WaitAsync(TimeSpan.FromSeconds(30));
        if (cancelEntirePlan) await _plans.CancelPlanAsync();
        else _plans.CancelRunningTask(plan.Id, task.Id);
        resume.SetResult();
        await starting.WaitAsync(TimeSpan.FromSeconds(30));

        Assert.True(preparationToken.IsCancellationRequested);
        Assert.Empty(_executor.Runs);
        Assert.Equal(PlanTaskStatus.Cancelled, Assert.Single((await _store.GetPlanAsync(plan.Id))!.Tasks).Status);
    }

    [Fact]
    public async Task Starting_a_draft_approves_it()
    {
        await _plans.StartAsync(Plan(Task(0, "only")));

        Assert.Equal(PlanState.Approved, _plans.ActivePlan!.State);
        Assert.Equal(PlanState.Approved, (await _store.GetPlanAsync(_plans.ActivePlan.Id))!.State);
    }

    [Fact]
    public async Task Drafts_and_corrected_plans_are_never_resumed()
    {
        var draft = Plan(Task(0, "draft"));
        var corrected = Plan(Task(0, "corrected")) with { State = PlanState.Corrected };
        await new PlanDrafts(_store, _plans).SaveAsync(draft);
        await _store.SavePlanAsync(corrected);

        Assert.Equal(draft.Id, (await _plans.FindPlanToShowAsync(_session))?.Id); // shown for editing, not resumed
        await Assert.ThrowsAsync<InvalidOperationException>(() => _plans.ResumeAsync(draft.Id));
        await Assert.ThrowsAsync<InvalidOperationException>(() => _plans.StartAsync(corrected));
        Assert.Empty(_executor.Ran);
    }

    [Fact]
    public async Task Another_plan_cannot_start_while_the_active_one_has_work()
    {
        var first = Task(0, "first");
        _executor.BlocksUntilCancelled(first.Prompt);
        var running = _plans.StartAsync(Plan(first));
        await _executor.Started;

        var other = Plan(Task(0, "other"));
        Assert.False(_plans.CanStart(other));
        await Assert.ThrowsAsync<InvalidOperationException>(() => _plans.StartAsync(other));

        await _plans.CancelPlanAsync();
        await running;
        Assert.True(_plans.CanStart(other));
    }

    [Fact]
    public async Task A_late_check_result_lands_on_the_task_it_belongs_to_after_the_plan_moved_on()
    {
        var first = Task(0, "first");
        var second = Task(1, "second");
        _executor.Stages(first.Prompt, "src/A.cs");
        await _plans.StartAsync(Plan(first, second));
        _engine.Set(0, MutationLifecycleState.Applied);
        await Idle();
        Assert.Equal(new[] { "first", "second" }, _executor.Ran); // the plan already moved on
        PlanRecord? changed = null;
        _plans.PlanChanged += p => changed = p;

        await _plans.AddTaskWarningAsync(_plans.ActivePlan!.Id, _executor.TaskIds[0], "1 new error(s) after its changes were applied: src/A.cs:3 CS1002");

        Assert.Equal(new[] { "1 new error(s) after its changes were applied: src/A.cs:3 CS1002" }, Current(first).Warnings);
        Assert.Null(Current(second).Warnings);
        Assert.NotNull(changed);
        Assert.Equal(Current(first).Warnings, (await _store.GetPlanAsync(changed!.Id))!.Tasks[0].Warnings);
    }

    [Fact]
    public async Task A_check_result_for_a_plan_that_is_not_running_is_saved_on_it()
    {
        var recordId = Guid.NewGuid();
        var saved = Plan(Task(0, "done") with { Status = PlanTaskStatus.Applied, TaskRecordId = recordId }) with { State = PlanState.Approved };
        await _store.SavePlanAsync(saved);

        await _plans.AddTaskWarningAsync(saved.Id, recordId, "2 new error(s)");
        await _plans.AddTaskWarningAsync(saved.Id, Guid.NewGuid(), "no such run: ignored");

        Assert.Equal(new[] { "2 new error(s)" }, (await _store.GetPlanAsync(saved.Id))!.Tasks[0].Warnings);
        Assert.Null(_plans.ActivePlan);
    }

    [Fact]
    public async Task Only_a_draft_can_be_saved_as_one()
    {
        await Assert.ThrowsAsync<InvalidOperationException>(() => new PlanDrafts(_store, _plans).SaveAsync(Plan() with { State = PlanState.Approved }));
    }

    [Fact]
    public async Task The_predecessor_changes_come_last_after_the_plan_challenges_and_the_revision_note()
    {
        var first = Task(0, "first");
        var challenges = new[] { new PlanRootChallenge("Risk", "Keep it thread-safe.", "Major", PassToTasks: true) };
        var plan = Plan(first) with { Challenges = challenges };
        string task = PlanTaskPrompt.Compose("first", challenges, goal: plan.Goal);
        _delta.Returns = (_, t) => t.Id == first.Id ? "PREDECESSOR CHANGES" : null;
        _executor.Stages(task + "\n\nPREDECESSOR CHANGES", "src/A.cs");
        await _plans.StartAsync(plan);

        await _plans.ReviseStagedRunAsync(_executor.TaskIds.Single(), "Use a lock.");

        // Last, so the journal can cut a prompt from the section's heading on and keep the revision note.
        Assert.Equal(ChangeSetRevisionPrompt.Compose(task, "Use a lock.") + "\n\nPREDECESSOR CHANGES", _executor.Runs[1].Prompt);
    }

    // --- Chained (setting on, decision 41) ---

    /// <summary>The fake delta names the needed tasks not on disk, as the real one sends their changes.</summary>
    private void DeltaNamesNeedsNotOnDisk() =>
        _delta.Returns = (plan, task) => PlanRunState.NeedsNotOnDisk(plan, task) is { Count: > 0 } needs
            ? "CHANGES OF " + string.Join(", ", needs.Select(n => n.Prompt))
            : null;

    private static string WithDelta(string prompt, params string[] needs) => $"{prompt}\n\nCHANGES OF {string.Join(", ", needs)}";

    /// <summary>Chained: A is staged, B (needing A) ran on A's changes in its own session; the plan is started.</summary>
    private async Task<(PlannedTask A, PlannedTask B)> StartChainedAsync()
    {
        _chained = true;
        DeltaNamesNeedsNotOnDisk();
        var a = Task(0, "A");
        var b = Task(1, "B", a);
        _executor.Stages("A", "src/A.cs");
        _executor.Stages(WithDelta("B", "A"), "src/B.cs");
        await _plans.StartAsync(Plan(a, b));
        return (a, b);
    }

    /// <summary>As <see cref="StartChainedAsync"/>, with C (needing B) staged on B's changes too.</summary>
    private async Task<(PlannedTask A, PlannedTask B, PlannedTask C)> StartChainedWithCAsync()
    {
        _chained = true;
        DeltaNamesNeedsNotOnDisk();
        var a = Task(0, "A");
        var b = Task(1, "B", a);
        var c = Task(2, "C", b);
        _executor.Stages("A", "src/A.cs");
        _executor.Stages(WithDelta("B", "A"), "src/B.cs");
        _executor.Stages(WithDelta("C", "B"), "src/C.cs");
        await _plans.StartAsync(Plan(a, b, c));
        return (a, b, c);
    }

    [Fact]
    public async Task Mark_applied_on_a_task_whose_needed_task_is_not_applied_is_refused()
    {
        var (_, b) = await StartChainedAsync();
        Assert.Equal(PlanTaskStatus.Staged, Current(b).Status);

        var refused = await Assert.ThrowsAsync<InvalidOperationException>(() => _plans.SettleTaskAsync(b.Id, applied: true));
        Assert.StartsWith("Apply task 1 first", refused.Message);
        Assert.Equal(PlanTaskStatus.Staged, Current(b).Status);

        await _plans.SettleTaskAsync(b.Id, applied: false); // rejecting is never held back
        Assert.Equal(PlanTaskStatus.Rejected, Current(b).Status);
    }

    [Fact]
    public async Task Chained_B_starts_on_a_staged_A_in_its_own_session_and_C_waits_until_A_is_applied()
    {
        var (a, b, c) = await StartChainedWithCAsync();

        // A staged in the selected session; B ran on it in a session of its own, with A's changes; C waits.
        Assert.Equal(new[] { "A", WithDelta("B", "A") }, _executor.Ran);
        Assert.Equal(new[] { false, true }, _executor.Runs.Select(r => r.InOwnSession));
        Assert.Equal(PlanTaskStatus.Staged, Current(a).Status);
        Assert.Equal(PlanTaskStatus.Staged, Current(b).Status);
        Assert.Equal(PlanTaskStatus.Pending, Current(c).Status);
        var (aRun, bRun) = (_executor.TaskIds[0], _executor.TaskIds[1]);
        Assert.True(_executor.HasOwn(bRun));

        // B's changes may not be applied before A's (decision 37); A's may.
        Assert.Equal("Apply task 1 first: this task's changes are written against its changes.", _executor.ApplyBlocks[bRun]);
        Assert.False(_executor.ApplyBlocks.TryGetValue(aRun, out var aBlock) && aBlock != null);

        // A applied in its own session: it settles alone, its session goes, B may be applied, C starts with B's changes only.
        _engine.Set(0, MutationLifecycleState.Applied);
        await Idle();

        Assert.Equal(PlanTaskStatus.Applied, Current(a).Status);
        Assert.Equal(PlanTaskStatus.Staged, Current(b).Status);
        Assert.Contains(aRun, _executor.Removed);
        Assert.Null(_executor.ApplyBlocks[bRun]);
        Assert.Equal(new[] { "A", WithDelta("B", "A"), WithDelta("C", "B") }, _executor.Ran);
        Assert.True(_executor.Runs[2].InOwnSession); // B is still staged
        Assert.Equal(PlanTaskStatus.Staged, Current(c).Status);

        // B settled on its own session, unshown: C's session is untouched and C may now be applied.
        _executor.Own(bRun).Set(0, MutationLifecycleState.Applied);
        await Idle();

        Assert.Equal(PlanTaskStatus.Applied, Current(b).Status);
        Assert.False(_executor.HasOwn(bRun));
        Assert.Equal(PlanTaskStatus.Staged, Current(c).Status);
        Assert.Null(_executor.ApplyBlocks[_executor.TaskIds[2]]);
    }

    [Fact]
    public async Task Chained_rejecting_a_task_acts_on_its_own_session_only()
    {
        var (a, b) = await StartChainedAsync();
        var bRun = _executor.TaskIds[1];

        await _plans.RejectTaskAsync(b.Id);
        await Idle();

        Assert.Equal(PlanTaskStatus.Rejected, Current(b).Status);
        Assert.Empty(_executor.StagedPlanRuns); // its live session was used: nothing restored, nothing shown
        Assert.Equal(MutationLifecycleState.Ready, _engine.Items[0].State); // A's changes untouched
        Assert.Equal(PlanTaskStatus.Staged, Current(a).Status);
        Assert.Contains(bRun, _executor.Removed);
    }

    [Fact]
    public async Task Chained_B_follows_what_was_applied_of_A_before_it_may_apply_itself()
    {
        // A's change as history has it: the one the fake session stages ("m0", replacing S in src/A.cs).
        _delta.Snapshots = _ => new TaskGraphSnapshot(
            new ChangeSet("Moderate", "", false, "None", Array.Empty<PlanChallenge>(), Array.Empty<PlanAlternative>(),
                new[] { new MutationTarget("m0", "src/A.cs", "d", "S", MutationAction.ReplaceSymbol, "a") }),
            "raw", null, Array.Empty<string>(), true,
            new[] { new MutationOverlay(ScopedMutationId.DirectScope, "m0", MutationState.Pending, MutationAction.ReplaceSymbol, "a", null, false, null) },
            Array.Empty<ScopedMutationId>());
        await StartChainedAsync();
        var (aRun, bRun) = (_executor.TaskIds[0], _executor.TaskIds[1]);
        Assert.Empty(_executor.Followed);

        var edit = new AppliedEdit(ScopedMutationId.Direct("m0"), "src/A.cs", "before", "after");
        _executor.AppliedEdits[aRun] = new[] { edit };
        _engine.Set(0, MutationLifecycleState.Applied);
        await Idle();

        var followed = _executor.Followed.First();
        Assert.Equal(bRun, followed.Run);
        Assert.Equal(new[] { edit }, followed.Edits);
        Assert.True(followed.WasBlocked); // else B could be applied against the old copy
        Assert.Null(_executor.ApplyBlocks[bRun]);
    }

    [Fact]
    public async Task Chained_an_error_hold_from_one_applied_task_holds_the_plan_while_others_are_staged()
    {
        var check = new PerRunErrorCheck();
        _plans.ErrorCheck = check;
        var (a, b, c) = await StartChainedWithCAsync();
        var (aRun, bRun) = (_executor.TaskIds[0], _executor.TaskIds[1]);
        check.Errors[aRun] = "1 new error(s) after A";

        // A applied with new errors: the plan holds, so C (which only needed A applied) does not start.
        _engine.Set(0, MutationLifecycleState.Applied);
        await Idle();
        Assert.True(Current(a).HoldsForErrors);
        Assert.Equal(PlanTaskStatus.Pending, Current(c).Status);
        Assert.Equal(2, _executor.Ran.Count());

        // B applied clean meanwhile: checked on its own, and A still holds the plan.
        _executor.Own(bRun).Set(0, MutationLifecycleState.Applied);
        await Idle();
        Assert.Equal(new[] { aRun, bRun }, check.Checked);
        Assert.Equal(PlanTaskStatus.Applied, Current(b).Status);
        Assert.True(Current(a).HoldsForErrors);
        Assert.Equal(2, _executor.Ran.Count());

        // A's fix released it: C starts, on applied code (nothing staged, so in the selected session).
        await _plans.ReleaseErrorHoldAsync(_plans.ActivePlan!.Id, aRun);
        Assert.Equal("C", _executor.Ran.Last());
        Assert.False(_executor.Runs.Last().InOwnSession);
    }

    [Fact]
    public async Task Chained_a_task_keeps_what_it_received_of_the_tasks_it_needs_and_runs_with_their_symbols()
    {
        var (a, b) = await StartChainedAsync();

        Assert.Null(Current(a).ReceivedPredecessors);
        var received = Current(b).ReceivedPredecessors;
        Assert.NotNull(received);
        Assert.Equal("hash of B", received!.Hash);
        Assert.Equal(new[] { a.Id }, received.Changes.Select(ch => ch.NeededTaskId));
        Assert.Equal(received.Changes, (await _store.GetPlanAsync(_plans.ActivePlan!.Id))!.Tasks.Single(t => t.Id == b.Id).ReceivedPredecessors!.Changes);
        Assert.Null(_executor.Runs[0].PredecessorSymbols);
        Assert.Equal(new[] { "Symbol of A" }, _executor.Runs[1].PredecessorSymbols);
    }

    [Fact]
    public async Task With_the_setting_off_a_task_waits_until_the_task_it_needs_is_applied()
    {
        var a = Task(0, "A");
        var b = Task(1, "B", a);
        _executor.Stages("A", "src/A.cs");

        await _plans.StartAsync(Plan(a, b));
        Assert.Equal(new[] { "A" }, _executor.Ran);

        _chained = true; // read at the next start decision
        await _plans.ResumeAsync(_plans.ActivePlan!.Id); // any action that asks the policy again
        Assert.Equal(new[] { "A", "B" }, _executor.Ran);
        Assert.True(_executor.Runs[1].InOwnSession);
    }

    [Fact]
    public async Task Cancelling_the_plan_drops_the_sessions_of_its_staged_tasks()
    {
        await StartChainedAsync();

        await _plans.CancelPlanAsync();

        Assert.Equal(new[] { _executor.TaskIds[0], _executor.TaskIds[1] }, _executor.Removed);
        Assert.False(_executor.HasOwn(_executor.TaskIds[1]));
    }

    // --- Completed (decision 42) and cancel with dependents (decision 45) ---

    [Theory]
    [InlineData(MutationLifecycleState.Applied, PlanTaskStatus.Applied)]
    [InlineData(MutationLifecycleState.Discarded, PlanTaskStatus.Rejected)]
    public async Task Chained_a_completed_task_keeps_its_apply_order_and_settles_as_usual(MutationLifecycleState final, PlanTaskStatus settled)
    {
        var (a, b) = await StartChainedAsync();
        var bRun = _executor.TaskIds[1];

        await _plans.CompleteTaskAsync(b.Id);
        Assert.Equal(PlanTaskStatus.Completed, Current(b).Status);
        Assert.StartsWith("Apply task 1 first", _executor.ApplyBlocks[bRun]);

        _engine.Set(0, MutationLifecycleState.Applied);
        await Idle();
        Assert.Null(_executor.ApplyBlocks[bRun]);

        _executor.Own(bRun).Set(0, final);
        await Idle();

        Assert.Equal(settled, Current(b).Status);
        Assert.False(_executor.HasOwn(bRun));
        Assert.Equal(new[] { (b.Id, PlanTaskStatus.Completed), (a.Id, PlanTaskStatus.Applied), (b.Id, settled) }, _completed.Calls);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Chained_rejecting_a_task_pauses_the_started_tasks_that_used_it_and_the_others_go_on(bool bGenerating)
    {
        _chained = true;
        DeltaNamesNeedsNotOnDisk();
        var a = Task(0, "A");
        var b = Task(1, "B", a);
        var c = Task(2, "C", b);
        var d = Task(3, "D");
        _executor.Stages("A", "src/A.cs");
        if (bGenerating) _executor.BlocksUntilCancelled(WithDelta("B", "A"));
        else _executor.Stages(WithDelta("B", "A"), "src/B.cs");

        var running = _plans.StartAsync(Plan(a, b, c, d));
        // The start is the caller's own work, not background work: wait for B to block, or for the start to end.
        if (bGenerating) await _executor.Blocked.WaitAsync(TimeSpan.FromSeconds(30));
        else await running.WaitAsync(TimeSpan.FromSeconds(30));
        await Idle();
        Assert.Equal(bGenerating ? PlanTaskStatus.Generating : PlanTaskStatus.Staged, Current(b).Status);
        var bRun = _executor.TaskIds[1];

        await _plans.RejectTaskAsync(a.Id);
        await running.WaitAsync(TimeSpan.FromSeconds(30));
        await Idle();

        Assert.Equal(PlanTaskStatus.Rejected, Current(a).Status);
        Assert.Equal(PlanTaskStatus.Paused, Current(b).Status);
        Assert.Equal(PlanTaskStatus.Paused, Current(c).Status);
        Assert.Equal(bGenerating, _executor.CancelCalled);
        Assert.Contains(bRun, _executor.Removed);
        Assert.False(_executor.HasOwn(bRun));
        Assert.Equal("D", _executor.Ran.Last());
        Assert.Equal(PlanTaskStatus.Applied, Current(d).Status);
    }

    [Fact]
    public async Task Dropping_a_task_pauses_the_started_tasks_that_used_it()
    {
        _chained = true;
        var a = Task(0, "A") with { Status = PlanTaskStatus.Paused };
        var b = Task(1, "B", a) with { Status = PlanTaskStatus.Completed, TaskRecordId = Guid.NewGuid() };
        var c = Task(2, "C", b);
        var plan = Plan(a, b, c) with { State = PlanState.Approved };
        await _store.SavePlanAsync(plan);
        await _plans.ActivateAsync(plan.Id);

        await _plans.ResolvePausedAsync(a.Id, regenerate: false);

        Assert.Equal(PlanTaskStatus.Dropped, Current(a).Status);
        Assert.Equal(PlanTaskStatus.Paused, Current(b).Status);
        Assert.Equal(PlanTaskStatus.Paused, Current(c).Status);
        Assert.Contains(b.TaskRecordId!.Value, _executor.Removed);
    }

    // --- Stale (decisions 39, 43, 44) ---

    private static readonly MutationTarget[] ATargets =
    {
        new("m1", "src/A.cs", "Describe m1", "Foo", MutationAction.ReplaceSymbol, "void Foo()"),
        new("m2", "src/A.cs", "Describe m2", "Bar", MutationAction.ReplaceSymbol, "void Bar()")
    };

    /// <summary>A's change set: Foo and Bar in src/A.cs, as they are now.</summary>
    private static TaskGraphSnapshot AChanges(bool barDiscarded = false, string fooCode = "void Foo() { }", bool fooMarkedDone = false) =>
        new(new ChangeSet("Moderate", "notes", false, "None", Array.Empty<PlanChallenge>(), Array.Empty<PlanAlternative>(), ATargets),
            "raw", null, Array.Empty<string>(), true,
            new[]
            {
                new MutationOverlay(ScopedMutationId.DirectScope, "m1", fooMarkedDone ? MutationState.Applied : MutationState.Pending, MutationAction.ReplaceSymbol, "void Foo()", fooCode, false, null) { IsMarkedDone = fooMarkedDone },
                new MutationOverlay(ScopedMutationId.DirectScope, "m2", MutationState.Pending, MutationAction.ReplaceSymbol, "void Bar()", "void Bar() { }", barDiscarded, null)
            },
            Array.Empty<ScopedMutationId>());

    /// <summary>Chained A → B → C: A staged, B staged on A's changes in its own session, C waiting.</summary>
    private async Task<(PlannedTask A, PlannedTask B, PlannedTask C)> StageAAndBOnItAsync()
    {
        _chained = true;
        DeltaNamesNeedsNotOnDisk();
        var a = Task(0, "A");
        var b = Task(1, "B", a);
        var c = Task(2, "C", b);
        _changeSets["A"] = AChanges();
        _executor.Stages("A", "src/A.cs");
        _executor.Stages(WithDelta("B", "A"), "src/B.cs");
        _executor.Stages("B", "src/B.cs");
        _executor.Stages(WithDelta("C", "B"), "src/C.cs");
        await _plans.StartAsync(Plan(a, b, c));
        Assert.Equal(PlanTaskStatus.Staged, Current(b).Status);
        return (a, b, c);
    }

    [Fact]
    public async Task Chained_a_change_discarded_after_B_used_it_makes_B_stale_until_it_is_regenerated()
    {
        var (a, b, c) = await StageAAndBOnItAsync();
        var bRun = _executor.TaskIds[1];

        _changeSets["A"] = AChanges(barDiscarded: true);
        await _plans.CompleteTaskAsync(a.Id);

        Assert.Equal("Task 1's change Bar in src/A.cs was discarded after this task used it.", Current(b).StaleReason);
        Assert.Equal(PlanTaskStatus.Staged, Current(b).Status);

        // A applied: C would start on B, but a stale B is no base.
        _engine.Set(0, MutationLifecycleState.Applied);
        await Idle();
        Assert.Equal(PlanTaskStatus.Applied, Current(a).Status);
        Assert.Equal(PlanTaskStatus.Pending, Current(c).Status);
        Assert.Equal(2, _executor.Runs.Count);

        // Regenerate: B runs again on A as it is now (applied, so no delta), its old session goes, then C starts on it.
        await _plans.RegenerateRunAsync(b.Id);

        Assert.Equal(new[] { "A", WithDelta("B", "A"), "B", WithDelta("C", "B") }, _executor.Ran);
        Assert.Null(Current(b).StaleReason);
        Assert.Null(Current(b).ReceivedPredecessors);
        Assert.Contains(bRun, _executor.Removed);
    }

    [Fact]
    public async Task A_staged_task_regenerated_runs_again_from_the_start_and_its_old_session_goes()
    {
        var first = Task(0, "first");
        var second = Task(1, "second", first);
        _executor.Stages(first.Prompt, "src/A.cs");
        await _plans.StartAsync(Plan(first, second));
        Assert.Equal(PlanTaskStatus.Staged, Current(first).Status);
        var oldRun = _executor.TaskIds[0];

        // Its code was made without its files (or is otherwise bad): the user makes the change set again.
        await _plans.RegenerateRunAsync(first.Id);

        Assert.Equal(new[] { "first", "first" }, _executor.Ran);
        Assert.Equal(PlanTaskStatus.Staged, Current(first).Status);
        Assert.Contains(oldRun, _executor.Removed);
        Assert.Equal(PlanTaskStatus.Pending, Current(second).Status);
    }

    [Fact]
    public async Task Regenerate_refuses_a_task_that_is_neither_staged_nor_stale()
    {
        var first = Task(0, "first");
        _executor.Stages(first.Prompt, "src/A.cs");
        await _plans.StartAsync(Plan(first));
        _engine.Set(0, MutationLifecycleState.Applied);
        await Idle();
        Assert.Equal(PlanTaskStatus.Applied, Current(first).Status);

        await _plans.RegenerateRunAsync(first.Id);

        Assert.Equal(new[] { "first" }, _executor.Ran);
    }

    [Fact]
    public async Task A_staged_task_regenerated_without_earlier_changes_runs_without_its_needed_tasks_changes()
    {
        var (_, b) = await StartChainedAsync();
        var bRun = _executor.TaskIds[1];
        _executor.Stages("B", "src/B.cs");

        // From the Task Root's menu: the staged run is mapped to its plan task.
        Assert.True(await _plans.RegenerateStagedRunAsync(bRun, withoutEarlierChanges: true));

        Assert.Equal(new[] { "A", WithDelta("B", "A"), "B" }, _executor.Ran);
        Assert.Equal(PlanTaskStatus.Staged, Current(b).Status);
        Assert.Contains(bRun, _executor.Removed);

        // Regenerate alone sends the needed tasks' changes again.
        Assert.True(await _plans.RegenerateStagedRunAsync(_executor.TaskIds[2], withoutEarlierChanges: false));
        Assert.Equal(WithDelta("B", "A"), _executor.Ran.Last());
    }

    [Fact]
    public async Task Regenerating_a_run_outside_the_plan_is_left_to_the_caller()
    {
        var first = Task(0, "first");
        _executor.Stages(first.Prompt, "src/A.cs");
        await _plans.StartAsync(Plan(first));

        Assert.False(await _plans.RegenerateStagedRunAsync(Guid.NewGuid(), withoutEarlierChanges: true));
        Assert.Equal(new[] { "first" }, _executor.Ran);
    }

    [Fact]
    public async Task Chained_B_still_generating_when_A_completes_with_a_change_is_restarted()
    {
        _chained = true;
        DeltaNamesNeedsNotOnDisk();
        var a = Task(0, "A");
        var b = Task(1, "B", a);
        _changeSets["A"] = AChanges();
        _executor.Stages("A", "src/A.cs");
        _executor.BlocksUntilCancelled(WithDelta("B", "A"));
        var running = _plans.StartAsync(Plan(a, b));
        // INVARIANT: B must be blocked before it stops blocking, or its run ends on its own (no cancel) under load.
        await _executor.Blocked.WaitAsync(TimeSpan.FromSeconds(30));
        Assert.Equal(PlanTaskStatus.Generating, Current(b).Status);
        var firstB = _executor.TaskIds[1];
        _executor.StopsBlocking(WithDelta("B", "A"));
        _executor.Stages(WithDelta("B", "A"), "src/B.cs");

        _changeSets["A"] = AChanges(fooCode: "void Foo() { Other(); }");
        await _plans.CompleteTaskAsync(a.Id);
        await running.WaitAsync(TimeSpan.FromSeconds(30));

        Assert.True(_executor.CancelCalled);
        Assert.Equal(new[] { "A", WithDelta("B", "A"), WithDelta("B", "A") }, _executor.Ran);
        Assert.Contains(firstB, _executor.Removed);
        Assert.Equal(PlanTaskStatus.Staged, Current(b).Status);
        Assert.Null(Current(b).StaleReason);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Chained_A_completed_as_B_received_it_leaves_B_alone_and_a_change_marked_done_only_warns(bool markedDone)
    {
        var (a, b, _) = await StageAAndBOnItAsync();
        var warningsBefore = Current(b).Warnings?.Count ?? 0;

        _changeSets["A"] = AChanges(fooMarkedDone: markedDone);
        await _plans.CompleteTaskAsync(a.Id);

        Assert.Null(Current(b).StaleReason);
        Assert.Equal(PlanTaskStatus.Staged, Current(b).Status);
        Assert.Equal(2, _executor.Runs.Count);
        var added = (Current(b).Warnings ?? Array.Empty<string>()).Skip(warningsBefore).ToList();
        if (markedDone) Assert.Equal("Task 1's change Foo in src/A.cs was marked done without being applied: check the file has it.", Assert.Single(added));
        else Assert.Empty(added);
    }

    [Fact]
    public async Task Chained_no_task_starts_on_a_dependent_before_the_drift_check_of_its_needed_task_is_saved()
    {
        var (a, b, c) = await StageAAndBOnItAsync();
        var planId = _plans.ActivePlan!.Id;
        _changeSets["A"] = AChanges(barDiscarded: true);
        var release = new TaskCompletionSource();
        _completed.Blocks = release.Task;

        // A pause, not Idle(): A's settle is held on its drift check until release, so the coordinator is not idle.
        // The pauses give a wrong start a chance to happen before the check is saved.
        _engine.Set(0, MutationLifecycleState.Applied); // A settles; its drift check is still running
        await System.Threading.Tasks.Task.Delay(10);
        var resumed = _plans.ResumeAsync(planId); // a start decision meanwhile
        await System.Threading.Tasks.Task.Delay(10);
        release.SetResult();
        await resumed.WaitAsync(TimeSpan.FromSeconds(30));
        await Idle();

        Assert.Equal(PlanTaskStatus.Applied, Current(a).Status);
        Assert.NotNull(Current(b).StaleReason);
        Assert.DoesNotContain(WithDelta("C", "B"), _executor.Ran);
        Assert.Equal(PlanTaskStatus.Pending, Current(c).Status);
    }

    /// <summary>The completion hook's calls (each task and the status it entered), answered by the real drift check.</summary>
    // --- Fixes from the plan-coordinator review (2026-12-19) ---

    [Theory]
    [InlineData(MutationLifecycleState.Applied)]
    [InlineData(MutationLifecycleState.Discarded)]
    public async Task A_task_waits_while_a_change_is_armed_in_the_session_it_would_take_over_and_starts_once_it_ends(MutationLifecycleState end)
    {
        var only = Task(0, "only");
        _engine.Load("src/Typed.cs"); // a typed prompt's change, armed in the selected session
        _engine.Set(0, MutationLifecycleState.Armed);

        await _plans.StartAsync(Plan(only));

        Assert.Empty(_executor.Ran); // the selected session is not cleared from under the armed change
        Assert.Equal(PlanTaskStatus.Pending, Current(only).Status);
        Assert.Equal(PlanCoordinator.ArmedChangeHoldReason, _plans.StartHeldReason(_plans.ActivePlan!.Id));

        _engine.Set(0, end);
        await Idle();

        Assert.Equal(new[] { "only" }, _executor.Ran);
        Assert.Null(_plans.StartHeldReason(_plans.ActivePlan!.Id));
    }

    [Fact]
    public async Task A_start_refused_by_a_change_armed_and_ended_in_the_meantime_is_tried_again()
    {
        var only = Task(0, "only");
        _engine.Load("src/Typed.cs");
        _executor.RefuseNextStart = () =>
        {
            _engine.Set(0, MutationLifecycleState.Armed);     // armed after the plan decided to start the task
            _engine.Set(0, MutationLifecycleState.Discarded); // and ended before the refusal is recorded
            return true;
        };

        await _plans.StartAsync(Plan(only));
        await Idle();

        Assert.Equal(new[] { "only" }, _executor.Ran);
        Assert.Null(_plans.StartHeldReason(_plans.ActivePlan!.Id));
    }

    [Fact]
    public async Task The_arming_HUD_says_the_plan_waits_while_its_change_is_armed()
    {
        using var hud = new ActiveArmingHudViewModel(
            new MutationWorkflowEngine(new FakeMutationStagingDispatcher()), new ImmediateUiDispatcher(), TestSettings.NewManager(), plans: _plans);
        var only = Task(0, "only");
        _engine.Load("src/Typed.cs");
        _engine.Set(0, MutationLifecycleState.Armed);

        await _plans.StartAsync(Plan(only));

        Assert.True(hud.HasPlanWaiting);
        Assert.Equal(ActiveArmingHudViewModel.PlanWaitingMessage, hud.PlanWaitingText);

        _engine.Set(0, MutationLifecycleState.Applied);
        await Idle();

        Assert.False(hud.HasPlanWaiting);
    }

    [Fact]
    public async Task Continue_right_after_a_run_started_on_the_active_plan_keeps_that_run()
    {
        var only = Task(0, "only");
        var (generating, release) = _executor.HoldsUntilReleased("only");
        var started = _plans.StartAsync(Plan(only));
        await generating.WaitAsync(TimeSpan.FromSeconds(30));

        await _plans.ResumeAsync(_plans.ActivePlan!.Id); // a Generating task of the active plan is running, not left by a crash

        Assert.Equal(PlanTaskStatus.Generating, Current(only).Status);
        release.SetResult();
        await started.WaitAsync(TimeSpan.FromSeconds(30));
        await Idle();

        Assert.Equal(new[] { "only" }, _executor.Ran);
        Assert.Equal(PlanTaskStatus.Applied, Current(only).Status); // its run was recorded, not thrown away
    }

    [Fact]
    public async Task After_a_restart_a_restored_dependent_run_may_not_apply_until_the_task_it_needs_is_applied()
    {
        var aRun = Guid.NewGuid();
        var bRun = Guid.NewGuid();
        var a = Task(0, "A") with { Status = PlanTaskStatus.Staged, TaskRecordId = aRun };
        var b = Task(1, "B", a) with { Status = PlanTaskStatus.Staged, TaskRecordId = bRun };
        var saved = Plan(a, b) with { State = PlanState.Approved };
        await _store.SavePlanAsync(saved);
        await _store.SaveTaskAsync(new TaskRecord() with { Id = bRun, SessionId = _session, PlanId = saved.Id });
        _executor.HasRun(bRun, "src/B.cs");

        _executor.ShowRun(bRun); // history restores B's run; no plan is active yet
        await Idle();

        Assert.Null(_plans.ActivePlan);
        Assert.NotNull(_executor.ApplyBlocks[bRun]);

        await _plans.ActivateAsync(saved.Id);
        await _plans.SettleTaskAsync(a.Id, applied: true);

        Assert.Null(_executor.ApplyBlocks[bRun]);
    }

    [Fact]
    public async Task Activating_a_saved_plan_blocks_a_dependent_run_restored_before_it()
    {
        var aRun = Guid.NewGuid();
        var bRun = Guid.NewGuid();
        var a = Task(0, "A") with { Status = PlanTaskStatus.Staged, TaskRecordId = aRun };
        var b = Task(1, "B", a) with { Status = PlanTaskStatus.Staged, TaskRecordId = bRun };
        var saved = Plan(a, b) with { State = PlanState.Approved };
        await _store.SavePlanAsync(saved);
        _executor.HasRun(bRun, "src/B.cs");
        _executor.ShowRun(bRun); // no history record names its plan here: the restore alone cannot block it
        await Idle();
        Assert.False(_executor.ApplyBlocks.ContainsKey(bRun));

        await _plans.ActivateAsync(saved.Id);

        Assert.NotNull(_executor.ApplyBlocks[bRun]);
    }

    [Fact]
    public async Task A_needed_task_applied_while_the_prompt_is_written_restarts_the_run_on_it()
    {
        _chained = true;
        DeltaNamesNeedsNotOnDisk();
        var a = Task(0, "A");
        var b = Task(1, "B", a);
        _executor.Stages("A", "src/A.cs");
        int composes = 0;
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var resume = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _delta.BeforeCompose = async _ =>
        {
            if (Interlocked.Increment(ref composes) != 2) return; // B's first prompt, written while A is staged
            entered.SetResult();
            await resume.Task;
        };

        var started = _plans.StartAsync(Plan(a, b));
        await entered.Task.WaitAsync(TimeSpan.FromSeconds(30));
        await _plans.SettleTaskAsync(a.Id, applied: true); // between B's read of A's changes and its record of them
        resume.SetResult();
        await started.WaitAsync(TimeSpan.FromSeconds(30));
        await Idle();

        Assert.Equal(3, composes);
        Assert.Equal(new[] { "A", "B" }, _executor.Ran); // B ran on A as applied, not on its changes as not on disk yet
    }

    [Fact]
    public async Task What_an_earlier_run_received_is_cleared_when_the_task_starts_again()
    {
        var a = Task(0, "A") with { Status = PlanTaskStatus.Applied };
        var b = Task(1, "B", a) with
        {
            ReceivedPredecessors = new PredecessorFingerprint("old", new[] { new ReceivedPredecessorChange(a.Id, ScopedMutationId.DirectScope, "m0", "Pending", "old code") })
        };
        var saved = Plan(a, b) with { State = PlanState.Approved };
        await _store.SavePlanAsync(saved);
        var (generating, release) = _executor.HoldsUntilReleased("B");

        var resumed = _plans.ResumeAsync(saved.Id);
        await generating.WaitAsync(TimeSpan.FromSeconds(30));

        Assert.Equal(PlanTaskStatus.Generating, Current(b).Status);
        Assert.Null(Current(b).ReceivedPredecessors);
        release.SetResult();
        await resumed.WaitAsync(TimeSpan.FromSeconds(30));
    }

    [Fact]
    public async Task Retiring_saves_the_active_plans_task_states_not_the_callers_copy()
    {
        var first = Task(0, "first");
        var plan = Plan(first);
        _executor.Stages(first.Prompt, "src/A.cs");
        await _plans.StartAsync(plan);

        await _plans.RetireAsync(plan); // the caller's copy is the draft, its task still Pending

        var stored = (await _store.GetPlanAsync(plan.Id))!;
        Assert.Equal(PlanState.Corrected, stored.State);
        Assert.Equal(PlanTaskStatus.Staged, stored.Tasks.Single().Status);
        Assert.Equal(_executor.TaskIds[0], stored.Tasks.Single().TaskRecordId);
    }

    [Fact]
    public async Task A_draft_copy_of_a_plan_approved_meanwhile_is_neither_discarded_nor_started_again()
    {
        var plan = Plan(Task(0, "only"));
        await _store.SavePlanAsync(plan with { State = PlanState.Approved });

        await Assert.ThrowsAsync<InvalidOperationException>(() => _plans.DiscardDraftAsync(plan));
        await Assert.ThrowsAsync<InvalidOperationException>(() => _plans.StartAsync(plan));

        Assert.Equal(PlanState.Approved, (await _store.GetPlanAsync(plan.Id))!.State);
        Assert.Empty(_executor.Ran);
    }

    [Fact]
    public async Task A_task_stale_for_one_needed_task_keeps_that_cause_when_another_makes_it_stale()
    {
        var a = Task(0, "A") with { Status = PlanTaskStatus.Applied };
        var b = Task(1, "B") with { Status = PlanTaskStatus.Staged, TaskRecordId = Guid.NewGuid() };
        var c = Task(2, "C", a, b) with { Status = PlanTaskStatus.Staged, TaskRecordId = Guid.NewGuid(), StaleReason = "Task 1 changed." };
        var saved = Plan(a, b, c) with { State = PlanState.Approved };
        await _store.SavePlanAsync(saved);
        var check = new FixedDrift(new DependentDrift(c.Id, new[] { new PredecessorDriftCause(PredecessorDriftKind.Changed, "Task 2 changed.") }));
        using var plans = new PlanCoordinator(_store, _executor, _executor, _executor, _delta, new PlanChainingSetting(() => _chained), check);
        await plans.ActivateAsync(saved.Id);

        await plans.SettleTaskAsync(b.Id, applied: true);

        Assert.Equal("Task 1 changed.\nTask 2 changed.", plans.ActivePlan!.Tasks.Single(t => t.Id == c.Id).StaleReason);
    }

    private sealed class FixedDrift(params DependentDrift[] drifts) : IPlanCompletionCheck
    {
        public Task<IReadOnlyList<DependentDrift>> TaskCompletedAsync(PlanRecord plan, PlannedTask task, CancellationToken ct = default) =>
            System.Threading.Tasks.Task.FromResult<IReadOnlyList<DependentDrift>>(drifts);
    }

    [Fact]
    public async Task Disposing_the_coordinator_stops_its_running_task()
    {
        _executor.BlocksUntilCancelled("only");
        var started = _plans.StartAsync(Plan(Task(0, "only")));
        await _executor.Blocked.WaitAsync(TimeSpan.FromSeconds(30));

        _plans.Dispose();

        Assert.True(_executor.CancelCalled);
        // The run ends instead of waiting forever (its loop then finds the coordinator gone).
        Assert.IsNotType<TimeoutException>(await Record.ExceptionAsync(() => started.WaitAsync(TimeSpan.FromSeconds(30))));
    }

    private sealed class RecordingCompletionCheck(IPlanCompletionCheck inner) : IPlanCompletionCheck
    {
        public List<(Guid Task, PlanTaskStatus Status)> Calls { get; } = new();

        /// <summary>When set, each check answers only once this completes (a slow read of the final changes).</summary>
        public Task? Blocks { get; set; }

        public async Task<IReadOnlyList<DependentDrift>> TaskCompletedAsync(PlanRecord plan, PlannedTask task, CancellationToken ct = default)
        {
            lock (Calls) Calls.Add((task.Id, task.Status));
            if (Blocks is { } blocks) await blocks;
            return await inner.TaskCompletedAsync(plan, task, ct);
        }
    }

    /// <summary>The error check per run: new errors for the runs a test names, none for the rest.</summary>
    private sealed class PerRunErrorCheck : IPlanErrorCheck
    {
        public Dictionary<Guid, string> Errors { get; } = new();
        public List<Guid> Checked { get; } = new();

        public Task<string?> NewErrorsAfterApplyAsync(Guid planId, Guid taskRecordId)
        {
            Checked.Add(taskRecordId);
            return System.Threading.Tasks.Task.FromResult(Errors.GetValueOrDefault(taskRecordId));
        }
    }

    /// <summary>Stands in for the predecessor delta: no section unless a test sets one.</summary>
    private sealed class FakeDelta : IPredecessorDelta
    {
        public Func<PlanRecord, PlannedTask, string?> Returns { get; set; } = (_, _) => null;
        public Func<CancellationToken, Task>? BeforeCompose { get; set; }

        /// <summary>The needed runs' change sets: when one is set, the fingerprint is the real one of its changes.</summary>
        public Func<Guid, TaskGraphSnapshot?> Snapshots { get; set; } = _ => null;

        /// <summary>The fingerprint sent with a section: the real one when the needed runs' change sets are known, else one change per needed task.</summary>
        public PredecessorFingerprint Fingerprint(PlanRecord plan, PlannedTask task)
        {
            var needs = PlanRunState.NeedsNotOnDisk(plan, task);
            var known = needs.Select(n => (Task: n, Snapshot: n.TaskRecordId is { } run ? Snapshots(run) : null)).ToList();
            if (known.Any(k => k.Snapshot != null))
            {
                return PredecessorDeltaPrompt.ComposeWithFingerprint(plan, known.Select(k => new PredecessorChangeSet(k.Task, k.Snapshot)).ToList()).Received!;
            }

            return new($"hash of {task.Prompt}", needs
                .Select(n => new ReceivedPredecessorChange(n.Id, ScopedMutationId.DirectScope, "m0", "Pending", $"code of {n.Prompt}"))
                .ToList());
        }

        public async Task<PredecessorDeltaResult> ComposeAsync(PlanRecord plan, PlannedTask task, CancellationToken ct = default)
        {
            if (BeforeCompose != null) await BeforeCompose(ct);
            string? section = Returns(plan, task);
            return section == null
                ? PredecessorDeltaResult.None
                : new PredecessorDeltaResult(section, Fingerprint(plan, task),
                    PlanRunState.NeedsNotOnDisk(plan, task).Select(n => $"Symbol of {n.Prompt}").ToList());
        }
    }

    /// <summary>A staging session's changes: the selected session's (the task staged last in it), or an own session's.</summary>
    private sealed class FakeEngine
    {
        private readonly List<MutationItemState> _items = new();

        public IReadOnlyList<MutationItemState> Items => _items.ToList();
        public event Action<MutationItemState>? ItemStateChanged;

        public void Load(params string[] files)
        {
            _items.Clear();
            _items.AddRange(files.Select((f, i) => new MutationItemState
            {
                Id = new ScopedMutationId(ScopedMutationId.DirectScope, $"m{i}"),
                FilePath = f,
                Action = MutationAction.ReplaceSymbol,
                TargetSymbol = "S",
                Anchor = "a",
                State = MutationLifecycleState.Ready
            }));
        }

        public void Set(int index, MutationLifecycleState state)
        {
            _items[index] = _items[index] with { State = state };
            ItemStateChanged?.Invoke(_items[index]);
        }

        public void Clear() => _items.Clear();

        /// <summary>The staging area rejects every change not applied or discarded yet, each through the engine.</summary>
        public void DiscardOpen()
        {
            for (int i = 0; i < _items.Count; i++)
            {
                if (_items[i].State is not (MutationLifecycleState.Applied or MutationLifecycleState.Discarded)) Set(i, MutationLifecycleState.Discarded);
            }
        }

        /// <summary>The staging area brings every rejected change back; it re-syncs the engine, which raises no event.</summary>
        public void RestoreDiscarded()
        {
            for (int i = 0; i < _items.Count; i++)
            {
                if (_items[i].State == MutationLifecycleState.Discarded) _items[i] = _items[i] with { State = MutationLifecycleState.Ready };
            }
        }

        /// <summary>A restored run's saved state, as history brings it back (no event).</summary>
        public void Restore(int index, MutationLifecycleState state) => _items[index] = _items[index] with { State = state };
    }

    /// <summary>
    /// Stands in for the prompt pipeline and the staging sessions: a task completes with no changes unless set up to
    /// stage files, fail or block until cancelled. Staging a task loads its files into the selected session's engine,
    /// or, for a run in its own session, into a new session of its own, as the real staging does.
    /// </summary>
    private sealed class FakeExecutor : IPlanTaskExecutor, IStagedRunSource, IPlanRunSessions
    {
        private readonly FakeEngine _engine;
        private readonly Dictionary<Guid, FakeEngine> _own = new();

        /// <summary>The run whose changes the staging area holds: the last run, until a test puts another one there.</summary>
        public Guid? StagedRunId { get; set; }
        private readonly Dictionary<string, string[]> _staging = new();
        private readonly HashSet<string> _failing = new();
        private readonly HashSet<string> _throwing = new();
        private readonly HashSet<string> _blocking = new();
        private readonly TaskCompletionSource _started = new();
        private readonly TaskCompletionSource _blocked = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private Task _lastStep = System.Threading.Tasks.Task.CompletedTask;

        public FakeExecutor(FakeEngine engine)
        {
            _engine = engine;
            _engine.ItemStateChanged += _ =>
            {
                if (StagedRunId is { } run) RunChanged?.Invoke(run);
                if (!IsArmed) HoldReleased?.Invoke(); // as the pipeline does once nothing is armed in the selected session
            };
        }

        // --- The executor's hold: a change armed in the selected session holds a task that would take it over. ---

        private bool IsArmed => _engine.Items.Any(i => i.State == MutationLifecycleState.Armed);

        public Task<string?> HeldReasonAsync(bool inOwnSession) =>
            System.Threading.Tasks.Task.FromResult(!inOwnSession && IsArmed ? PlanCoordinator.ArmedChangeHoldReason : null);

        public event Action? HoldReleased;

        /// <summary>History holds <paramref name="runId"/> with these files (a run of an earlier app session).</summary>
        public void HasRun(Guid runId, params string[] files) => _runFiles[runId] = files;

        // --- IPlanRunSessions: the selected session holds StagedRunId; own sessions hold their run until removed. ---

        public event Action<Guid>? RunChanged;

        /// <summary>The live own session of <paramref name="runId"/> (a test applies or discards its changes there).</summary>
        public FakeEngine Own(Guid runId) => _own[runId];
        public bool HasOwn(Guid runId) => _own.ContainsKey(runId);

        /// <summary>The runs whose sessions the plan said were no longer needed, in order.</summary>
        public List<Guid> Removed { get; } = new();

        /// <summary>The apply block each run's session was given last (null: may apply).</summary>
        public Dictionary<Guid, string?> ApplyBlocks { get; } = new();

        private FakeEngine? Live(Guid runId) =>
            _own.TryGetValue(runId, out var own) ? own : StagedRunId == runId ? _engine : null;

        public IReadOnlyList<MutationItemState>? ItemsOf(Guid runId) => Live(runId)?.Items;

        public Task<TaskGraphSnapshot?> SnapshotOfAsync(Guid runId) => System.Threading.Tasks.Task.FromResult<TaskGraphSnapshot?>(null);

        public bool RejectOpen(Guid runId)
        {
            if (Live(runId) is not { } live) return false;
            live.DiscardOpen();
            return true;
        }

        public bool RestoreRejected(Guid runId)
        {
            if (Live(runId) is not { } live) return false;
            live.RestoreDiscarded();
            return true;
        }

        public void SetApplyBlockedReason(Guid runId, string? reason)
        {
            if (Live(runId) != null) ApplyBlocks[runId] = reason;
        }

        public void SetConflictHints(Guid runId, IReadOnlyDictionary<string, string>? hints) { }

        /// <summary>The applied edits each run's session reports.</summary>
        public Dictionary<Guid, IReadOnlyList<AppliedEdit>> AppliedEdits { get; } = new();

        /// <summary>The edits a run was given to follow, each with whether it might apply at that moment.</summary>
        public List<(Guid Run, IReadOnlyList<AppliedEdit> Edits, bool WasBlocked)> Followed { get; } = new();

        /// <summary>The notes each run's changes were given last.</summary>
        public Dictionary<Guid, IReadOnlyDictionary<ScopedMutationId, string>> Notes { get; } = new();

        public IReadOnlyList<AppliedEdit> AppliedEditsOf(Guid runId) =>
            Live(runId) != null && AppliedEdits.TryGetValue(runId, out var edits) ? edits : Array.Empty<AppliedEdit>();

        public void FollowAppliedEdits(Guid runId, IReadOnlyList<AppliedEdit> edits) =>
            Followed.Add((runId, edits, ApplyBlocks.GetValueOrDefault(runId) != null));

        public void SetEarlierTaskNotes(Guid runId, IReadOnlyDictionary<ScopedMutationId, string> notes) => Notes[runId] = notes;

        /// <summary>An own session goes at once; the selected one stays on screen (it would go when the user leaves it).</summary>
        public void Remove(Guid runId)
        {
            Removed.Add(runId);
            _own.Remove(runId);
        }

        public List<PlanTaskRun> Runs { get; } = new();
        public List<Guid> TaskIds { get; } = new();
        public IEnumerable<string> Ran => Runs.Select(r => Key(r.Prompt));

        /// <summary>The prompt without the scope line every task but the last gets and the plan's goal (PlanTaskPrompt), as the tests name it.</summary>
        internal static string Key(string prompt) => System.Text.RegularExpressions.Regex.Replace(PlanTaskPrompt.WithoutGoal(prompt), @"(\r?\n){2}" + System.Text.RegularExpressions.Regex.Escape(PlanTaskPrompt.ScopeLine), string.Empty);
        public bool HitsLargeOutline { get; set; }
        public int ConfirmationsAsked { get; private set; }
        public bool CancelCalled { get; private set; }
        public Task Started => _started.Task;

        /// <summary>A run of a blocking prompt is waiting to be cancelled.</summary>
        public Task Blocked => _blocked.Task;

        public void Stages(string prompt, params string[] files) => _staging[Key(prompt)] = files;

        /// <summary>The runs put back in the staging area for a task action, in order.</summary>
        public List<Guid> StagedPlanRuns { get; } = new();
        private readonly Dictionary<Guid, string[]> _runFiles = new();
        private readonly Dictionary<Guid, MutationLifecycleState[]> _runStates = new();

        /// <summary>Raised as the real source does: after history restored the run into the staging area.</summary>
        public event Action? StagedRunChanged;

        /// <summary>History brings the run back with the states it was saved with.</summary>
        public Task StagePlanRunAsync(Guid planId, Guid runId)
        {
            StagedPlanRuns.Add(runId);
            ShowRun(runId);
            return System.Threading.Tasks.Task.CompletedTask;
        }

        /// <summary>The user opens the run's tab: history restores it with the states it was saved with.</summary>
        public void ShowRun(Guid runId)
        {
            KeepStates();
            StagedRunId = runId;
            _engine.Load(_runFiles.TryGetValue(runId, out var files) ? files : Array.Empty<string>());
            if (_runStates.TryGetValue(runId, out var states))
            {
                for (int i = 0; i < states.Length; i++) _engine.Restore(i, states[i]);
            }

            StagedRunChanged?.Invoke();
        }

        /// <summary>Another history tab takes the staging area over; the run left keeps its states, as history does.</summary>
        public void ShowOtherRun()
        {
            KeepStates();
            StagedRunId = Guid.NewGuid();
            _engine.Load("src/Other.cs");
            StagedRunChanged?.Invoke();
        }

        /// <summary>History holds <paramref name="runId"/> with these states, as if its changes were settled meanwhile.</summary>
        public void SavesState(Guid runId, params MutationLifecycleState[] states) => _runStates[runId] = states;

        private void KeepStates()
        {
            if (StagedRunId is { } current && _runFiles.ContainsKey(current)) _runStates[current] = _engine.Items.Select(i => i.State).ToArray();
        }


        public void Fails(string prompt) => _failing.Add(prompt);
        public void Throws(string prompt) => _throwing.Add(prompt);
        public void NoLongerThrows(string prompt) => _throwing.Remove(prompt);
        public void Succeeds(string prompt) => _failing.Remove(prompt);
        public void BlocksUntilCancelled(string prompt) => _blocking.Add(prompt);

        private readonly Dictionary<string, (TaskCompletionSource Reached, TaskCompletionSource Release)> _held = new();

        /// <summary>The next run of <paramref name="prompt"/> waits, generating, until Release is completed; Reached completes when it waits.</summary>
        public (Task Reached, TaskCompletionSource Release) HoldsUntilReleased(string prompt)
        {
            var hold = (Reached: new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously),
                Release: new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously));
            _held[prompt] = hold;
            return (hold.Reached.Task, hold.Release);
        }

        /// <summary>A later run of <paramref name="prompt"/> no longer blocks (one already blocking waits on).</summary>
        public void StopsBlocking(string prompt) => _blocking.Remove(prompt);

        /// <summary>Runs before the next start only; true refuses it (the pipeline found a change armed meanwhile).</summary>
        public Func<bool>? RefuseNextStart { get; set; }

        public async Task<TaskOutcome?> RunPlanTaskAsync(PlanTaskRun run, CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            if (RefuseNextStart is { } refuse)
            {
                RefuseNextStart = null;
                if (refuse()) return null;
            }
            using var cancellation = ct.Register(() => CancelCalled = true);
            try
            {
                return await RunAsync(run, ct);
            }
            finally
            {
                // INVARIANT: a cancel the run saw counts even if the registration above never fired: Task.Delay's
                // own callback (registered later, so run first) can resume the run and dispose it before ours runs.
                if (ct.IsCancellationRequested) CancelCalled = true;
            }
        }

        private async Task<TaskOutcome?> RunAsync(PlanTaskRun run, CancellationToken ct)
        {
            Runs.Add(run);
            var taskId = Guid.NewGuid();
            TaskIds.Add(taskId);
            if (!run.InOwnSession) StagedRunId = taskId;
            if (run.ApplyBlockedReason != null) ApplyBlocks[taskId] = run.ApplyBlockedReason;
            _started.TrySetResult();

            if (HitsLargeOutline && !await run.ConfirmLargeOutline(50_000, 25_000, ct))
            {
                return Outcome(taskId, TaskRunStatus.Cancelled, null);
            }

            if (_held.Remove(Key(run.Prompt), out var hold))
            {
                hold.Reached.TrySetResult();
                await hold.Release.Task;
            }

            if (_blocking.Contains(Key(run.Prompt)))
            {
                _blocked.TrySetResult();
                try { await System.Threading.Tasks.Task.Delay(Timeout.Infinite, ct); }
                catch (OperationCanceledException) when (ct.IsCancellationRequested) { }
                return Outcome(taskId, TaskRunStatus.Cancelled, null);
            }

            if (_throwing.Contains(Key(run.Prompt))) throw new InvalidOperationException("the run broke before it began");
            if (_failing.Contains(Key(run.Prompt))) return Outcome(taskId, TaskRunStatus.Failed, null);

            if (_staging.TryGetValue(Key(run.Prompt), out var files))
            {
                _runFiles[taskId] = files;
                if (run.InOwnSession)
                {
                    var own = new FakeEngine();
                    own.ItemStateChanged += _ => RunChanged?.Invoke(taskId);
                    _own[taskId] = own;
                    own.Load(files);
                }
                else
                {
                    _engine.Load(files);
                }
                var plan = new SovereignFlowResponse(ChallengeLevel.Trivial, Array.Empty<ChallengeItem>(), string.Empty,
                    files.Select(f => new FileToCurate(f, Array.Empty<CodeMutation>())).ToList());
                return Outcome(taskId, TaskRunStatus.Completed, plan);
            }

            if (!run.InOwnSession) _engine.Clear();
            return Outcome(taskId, TaskRunStatus.Completed, null);
        }

        private static TaskOutcome Outcome(Guid taskId, TaskRunStatus status, SovereignFlowResponse? plan) =>
            new(taskId, status, status == TaskRunStatus.Failed ? "failed" : null, TimeSpan.Zero, null, plan,
                Array.Empty<string>(), plan?.FilesToCurate.Select(f => f.FilePath).ToList() ?? (IReadOnlyList<string>)Array.Empty<string>());

        public Task<bool> ConfirmLargeOutlineAsync(int tokens, int threshold, CancellationToken ct)
        {
            ConfirmationsAsked++;
            return System.Threading.Tasks.Task.FromResult(true);
        }

        public int StagedItemCount(Guid runId) => Live(runId)?.Items.Count ?? 0;
    }
}
