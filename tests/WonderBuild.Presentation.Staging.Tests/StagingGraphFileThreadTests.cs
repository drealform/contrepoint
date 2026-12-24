using WonderBuild.Core.Models;
using WonderBuild.Core.Orchestration.Pipelines;
using WonderBuild.Presentation.Staging.Coordination;
using WonderBuild.Presentation.Staging.Services;
using WonderBuild.Presentation.Staging.ViewModels.Graph;

namespace WonderBuild.Presentation.Tests;

/// <summary>
/// File threads in the staging graph: each file hangs under its parent, its changes are chained in apply order, and a
/// change that needs another file's change gets a Dependency edge from it.
/// </summary>
public sealed class StagingGraphFileThreadTests
{
    private static MutationTarget Change(
        string id,
        string file,
        int order,
        string[]? dependsOn = null,
        string[]? provides = null,
        string[]? consumes = null) =>
        new(id, file, $"Change {id}", $"Sym{id}", MutationAction.ReplaceBlock, $"anchor {id}",
            ExecutionOrder: order, DependsOn: dependsOn, Provides: provides, Consumes: consumes);

    private static (StagingGraph Graph, List<MutationVertex> Queue) BuildDirect(params MutationTarget[] targets) =>
        new StagingGraphBuilder(TestSettings.NewManager()).BuildGraph(new PlanBuilder().WithDirectTargets(targets).Build(), ReadOnlyGraphActions.Instance);

    private static (StagingGraph Graph, List<MutationVertex> Queue) Build(ChangeSet plan) =>
        new StagingGraphBuilder(TestSettings.NewManager()).BuildGraph(plan, ReadOnlyGraphActions.Instance);

    private static IEnumerable<StagingEdge> EdgesOf(StagingGraph graph, StagingEdgeKind kind) =>
        graph.Edges.OfType<StagingEdge>().Where(e => e.Kind == kind);

    private static FileGroupVertex File(StagingGraph graph, string path) =>
        graph.Vertices.OfType<FileGroupVertex>().Single(f => f.FilePath == path);

    private static MutationVertex Mutation(StagingGraph graph, string id) =>
        graph.Vertices.OfType<MutationVertex>().Single(m => m.Id == id);

    /// <summary>The ids along the file's thread, following FileThread edges from the file.</summary>
    private static string[] ThreadOf(StagingGraph graph, FileGroupVertex file)
    {
        var ids = new List<string>();
        IStagingVertex current = file;
        while (true)
        {
            var next = graph.OutEdges(current).OfType<StagingEdge>().Where(e => e.Kind == StagingEdgeKind.FileThread).ToList();
            Assert.True(next.Count <= 1, "A thread vertex has more than one next change.");
            if (next.Count == 0) return ids.ToArray();
            var mutation = Assert.IsType<MutationVertex>(next[0].Target);
            ids.Add(mutation.Id);
            Assert.True(ids.Count <= 100, "The thread loops.");
            current = mutation;
        }
    }

    // --- Builder, direct scope ---

    [Fact]
    public void Every_file_hangs_under_the_change_set_root_by_a_structure_edge_even_when_it_depends_on_another_file()
    {
        var (graph, _) = BuildDirect(
            Change("a1", "A.cs", 1),
            Change("b1", "B.cs", 2, new[] { "a1" }));
        var root = graph.Vertices.OfType<ChangeSetRootVertex>().Single();

        foreach (var file in graph.Vertices.OfType<FileGroupVertex>())
        {
            var inEdge = Assert.Single(graph.InEdges(file));
            Assert.Same(root, inEdge.Source);
            Assert.Equal(StagingEdgeKind.Structure, ((StagingEdge)inEdge).Kind);
        }
        Assert.Equal(2, graph.Vertices.OfType<FileGroupVertex>().Count());
    }

