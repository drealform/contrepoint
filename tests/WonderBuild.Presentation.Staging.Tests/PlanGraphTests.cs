using System.ComponentModel;

using Microsoft.Extensions.DependencyInjection;
using WonderBuild.Core.History;
using WonderBuild.Core.Models;
using WonderBuild.Presentation.Abstractions;
using WonderBuild.Presentation.Staging.ViewModels.Components;
using WonderBuild.Presentation.Staging.ViewModels.Graph;
using WonderBuild.Presentation.Staging.ViewModels.Manuscript;

namespace WonderBuild.Presentation.Tests;

/// <summary>The plan in the staging graph (docs/plan-feature.md, step 1.9).</summary>
public sealed partial class PlanGraphTests
{
    private static StagingAreaCoordinatorViewModel CreateCoordinator() =>
        PresentationHost.Create().GetRequiredService<StagingAreaCoordinatorViewModel>();

    private static StagingGraph Shown(StagingAreaCoordinatorViewModel coordinator) => coordinator.StagingGraph!;

    /// <summary>The selected session holds a run of <paramref name="task"/> (step 2.4: a task nests its own session's graph).</summary>
    private static Guid Run(StagingAreaCoordinatorViewModel coordinator, FakeTask task)
    {
        var run = Guid.NewGuid();
        coordinator.BeginRun(run, task.Id, inOwnSession: false);
        return run;
    }

    [Fact]
    public void A_shown_plan_has_its_root_tasks_needs_and_challenges()
    {
        var coordinator = CreateCoordinator();
        var first = new FakeTask(1, "Cache store");
        var second = new FakeTask(2, "Use it", first.Id);
        var plan = new FakePlan(first, second) { Challenges = { new PlanChallenge("Alternative", "Use MemoryCache.", "Major") } };

        coordinator.ShowPlan(plan);

        var graph = Shown(coordinator);
        var root = graph.Vertices.OfType<PlanGoalVertex>().Single();
        var tasks = graph.Vertices.OfType<PlanTaskVertex>().ToList();
        Assert.Same(plan, root.Plan);
        Assert.Equal(new[] { "1. Cache store", "2. Use it" }, tasks.Select(t => t.DisplayTitle));
        Assert.True(graph.ContainsEdge(root, tasks[0]));
        Assert.True(graph.ContainsEdge(tasks[0], tasks[1]));
        Assert.False(graph.ContainsEdge(root, tasks[1]));
        var hub = graph.Vertices.OfType<ChallengesHubVertex>().Single();
        Assert.True(graph.ContainsEdge(root, hub));
        if (!graph.Vertices.OfType<ChallengeVertex>().Any()) hub.ToggleCollapsedCommand!.Execute(null); // minor ones start folded
        var challenge = graph.Vertices.OfType<ChallengeVertex>().Single();
        Assert.Equal("Use this", challenge.SparLabel);
        challenge.SparCommand!.Execute(null);
        Assert.Equal("Use MemoryCache.", plan.Chosen?.Description);
        Assert.Same(plan, coordinator.ShownPlan);
    }

    [Fact]
    public void A_tasks_needs_are_plan_need_edges_and_a_task_without_needs_hangs_under_the_root()
    {
        var coordinator = CreateCoordinator();
        var first = new FakeTask(1, "Cache store");
        var second = new FakeTask(2, "Use it", first.Id);
        var third = new FakeTask(3, "Wire it", first.Id, second.Id);
        var loose = new FakeTask(4, "Docs");
        coordinator.ShowPlan(new FakePlan(first, second, third, loose));

        var graph = Shown(coordinator);
        var root = graph.Vertices.OfType<PlanGoalVertex>().Single();
        PlanTaskVertex Node(FakeTask task) => graph.Vertices.OfType<PlanTaskVertex>().Single(v => ReferenceEquals(v.Task, task));
        StagingEdgeKind KindOf(IStagingVertex source, IStagingVertex target)
        {
            Assert.True(graph.TryGetEdge(source, target, out var edge));
            return Assert.IsType<StagingEdge>(edge).Kind;
        }

        Assert.Equal(StagingEdgeKind.Structure, KindOf(root, Node(first)));
        Assert.Equal(StagingEdgeKind.Structure, KindOf(root, Node(loose)));
        Assert.Equal(StagingEdgeKind.PlanNeed, KindOf(Node(first), Node(second)));
        Assert.Equal(StagingEdgeKind.PlanNeed, KindOf(Node(first), Node(third)));
        Assert.Equal(StagingEdgeKind.PlanNeed, KindOf(Node(second), Node(third)));
        Assert.False(graph.ContainsEdge(root, Node(second)));
        Assert.False(graph.ContainsEdge(root, Node(third)));
        Assert.Equal(3, graph.Edges.OfType<StagingEdge>().Count(e => e.Kind == StagingEdgeKind.PlanNeed));
    }

