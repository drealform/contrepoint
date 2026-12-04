using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;

using Microsoft.Extensions.DependencyInjection;
using WonderBuild.Core.Models;
using WonderBuild.Core.Orchestration.Schemas;
using WonderBuild.Presentation.Abstractions;
using WonderBuild.Presentation.Common;
using WonderBuild.Presentation.Staging.Coordination;
using WonderBuild.Presentation.Staging.ViewModels.Components;
using WonderBuild.Presentation.Staging.ViewModels.Graph;
using WonderBuild.Presentation.Staging.ViewModels.Manuscript;
using Xunit;

namespace WonderBuild.Presentation.Tests;

/// <summary>Step 2.4 (d): the plan graph with several live tasks, each in its own staging session (docs/plan-feature.md).</summary>
public sealed partial class PlanGraphTests
{
    private static TaskOutlineSchema Outline(string id, string file) =>
        new(targetChanges: new[] { new TargetChangeItem(id, file, "d", "Run", MutationAction.ReplaceSymbol, "void Run()") });

    private static ChangeSetRootVertex RootOf(TaskStagingSession session) => session.Graph!.Vertices.OfType<ChangeSetRootVertex>().Single();

    private static PlanTaskVertex NodeOf(StagingGraph graph, IPlanTaskNode task) =>
        graph.Vertices.OfType<PlanTaskVertex>().Single(v => ReferenceEquals(v.Task, task));

    /// <summary>A staged task A in the selected session and B in its own session; B has a record only when asked.</summary>
    private sealed record TwoLive(
        IServiceProvider Host, StagingAreaCoordinatorViewModel Staging, IStagingSessions Sessions,
        FakeTask A, FakeTask B, TaskStagingSession SessionA, TaskStagingSession SessionB, FakePlan Plan)
    {
        public static TwoLive Start(bool aSelected = true, bool bHasRecord = true)
        {
            var host = PresentationHost.Create();
            var staging = host.GetRequiredService<StagingAreaCoordinatorViewModel>();
            var sessions = host.GetRequiredService<IStagingSessions>();
            var (runA, runB) = (Guid.NewGuid(), Guid.NewGuid());
            var a = new FakeTask(1, "Staged") { IsActive = true, TaskRecordId = runA };
            var b = new FakeTask(2, "Next", a.Id) { IsActive = true, TaskRecordId = bHasRecord ? runB : null };
            staging.BeginRun(runA, a.Id, inOwnSession: !aSelected).AcceptPayload(Outline("m1", "src/A.cs"));
            staging.BeginRun(runB, b.Id, inOwnSession: aSelected).AcceptPayload(Outline("m1", "src/B.cs"));
            var plan = new FakePlan(a, b);
            staging.ShowPlan(plan);
            return new TwoLive(host, staging, sessions, a, b, sessions.Find(runA)!, sessions.Find(runB)!, plan);
        }
    }

    [Fact]
    public void Each_live_task_nests_its_own_sessions_graph_and_a_generating_one_is_found_by_its_plan_task()
    {
        var t = TwoLive.Start(aSelected: true, bHasRecord: false);

        var graph = Shown(t.Staging);
        Assert.True(graph.ContainsEdge(NodeOf(graph, t.A), RootOf(t.SessionA)));
        Assert.True(graph.ContainsEdge(NodeOf(graph, t.B), RootOf(t.SessionB)));
        Assert.False(graph.ContainsEdge(NodeOf(graph, t.B), RootOf(t.SessionA)));
        Assert.Same(t.SessionA.Graph, NodeOf(graph, t.A).ChangeSet);
        Assert.Same(t.SessionB.Graph, NodeOf(graph, t.B).ChangeSet);
        Assert.Contains(t.SessionB.ActiveQueue.Single(), graph.Vertices);
    }

    [Fact]
    public void A_change_in_one_live_session_updates_only_its_own_nest_in_place()
    {
        var t = TwoLive.Start(aSelected: false);
        var graph = Shown(t.Staging);
        int rebuilds = 0;
        t.Staging.PropertyChanged += (_, e) => { if (e.PropertyName == nameof(StagingAreaCoordinatorViewModel.StagingGraph)) rebuilds++; };
        var nestedB = t.SessionB.Graph!.Vertices.Where(graph.ContainsVertex).ToList();

        // A is not the selected session; its edits still reach its nest.
        var extraA = new FileGroupVertex { FilePath = "src/Extra.cs" };
        t.SessionA.Graph!.AddVertex(extraA);
        t.SessionA.Graph.AddEdge(new StagingEdge(RootOf(t.SessionA), extraA));

        Assert.Same(graph, Shown(t.Staging));
        Assert.Equal(0, rebuilds);
        Assert.Contains(extraA, graph.Vertices);
        Assert.True(graph.ContainsEdge(RootOf(t.SessionA), extraA));
        Assert.Equal(nestedB, t.SessionB.Graph!.Vertices.Where(graph.ContainsVertex).ToList());

        t.SessionA.Graph.RemoveVertex(extraA);
        Assert.DoesNotContain(extraA, graph.Vertices);
    }

