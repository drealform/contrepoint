using System;
using System.Linq;
using System.Threading.Tasks;
using WonderBuild.Core.Models;
using WonderBuild.Presentation.Staging.Coordination;
using WonderBuild.Presentation.Staging.ViewModels.Graph;
using Xunit;

namespace WonderBuild.Presentation.Tests;

public sealed class StagingSessionsTests
{
    private static MutationItemState Item(string id) => new()
    {
        Id = ScopedMutationId.Direct(id),
        FilePath = "test.cs",
        Action = MutationAction.ReplaceSymbol,
        TargetSymbol = $"Symbol_{id}",
        Anchor = "int x = 0;",
        ReplacementCode = "int x = 1;",
        DependsOn = Array.Empty<string>()
    };

    [Fact]
    public void Each_session_owns_its_queue_and_engine()
    {
        var factory = new TaskStagingSessionFactory(new FakeMutationStagingDispatcher());

        var first = factory.Create();
        var second = factory.Create();
        first.Engine.InitializeChangeSet(new[] { Item("m1") });

        Assert.NotSame(first.Queue, second.Queue);
        Assert.NotSame(first.Engine, second.Engine);
        Assert.Single(first.Engine.Items);
        Assert.Empty(second.Engine.Items);
    }

    [Fact]
    public void Replacing_the_graph_is_announced_once()
    {
        var session = new TaskStagingSessionFactory(new FakeMutationStagingDispatcher()).Create();
        int replaced = 0;
        session.GraphReplaced += () => replaced++;
        var graph = new StagingGraph();

        session.Graph = graph;
        session.Graph = graph; // the same graph again: nothing to announce

        Assert.Same(graph, session.Graph);
        Assert.Equal(1, replaced);
    }

    private static StagingSessions Sessions() => new(new TaskStagingSessionFactory(new FakeMutationStagingDispatcher()));

    [Fact]
    public void A_sync_keeps_what_the_engine_decided_about_the_shown_changes()
    {
        var blocked = new WonderBuild.Presentation.Staging.ViewModels.Graph.MutationVertex
        {
            Id = "m2", FilePath = "src/A.cs",
            IsBlockedByDiscardedPrerequisite = true, DiscardedPrerequisiteWarning = "Prerequisite 'Get' was discarded."
        };
        var markedDone = new WonderBuild.Presentation.Staging.ViewModels.Graph.MutationVertex
        {
            Id = "m3", FilePath = "src/B.cs", State = MutationState.Applied, IsMarkedDone = true
        };
        var plain = new WonderBuild.Presentation.Staging.ViewModels.Graph.MutationVertex { Id = "m4", FilePath = "src/C.cs" };

        var items = WonderBuild.Presentation.Staging.Services.StagingGraphEvaluator.ProjectToDomain(new[] { blocked, markedDone, plain });

        Assert.True(items[0].IsBlockedByDiscardedPrerequisite);
        Assert.Equal("Prerequisite 'Get' was discarded.", items[0].StateReason);
        Assert.True(items[1].IsManuallyOverridden);
        Assert.False(items[2].IsBlockedByDiscardedPrerequisite);
        Assert.Null(items[2].StateReason);
        Assert.False(items[2].IsManuallyOverridden);
    }

    [Fact]
    public void Selecting_another_session_shows_it()
    {
        var sessions = Sessions();
        var first = sessions.Selected;
        var second = sessions.Create();
        SessionSelectionChange? change = null;
        sessions.SelectedChanged += c => change = c;

        Assert.Same(first, sessions.Selected); // a new session is not selected
        Assert.True(sessions.Select(second));

        Assert.Same(second, sessions.Selected);
        Assert.Equal(new SessionSelectionChange(first, second), change);
        Assert.Equal(new[] { first, second }, sessions.All);
    }

    [Fact]
    public void Only_a_session_that_is_not_shown_can_be_removed()
    {
        var sessions = Sessions();
        var shown = sessions.Selected;
        var other = sessions.Create();
        TaskStagingSession? removed = null;
        sessions.Removed += s => removed = s;

        Assert.False(sessions.Remove(shown));
        Assert.True(sessions.Remove(other));

        Assert.Same(other, removed);
        Assert.Equal(new[] { shown }, sessions.All);
        Assert.Throws<ArgumentException>(() => sessions.Select(other)); // gone
    }