    [Fact]
    public void A_need_already_reached_through_another_need_is_hidden_until_a_task_it_joins_is_pointed_at()
    {
        var coordinator = CreateCoordinator();
        var first = new FakeTask(1, "Cache store") { TaskRecordId = Guid.NewGuid(), HasSettledRun = true };
        var second = new FakeTask(2, "Use it", first.Id);
        var third = new FakeTask(3, "Wire it", first.Id, second.Id);
        var fourth = new FakeTask(4, "Test it", first.Id, second.Id, third.Id);
        var side = new FakeTask(5, "Docs", first.Id);
        var both = new FakeTask(6, "Release", side.Id, third.Id); // two branches: neither need is implied
        coordinator.ShowPlan(new FakePlan(first, second, third, fourth, side, both));

        var graph = Shown(coordinator);
        PlanTaskVertex Node(FakeTask task) => graph.Vertices.OfType<PlanTaskVertex>().Single(v => ReferenceEquals(v.Task, task));
        StagingEdge Edge(FakeTask source, FakeTask target)
        {
            Assert.True(graph.TryGetEdge(Node(source), Node(target), out var edge));
            return Assert.IsType<StagingEdge>(edge);
        }

        // The chain 1 → 2 → 3 → 4 shows; 1 → 3, 1 → 4 and 2 → 4 are implied.
        Assert.False(Edge(first, second).IsImpliedNeed);
        Assert.False(Edge(second, third).IsImpliedNeed);
        Assert.False(Edge(third, fourth).IsImpliedNeed);
        Assert.All(new[] { Edge(first, third), Edge(first, fourth), Edge(second, fourth) }, e => Assert.True(e.IsImpliedNeed && e.IsHidden));
        Assert.False(Edge(side, both).IsImpliedNeed);
        Assert.False(Edge(third, both).IsImpliedNeed);

        // Pointing at task 4 shows its implied needs, and only those; leaving hides them again.
        Node(fourth).HoverCommand!.Execute(true);
        Assert.False(Edge(first, fourth).IsHidden);
        Assert.False(Edge(second, fourth).IsHidden);
        Assert.True(Edge(first, third).IsHidden);
        Node(fourth).HoverCommand!.Execute(false);
        Assert.True(Edge(first, fourth).IsHidden);
        Assert.Null(Node(both).HoverCommand); // nothing implied to show

        // A need into a task that ran and was settled is quiet; the others are not.
        Assert.False(Edge(first, second).IsQuiet);
        Assert.True(graph.TryGetEdge(graph.Vertices.OfType<PlanGoalVertex>().Single(), Node(first), out var rootEdge));
        Assert.True(Assert.IsType<StagingEdge>(rootEdge).IsQuiet);
    }

