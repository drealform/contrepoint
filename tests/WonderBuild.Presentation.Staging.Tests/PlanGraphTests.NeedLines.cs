using WonderBuild.Core.Models;
using WonderBuild.Presentation.Staging.Coordination;
using WonderBuild.Presentation.Staging.Services;
using WonderBuild.Presentation.Staging.ViewModels.Graph;

namespace WonderBuild.Presentation.Tests;

/// <summary>
/// Fewer need lines: implied lines hidden, and above three left into a card only the one
/// from the need last in apply order drawn, the rest folded into a "depends on N more" chip; both show while a card they join is
/// pointed at. The same for changes (Dependency) and plan tasks (PlanNeed).
/// </summary>
public sealed partial class PlanGraphTests
{
    private static MutationTarget NeedChange(string id, string file, int order, params string[] needs) =>
        new(id, file, $"Change {id}", $"Sym{id}", MutationAction.ReplaceBlock, $"anchor {id}", ExecutionOrder: order, DependsOn: needs);

    private static StagingGraph BuildChanges(params MutationTarget[] targets)
    {
        var (graph, queue) = new StagingGraphBuilder(TestSettings.NewManager())
            .BuildGraph(new PlanBuilder().WithDirectTargets(targets).Build(), ReadOnlyGraphActions.Instance);
        new MutationQueueStore().SetActiveQueue(queue); // the apply order numbers the cards show
        return graph;
    }

    private static MutationVertex Change(StagingGraph graph, string id) =>
        graph.Vertices.OfType<MutationVertex>().Single(m => m.Id == id);

    private static StagingEdge NeedLine(StagingGraph graph, string from, string to) =>
        graph.Edges.OfType<StagingEdge>().Single(e =>
            e.Kind == StagingEdgeKind.Dependency && ReferenceEquals(e.Source, Change(graph, from)) && ReferenceEquals(e.Target, Change(graph, to)));

    // Session #58, task 7: change 4 needs 1, 2 and 3; changes 5 and 6 need 1, 2, 3 and 4 (each in its own file).
    private static StagingGraph Session58Shape() => BuildChanges(
        NeedChange("c1", "One.cs", 1),
        NeedChange("c2", "Two.cs", 2),
        NeedChange("c3", "Three.cs", 3),
        NeedChange("c4", "Board.cs", 4, "c1", "c2", "c3"),
        NeedChange("c5", "Five.cs", 5, "c1", "c2", "c3", "c4"),
        NeedChange("c6", "Six.cs", 6, "c1", "c2", "c3", "c4"));

    // A change that needs five others, none of which needs another.
    private static StagingGraph FiveIndependentNeeds() => BuildChanges(
        NeedChange("n1", "N1.cs", 1),
        NeedChange("n2", "N2.cs", 2),
        NeedChange("n3", "N3.cs", 3),
        NeedChange("n4", "N4.cs", 4),
        NeedChange("n5", "N5.cs", 5),
        NeedChange("all", "All.cs", 6, "n3", "n5", "n1", "n4", "n2"));

    [Fact]
    public void Session_58s_change_set_draws_the_chain_through_change_4_and_hides_the_six_implied_lines()
    {
        var graph = Session58Shape();
        var lines = graph.Edges.OfType<StagingEdge>().Where(e => e.Kind == StagingEdgeKind.Dependency).ToList();

        Assert.Equal(11, lines.Count);
        var drawn = lines.Where(e => !e.IsHoverOnlyNeed).Select(e => $"{((MutationVertex)e.Source).Id}→{((MutationVertex)e.Target).Id}").OrderBy(s => s);
        Assert.Equal(new[] { "c1→c4", "c2→c4", "c3→c4", "c4→c5", "c4→c6" }, drawn);
        var implied = lines.Where(e => e.IsImpliedNeed).ToList();
        Assert.Equal(6, implied.Count);
        Assert.All(implied, e => Assert.True(e.IsHidden));
        Assert.All(lines.Where(e => !e.IsHoverOnlyNeed), e => Assert.False(e.IsHidden));
        Assert.DoesNotContain(lines, e => e.IsFoldedNeed);
        Assert.All(graph.Vertices.OfType<MutationVertex>(), m => Assert.False(m.HasFoldedNeeds)); // card 4 has 3
    }

    [Fact]
    public void A_change_with_five_independent_needs_draws_the_one_last_in_apply_order_and_folds_four()
    {
        var graph = FiveIndependentNeeds();

        Assert.False(NeedLine(graph, "n5", "all").IsHoverOnlyNeed);
        Assert.All(new[] { "n1", "n2", "n3", "n4" }, need =>
        {
            var line = NeedLine(graph, need, "all");
            Assert.True(line.IsFoldedNeed && line.IsHidden);
            Assert.False(line.IsImpliedNeed);
        });
        var card = Change(graph, "all");
        Assert.Equal(4, card.FoldedNeedCount);
        Assert.Equal("depends on 4 more", card.FoldedNeedsText);
        Assert.Null(Change(graph, "n5").FoldedNeedsText);
    }