    [Fact]
    public void A_files_changes_are_threaded_in_apply_order_with_the_files_colour()
    {
        var (graph, _) = BuildDirect(
            Change("a2", "A.cs", 2),
            Change("a1", "A.cs", 1),
            Change("a3", "A.cs", 3));
        var file = File(graph, "A.cs");

        Assert.Equal(new[] { "a1", "a2", "a3" }, file.Mutations.Select(m => m.Id));
        Assert.Equal(new[] { "a1", "a2", "a3" }, ThreadOf(graph, file));
        var thread = EdgesOf(graph, StagingEdgeKind.FileThread).ToList();
        Assert.Equal(3, thread.Count);
        Assert.All(thread, e => Assert.Equal(file.ThreadColorHex, e.AccentColor));
        Assert.All(file.Mutations, m => Assert.Equal(file.ThreadColorHex, m.FileColorHex));
        Assert.Equal(FileThreadPalette.ColorFor(0), file.ThreadColorHex);
    }

    [Fact]
    public void A_cross_file_dependency_runs_from_the_prerequisite_to_the_dependent_and_names_what_is_shared()
    {
        var (graph, _) = BuildDirect(
            Change("a1", "A.cs", 1, provides: new[] { "ICache", "CacheKey", "Unused" }),
            Change("b1", "B.cs", 2, new[] { "a1" }, consumes: new[] { "cachekey", "ICache", "Other" }));

        var edge = Assert.Single(EdgesOf(graph, StagingEdgeKind.Dependency));
        Assert.Same(Mutation(graph, "a1"), edge.Source);
        Assert.Same(Mutation(graph, "b1"), edge.Target);
        Assert.Equal("depends on ICache, CacheKey", edge.Reason);
        Assert.All(graph.Edges, e => Assert.IsType<StagingEdge>(e));
        Assert.Same(edge, Assert.Single(Mutation(graph, "a1").DependencyEdges)); // both ends hold the same edge object
        Assert.Same(edge, Assert.Single(Mutation(graph, "b1").DependencyEdges));
    }

    [Fact]
    public void A_dependency_without_shared_names_is_explained_by_the_prerequisites_symbol()
    {
        var (graph, _) = BuildDirect(
            Change("a1", "A.cs", 1, provides: new[] { "ICache" }),
            Change("b1", "B.cs", 2, new[] { "a1" }, consumes: new[] { "Other" }));

        var edge = Assert.Single(EdgesOf(graph, StagingEdgeKind.Dependency));
        Assert.Equal("depends on Syma1", edge.Reason);
    }

    [Fact]
    public void Same_file_dependencies_unknown_ids_and_self_references_add_no_dependency_edge()
    {
        var (graph, _) = BuildDirect(
            Change("a1", "A.cs", 1),
            Change("a2", "A.cs", 2, new[] { "a1" }),
            Change("b1", "B.cs", 3, new[] { "ghost" }),
            Change("b2", "B.cs", 4, new[] { "b2" }));

        Assert.Empty(EdgesOf(graph, StagingEdgeKind.Dependency));
        Assert.All(graph.Vertices.OfType<MutationVertex>(), m => Assert.Empty(m.DependencyEdges));
    }

    [Fact]
    public void The_palette_has_eight_distinct_colours_and_then_cycles()
    {
        var targets = Enumerable.Range(0, 9).Select(i => Change($"m{i}", $"F{i}.cs", i + 1)).ToArray();
        var (graph, _) = BuildDirect(targets);

        var colours = Enumerable.Range(0, 9).Select(i => File(graph, $"F{i}.cs").ThreadColorHex).ToList();
        Assert.Equal(8, colours.Take(8).Distinct().Count());
        Assert.Equal(FileThreadPalette.ColorFor(1), colours[1]);
        Assert.Equal(colours[0], colours[8]);
        Assert.Equal(FileThreadPalette.ColorFor(0), FileThreadPalette.ColorFor(8));
        Assert.Equal(FileThreadPalette.ColorFor(7), FileThreadPalette.ColorFor(-1));
    }