    [Fact]
    public void The_running_tasks_change_set_hangs_under_its_node_and_follows_its_edits()
    {
        var coordinator = CreateCoordinator();
        var running = new FakeTask(1, "Cache store") { IsActive = true };
        coordinator.ShowPlan(new FakePlan(running, new FakeTask(2, "Use it")));
        Run(coordinator, running);
        coordinator.BuildInitialGraph(new PlanBuilder().WithDirectTargets(PlanBuilder.Target("m1", "src/Cache.cs", "Cache")).Build());

        var graph = Shown(coordinator);
        var node = graph.Vertices.OfType<PlanTaskVertex>().First();
        var changeSetRoot = graph.Vertices.OfType<ChangeSetRootVertex>().Single();
        Assert.True(node.IsExpanded);
        Assert.True(graph.TryGetEdge(node, changeSetRoot, out var edge));
        Assert.Equal(StagingEdgeKind.Structure, Assert.IsType<StagingEdge>(edge).Kind);
        Assert.Contains(graph.Vertices, v => v is MutationVertex m && m.Id == "m1");

        // The staging area edits its own graph in place; the shown plan graph follows.
        var own = (StagingGraph)((IStagingAreaCoordinator)coordinator).ChangeSetGraph!;
        var extra = new FileGroupVertex { FilePath = "src/Extra.cs" };
        own.AddVertex(extra);
        Assert.Contains(extra, Shown(coordinator).Vertices);
        own.RemoveVertex(extra);
        Assert.DoesNotContain(extra, Shown(coordinator).Vertices);
    }

    [Fact]
    public void The_spinner_stays_out_of_the_plan_graph()
    {
        var coordinator = CreateCoordinator();
        var generating = new FakeTask(1, "Generating") { IsActive = true };
        coordinator.ShowPlan(new FakePlan(generating));
        Run(coordinator, generating);

        coordinator.ShowLoadingGraph();

        Assert.DoesNotContain(Shown(coordinator).Vertices, v => v is LoadingNodeVertex);
        Assert.Single(Shown(coordinator).Vertices.OfType<PlanTaskVertex>());
    }

    [Fact]
    public void Hiding_the_plan_shows_the_staging_areas_own_graph_again()
    {
        var coordinator = CreateCoordinator();
        coordinator.BuildInitialGraph(new PlanBuilder().WithDirectTargets(PlanBuilder.Target("m1", "src/A.cs", "A")).Build());
        coordinator.ShowPlan(new FakePlan(new FakeTask(1, "Pending")));
        Assert.DoesNotContain(Shown(coordinator).Vertices, v => v is MutationVertex); // a pending task's changes are not shown

        coordinator.ShowPlan(null);

        Assert.Null(coordinator.ShownPlan);
        Assert.DoesNotContain(Shown(coordinator).Vertices, v => v is PlanGoalVertex);
        Assert.Contains(Shown(coordinator).Vertices, v => v is MutationVertex);
    }

    [Fact]
    public void A_structure_change_rebuilds_the_plan_graph()
    {
        var coordinator = CreateCoordinator();
        var plan = new FakePlan(new FakeTask(1, "One"));
        coordinator.ShowPlan(plan);
        int changes = 0;
        coordinator.PropertyChanged += (_, e) => { if (e.PropertyName == nameof(StagingAreaCoordinatorViewModel.StagingGraph)) changes++; };

        plan.Add(new FakeTask(2, "Two"));

        Assert.Equal(1, changes);
        Assert.Equal(2, Shown(coordinator).Vertices.OfType<PlanTaskVertex>().Count());
    }

    [Theory]
    [InlineData(false)] // activating the node
    [InlineData(true)]  // its open command
    public void Opening_a_task_node_asks_for_its_editor(bool viaOpenCommand)
    {
        var coordinator = CreateCoordinator();
        var task = new FakeTask(1, "One");
        coordinator.ShowPlan(new FakePlan(task));
        IPlanTaskNode? opened = null;
        coordinator.PlanTaskFocusRequested += t => opened = t;
        var node = Shown(coordinator).Vertices.OfType<PlanTaskVertex>().Single();

        if (viaOpenCommand) node.OpenCommand!.Execute(null);
        else coordinator.ActivateVertex(node);

        Assert.Same(task, opened);
    }