    [Fact]
    public void The_codex_card_of_a_task_not_shown_follows_its_sessions_changes_in_place()
    {
        var t = TwoLive.Start(aSelected: true);
        var codex = t.Host.GetRequiredService<LinearManuscriptCoordinator>();
        var cardB = codex.PlanTasks.Single(c => ReferenceEquals(c.Vertex.Task, t.B));
        Assert.Equal(new[] { "src/B.cs" }, cardB.SavedChanges.Select(g => g.FilePath));
        var notified = new List<string?>();
        codex.PropertyChanged += (_, e) => notified.Add(e.PropertyName);

        // Rejecting B's change in the plan graph takes it out of B's session graph; the Codex card follows.
        var changeB = t.SessionB.ActiveQueue.Single();
        changeB.RejectCommand!.Execute(null);
        Assert.Same(cardB, codex.PlanTasks.Single(c => ReferenceEquals(c.Vertex.Task, t.B)));
        Assert.False(cardB.HasSavedChanges);
        Assert.Contains(nameof(LinearManuscriptCoordinator.PlanTasks), notified);

        changeB.RejectCommand.Execute(null);
        Assert.Equal(new[] { "src/B.cs" }, cardB.SavedChanges.Select(g => g.FilePath));
    }

    [Fact]
    public void A_recompose_keeps_read_marks_shown_minor_challenges_and_task_expansion()
    {
        var coordinator = CreateCoordinator();
        var running = new FakeTask(1, "Running") { IsActive = true };
        var pending = new FakeTask(2, "Pending", running.Id);
        var plan = new FakePlan(running, pending)
        {
            Challenges = { new PlanChallenge("Risk", "The cache may go stale.", "Critical"), new PlanChallenge("Risk", "A minor one.", "Minor") }
        };
        coordinator.ShowPlan(plan);
        Run(coordinator, running);
        coordinator.BuildInitialGraph(new PlanBuilder().WithDirectTargets(PlanBuilder.Target("m1", "src/Cache.cs", "Cache")).Build());

        var before = Shown(coordinator);
        ChallengeVertex Challenge(StagingGraph g, string text) => g.Vertices.OfType<ChallengeVertex>().Single(c => c.Description == text);
        before.Vertices.OfType<PlanGoalVertex>().Single().IsRead = true;
        Challenge(before, "The cache may go stale.").IsRead = true;
        before.Vertices.OfType<ChallengesHubVertex>().Single().ToggleCollapsedCommand!.Execute(null);
        NodeOf(before, pending).IsRead = true;
        NodeOf(before, running).ToggleChangesCommand!.Execute(null);

        plan.Touch(); // another task's status changed

        var after = Shown(coordinator);
        Assert.True(after.Vertices.OfType<PlanGoalVertex>().Single().IsRead);
        Assert.True(Challenge(after, "The cache may go stale.").IsRead);
        Assert.False(Challenge(after, "A minor one.").IsRead);
        Assert.True(after.Vertices.OfType<ChallengesHubVertex>().Single().IsCollapsedExpanded);
        Assert.True(NodeOf(after, pending).IsRead);
        Assert.False(NodeOf(after, running).IsRead);
        Assert.False(NodeOf(after, running).IsExpanded);
    }

    [Fact]
    public async Task A_command_in_a_nested_graph_acts_on_its_own_session_while_another_is_selected()
    {
        var t = TwoLive.Start(aSelected: false);
        var shownRuns = new List<Guid>();
        t.Staging.SetLiveRunSelector(run =>
        {
            shownRuns.Add(run);
            t.Staging.SelectRun(run);
            return Task.CompletedTask;
        });
        var changeA = t.SessionA.ActiveQueue.Single();
        var changeB = t.SessionB.ActiveQueue.Single();
        Assert.Contains(changeA, Shown(t.Staging).Vertices);

        // Rejecting needs no session shown: it acts on A's session and leaves the selection alone.
        changeA.RejectCommand!.Execute(null);
        Assert.True(changeA.IsRejected);
        Assert.False(changeB.IsRejected);
        Assert.Same(t.SessionB, t.Sessions.Selected);
        Assert.Empty(shownRuns);
        changeA.RejectCommand.Execute(null);
        Assert.False(changeA.IsRejected);

        // Arming goes through the editor, which follows the shown session: A's session is shown first.
        t.Staging.ForSession(t.SessionA).AcceptPayload(new MutationCodeResult("m1", ReplacementCode: "void Run() { }", Succeeded: true));
        await ((AsyncRelayCommand)changeA.ApproveCommand!).ExecuteAsync();

        Assert.Equal(new[] { t.A.TaskRecordId!.Value }, shownRuns);
        Assert.Same(t.SessionA, t.Sessions.Selected);
        Assert.Null(t.SessionB.Engine.CurrentlyArmedItem);

        // Opening a live task's node shows its session; opening the shown one only focuses it.
        IPlanTaskNode? opened = null;
        t.Staging.PlanTaskFocusRequested += task => opened = task;
        NodeOf(Shown(t.Staging), t.B).OpenCommand!.Execute(null);
        NodeOf(Shown(t.Staging), t.B).OpenCommand!.Execute(null); // now shown

        Assert.Equal(new[] { t.A.TaskRecordId!.Value, t.B.TaskRecordId!.Value }, shownRuns);
        Assert.Same(t.B, opened);
    }
}