    [Fact]
    public void A_same_file_need_on_the_path_still_makes_a_cross_file_line_implied()
    {
        // x → a1 → a2 → b1, where a1 → a2 is the same file (no line of its own); b1 also needs x directly.
        var graph = BuildChanges(
            NeedChange("x", "X.cs", 1),
            NeedChange("a1", "A.cs", 2, "x"),
            NeedChange("a2", "A.cs", 3, "a1"),
            NeedChange("b1", "B.cs", 4, "x", "a2"));

        Assert.True(NeedLine(graph, "x", "b1").IsImpliedNeed);
        Assert.False(NeedLine(graph, "a2", "b1").IsHoverOnlyNeed);
        Assert.False(NeedLine(graph, "x", "a1").IsHoverOnlyNeed);
        Assert.DoesNotContain(graph.Edges.OfType<StagingEdge>(), e =>
            e.Kind == StagingEdgeKind.Dependency && ReferenceEquals(e.Source, Change(graph, "a1")));
    }

    [Fact]
    public void A_change_cards_tooltip_lists_every_need_with_its_reason_implied_and_folded_included()
    {
        var chain = Session58Shape();
        var implied = Change(chain, "c5").CardTip.Facts.Where(f => f.Label == "Depends on").Select(f => f.Value);
        Assert.Equal(new[] { "1 One.cs: Symc1", "2 Two.cs: Symc2", "3 Three.cs: Symc3", "4 Board.cs: Symc4" }, implied);

        var folded = Change(FiveIndependentNeeds(), "all").CardTip.Facts.Where(f => f.Label == "Depends on").Select(f => f.Value).OrderBy(v => v);
        Assert.Equal(new[] { "1 N1.cs: Symn1", "2 N2.cs: Symn2", "3 N3.cs: Symn3", "4 N4.cs: Symn4", "5 N5.cs: Symn5" }, folded);

        // A same-file need, which never has a line, is listed too.
        var sameFile = BuildChanges(NeedChange("a1", "A.cs", 1), NeedChange("a2", "A.cs", 2, "a1"));
        Assert.Equal("1 A.cs: Syma1", Assert.Single(Change(sameFile, "a2").CardTip.Facts, f => f.Label == "Depends on").Value);
    }

    [Fact]
    public void Pointing_at_a_card_shows_its_implied_and_folded_need_lines_and_leaving_hides_them_for_changes_and_tasks()
    {
        // Changes: card 5 of session #58 (implied), and a card with five independent needs (folded).
        var chain = Session58Shape();
        var impliedInto5 = new[] { NeedLine(chain, "c1", "c5"), NeedLine(chain, "c2", "c5"), NeedLine(chain, "c3", "c5") };
        Change(chain, "c5").HoverCommand!.Execute(true);
        Assert.All(impliedInto5, e => Assert.False(e.IsHidden));
        Assert.True(NeedLine(chain, "c1", "c6").IsHidden); // another card's
        Change(chain, "c5").HoverCommand!.Execute(false);
        Assert.All(impliedInto5, e => Assert.True(e.IsHidden));

        var five = FiveIndependentNeeds();
        var foldedLines = new[] { "n1", "n2", "n3", "n4" }.Select(need => NeedLine(five, need, "all")).ToList();
        Change(five, "all").HoverCommand!.Execute(true);
        Assert.All(foldedLines, e => Assert.False(e.IsHidden));
        Change(five, "all").HoverCommand!.Execute(false);
        Assert.All(foldedLines, e => Assert.True(e.IsHidden));
        Assert.Null(Change(five, "n5").HoverCommand); // its one line is drawn: nothing to show

        // Tasks: one that needs five tasks, none of which needs another.
        var coordinator = CreateCoordinator();
        var needs = Enumerable.Range(1, 5).Select(n => new FakeTask(n, $"Part {n}")).ToList();
        var whole = new FakeTask(6, "Whole", needs.Select(t => t.Id).ToArray());
        coordinator.ShowPlan(new FakePlan(needs.Append(whole).ToArray()));

        var graph = Shown(coordinator);
        PlanTaskVertex Node(FakeTask task) => graph.Vertices.OfType<PlanTaskVertex>().Single(v => ReferenceEquals(v.Task, task));
        StagingEdge TaskLine(FakeTask source)
        {
            Assert.True(graph.TryGetEdge(Node(source), Node(whole), out var edge));
            return Assert.IsType<StagingEdge>(edge);
        }

        Assert.False(TaskLine(needs[4]).IsHoverOnlyNeed); // last in the plan's order
        var foldedTasks = needs.Take(4).Select(TaskLine).ToList();
        Assert.All(foldedTasks, e => Assert.True(e.IsFoldedNeed && e.IsHidden));
        Assert.Equal("depends on 4 more", Node(whole).FoldedNeedsText);
        Node(whole).HoverCommand!.Execute(true);
        Assert.All(foldedTasks, e => Assert.False(e.IsHidden));
        Node(whole).HoverCommand!.Execute(false);
        Assert.All(foldedTasks, e => Assert.True(e.IsHidden));
    }
}