    [Fact]
    public void The_linear_codex_shows_the_plan_and_the_running_tasks_changes()
    {
        var services = PresentationHost.Create();
        var coordinator = services.GetRequiredService<StagingAreaCoordinatorViewModel>();
        var codex = services.GetRequiredService<LinearManuscriptCoordinator>();
        var running = new FakeTask(1, "Cache store") { IsActive = true };
        var plan = new FakePlan(running, new FakeTask(2, "Use it", running.Id));

        coordinator.ShowPlan(plan);
        Assert.True(codex.HasShownPlan);
        Assert.Equal(new[] { "1. Cache store", "2. Use it" }, codex.PlanTasks.Select(t => t.Vertex.DisplayTitle));
        Assert.False(codex.HasMutations); // nothing runs yet

        Run(coordinator, running);
        coordinator.BuildInitialGraph(new PlanBuilder().WithDirectTargets(PlanBuilder.Target("m1", "src/Cache.cs", "Cache")).Build());
        Assert.True(codex.PlanTasks[0].IsLive);
        Assert.True(codex.HasMutations);

        coordinator.ShowPlan(null);
        Assert.False(codex.HasShownPlan);
        Assert.Empty(codex.PlanTasks);
    }

    [Fact]
    public void A_plan_change_rebuilds_the_linear_codex_once()
    {
        var services = PresentationHost.Create();
        var coordinator = services.GetRequiredService<StagingAreaCoordinatorViewModel>();
        var codex = services.GetRequiredService<LinearManuscriptCoordinator>();
        var plan = new FakePlan(new FakeTask(1, "Cache store"));
        coordinator.ShowPlan(plan);
        int rebuilds = 0;
        codex.PlanTasks.CollectionChanged += (_, e) =>
        {
            if (e.Action == System.Collections.Specialized.NotifyCollectionChangedAction.Reset) rebuilds++;
        };

        plan.Add(new FakeTask(2, "Use it"));

        Assert.Equal(1, rebuilds);
        Assert.Equal(2, codex.PlanTasks.Count);
    }

    [Fact]
    public void The_linear_codex_nests_the_running_tasks_changes_between_its_card_and_the_later_tasks()
    {
        var services = PresentationHost.Create();
        var coordinator = services.GetRequiredService<StagingAreaCoordinatorViewModel>();
        var codex = services.GetRequiredService<LinearManuscriptCoordinator>();
        var running = new FakeTask(2, "Running") { IsActive = true };
        coordinator.ShowPlan(new FakePlan(new FakeTask(1, "Done"), running, new FakeTask(3, "Later")));
        Run(coordinator, running);

        // Nothing runs yet: every task is above the (empty) change set.
        Assert.False(codex.IsChangeSetInPlan);
        Assert.Equal(3, codex.LeadingPlanTasks.Count);
        Assert.Empty(codex.TrailingPlanTasks);

        coordinator.BuildInitialGraph(new PlanBuilder().WithDirectTargets(PlanBuilder.Target("m1", "src/Cache.cs", "Cache")).Build());

        Assert.True(codex.IsChangeSetInPlan);
        Assert.True(codex.HasMutations);
        Assert.Equal(new[] { "1. Done", "2. Running" }, codex.LeadingPlanTasks.Select(t => t.Vertex.DisplayTitle));
        Assert.Equal(new[] { "3. Later" }, codex.TrailingPlanTasks.Select(t => t.Vertex.DisplayTitle));
    }

    [Fact]
    public void A_tasks_expand_choice_outlives_hiding_the_plan_and_showing_another()
    {
        var coordinator = CreateCoordinator();
        var running = new FakeTask(1, "Running") { IsActive = true };
        var plan = new FakePlan(running);
        coordinator.ShowPlan(plan);
        Shown(coordinator).Vertices.OfType<PlanTaskVertex>().Single().ToggleChangesCommand!.Execute(null);
        Assert.False(Shown(coordinator).Vertices.OfType<PlanTaskVertex>().Single().IsExpanded);

        coordinator.ShowPlan(null); // another history tab, or a typed prompt
        coordinator.ShowPlan(new FakePlan(new FakeTask(1, "Other")));
        coordinator.ShowPlan(plan);

        Assert.False(Shown(coordinator).Vertices.OfType<PlanTaskVertex>().Single().IsExpanded);
    }