    [Fact]
    public void The_tracker_follows_the_selection_and_keeps_collaborators_per_session()
    {
        var sessions = Sessions();
        var first = sessions.Selected;
        var second = sessions.Create();
        int created = 0, switched = 0, graphs = 0;
        using var tracker = new SelectedSessionTracker(sessions, session =>
        {
            created++;
            return new StagingSessionServices(session, new StagingStatus(null), new DirectApplyLimitDecorator(new DirectApplyGate(() => DateTime.UtcNow), new ImmediateUiDispatcher(), () => true),
                new ImmediateUiDispatcher(), new DummyClipboardService(), TestSettings.NewManager(), null, () => { });
        });
        tracker.Switched += () => switched++;
        tracker.GraphReplaced += () => graphs++;

        var firstServices = tracker.Services;
        sessions.Select(second);
        first.Graph = new StagingGraph();  // not shown any more: not heard
        second.Graph = new StagingGraph(); // shown: heard
        var secondServices = tracker.Services;
        sessions.Select(first);

        Assert.Same(firstServices, tracker.Services); // kept while the other session was shown
        Assert.NotSame(firstServices, secondServices);
        Assert.Equal(2, created);
        Assert.Equal(2, switched);
        Assert.Equal(1, graphs);

        sessions.Remove(second);
        sessions.Select(sessions.Create());
        _ = tracker.Services;
        Assert.Equal(3, created); // the removed session's collaborators were dropped, the new one gets its own
    }

    [Fact]
    public async Task The_selection_is_locked_while_a_change_is_being_armed()
    {
        var dispatcher = new FakeMutationStagingDispatcher();
        var editorAnswers = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        dispatcher.StageAndLocateGate = () => editorAnswers.Task;
        var sessions = new StagingSessions(new TaskStagingSessionFactory(dispatcher));
        var first = sessions.Selected;
        var second = sessions.Create();
        first.Engine.InitializeChangeSet(new[] { Item("m1") });

        var arming = first.Engine.ArmAsync(ScopedMutationId.Direct("m1"));

        Assert.Null(first.Engine.CurrentlyArmedItem); // the locate is still in the editor
        Assert.Equal(StagingSessions.ArmingLockReason, sessions.SelectionLockReason);
        Assert.False(sessions.Select(second));
        Assert.Same(first, sessions.Selected);

        editorAnswers.SetResult();
        Assert.True(await arming.WaitAsync(TimeSpan.FromSeconds(30)));

        Assert.Equal(StagingSessions.ArmedLockReason, sessions.SelectionLockReason);
    }

    // Change ids recur across runs ("c1"): a run that takes a session over must not get the outcome of the previous run's apply.
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task An_applys_outcome_is_not_written_to_the_run_that_took_its_session_over(bool success)
    {
        var editor = new FakeMutationStagingDispatcher { DirectApplyResult = success, DirectApplyFailureReason = success ? null : "no" };
        var session = new TaskStagingSessionFactory(editor).Create();
        session.BindRun(Guid.NewGuid(), null);
        session.Engine.InitializeChangeSet(new[] { Item("c1") });
        editor.DuringDirectApply = (_, _) =>
        {
            session.BindRun(Guid.NewGuid(), null);
            session.Engine.InitializeChangeSet(new[] { Item("c1") });
        };

        Assert.Equal(success, await session.Engine.DirectApplyAsync(ScopedMutationId.Direct("c1")));

        var change = Assert.Single(session.Engine.Items);
        Assert.Equal(Item("c1").State, change.State);
        Assert.Null(change.CurrentArmSessionToken);
    }

    [Fact]
    public async Task A_late_status_event_does_not_settle_a_change_of_the_run_that_took_the_session_over()
    {
        var editor = new FakeMutationStagingDispatcher
        {
            DirectApplyResult = false, DirectApplyFailureReason = "no answer", DirectApplyFailureStage = WonderBuild.Core.Ipc.ApplyFailureStages.Unconfirmed
        };
        var session = new TaskStagingSessionFactory(editor).Create();
        var run = Guid.NewGuid();
        session.BindRun(run, null);
        session.Engine.InitializeChangeSet(new[] { Item("c1") });
        await session.Engine.DirectApplyAsync(ScopedMutationId.Direct("c1"));
        session.BindRun(run, null); // the same run again keeps waiting for it
        var late = new WonderBuild.Core.Ipc.MutationStatusEventPayload("c1", MutationState.Applied, "test.cs", ArmSessionToken: editor.LastDirectAppliedToken);
        Assert.Equal(editor.LastDirectAppliedToken, session.Engine.Items.Single().CurrentArmSessionToken);

        session.BindRun(Guid.NewGuid(), null);
        session.Engine.InitializeChangeSet(new[] { Item("c1") });
        session.Engine.HandleStatusEvent(late);

        Assert.Equal(Item("c1").State, session.Engine.Items.Single().State);
    }