    [Fact]
    public void The_queue_keeps_the_execution_order_while_the_graph_threads_by_file()
    {
        var targets = new[]
        {
            Change("a1", "A.cs", 1),
            Change("b1", "B.cs", 2),
            Change("a2", "A.cs", 3, new[] { "b1" })
        };
        var (graph, queue) = BuildDirect(targets);

        Assert.Equal(MutationDagOrderResolver.ResolveExecutionOrder(targets).Select(t => t.Id), queue.Select(m => m.Id));
        Assert.Equal(new[] { "a1", "b1", "a2" }, queue.Select(m => m.Id));
        Assert.Equal(new[] { "a1", "a2" }, ThreadOf(graph, File(graph, "A.cs")));
        Assert.Equal(new[] { "b1" }, ThreadOf(graph, File(graph, "B.cs")));
    }

    // --- Builder, alternatives ---

    private static ChangeSet TwoAlternativesWithThreads() => new PlanBuilder()
        .WithAlternative("alt1", isRecommended: true,
            Change("a1", "A.cs", 1),
            Change("a2", "A.cs", 2),
            Change("b1", "B.cs", 3, new[] { "a1" }))
        .WithAlternative("alt2", isRecommended: false,
            Change("c1", "C.cs", 1),
            Change("c2", "C.cs", 2),
            Change("c3", "C.cs", 3),
            Change("d1", "D.cs", 4, new[] { "c2" }))
        .Build();

    [Fact]
    public void Each_alternative_has_its_files_under_it_threaded_and_linked_by_dependencies()
    {
        var (graph, _) = Build(TwoAlternativesWithThreads());
        var alt1 = graph.Vertices.OfType<AlternativeVertex>().Single(a => a.Id == "alt1");
        var alt2 = graph.Vertices.OfType<AlternativeVertex>().Single(a => a.Id == "alt2");

        foreach (var (alt, path) in new[] { (alt1, "A.cs"), (alt1, "B.cs"), (alt2, "C.cs"), (alt2, "D.cs") })
        {
            var inEdge = Assert.Single(graph.InEdges(File(graph, path)));
            Assert.Same(alt, inEdge.Source);
            Assert.Equal(StagingEdgeKind.Structure, ((StagingEdge)inEdge).Kind);
        }

        Assert.Equal(new[] { "a1", "a2" }, ThreadOf(graph, File(graph, "A.cs")));
        Assert.Equal(new[] { "b1" }, ThreadOf(graph, File(graph, "B.cs")));
        Assert.Equal(new[] { "c1", "c2", "c3" }, ThreadOf(graph, File(graph, "C.cs")));
        Assert.Equal(new[] { "d1" }, ThreadOf(graph, File(graph, "D.cs")));
        Assert.NotEqual(File(graph, "A.cs").ThreadColorHex, File(graph, "B.cs").ThreadColorHex);

        var dependencies = EdgesOf(graph, StagingEdgeKind.Dependency).ToList();
        Assert.Equal(2, dependencies.Count);
        Assert.Contains(dependencies, e => ReferenceEquals(e.Source, Mutation(graph, "a1")) && ReferenceEquals(e.Target, Mutation(graph, "b1")));
        Assert.Contains(dependencies, e => ReferenceEquals(e.Source, Mutation(graph, "c2")) && ReferenceEquals(e.Target, Mutation(graph, "d1")));
        Assert.DoesNotContain(graph.Edges, e => e.Source is FileGroupVertex && e.Target is FileGroupVertex);
    }

    [Fact]
    public void An_alternatives_stored_edges_hold_no_thread_edge()
    {
        var (graph, _) = Build(TwoAlternativesWithThreads());

        foreach (var alt in graph.Vertices.OfType<AlternativeVertex>())
        {
            Assert.NotEmpty(alt.SubTreeEdges);
            Assert.DoesNotContain(alt.SubTreeEdges, e => e is StagingEdge { Kind: StagingEdgeKind.FileThread });
        }
    }

