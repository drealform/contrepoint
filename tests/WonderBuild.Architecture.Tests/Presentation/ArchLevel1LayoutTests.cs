using System.Linq;
using WonderBuild.Presentation.Architecture;
using WonderBuild.Presentation.Architecture.Graph;
using WonderBuild.Presentation.Staging.Common;
using WonderBuild.Presentation.Staging.ViewModels.Graph;
using Xunit;

namespace WonderBuild.Architecture.Tests.Presentation;

/// <summary>A Level 1 flow is laid out at its cards' size; only gaps crossed by a labelled edge widen, by the label.</summary>
public class ArchLevel1LayoutTests
{
    private static ArchStepVertex Step(string id) => new() { NodeId = id, SubsystemId = "sub:core", Title = id };

    private static StagingEdge Edge(IStagingVertex a, IStagingVertex b, string label = "") =>
        new(a, b, "#00FFAA") { Kind = StagingEdgeKind.Dependency, ConditionLabel = label };

    [Fact]
    public void A_flow_with_a_next_round_loop_reads_left_to_right_in_call_order()
    {
        // Start → Place → Harvest → Check → (next round) Place, and Check → End: the CoreHaven main flow's shape.
        var (start, place, harvest, check, end) = (Step("start"), Step("place"), Step("harvest"), Step("check"), Step("end"));
        var graph = new StagingGraph();
        foreach (var v in new[] { start, place, harvest, check, end }) graph.AddVertex(v);
        graph.AddEdge(Edge(start, place));
        graph.AddEdge(Edge(place, harvest));
        graph.AddEdge(Edge(harvest, check));
        var nextRound = Edge(check, place, "CurrentRound < MaxRounds");
        graph.AddEdge(nextRound);
        graph.AddEdge(Edge(check, end, "CurrentRound >= MaxRounds"));

        var slots = ArchLevel1Layout.Calculate(graph);

        // One column each, in call order: the loop no longer pushes its steps right until a cap.
        Assert.Equal(new[] { 0, 1, 2, 3, 4 }, new[] { start, place, harvest, check, end }.Select(v => slots[v].Layer));
        Assert.Equal(new[] { nextRound }, ArchLevel1Layout.LoopClosingEdges(graph.Vertices, graph.Edges.OfType<StagingEdge>().ToList()));
    }

    [Fact]
    public void The_main_path_is_one_row_and_steps_it_skips_sit_above_or_below_between_their_neighbours()
    {
        // The CoreHaven lobby's shape: start → place → harvest → execute → final → end, harvest → check → execute
        // (a check the row skips with a direct call), execute → resolve → final, and the loops back.
        var names = new[] { "start", "place", "harvest", "check", "execute", "resolve", "final", "end" };
        var v = names.ToDictionary(n => n, Step);
        var graph = new StagingGraph();
        foreach (var n in names) graph.AddVertex(v[n]);
        void Link(string a, string b, string label = "") => graph.AddEdge(Edge(v[a], v[b], label));
        Link("start", "place"); Link("place", "harvest"); Link("harvest", "execute");
        Link("harvest", "check"); Link("check", "execute", "HasWorkers == false"); Link("check", "harvest", "HasWorkers == true");
        Link("execute", "final"); Link("execute", "resolve"); Link("resolve", "final");
        Link("final", "place", "CurrentRound < MaxRounds"); Link("final", "end", "CurrentRound >= MaxRounds");

        var slots = ArchLevel1Layout.Calculate(graph);

        // The main path is one row, left to right in call order.
        var row = new[] { "start", "place", "harvest", "execute", "final", "end" }.Select(n => slots[v[n]]).ToList();
        Assert.Single(row.Select(s => s.Y).Distinct());
        Assert.True(row.Zip(row.Skip(1)).All(p => p.First.X + ArchLevel1Layout.StepCardWidth < p.Second.X));
        // The check and the resolve step leave the row, on opposite sides, each between the row steps around it.
        var (check, resolve) = (slots[v["check"]], slots[v["resolve"]]);
        Assert.True(check.Y < row[0].Y && resolve.Y > row[0].Y || check.Y > row[0].Y && resolve.Y < row[0].Y);
        Assert.InRange(check.X, slots[v["harvest"]].X, slots[v["execute"]].X);
        Assert.InRange(resolve.X, slots[v["execute"]].X, slots[v["final"]].X);
    }

