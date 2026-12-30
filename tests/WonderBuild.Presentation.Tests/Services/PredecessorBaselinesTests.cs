using Microsoft.Extensions.DependencyInjection;
using WonderBuild.Core.History;
using WonderBuild.Core.Models;
using WonderBuild.Core.Orchestration.Schemas;
using WonderBuild.Core.Plans;
using WonderBuild.Presentation.Abstractions;
using WonderBuild.Presentation.Services;
using WonderBuild.Presentation.Staging.Coordination;
using WonderBuild.Presentation.Staging.Services;
using WonderBuild.Presentation.Staging.ViewModels.Components;

namespace WonderBuild.Presentation.Tests.Services;

/// <summary>
/// Two plan tasks that replace the same method: the second was written on top of the first's change, before that was
/// applied. Its change baseline has to follow, or the editor takes the first task's code for an edit of the user's.
/// </summary>
public sealed class PredecessorBaselinesTests
{
    private const string File = "src/SessionBar.cs";

    /// <summary>Task 1 (changes m1, m2) and task 2 (change m1), each staged in its own real session on the same file text "v0".</summary>
    private sealed class TwoTasks
    {
        public FakeMutationStagingDispatcher Editor { get; } = new();
        public StagingAreaCoordinatorViewModel Staging { get; }
        public IStagingSessions Sessions { get; }
        public PlanRecord Plan { get; private set; }
        private readonly StagingPlanRunSessions _runs;
        private readonly PredecessorBaselines _baselines;
        private readonly Guid _first = Guid.NewGuid();
        private readonly Guid _second = Guid.NewGuid();

        public TwoTasks(string secondReads = "v0", PlanTaskStatus second = PlanTaskStatus.Staged)
        {
            var host = PresentationHost.Create(replace: s => s.AddSingleton<IMutationStagingDispatcher>(Editor));
            Staging = host.GetRequiredService<StagingAreaCoordinatorViewModel>();
            Sessions = host.GetRequiredService<IStagingSessions>();
            _runs = new StagingPlanRunSessions(Staging, host.GetRequiredService<IUiDispatcher>());
            _baselines = new PredecessorBaselines(_runs);

            Stage(_first, "v0", ("m1", "RefreshAll"), ("m2", "Other"));
            var one = PlanTestData.Task(0, "1", PlanTaskStatus.Staged, taskRecordId: _first);
            var two = PlanTestData.Task(1, "2", second, new[] { one }, _second);
            Plan = PlanTestData.Plan(new[] { one, two }, state: PlanState.Approved);
            // What task 2's prompt carried, as the app records it.
            var shown = PredecessorDeltaPrompt.ComposeWithFingerprint(Plan, new[] { new PredecessorChangeSet(one, _runs.SnapshotOfAsync(_first).Result) });
            Plan = Plan with { Tasks = new[] { one, two with { ReceivedPredecessors = shown.Received } } };
            Stage(_second, secondReads, ("m1", "RefreshAll"));
        }

        public TaskStagingSession First => Sessions.Find(_first)!;
        public TaskStagingSession Second => Sessions.Find(_second)!;

        private void Stage(Guid run, string text, params (string Id, string Symbol)[] changes)
        {
            var target = Staging.BeginRun(run, Guid.NewGuid(), inOwnSession: true);
            target.AcceptPayload(new TaskOutlineSchema(targetChanges: changes
                .Select(c => new TargetChangeItem(c.Id, File, "d", c.Symbol, MutationAction.ReplaceSymbol, $"void {c.Symbol}()")).ToArray()));
            foreach (var (id, symbol) in changes) Write(run, id, $"void {symbol}() {{ }}");
            target.UpdateFileBaselines(new[] { new FileBaseline(File, text) });
        }

        public void Write(Guid run, string id, string code)
        {
            var session = Sessions.Find(run)!;
            session.Queue.Find(ScopedMutationId.Direct(id))!.ReplacementCode = code;
            session.SyncEngine();
        }

        public void RetryFirst(string id) => Write(_first, id, "void RefreshAll() { Different(); }");