    [Fact]
    public void The_queue_holds_only_the_active_alternative_in_execution_order()
    {
        var plan = new PlanBuilder()
            .WithAlternative("alt1", isRecommended: true,
                Change("a1", "A.cs", 1),
                Change("b1", "B.cs", 2),
                Change("a2", "A.cs", 3, new[] { "b1" }))
            .WithAlternative("alt2", isRecommended: false, Change("c1", "C.cs", 1))
            .Build();

        var (_, queue) = Build(plan);

        Assert.Equal(new[] { "a1", "b1", "a2" }, queue.Select(m => m.Id));
        Assert.All(queue, m => Assert.Equal("alt1", m.ScopeId));
    }

    // --- Reject, show rejected, un-reject ---

    private static (StagingGraph Graph, FileGroupVertex File, StagingEdge Dependency) ThreeChangesWithADependent()
    {
        var (graph, _) = BuildDirect(
            Change("a1", "A.cs", 1),
            Change("a2", "A.cs", 2),
            Change("a3", "A.cs", 3),
            Change("b1", "B.cs", 4, new[] { "a2" }));
        return (graph, File(graph, "A.cs"), Assert.Single(EdgesOf(graph, StagingEdgeKind.Dependency)));
    }

    private static void ToggleReject(StagingGraph graph, MutationVertex vertex) =>
        StagingGraphMutationManipulator.ToggleRejectMutation(graph, vertex, () => { });

    [Fact]
    public void Rejecting_the_middle_change_relinks_the_thread_and_drops_it_and_its_dependency()
    {
        var (graph, file, dependency) = ThreeChangesWithADependent();
        var a2 = Mutation(graph, "a2");

        ToggleReject(graph, a2);

        Assert.True(a2.IsRejected);
        Assert.False(graph.ContainsVertex(a2));
        Assert.False(graph.ContainsEdge(dependency));
        Assert.Empty(EdgesOf(graph, StagingEdgeKind.Dependency));
        Assert.Equal(new[] { "a1", "a3" }, ThreadOf(graph, file));
        Assert.Equal(3, EdgesOf(graph, StagingEdgeKind.FileThread).Count()); // a1→a3 plus B's thread
        Assert.Contains(a2, file.RejectedMutations);
    }

    [Fact]
    public void A_shown_rejected_change_hangs_off_its_file_outside_the_thread()
    {
        var (graph, file, _) = ThreeChangesWithADependent();
        var a2 = Mutation(graph, "a2");
        ToggleReject(graph, a2);

        file.ToggleRejectedCommand!.Execute(null);

        Assert.True(graph.ContainsVertex(a2));
        var inEdge = Assert.Single(graph.InEdges(a2));
        Assert.Same(file, inEdge.Source);
        Assert.Equal(StagingEdgeKind.Structure, ((StagingEdge)inEdge).Kind);
        Assert.Empty(graph.OutEdges(a2));
        Assert.Equal(new[] { "a1", "a3" }, ThreadOf(graph, file));
        Assert.Empty(EdgesOf(graph, StagingEdgeKind.Dependency));

        file.ToggleRejectedCommand!.Execute(null); // hide again
        Assert.False(graph.ContainsVertex(a2));
        Assert.Equal(new[] { "a1", "a3" }, ThreadOf(graph, file));
    }

    [Fact]
    public void Unrejecting_puts_the_change_back_in_its_place_with_the_same_dependency_edge()
    {
        var (graph, file, dependency) = ThreeChangesWithADependent();
        var a2 = Mutation(graph, "a2");
        ToggleReject(graph, a2);

        ToggleReject(graph, a2);

        Assert.False(a2.IsRejected);
        Assert.Equal(new[] { "a1", "a2", "a3" }, ThreadOf(graph, file));
        Assert.True(graph.ContainsEdge(dependency));
        Assert.Same(dependency, Assert.Single(EdgesOf(graph, StagingEdgeKind.Dependency)));
        Assert.Equal(4, EdgesOf(graph, StagingEdgeKind.FileThread).Count());
        Assert.DoesNotContain(graph.InEdges(a2), e => e is StagingEdge { Kind: StagingEdgeKind.Structure });
    }