    [Fact]
    public void The_marked_start_leads_the_row_even_when_steps_with_no_edges_sit_above_it()
    {
        // The WonderBuild.Contracts shape: two unconnected steps, the start → a decision two other projects call.
        var (resolve, compute, translate, compile) = (Step("resolve"), Step("compute"), Step("translate"), Step("compile"));
        translate.IsStart = true;
        var graph = new StagingGraph();
        // The callers first, then the steps with the unconnected ones before the start: the calculator then puts the
        // decision up by its callers and the start last in its column.
        var portals = new[] { "core", "orchestration" }
            .Select(name => new ArchPortalVertex { NodeId = $"portal:{name}", TargetSubsystemId = $"sub:{name}", Label = name, IsIncoming = true })
            .ToList();
        foreach (var p in portals) graph.AddVertex(p);
        foreach (var s in new[] { resolve, compute, translate, compile }) graph.AddVertex(s);
        foreach (var p in portals) graph.AddEdge(Edge(p, compile));
        var flow = Edge(translate, compile);
        graph.AddEdge(flow);

        var slots = ArchLevel1Layout.Calculate(graph);

        // The start and the decision it leads to are one row, the decision right of it; the unconnected steps sit off that row.
        Assert.Equal(slots[translate].Y, slots[compile].Y);
        Assert.True(slots[translate].X + ArchLevel1Layout.StepCardWidth < slots[compile].X);
        Assert.NotEqual(slots[translate].Y, slots[resolve].Y);
        Assert.NotEqual(slots[translate].Y, slots[compute].Y);

        // That edge is the flow itself: never a jump.
        foreach (var (v, s) in slots)
        {
            ((IArchPositionedVertex)v).SavedX = s.X;
            ((IArchPositionedVertex)v).SavedY = s.Y;
        }
        var placed = graph.Vertices.OfType<IArchPositionedVertex>().ToList();
        Assert.DoesNotContain(ArchJumpPlanner.Plan(placed, graph.Edges.OfType<StagingEdge>().ToList()), c => c.Edges.Any(x => ReferenceEquals(x.Edge, flow)));
    }

    [Fact]
    public void A_chain_beside_the_flow_keeps_its_steps_together_and_off_the_unlinked_ones()
    {
        // The artifacts shape: a row of five; a second start leading to one check; a step linked to nothing.
        var names = new[] { "seed", "clipboard", "generate", "patch", "instrument", "launch", "dispatch", "strip" };
        var v = names.ToDictionary(n => n, Step);
        v["seed"].IsStart = v["generate"].IsStart = true;
        var graph = new StagingGraph();
        foreach (var n in names) graph.AddVertex(v[n]);
        foreach (var (a, b) in new[] { ("generate", "patch"), ("patch", "instrument"), ("instrument", "launch"), ("launch", "dispatch") }) graph.AddEdge(Edge(v[a], v[b]));
        var verify = Edge(v["seed"], v["strip"], "verify seeded settings");
        graph.AddEdge(verify);

        var slots = ArchLevel1Layout.Calculate(graph);

        // Seed and Strip are neighbours, left to right; Clipboard is not between them.
        var (seed, strip, clipboard) = (slots[v["seed"]], slots[v["strip"]], slots[v["clipboard"]]);
        Assert.True(seed.X < strip.X);
        Assert.True(strip.X - seed.X < 2 * ArchLevel1Layout.StepCardWidth, $"seed {seed.X}, strip {strip.X}");
        Assert.False(clipboard.Y == seed.Y && clipboard.X > seed.X && clipboard.X < strip.X, "clipboard between them");

        // So their edge is short: never a jump.
        foreach (var (vertex, s) in slots)
        {
            ((IArchPositionedVertex)vertex).SavedX = s.X;
            ((IArchPositionedVertex)vertex).SavedY = s.Y;
        }
        var placed = graph.Vertices.OfType<IArchPositionedVertex>().ToList();
        Assert.DoesNotContain(ArchJumpPlanner.Plan(placed, graph.Edges.OfType<StagingEdge>().ToList()), c => c.Edges.Any(x => ReferenceEquals(x.Edge, verify)));
    }

    // The onboarding server's shape (2026-12-09): host → pipeline → compliance → outbox is the row; the pipeline also
    // leads to two dead ends (health, handler), to mapping and to the workflow step, which leads to mapping and to a
    // step that leads nowhere (crm).
    private static (StagingGraph Graph, Dictionary<string, ArchStepVertex> Steps, StagingEdge ToCrm) OnboardingServerFlow()
    {
        var names = new[] { "host", "pipeline", "workflow", "crm", "mapping", "compliance", "outbox", "health", "handler" };
        var v = names.ToDictionary(n => n, Step);
        v["host"].IsStart = true;
        var graph = new StagingGraph();
        foreach (var n in names) graph.AddVertex(v[n]);
        StagingEdge Link(string a, string b, string label = "")
        {
            var edge = Edge(v[a], v[b], label);
            graph.AddEdge(edge);
            return edge;
        }
        Link("host", "pipeline", "web server mode");
        Link("pipeline", "workflow", "identification & webhook routes");
        Link("pipeline", "compliance", "compliance, gate, recovery & status routes");
        Link("pipeline", "mapping", "simulation route");
        Link("pipeline", "health", "health check routes");
        var toCrm = Link("workflow", "crm", "on workflow start");
        Link("workflow", "mapping", "on workflow registration");
        Link("mapping", "outbox");
        Link("compliance", "outbox", "on state mutation");
        Link("pipeline", "handler", "on unhandled exception");
        return (graph, v, toCrm);
    }