    [Fact]
    public void Collapsing_the_running_task_hides_its_changes_in_the_linear_codex_too()
    {
        var services = PresentationHost.Create();
        var coordinator = services.GetRequiredService<StagingAreaCoordinatorViewModel>();
        var codex = services.GetRequiredService<LinearManuscriptCoordinator>();
        var running = new FakeTask(1, "Running") { IsActive = true };
        coordinator.ShowPlan(new FakePlan(running, new FakeTask(2, "Later")));
        Run(coordinator, running);
        coordinator.BuildInitialGraph(new PlanBuilder().WithDirectTargets(PlanBuilder.Target("m1", "src/Cache.cs", "Cache")).Build());
        Assert.True(codex.HasMutations);

        codex.PlanTasks[0].Vertex.ToggleChangesCommand!.Execute(null);

        Assert.False(codex.IsChangeSetInPlan);
        Assert.False(codex.HasMutations);
        Assert.Equal(2, codex.LeadingPlanTasks.Count);
        Assert.Empty(codex.TrailingPlanTasks);
    }

    [Fact]
    public async Task The_linear_codex_counts_a_settled_tasks_changes_and_lists_them_once_expanded()
    {
        var run = Guid.NewGuid();
        var snapshots = new FakeSnapshots(run, new PlanBuilder().WithDirectTargets(PlanBuilder.Target("m1", "src/Cache.cs", "Cache")).Build());
        var services = PresentationHost.Create(s => s.AddSingleton<IPlanTaskSnapshotSource>(snapshots));
        var coordinator = services.GetRequiredService<StagingAreaCoordinatorViewModel>();
        var codex = services.GetRequiredService<LinearManuscriptCoordinator>();
        var settled = new FakeTask(1, "Cache store") { TaskRecordId = run, HasSettledRun = true };

        coordinator.ShowPlan(new FakePlan(settled, new FakeTask(2, "Use it", settled.Id)));
        for (int i = 0; i < 100 && !codex.PlanTasks[0].HasSavedChanges; i++) await Task.Delay(10);

        Assert.True(codex.PlanTasks[0].HasSavedChanges);
        Assert.Equal(new[] { "src/Cache.cs" }, codex.PlanTasks[0].SavedChanges.Select(g => g.FilePath));
        Assert.False(codex.PlanTasks[0].ShowsSavedChanges); // collapsed: the count only
        Assert.False(Shown(coordinator).Vertices.OfType<PlanTaskVertex>().First().IsExpanded);
        Assert.Empty(Shown(coordinator).Vertices.OfType<ChangeSetRootVertex>()); // the graph nests it only when expanded
        Assert.Equal(1, snapshots.Loads);

        codex.PlanTasks[0].Vertex.ToggleChangesCommand!.Execute(null);

        Assert.True(codex.PlanTasks[0].ShowsSavedChanges);
        Assert.Equal(1, snapshots.Loads);
        Assert.Null(Shown(coordinator).Vertices.OfType<ChangeSetRootVertex>().Single().Revision); // a saved run is read-only: nothing to revise
        Assert.Null(Shown(coordinator).Vertices.OfType<ChangeSetRootVertex>().Single().AskCommand); // nor to ask about: Quick Ask reads the staged run
        var readOnlyMutation = Assert.Single(Shown(coordinator).Vertices.OfType<MutationVertex>());
        Assert.Null(readOnlyMutation.AskCommand);
        Assert.True(readOnlyMutation.IsReadOnly);
        Assert.False(readOnlyMutation.CanArm);
        Assert.False(readOnlyMutation.CanDirectApply);
        Assert.False(readOnlyMutation.CanReArm);
        Assert.Null(readOnlyMutation.ApproveCommand);
        Assert.Null(readOnlyMutation.DirectApplyCommand);
        Assert.Null(readOnlyMutation.MarkDoneCommand);
        Assert.Null(readOnlyMutation.RejectCommand);
    }