    [Fact]
    public void Unrejecting_a_shown_rejected_change_moves_it_from_the_file_back_into_the_thread()
    {
        var (graph, file, dependency) = ThreeChangesWithADependent();
        var a2 = Mutation(graph, "a2");
        ToggleReject(graph, a2);
        file.ToggleRejectedCommand!.Execute(null);

        ToggleReject(graph, a2);

        Assert.Equal(new[] { "a1", "a2", "a3" }, ThreadOf(graph, file));
        var inEdge = Assert.Single(graph.InEdges(a2));
        Assert.Equal(StagingEdgeKind.FileThread, ((StagingEdge)inEdge).Kind);
        Assert.True(graph.ContainsEdge(dependency));
        Assert.Empty(file.RejectedMutations);
    }

    [Fact]
    public void Rejecting_the_first_and_the_last_change_relinks_the_thread()
    {
        var (graph, file, _) = ThreeChangesWithADependent();
        var a1 = Mutation(graph, "a1");
        var a3 = Mutation(graph, "a3");

        ToggleReject(graph, a1);
        Assert.Equal(new[] { "a2", "a3" }, ThreadOf(graph, file));

        ToggleReject(graph, a3);
        Assert.Equal(new[] { "a2" }, ThreadOf(graph, file));

        ToggleReject(graph, a1);
        Assert.Equal(new[] { "a1", "a2" }, ThreadOf(graph, file));

        ToggleReject(graph, a3);
        Assert.Equal(new[] { "a1", "a2", "a3" }, ThreadOf(graph, file));
    }

    // --- Alternative collapse and expand ---

    private static (int Structure, int Thread, int Dependency, int Total) EdgeCounts(StagingGraph graph) => (
        EdgesOf(graph, StagingEdgeKind.Structure).Count(),
        EdgesOf(graph, StagingEdgeKind.FileThread).Count(),
        EdgesOf(graph, StagingEdgeKind.Dependency).Count(),
        graph.EdgeCount);

    [Fact]
    public void Expanding_a_collapsed_alternative_restores_its_files_changes_edges_and_threads_once()
    {
        var (graph, _) = Build(TwoAlternativesWithThreads());
        var alt2 = graph.Vertices.OfType<AlternativeVertex>().Single(a => a.Id == "alt2");
        var vertices = graph.Vertices.ToHashSet();
        var counts = EdgeCounts(graph);
        var dependency = EdgesOf(graph, StagingEdgeKind.Dependency).Single(e => ReferenceEquals(e.Target, Mutation(graph, "d1")));

        StagingGraphMutationManipulator.CollapseAlternativeSubTree(graph, alt2);
        Assert.DoesNotContain(graph.Vertices, v => v is FileGroupVertex { FilePath: "C.cs" or "D.cs" });
        Assert.DoesNotContain(graph.Vertices, v => v is MutationVertex { ScopeId: "alt2" });

        StagingGraphMutationManipulator.ExpandAlternativeSubTree(graph, alt2);
        StagingGraphMutationManipulator.ExpandAlternativeSubTree(graph, alt2);

        Assert.True(vertices.SetEquals(graph.Vertices));
        Assert.Equal(counts, EdgeCounts(graph));
        Assert.True(graph.ContainsEdge(dependency));
        Assert.Equal(new[] { "c1", "c2", "c3" }, ThreadOf(graph, File(graph, "C.cs")));
        Assert.Equal(new[] { "d1" }, ThreadOf(graph, File(graph, "D.cs")));
        Assert.Same(alt2, Assert.Single(graph.InEdges(File(graph, "C.cs"))).Source);
    }