    [Fact]
    public void A_step_that_leads_nowhere_sits_by_the_side_step_that_calls_it_not_across_the_row()
    {
        var (graph, v, toCrm) = OnboardingServerFlow();

        var slots = ArchLevel1Layout.Calculate(graph);

        // The row, and the workflow step off it.
        double row = slots[v["host"]].Y;
        Assert.All(new[] { "pipeline", "compliance", "outbox" }, n => Assert.Equal(row, slots[v[n]].Y));
        var (workflow, crm) = (slots[v["workflow"]], slots[v["crm"]]);
        Assert.NotEqual(row, workflow.Y);
        // Crm is on the workflow step's side of the row, one row further out, in its column: it was two rows on the other
        // side, its only edge running through the row.
        Assert.Equal(Math.Sign(workflow.Y - row), Math.Sign(crm.Y - row));
        Assert.True(Math.Abs(crm.Y - row) > Math.Abs(workflow.Y - row), $"workflow y {workflow.Y}, crm y {crm.Y}");
        Assert.True(Math.Abs(crm.Y - workflow.Y) < 2 * (ArchLevel1Layout.StepCardHeight + 130) - 1, $"workflow y {workflow.Y}, crm y {crm.Y}");
        Assert.True(Math.Abs(crm.X - workflow.X) < ArchLevel1Layout.StepCardWidth, $"workflow x {workflow.X}, crm x {crm.X}");
        // No card lies on another.
        string layout = string.Join("; ", v.Select(kv => $"{kv.Key} ({slots[kv.Value].X}, {slots[kv.Value].Y})"));
        var cards = v.Values.Select(step => slots[step]).ToList();
        Assert.False(Enumerable.Range(0, cards.Count).Any(i => Enumerable.Range(0, i).Any(j =>
            Math.Abs(cards[i].X - cards[j].X) < ArchLevel1Layout.StepCardWidth && Math.Abs(cards[i].Y - cards[j].Y) < ArchLevel1Layout.StepCardHeight)), layout);

        // So the edge to it is short and crosses no card: never a jump.
        foreach (var (vertex, s) in slots)
        {
            ((IArchPositionedVertex)vertex).SavedX = s.X;
            ((IArchPositionedVertex)vertex).SavedY = s.Y;
        }
        var placed = graph.Vertices.OfType<IArchPositionedVertex>().ToList();
        var jumps = ArchJumpPlanner.Plan(placed, graph.Edges.OfType<StagingEdge>().ToList());
        Assert.False(jumps.Any(c => c.Edges.Any(x => ReferenceEquals(x.Edge, toCrm))), layout);
    }

    [Fact]
    public void A_chain_of_steps_that_lead_nowhere_runs_outwards_from_its_first_step()
    {
        // a → b → c → d → e → f is the row; b also leads to x, x to y, y to z, and none of them comes back.
        var names = new[] { "a", "b", "c", "d", "e", "f", "x", "y", "z" };
        var v = names.ToDictionary(n => n, Step);
        var graph = new StagingGraph();
        foreach (var n in names) graph.AddVertex(v[n]);
        foreach (var (from, to) in new[] { ("a", "b"), ("b", "c"), ("c", "d"), ("d", "e"), ("e", "f"), ("b", "x"), ("x", "y"), ("y", "z") }) graph.AddEdge(Edge(v[from], v[to]));

        var slots = ArchLevel1Layout.Calculate(graph);

        double row = slots[v["a"]].Y;
        var distances = new[] { "x", "y", "z" }.Select(n => slots[v[n]].Y - row).ToList();
        // All on one side of the row, each one row further out than the step before it.
        Assert.Single(distances.Select(Math.Sign).Distinct());
        Assert.True(Math.Abs(distances[0]) < Math.Abs(distances[1]) && Math.Abs(distances[1]) < Math.Abs(distances[2]), string.Join(", ", distances));
    }