        /// <summary>Applies a change of task 1; the editor answers with the file's text once it is in.</summary>
        public async Task ApplyFirstAsync(string id, string next)
        {
            Editor.NextBaselineText = next;
            Assert.True(await First.Engine.DirectApplyAsync(ScopedMutationId.Direct(id)));
        }

        public void Refresh() => _baselines.Carry(Plan);

        public void SecondIs(PlanTaskStatus status) => Plan = Plan with { Tasks = Plan.Tasks.Select(t => t.Order == 1 ? t with { Status = status } : t).ToList() };

        public void RemoveFirst() => _runs.Remove(_first);

        /// <summary>The file text the editor is told task 2's change was made from: it refuses when the method differs from it.</summary>
        public async Task<string?> SentForSecondAsync()
        {
            Assert.True(await Second.Engine.DirectApplyAsync(ScopedMutationId.Direct("m1")));
            return Editor.LastBaselineText;
        }
    }

    [Fact]
    public async Task The_second_task_is_checked_against_the_file_with_the_first_tasks_changes_in_it()
    {
        var t = new TwoTasks();
        await t.ApplyFirstAsync("m1", "v1");
        t.Refresh();
        await t.ApplyFirstAsync("m2", "v2");
        t.Refresh();

        Assert.Equal("v2", Assert.Single(t.Second.Baselines.Current!).Text); // saved with the task, so a restart keeps it
        Assert.Equal("v2", await t.SentForSecondAsync());
    }

    [Fact]
    public async Task A_task_still_being_written_when_the_first_one_settled_catches_up_once_it_is_staged()
    {
        var t = new TwoTasks(second: PlanTaskStatus.Generating);
        await t.ApplyFirstAsync("m1", "v1");
        await t.ApplyFirstAsync("m2", "v2");
        t.Refresh();
        t.RemoveFirst(); // settled: its session goes
        Assert.Equal("v0", Assert.Single(t.Second.Baselines.Current!).Text);

        t.SecondIs(PlanTaskStatus.Staged);
        t.Refresh();

        Assert.Equal("v2", await t.SentForSecondAsync());
    }

    [Fact]
    public async Task Code_the_second_task_never_saw_does_not_move_its_baseline()
    {
        var t = new TwoTasks();
        t.RetryFirst("m1"); // written again after task 2 was

        await t.ApplyFirstAsync("m1", "v1");
        t.Refresh();

        Assert.Equal("v0", await t.SentForSecondAsync());
    }

    [Fact]
    public async Task A_file_the_user_edited_between_the_two_keeps_the_second_tasks_own_baseline()
    {
        var t = new TwoTasks(secondReads: "v0 with the user's edit");
        await t.ApplyFirstAsync("m1", "v1");
        t.Refresh();

        Assert.Equal("v0 with the user's edit", await t.SentForSecondAsync());
    }

    [Fact]
    public async Task A_second_task_that_read_the_file_after_the_first_change_follows_from_there()
    {
        var t = new TwoTasks(secondReads: "v1\r\n");
        await t.ApplyFirstAsync("m1", "v1\n");
        await t.ApplyFirstAsync("m2", "v2\n");
        t.Refresh();

        Assert.Equal("v2\n", await t.SentForSecondAsync());
    }

    [Fact]
    public void A_change_to_a_member_the_first_task_changed_too_says_so_until_it_is_applied()
    {
        var t = new TwoTasks();
        var change = t.Second.ActiveQueue.Single();
        var target = t.Staging.ForRun(t.Second.RunId!.Value)!;

        target.SetEarlierTaskNotes(PredecessorDrift.SharedMemberNotes(t.Plan, t.Plan.Tasks[1], target.Items));
        Assert.Equal("⚠ Also changed by task 1: check that its lines are still there", change.ApplyHint);

        target.SetEarlierTaskNotes(PredecessorDrift.SharedMemberNotes(t.Plan, t.Plan.Tasks[1],
            target.Items.Select(i => i with { State = MutationLifecycleState.Applied })));
        Assert.False(change.HasApplyHint);
    }
}