    [Fact]
    public void A_hidden_rejected_change_stays_out_when_its_alternative_is_expanded_again()
    {
        var (graph, _) = Build(TwoAlternativesWithThreads());
        var alt2 = graph.Vertices.OfType<AlternativeVertex>().Single(a => a.Id == "alt2");
        var c2 = Mutation(graph, "c2");
        ToggleReject(graph, c2);

        StagingGraphMutationManipulator.CollapseAlternativeSubTree(graph, alt2);
        StagingGraphMutationManipulator.ExpandAlternativeSubTree(graph, alt2);
        StagingGraphMutationManipulator.ExpandAlternativeSubTree(graph, alt2);

        Assert.False(graph.ContainsVertex(c2));
        Assert.Equal(new[] { "c1", "c3" }, ThreadOf(graph, File(graph, "C.cs")));
        Assert.True(graph.ContainsVertex(Mutation(graph, "d1")));
        Assert.DoesNotContain(EdgesOf(graph, StagingEdgeKind.Dependency), e => ReferenceEquals(e.Source, c2));
        Assert.Single(EdgesOf(graph, StagingEdgeKind.Dependency)); // alt1's a1 → b1 only
    }

    // --- FileThreads.Relink ---

    [Fact]
    public void Relinking_a_thread_twice_leaves_exactly_one_chain()
    {
        var (graph, _) = BuildDirect(
            Change("a1", "A.cs", 1),
            Change("a2", "A.cs", 2),
            Change("a3", "A.cs", 3));
        var file = File(graph, "A.cs");

        FileThreads.Relink(graph, file);
        FileThreads.Relink(graph, file);

        Assert.Equal(3, EdgesOf(graph, StagingEdgeKind.FileThread).Count());
        Assert.Equal(new[] { "a1", "a2", "a3" }, ThreadOf(graph, file));
    }

    [Fact]
    public void Relinking_an_unchanged_thread_changes_no_edge()
    {
        // The graph view replays edge changes after a delay; removing and re-adding unchanged edges churned it (and
        // replaying a twice-removed edge crashed GraphShape).
        var (graph, _) = BuildDirect(
            Change("a1", "A.cs", 1),
            Change("a2", "A.cs", 2));
        var file = File(graph, "A.cs");
        var before = EdgesOf(graph, StagingEdgeKind.FileThread).ToList();
        int changes = 0;
        graph.EdgeAdded += _ => changes++;
        graph.EdgeRemoved += _ => changes++;

        FileThreads.Relink(graph, file);

        Assert.Equal(0, changes);
        Assert.True(before.ToHashSet().SetEquals(EdgesOf(graph, StagingEdgeKind.FileThread)));
    }

    [Fact]
    public void Rejecting_a_change_replaces_only_the_links_around_it()
    {
        var (graph, file, _) = ThreeChangesWithADependent();
        var a1 = Mutation(graph, "a1");
        var fileToA1 = EdgesOf(graph, StagingEdgeKind.FileThread).Single(e => ReferenceEquals(e.Target, a1));
        var added = new List<StagingEdge>();
        graph.EdgeAdded += e => added.Add((StagingEdge)e);

        ToggleReject(graph, Mutation(graph, "a2"));

        Assert.True(graph.ContainsEdge(fileToA1)); // the link that stays keeps its edge object
        var link = Assert.Single(added, e => e.Kind == StagingEdgeKind.FileThread);
        Assert.Same(a1, link.Source);
        Assert.Same(Mutation(graph, "a3"), link.Target);
    }

    [Fact]
    public void Relinking_skips_changes_that_are_not_in_the_graph()
    {
        var (graph, _) = BuildDirect(
            Change("a1", "A.cs", 1),
            Change("a2", "A.cs", 2),
            Change("a3", "A.cs", 3));
        var file = File(graph, "A.cs");

        graph.RemoveVertex(Mutation(graph, "a2"));
        FileThreads.Relink(graph, file);

        Assert.Equal(new[] { "a1", "a3" }, ThreadOf(graph, file));
        Assert.Equal(2, EdgesOf(graph, StagingEdgeKind.FileThread).Count());
    }
}