    [Fact]
    public async Task The_selection_is_locked_while_a_change_is_armed()
    {
        var sessions = Sessions();
        var first = sessions.Selected;
        var second = sessions.Create();
        first.Engine.InitializeChangeSet(new[] { Item("m1") });
        await first.Engine.ArmAsync(ScopedMutationId.Direct("m1"));

        Assert.Equal(StagingSessions.ArmedLockReason, sessions.SelectionLockReason);
        Assert.False(sessions.Select(second));
        Assert.Same(first, sessions.Selected);

        await first.Engine.DisarmAsync();

        Assert.Null(sessions.SelectionLockReason);
        Assert.True(sessions.Select(second));
    }

    [Fact]
    public async Task The_app_wide_engine_follows_the_selection()
    {
        var sessions = Sessions();
        var first = sessions.Selected;
        var second = sessions.Create();
        first.Engine.InitializeChangeSet(new[] { Item("m1") });
        second.Engine.InitializeChangeSet(new[] { Item("m2") });
        var engine = new SelectedSessionWorkflowEngine(sessions);
        var heard = new System.Collections.Generic.List<ScopedMutationId?>();
        engine.ArmedItemChanged += item => heard.Add(item?.Id);

        sessions.Select(second);
        await first.Engine.ArmAsync(ScopedMutationId.Direct("m1")); // not selected any more: not heard
        await first.Engine.DisarmAsync();
        await engine.ArmAsync(ScopedMutationId.Direct("m2"));

        Assert.Equal(ScopedMutationId.Direct("m2"), engine.Items.Single().Id);
        Assert.Equal(new ScopedMutationId?[] { null, ScopedMutationId.Direct("m2") }, heard); // the switch, then the new arm
        Assert.Equal(ScopedMutationId.Direct("m2"), second.Engine.CurrentlyArmedItem?.Id);
    }

    [Fact]
    public async Task An_editor_event_goes_to_the_session_holding_its_arm_token_not_to_the_selected_one()
    {
        var dispatcher = new FakeMutationStagingDispatcher();
        var sessions = new StagingSessions(new TaskStagingSessionFactory(dispatcher));
        var applying = sessions.Selected;
        var other = sessions.Create();
        applying.Engine.InitializeChangeSet(new[] { Item("m1") });
        other.Engine.InitializeChangeSet(new[] { Item("m1") }); // the same mutation id, in another task
        var engine = new SelectedSessionWorkflowEngine(sessions);

        // A direct apply does not lock the selection: the other session is shown before the editor reports.
        dispatcher.DuringDirectApply = (item, token) =>
        {
            Assert.True(sessions.Select(other));
            engine.HandleStatusEvent(new WonderBuild.Core.Ipc.MutationStatusEventPayload(
                item.Id.MutationId, MutationState.Applied, item.FilePath, ArmSessionToken: token));
        };

        Assert.True(await applying.Engine.DirectApplyAsync(ScopedMutationId.Direct("m1")));

        Assert.Equal(MutationLifecycleState.Applied, applying.Engine.Items.Single().State);
        Assert.Equal(MutationLifecycleState.Pending, other.Engine.Items.Single().State);
    }

    [Fact]
    public async Task The_app_wide_engine_is_the_selected_sessions()
    {
        var sessions = new StagingSessions(new TaskStagingSessionFactory(new FakeMutationStagingDispatcher()));
        var engine = new SelectedSessionWorkflowEngine(sessions);
        MutationItemState? armed = null;
        engine.ArmedItemChanged += item => armed = item;

        engine.InitializeChangeSet(new[] { Item("m1") });
        await engine.ArmAsync(ScopedMutationId.Direct("m1"));

        Assert.Single(sessions.Selected.Engine.Items);
        Assert.Equal(ScopedMutationId.Direct("m1"), sessions.Selected.Engine.CurrentlyArmedItem?.Id);
        Assert.Equal(ScopedMutationId.Direct("m1"), armed?.Id); // the event comes from the selected session's engine
    }
}