    [Theory]
    [InlineData(true)]  // the saved change set cannot be read
    [InlineData(false)] // none was saved
    public async Task A_settled_task_without_a_readable_change_set_is_read_once_and_the_plan_still_shows(bool damaged)
    {
        var snapshots = new FakeSnapshots(Guid.NewGuid(), new PlanBuilder().Build()) { Damaged = damaged };
        var coordinator = PresentationHost.Create(s => s.AddSingleton<IPlanTaskSnapshotSource>(snapshots))
            .GetRequiredService<StagingAreaCoordinatorViewModel>();
        var plan = new FakePlan(new FakeTask(1, "Cache store") { TaskRecordId = Guid.NewGuid(), HasSettledRun = true });

        coordinator.ShowPlan(plan);
        for (int i = 0; i < 100 && snapshots.Loads == 0; i++) await Task.Delay(10);
        await Task.Delay(30);
        coordinator.ShowPlan(plan); // each recompose looks at the settled tasks again
        coordinator.ShowPlan(plan);
        await Task.Delay(30);

        Assert.Equal(1, snapshots.Loads);
        Assert.Single(Shown(coordinator).Vertices.OfType<PlanTaskVertex>());
    }

    private sealed class FakeSnapshots : IPlanTaskSnapshotSource
    {
        private readonly Guid _run;
        private readonly ChangeSet _plan;

        public FakeSnapshots(Guid run, ChangeSet plan) => (_run, _plan) = (run, plan);

        public int Loads { get; private set; }

        /// <summary>Every read fails, as a damaged snapshot does.</summary>
        public bool Damaged { get; init; }

        public Task<TaskGraphSnapshot?> LoadAsync(Guid taskRecordId, CancellationToken ct = default)
        {
            Loads++;
            if (Damaged) return Task.FromException<TaskGraphSnapshot?>(new InvalidOperationException("The snapshot is damaged."));
            return Task.FromResult<TaskGraphSnapshot?>(taskRecordId != _run ? null : new TaskGraphSnapshot(
                _plan, "Plan generated.", null, Array.Empty<string>(), false, Array.Empty<MutationOverlay>(), Array.Empty<ScopedMutationId>()));
        }
    }

    private sealed class FakePlan : IPlanGraphSource
    {
        private readonly List<IPlanTaskNode> _tasks;

        public FakePlan(params IPlanTaskNode[] tasks) => _tasks = tasks.ToList();

        public Guid? PlanId { get; } = Guid.NewGuid();
        public IReadOnlyList<IPlanTaskNode> TaskNodes => _tasks;
        public List<PlanChallenge> Challenges { get; } = new();
        public IReadOnlyList<PlanChallenge> RootChallenges => Challenges;
        public PlanChallenge? Chosen { get; private set; }
        public PlanChangeBookmark? BookmarkedChange { get; private set; }

        public event Action? StructureChanged;
        public event PropertyChangedEventHandler? PropertyChanged { add { } remove { } }

        public void OnChallengeChosen(PlanChallenge challenge) => Chosen = challenge;

        void IPlanGraphSource.SetBookmarkedChange(PlanChangeBookmark? bookmark) => BookmarkedChange = bookmark;

        public void Add(IPlanTaskNode task)
        {
            _tasks.Add(task);
            StructureChanged?.Invoke();
        }

        /// <summary>A task changed state (or a need was ticked): the plan graph is recomposed.</summary>
        public void Touch() => StructureChanged?.Invoke();

        public event Action<Guid>? TaskRemovedByUser;

        /// <summary>Remove task, as the plan does it: announced while the task is still there, then the graph is recomposed.</summary>
        public void Remove(IPlanTaskNode task)
        {
            TaskRemovedByUser?.Invoke(task.Id);
            _tasks.Remove(task);
            StructureChanged?.Invoke();
        }
    }

    private sealed class FakeTask : IPlanTaskNode
    {
        public FakeTask(int number, string title, params Guid[] needs)
        {
            Number = number;
            Title = title;
            NeedIds = needs;
        }

        public Guid Id { get; } = Guid.NewGuid();
        public int Number { get; }
        public string Title { get; }
        public IReadOnlyList<Guid> NeedIds { get; }
        public Guid? TaskRecordId { get; init; }
        public bool IsActive { get; init; }
        public bool HasSettledRun { get; init; }

        public event PropertyChangedEventHandler? PropertyChanged { add { } remove { } }
    }
}