    [Fact]
    public void A_flow_longer_than_a_row_wraps_into_rows_that_read_like_lines_of_text()
    {
        var chain = Enumerable.Range(0, ArchLevel1Layout.MaxColumnsPerRow + 4).Select(i => Step($"s{i}")).ToList();
        var graph = new StagingGraph();
        foreach (var s in chain) graph.AddVertex(s);
        foreach (var (a, b) in chain.Zip(chain.Skip(1))) graph.AddEdge(Edge(a, b));

        var slots = ArchLevel1Layout.Calculate(graph);

        // Two rows of about equal length; the second starts at the left edge, below the first with room between.
        var rows = chain.GroupBy(s => slots[s].Y).OrderBy(g => g.Key).ToList();
        Assert.Equal(2, rows.Count);
        Assert.Equal(new[] { 6, 6 }, rows.Select(r => r.Count()));
        Assert.Equal(slots[chain[0]].X, slots[rows[1].First()].X);
        Assert.True(rows[1].Key - rows[0].Key >= ArchLevel1Layout.StepCardHeight + ArchLevel1Layout.WrapRowGap - 1);
    }

    [Fact]
    public void Only_gaps_with_a_labelled_edge_widen()
    {
        var (a, b, c, d) = (Step("a"), Step("b"), Step("c"), Step("d"));
        const string label = "MapGraph broadcast complete";
        var graph = new StagingGraph();
        foreach (var v in new[] { a, b, c, d }) graph.AddVertex(v);
        graph.AddEdge(Edge(a, b));
        graph.AddEdge(Edge(b, c, label));
        graph.AddEdge(Edge(c, d));

        var slots = ArchLevel1Layout.Calculate(graph);
        double Gap(IStagingVertex left, IStagingVertex right) => slots[right].X - (slots[left].X + ArchLevel1Layout.StepCardWidth);

        Assert.Equal(StagingDagLayoutCalculator.LeftToRightLayerGap, Gap(a, b), 1);   // no label: the calculator's gap
        Assert.Equal(StagingDagLayoutCalculator.LeftToRightLayerGap, Gap(c, d), 1);
        Assert.True(Gap(b, c) >= ArchLevel1Layout.LabelWidth(label) + 20, $"labelled gap {Gap(b, c)}");
        Assert.True(Gap(b, c) < ArchLevel1Layout.StepCardWidth, "a label never needs a card's width");
        Assert.Single(slots.Values.Select(s => s.Y).Distinct());                       // a chain stays one row
    }

    [Fact]
    public void Several_flows_are_laid_out_as_stacked_left_aligned_lanes_that_cross_flow_edges_do_not_pull()
    {
        var (a1, a2, b1, b2, loose) = (Step("a1"), Step("a2"), Step("b1"), Step("b2"), Step("loose"));
        var graph = new StagingGraph();
        foreach (var v in new[] { a1, a2, b1, b2, loose }) graph.AddVertex(v);
        graph.AddEdge(Edge(a1, a2));
        graph.AddEdge(Edge(b1, b2));
        graph.AddEdge(Edge(a2, b1));   // a hand-over between flows
        var flowOf = new Dictionary<string, string?> { ["a1"] = "f:a", ["a2"] = "f:a", ["b1"] = "f:b", ["b2"] = "f:b", ["loose"] = null };

        // Lane order is the graph's flow order (B first here); steps in no flow come last.
        var slots = ArchLevel1Layout.Calculate(graph, s => flowOf[s.NodeId], new[] { "f:b", "f:a" });

        double Bottom(params IStagingVertex[] lane) => lane.Max(v => slots[v].Y) + ArchLevel1Layout.StepCardHeight;
        Assert.Equal(slots[b1].Y, slots[b2].Y);                      // each flow one row
        Assert.Equal(slots[a1].Y, slots[a2].Y);
        Assert.True(slots[a1].Y >= Bottom(b1, b2) + ArchLevel1Layout.LaneGap - 1);
        Assert.True(slots[loose].Y >= Bottom(a1, a2) + ArchLevel1Layout.LaneGap - 1);
        Assert.Equal(0, slots[a1].X);                                // left-aligned, not pushed right by the hand-over
        Assert.Equal(0, slots[b1].X);

        // One flow (or none): the usual layout.
        var single = ArchLevel1Layout.Calculate(graph, _ => "f:a", new[] { "f:a" });
        Assert.Equal(ArchLevel1Layout.Calculate(graph)[a1], single[a1]);
    }

    [Fact]
    public void A_flow_without_labels_keeps_the_calculated_layout()
    {
        var (a, b) = (Step("a"), Step("b"));
        var graph = new StagingGraph();
        graph.AddVertex(a);
        graph.AddVertex(b);
        graph.AddEdge(Edge(a, b));
        var slots = StagingDagLayoutCalculator.CalculateLayout(graph, _ => (ArchLevel1Layout.StepCardWidth, 82), StagingLayoutOrientation.LeftToRight).Slots;

        Assert.Same(slots, ArchLevel1Layout.WidenLabelledGaps(slots, graph.Edges.OfType<StagingEdge>()));
    }
}
