using WonderBuild.Architecture;
using WonderBuild.Architecture.Level1;
using WonderBuild.Architecture.Runs;
using WonderBuild.Core.History;
using WonderBuild.Core.Ipc;
using WonderBuild.Presentation.Architecture;
using WonderBuild.Presentation.Architecture.Graph;
using WonderBuild.Presentation.Staging.Common;
using WonderBuild.Presentation.Staging.ViewModels.Graph;

namespace WonderBuild.Architecture.Tests.Presentation;

/// <summary>A multi-flow map seen as rooms: the lobby, doors, back links, the breadcrumb chain, and the plan mark on doors.</summary>
public sealed partial class ArchTabRoomsTests : ArchTabTestBase
{
    private const string ExportFlow = "flow:sub:core:export";

    /// <summary>
    /// Run pipeline (4 steps) hands over from run3 to Plan drafting (4 steps, anchored on Engine.cs); Export (2 steps)
    /// gets no hand-over. With <paramref name="plan"/>, a task touching Engine.cs is active.
    /// </summary>
    private async Task<(ArchTabViewModel Vm, string CoreId)> RoomsHarnessAsync(PlanRecord? plan = null)
    {
        var map = new WorkspaceSymbolMapPayload(new[]
        {
            new FileSymbolOutline("src/Core/Engine.cs", new[] { new OutlineSymbol("Engine", "class", 1, 30) })
        });
        var (repo, coreId) = await SeedAsync(map, (record, core) =>
        {
            var anchor = new[] { new ArchAnchor("src/Core/Engine.cs", "Engine", "class", string.Empty) };
            var steps = new List<ArchStepNode>();
            var edges = new List<ArchStepEdge>();
            foreach (var (flow, name, row, count) in new[] { (RunFlow, "run", 0, 4), (PlanFlow, "plan", 1, 4), (ExportFlow, "export", 2, 2) })
            {
                for (int i = 0; i < count; i++)
                {
                    steps.Add(new ArchStepNode($"step:sub:src/core:{name}{i}", core, $"{name} {i}", "s", FlowId: flow, SavedX: i * 400, SavedY: row * 300,
                        Anchors: name == "plan" ? anchor : null));
                    if (i > 0) edges.Add(new ArchStepEdge($"e:{name}{i}", $"step:sub:src/core:{name}{i - 1}", $"step:sub:src/core:{name}{i}", $"{name} ok"));
                }
            }
            edges.Add(new ArchStepEdge("e:hand", "step:sub:src/core:run3", "step:sub:src/core:plan0", "hand over"));
            return WithLevel1(record, core, new ArchLevel1Graph(core, steps, edges,
                MappedFiles: new[] { "src/Core/Engine.cs" },
                LayoutVersion: ArchLevel1Layout.Version,
                Flows: new[] { new ArchLevel1Flow(PlanFlow, "Plan drafting"), new ArchLevel1Flow(RunFlow, "Run pipeline"), new ArchLevel1Flow(ExportFlow, "Export") }));
        });
        var harness = CreateHarness(enableArchDag: true, repo: repo);
        harness.Bridge.ActivePlan = plan;
        await harness.ViewModel.RefreshWithSymbolMapAsync(map);
        return (harness.ViewModel, coreId);
    }

    private static ArchRoomLinkVertex Link(ArchTabViewModel vm, ArchRoomLinkKind kind, string flowId) =>
        vm.ArchitectureGraph!.Vertices.OfType<ArchRoomLinkVertex>().Single(l => l.Kind == kind && l.RoomFlowId == flowId);

    [Fact]
    public async Task In_a_flow_wrapped_into_rows_doors_go_on_the_outer_side_leaving_the_band_between_rows_to_the_edges()
    {
        var map = new WorkspaceSymbolMapPayload(new[]
        {
            new FileSymbolOutline("src/Core/Engine.cs", new[] { new OutlineSymbol("Engine", "class", 1, 30) })
        });
        var (repo, coreId) = await SeedAsync(map, (record, core) =>
        {
            // The lobby in two rows (as Sort wraps a long flow): top0..top2 over bottom0..bottom2.
            var steps = new List<ArchStepNode>();
            var edges = new List<ArchStepEdge>();
            string? previous = null;
            foreach (var (name, row) in new[] { ("top", 0), ("bottom", 1) })
            {
                for (int i = 0; i < 3; i++)
                {
                    string id = $"step:sub:src/core:{name}{i}";
                    steps.Add(new ArchStepNode(id, core, $"{name} {i}", "s", FlowId: RunFlow, SavedX: i * 400, SavedY: row * 400));
                    if (previous != null) edges.Add(new ArchStepEdge($"e:{id}", previous, id));
                    previous = id;
                }
            }
            steps.Add(new ArchStepNode("step:sub:src/core:a", core, "a", "s", FlowId: PlanFlow, SavedX: 0, SavedY: 1000));
            steps.Add(new ArchStepNode("step:sub:src/core:b", core, "b", "s", FlowId: ExportFlow, SavedX: 0, SavedY: 1200));
            edges.Add(new ArchStepEdge("e:up", "step:sub:src/core:top1", "step:sub:src/core:a"));
            edges.Add(new ArchStepEdge("e:down", "step:sub:src/core:bottom1", "step:sub:src/core:b"));
            return WithLevel1(record, core, new ArchLevel1Graph(core, steps, edges,
                LayoutVersion: ArchLevel1Layout.Version,
                Flows: new[] { new ArchLevel1Flow(RunFlow, "Run pipeline", IsMain: true), new ArchLevel1Flow(PlanFlow, "Plan drafting"), new ArchLevel1Flow(ExportFlow, "Export") }));
        });
        var harness = CreateHarness(enableArchDag: true, repo: repo);
        using var vm = harness.ViewModel;
        await vm.RefreshWithSymbolMapAsync(map);
        vm.ZoomInSubsystem(coreId);

        var steps = vm.ArchitectureGraph!.Vertices.OfType<ArchStepVertex>().ToDictionary(s => s.NodeId);
        // The top row's door goes over its step; the bottom row's under its step: neither sits between the rows.
        Assert.True(Link(vm, ArchRoomLinkKind.Door, PlanFlow).SavedY + ArchRoomLinkVertex.CardHeight <= steps["step:sub:src/core:top1"].SavedY);
        Assert.True(Link(vm, ArchRoomLinkKind.Door, ExportFlow).SavedY >= steps["step:sub:src/core:bottom1"].SavedY + ArchLevel1Layout.HeightOf(steps["step:sub:src/core:bottom1"]));
    }

    [Fact]
    public async Task A_long_edge_ends_on_a_small_jump_card_beside_its_step_and_a_short_one_stays_an_edge()
    {
        var map = new WorkspaceSymbolMapPayload(new[]
        {
            new FileSymbolOutline("src/Core/Engine.cs", new[] { new OutlineSymbol("Engine", "class", 1, 30) })
        });
        var (repo, coreId) = await SeedAsync(map, (record, core) =>
        {
            var steps = new List<ArchStepNode>();
            var edges = new List<ArchStepEdge>();
            for (int i = 0; i < 4; i++)
            {
                // run3 stands far across the room: its hand-over is long wherever the ghost goes (a ghost between two near
                // steps takes both edges short, with no jump).
                steps.Add(new ArchStepNode($"step:sub:src/core:run{i}", core, $"run {i}", "s", FlowId: RunFlow, SavedX: i == 3 ? 3000 : i * 500, SavedY: 0));
                if (i > 0) edges.Add(new ArchStepEdge($"e:run{i}", $"step:sub:src/core:run{i - 1}", $"step:sub:src/core:run{i}"));
            }
            steps.Add(new ArchStepNode("step:sub:src/core:plan0", core, "plan 0", "s", FlowId: PlanFlow, SavedX: 0, SavedY: 600));
            // Two steps hand over to Plan drafting: run1 (the door sits beside it) and run3, far across the room.
            edges.Add(new ArchStepEdge("e:near", "step:sub:src/core:run1", "step:sub:src/core:plan0", "near"));
            edges.Add(new ArchStepEdge("e:far", "step:sub:src/core:run3", "step:sub:src/core:plan0", "far"));
            return WithLevel1(record, core, new ArchLevel1Graph(core, steps, edges,
                LayoutVersion: ArchLevel1Layout.Version,
                Flows: new[] { new ArchLevel1Flow(RunFlow, "Run pipeline", IsMain: true), new ArchLevel1Flow(PlanFlow, "Plan drafting") }));
        });
        var harness = CreateHarness(enableArchDag: true, repo: repo);
        using var vm = harness.ViewModel;
        await vm.RefreshWithSymbolMapAsync(map);
        vm.ZoomInSubsystem(coreId);

        var graph = vm.ArchitectureGraph!;
        var door = Link(vm, ArchRoomLinkKind.Door, PlanFlow);
        // plan 0 shows as a ghost step, hanging from Plan drafting's card by a thin link.
        var ghost = Link(vm, ArchRoomLinkKind.Ghost, PlanFlow);
        Assert.Equal(("step:sub:src/core:plan0", "plan 0", "in Plan drafting"), (ghost.StepId, ghost.Title, ghost.CardMetaText));
        Assert.Contains(graph.Edges.OfType<StagingEdge>(), e => ReferenceEquals(e.Source, ghost) && ReferenceEquals(e.Target, door) && e.Kind == StagingEdgeKind.Structure);
        // The near hand-over is a plain edge into the ghost; nothing is hidden.
        var into = Assert.Single(graph.Edges.OfType<StagingEdge>(), e => ReferenceEquals(e.Target, ghost));
        Assert.Equal("step:sub:src/core:run1", ((ArchStepVertex)into.Source).NodeId);
        Assert.DoesNotContain(graph.Edges.OfType<StagingEdge>(), e => e.IsHidden);
        Assert.Contains("1 more step of this room connects with it", door.ToolTip);

        // The far one ends on a small jump card beside run3, which keeps the edge's id and selects the door.
        var jump = Assert.Single(graph.Vertices.OfType<ArchRoomLinkVertex>(), l => l.Kind == ArchRoomLinkKind.Jump);
        Assert.Equal(("→ ▸", "plan 0", "far", ghost.NodeId), (jump.Glyph, jump.Title, jump.JumpLabel, jump.JumpTargetId));
        // It leads to another room: the dashed outline of a door, in the room's colour.
        Assert.True(jump.JumpToRoom);
        Assert.Equal(door.FlowColorHex, jump.FlowColorHex);
        Assert.Contains("(a step of the Plan drafting room)", jump.ToolTip);
        var run3 = graph.Vertices.OfType<ArchStepVertex>().Single(s => s.NodeId == "step:sub:src/core:run3");
        var stub = Assert.Single(graph.Edges.OfType<StagingEdge>(), e => ReferenceEquals(e.Target, jump));
        Assert.Same(run3, stub.Source);
        Assert.Equal(ArchEdgeIds.Flow("e:far"), stub.ArchEdgeId);
        Assert.True(Math.Abs(jump.SavedX!.Value - run3.SavedX!.Value) < ArchLevel1Layout.StepCardWidth);
        // A jump stays on this map (Show); the ghost's room is another map (Go to).
        Assert.Equal("Show", jump.CardAction?.Label);
        jump.OpenCommand!.Execute(null);
        Assert.Equal(ghost.NodeId, vm.SelectedNodeId);
        // The ghost's inspector is the real step's, as a step of its room, with Go to first.
        Assert.Equal("Step in Plan drafting", vm.Inspector.KindLabel);
        Assert.Equal("Go to", vm.Inspector.Actions[0].Label);
        // ...its subtitle and code anchors included.
        Assert.StartsWith("Step · ", vm.Inspector.Subtitle);
        Assert.Equal("CODE ANCHORS", vm.Inspector.MembersHeader);
        // The jump knows the step its ghost stands for (the task lens lights it with that step).
        Assert.Equal("step:sub:src/core:plan0", jump.JumpStepId);
        // Edit note… (and F2) on the ghost edits the step it stands for, in the editor: its card is not drawn here.
        ArchEditRequest? requested = null;
        vm.EditRequested += r => requested = r;
        vm.Inspector.Actions.Single(a => a.Label == "Edit note…").Command.Execute(null);
        Assert.Equal(("Edit step note", "plan 0", (string?)null), (requested?.Heading, requested?.Title.Text, requested?.InlineNodeId));
        Assert.Equal("Edit step note", vm.EditRequestFor(ghost.NodeId)?.Heading);
    }

    [Fact]
    public async Task In_a_wrapped_flow_the_edge_running_on_to_the_next_row_stays_an_edge_and_a_far_loop_back_is_a_jump()
    {
        var map = new WorkspaceSymbolMapPayload(new[]
        {
            new FileSymbolOutline("src/Core/Engine.cs", new[] { new OutlineSymbol("Engine", "class", 1, 30) })
        });
        var (repo, coreId) = await SeedAsync(map, (record, core) =>
        {
            // One flow in two rows: s0 s1 s2 over s3 s4 s5; s2 → s3 runs on to the next row; s5 → s0 loops back, past
            // the length a clear edge stays an edge.
            var steps = Enumerable.Range(0, 6)
                .Select(i => new ArchStepNode($"step:sub:src/core:s{i}", core, $"s {i}", "s", SavedX: (i % 3) * 600, SavedY: (i / 3) * 400))
                .ToList();
            var edges = Enumerable.Range(1, 5).Select(i => new ArchStepEdge($"e:s{i}", $"step:sub:src/core:s{i - 1}", $"step:sub:src/core:s{i}")).ToList();
            edges.Add(new ArchStepEdge("e:loop", "step:sub:src/core:s5", "step:sub:src/core:s0", "next round"));
            return WithLevel1(record, core, new ArchLevel1Graph(core, steps, edges, LayoutVersion: ArchLevel1Layout.Version));
        });
        var harness = CreateHarness(enableArchDag: true, repo: repo);
        using var vm = harness.ViewModel;
        await vm.RefreshWithSymbolMapAsync(map);
        vm.ZoomInSubsystem(coreId);

        var graph = vm.ArchitectureGraph!;
        Assert.Contains(graph.Edges.OfType<StagingEdge>(), e => e.ArchEdgeId == ArchEdgeIds.Flow("e:s3") &&
                                                               e.Target is ArchStepVertex { NodeId: "step:sub:src/core:s3" });
        var jump = Assert.Single(graph.Vertices.OfType<ArchRoomLinkVertex>(), l => l.Kind == ArchRoomLinkKind.Jump);
        // A plain step: the arrow alone, a muted solid outline.
        Assert.Equal(("↩", "step:sub:src/core:s0"), (jump.Glyph, jump.JumpTargetId));
        Assert.False(jump.JumpToRoom);
        Assert.Null(jump.JumpKindColorHex);
    }

    /// <summary>
    /// An edge whose curve only grazes a card's corner (the user's onboarding map: Dispatch → Ingest Webhooks past Probe)
    /// is not a jump: its far step moves a little instead, and that spot is saved.
    /// </summary>
    [Fact]
    public async Task A_step_whose_edge_only_grazes_a_card_moves_a_little_instead_of_becoming_a_jump()
    {
        var map = new WorkspaceSymbolMapPayload(new[]
        {
            new FileSymbolOutline("src/Core/Engine.cs", new[] { new OutlineSymbol("Engine", "class", 1, 30) })
        });
        var (repo, coreId) = await SeedAsync(map, (record, core) =>
        {
            ArchStepNode Step(string id, double x, double y) => new($"step:sub:src/core:{id}", core, id, "s", SavedX: x, SavedY: y);
            var steps = new List<ArchStepNode>
            {
                Step("start", 300, 1234), Step("dispatch", 1110, 1234), Step("mid", 1900, 1234), Step("mid2", 2600, 1234),
                Step("end", 3300, 1234), Step("probe", 1570, 960), Step("ingest", 1720, 690), Step("after", 2100, 690)
            };
            ArchStepEdge Edge(string from, string to) => new($"e:{from}-{to}", $"step:sub:src/core:{from}", $"step:sub:src/core:{to}");
            var edges = new List<ArchStepEdge>
            {
                Edge("start", "dispatch"), Edge("dispatch", "mid"), Edge("mid", "mid2"), Edge("mid2", "end"),
                Edge("dispatch", "probe"), Edge("dispatch", "ingest"), Edge("ingest", "after")
            };
            return WithLevel1(record, core, new ArchLevel1Graph(core, steps, edges, LayoutVersion: ArchLevel1Layout.Version));
        });
        var harness = CreateHarness(enableArchDag: true, repo: repo);
        using var vm = harness.ViewModel;
        await vm.RefreshWithSymbolMapAsync(map);
        vm.ZoomInSubsystem(coreId);

        var graph = vm.ArchitectureGraph!;
        Assert.DoesNotContain(graph.Vertices.OfType<ArchRoomLinkVertex>(), l => l.Kind == ArchRoomLinkKind.Jump);
        var ingest = graph.Vertices.OfType<ArchStepVertex>().Single(s => s.NodeId == "step:sub:src/core:ingest");
        Assert.NotEqual((1720.0, 690.0), (ingest.SavedX!.Value, ingest.SavedY!.Value));
        Assert.InRange(Math.Abs(ingest.SavedX!.Value - 1720), 0, ArchJumpPlanner.NudgeReach);
        Assert.InRange(Math.Abs(ingest.SavedY!.Value - 690), 0, ArchJumpPlanner.NudgeReach);

        await vm.FlushPendingSavesAsync();
        var persisted = repo.LastSaved!.Subsystems.Single(s => s.Id == coreId).Level1Graph!.Steps.Single(s => s.Id == "step:sub:src/core:ingest");
        Assert.Equal((ingest.SavedX!.Value, ingest.SavedY!.Value), (persisted.SavedX, persisted.SavedY));
    }

    [Fact]
    public async Task Neighbours_jumping_to_the_same_step_share_one_card_and_a_steps_cards_sit_side_by_side_clear_of_it()
    {
        var map = new WorkspaceSymbolMapPayload(new[]
        {
            new FileSymbolOutline("src/Core/Engine.cs", new[] { new OutlineSymbol("Engine", "class", 1, 30) })
        });
        var (repo, coreId) = await SeedAsync(map, (record, core) =>
        {
            // One row s0..s4; s3 and s4 both loop back to s0, and s4 also to s1: all three are long edges.
            var steps = Enumerable.Range(0, 5)
                .Select(i => new ArchStepNode($"step:sub:src/core:s{i}", core, $"s {i}", "s", SavedX: i * 400, SavedY: 0))
                .ToList();
            var edges = Enumerable.Range(1, 4).Select(i => new ArchStepEdge($"e:s{i}", $"step:sub:src/core:s{i - 1}", $"step:sub:src/core:s{i}")).ToList();
            edges.Add(new ArchStepEdge("e:a", "step:sub:src/core:s3", "step:sub:src/core:s0", "retry"));
            edges.Add(new ArchStepEdge("e:b", "step:sub:src/core:s4", "step:sub:src/core:s0", "next round"));
            edges.Add(new ArchStepEdge("e:c", "step:sub:src/core:s4", "step:sub:src/core:s1"));
            return WithLevel1(record, core, new ArchLevel1Graph(core, steps, edges, LayoutVersion: ArchLevel1Layout.Version));
        });
        var harness = CreateHarness(enableArchDag: true, repo: repo);
        using var vm = harness.ViewModel;
        await vm.RefreshWithSymbolMapAsync(map);
        vm.ZoomInSubsystem(coreId);

        var graph = vm.ArchitectureGraph!;
        var jumps = graph.Vertices.OfType<ArchRoomLinkVertex>().Where(l => l.Kind == ArchRoomLinkKind.Jump).ToList();
        // s3 and s4 share one card to s0 (two short edges into it, both labels); s4's card to s1 is its own.
        var toS0 = Assert.Single(jumps, j => j.JumpTargetId == "step:sub:src/core:s0");
        Assert.Equal(2, graph.Edges.OfType<StagingEdge>().Count(e => ReferenceEquals(e.Target, toS0)));
        Assert.Equal("retry · next round", toS0.JumpLabel);
        var toS1 = Assert.Single(jumps, j => j.JumpTargetId == "step:sub:src/core:s1");
        // Side by side, not stacked, and clear of the row.
        Assert.Equal(toS0.SavedY, toS1.SavedY);
        Assert.True(Math.Abs(toS0.SavedX!.Value - toS1.SavedX!.Value) >= ArchRoomLinkVertex.JumpWidth);
        Assert.True(toS0.SavedY >= ArchLevel1Layout.StepCardHeight + 60);
    }

    [Fact]
    public async Task A_jump_card_whose_usual_spot_a_door_took_goes_to_the_clear_side_of_its_step()
    {
        var map = new WorkspaceSymbolMapPayload(new[]
        {
            new FileSymbolOutline("src/Core/Engine.cs", new[] { new OutlineSymbol("Engine", "class", 1, 30) })
        });
        var (repo, coreId) = await SeedAsync(map, (record, core) =>
        {
            // One row run0..run4; run1 hands over to Plan drafting (its door sits under run1) and calls run4, far away.
            var steps = Enumerable.Range(0, 5)
                .Select(i => new ArchStepNode($"step:sub:src/core:run{i}", core, $"run {i}", "s", FlowId: RunFlow, SavedX: i * 400, SavedY: 0))
                .ToList();
            steps.Add(new ArchStepNode("step:sub:src/core:plan0", core, "plan 0", "s", FlowId: PlanFlow, SavedX: 0, SavedY: 900));
            var edges = Enumerable.Range(1, 4).Select(i => new ArchStepEdge($"e:run{i}", $"step:sub:src/core:run{i - 1}", $"step:sub:src/core:run{i}")).ToList();
            edges.Add(new ArchStepEdge("e:hand", "step:sub:src/core:run1", "step:sub:src/core:plan0"));
            edges.Add(new ArchStepEdge("e:far", "step:sub:src/core:run1", "step:sub:src/core:run4", "skip ahead"));
            return WithLevel1(record, core, new ArchLevel1Graph(core, steps, edges,
                LayoutVersion: ArchLevel1Layout.Version,
                Flows: new[] { new ArchLevel1Flow(RunFlow, "Run pipeline", IsMain: true), new ArchLevel1Flow(PlanFlow, "Plan drafting") }));
        });
        var harness = CreateHarness(enableArchDag: true, repo: repo);
        using var vm = harness.ViewModel;
        await vm.RefreshWithSymbolMapAsync(map);
        vm.ZoomInSubsystem(coreId);

        var door = Link(vm, ArchRoomLinkKind.Door, PlanFlow);
        var jump = Assert.Single(vm.ArchitectureGraph!.Vertices.OfType<ArchRoomLinkVertex>(), l => l.Kind == ArchRoomLinkKind.Jump);
        // The door is under run1: the jump goes over it (the clear side), centred on run1, not squeezed beside the door.
        Assert.True(door.SavedY >= ArchLevel1Layout.StepCardHeight + 70);
        Assert.True(jump.SavedY + ArchRoomLinkVertex.JumpHeight <= -70, $"jump at {jump.SavedX},{jump.SavedY}");
        Assert.Equal(400 + (ArchLevel1Layout.StepCardWidth - ArchRoomLinkVertex.JumpWidth) / 2, jump.SavedX!.Value, 1);
    }

    [Fact]
    public async Task At_most_two_jump_cards_the_ones_that_untangle_most_and_the_main_path_never_jumps()
    {
        var map = new WorkspaceSymbolMapPayload(new[]
        {
            new FileSymbolOutline("src/Core/Engine.cs", new[] { new OutlineSymbol("Engine", "class", 1, 30) })
        });
        var (repo, coreId) = await SeedAsync(map, (record, core) =>
        {
            // One row s0..s7; loop-backs s7 → s0 (crosses 6 cards), s6 → s1 (4), s5 → s2 (2); a shortcut s0 → s7 (6).
            // s0 is a decision: a jump to it says so.
            var steps = Enumerable.Range(0, 8)
                .Select(i => new ArchStepNode($"step:sub:src/core:s{i}", core, $"s {i}", "s", Kind: i == 0 ? ArchStepKind.Decision : ArchStepKind.Step, SavedX: i * 400, SavedY: 0))
                .ToList();
            var edges = Enumerable.Range(1, 7).Select(i => new ArchStepEdge($"e:s{i}", $"step:sub:src/core:s{i - 1}", $"step:sub:src/core:s{i}")).ToList();
            edges.Add(new ArchStepEdge("e:back7", "step:sub:src/core:s7", "step:sub:src/core:s0"));
            edges.Add(new ArchStepEdge("e:back6", "step:sub:src/core:s6", "step:sub:src/core:s1"));
            edges.Add(new ArchStepEdge("e:back5", "step:sub:src/core:s5", "step:sub:src/core:s2"));
            edges.Add(new ArchStepEdge("e:skip", "step:sub:src/core:s0", "step:sub:src/core:s7"));
            return WithLevel1(record, core, new ArchLevel1Graph(core, steps, edges, LayoutVersion: ArchLevel1Layout.Version));
        });
        var harness = CreateHarness(enableArchDag: true, repo: repo);
        using var vm = harness.ViewModel;
        await vm.RefreshWithSymbolMapAsync(map);
        vm.ZoomInSubsystem(coreId);

        var graph = vm.ArchitectureGraph!;
        var jumpIds = graph.Edges.OfType<StagingEdge>()
            .Where(e => e.Source is ArchRoomLinkVertex { Kind: ArchRoomLinkKind.Jump } || e.Target is ArchRoomLinkVertex { Kind: ArchRoomLinkKind.Jump })
            .Select(e => e.ArchEdgeId).ToHashSet();
        Assert.Equal(ArchJumpPlanner.MaxJumpCards, graph.Vertices.OfType<ArchRoomLinkVertex>().Count(l => l.Kind == ArchRoomLinkKind.Jump));
        // The two longest loop-backs are jumps; the shortcut (it crosses as much, at half weight) and the short loop-back stay.
        Assert.Equal(new[] { "e:back6", "e:back7" }.Select(ArchEdgeIds.Flow).Order(), jumpIds.Order());
        // The main path is drawn as it is.
        Assert.All(Enumerable.Range(1, 7), i => Assert.DoesNotContain(ArchEdgeIds.Flow($"e:s{i}"), jumpIds));
        // The jump to the decision step carries its symbol and colour (a solid outline, not a door's dashes).
        var toDecision = graph.Vertices.OfType<ArchRoomLinkVertex>().Single(l => l.Kind == ArchRoomLinkKind.Jump && l.JumpTargetId == "step:sub:src/core:s0");
        Assert.Equal(("↩ ◇", ArchStepKindColors.Decision, false), (toDecision.Glyph, toDecision.JumpKindColorHex, toDecision.JumpToRoom));
        Assert.Contains("(a decision step)", toDecision.ToolTip);
    }

    [Fact]
    public async Task In_a_room_whose_steps_stand_in_a_column_a_door_sits_beside_its_step_with_its_own_edge()
    {
        var map = new WorkspaceSymbolMapPayload(new[]
        {
            new FileSymbolOutline("src/Core/Engine.cs", new[] { new OutlineSymbol("Engine", "class", 1, 30) })
        });
        var (repo, coreId) = await SeedAsync(map, (record, core) =>
        {
            // Three steps with no calls among them, one under the other (as Sort stacks them); r0 hands over to Plan.
            var steps = Enumerable.Range(0, 3)
                .Select(i => new ArchStepNode($"step:sub:src/core:run{i}", core, $"run {i}", "s", FlowId: RunFlow, SavedX: 0, SavedY: i * 200))
                .ToList();
            steps.Add(new ArchStepNode("step:sub:src/core:plan0", core, "plan 0", "s", FlowId: PlanFlow, SavedX: 0, SavedY: 1000));
            var edges = new List<ArchStepEdge> { new("e:hand", "step:sub:src/core:run0", "step:sub:src/core:plan0") };
            return WithLevel1(record, core, new ArchLevel1Graph(core, steps, edges,
                LayoutVersion: ArchLevel1Layout.Version,
                Flows: new[] { new ArchLevel1Flow(RunFlow, "Run pipeline", IsMain: true), new ArchLevel1Flow(PlanFlow, "Plan drafting") }));
        });
        var harness = CreateHarness(enableArchDag: true, repo: repo);
        using var vm = harness.ViewModel;
        await vm.RefreshWithSymbolMapAsync(map);
        vm.ZoomInSubsystem(coreId);

        var graph = vm.ArchitectureGraph!;
        var door = Link(vm, ArchRoomLinkKind.Door, PlanFlow);
        // Under run0 is run1: the door stays beside run0 (here over it, the top of the column), not under the whole column.
        Assert.True(door.SavedY < 200, $"door at {door.SavedX},{door.SavedY}");
        Assert.True(door.SavedX < ArchLevel1Layout.StepCardWidth + 200);
        // Its edge from run0 is a plain edge (to the ghost of the step it reaches); no jump card stands in for it.
        Assert.Single(graph.Edges.OfType<StagingEdge>(), e => e.Target is ArchRoomLinkVertex { Kind: ArchRoomLinkKind.Ghost } && e.Source is ArchStepVertex { NodeId: "step:sub:src/core:run0" });
        Assert.DoesNotContain(graph.Vertices.OfType<ArchRoomLinkVertex>(), l => l.Kind == ArchRoomLinkKind.Jump);
    }

    [Fact]
    public async Task A_room_both_entered_from_and_handing_over_to_another_shows_it_once_with_both_ways()
    {
        var map = new WorkspaceSymbolMapPayload(new[]
        {
            new FileSymbolOutline("src/Core/Engine.cs", new[] { new OutlineSymbol("Engine", "class", 1, 30) })
        });
        var (repo, coreId) = await SeedAsync(map, (record, core) =>
        {
            // Run (lobby) run0 → run1; run0 hands over into plan0, plan1 hands back to run1.
            var steps = new List<ArchStepNode>
            {
                new("step:sub:src/core:run0", core, "Harvest", "s", FlowId: RunFlow, SavedX: 0, SavedY: 0),
                new("step:sub:src/core:run1", core, "Emit UI", "s", FlowId: RunFlow, SavedX: 400, SavedY: 0),
                new("step:sub:src/core:plan0", core, "Apply", "s", FlowId: PlanFlow, SavedX: 0, SavedY: 0),
                new("step:sub:src/core:plan1", core, "Present", "s", FlowId: PlanFlow, SavedX: 400, SavedY: 0)
            };
            var edges = new List<ArchStepEdge>
            {
                new("e:run", "step:sub:src/core:run0", "step:sub:src/core:run1"),
                new("e:plan", "step:sub:src/core:plan0", "step:sub:src/core:plan1"),
                new("e:in", "step:sub:src/core:run0", "step:sub:src/core:plan0", "standard"),
                new("e:out", "step:sub:src/core:plan1", "step:sub:src/core:run1", "prompts UI")
            };
            return WithLevel1(record, core, new ArchLevel1Graph(core, steps, edges,
                LayoutVersion: ArchLevel1Layout.Version,
                Flows: new[] { new ArchLevel1Flow(RunFlow, "Main flow", IsMain: true), new ArchLevel1Flow(PlanFlow, "Node effects") }));
        });
        var harness = CreateHarness(enableArchDag: true, repo: repo);
        using var vm = harness.ViewModel;
        await vm.RefreshWithSymbolMapAsync(map);
        vm.ZoomInSubsystem(coreId);
        vm.Breadcrumb[^1].Siblings!.Single(a => a.Label.Contains("Node effects", StringComparison.Ordinal)).Command.Execute(null);

        // In the Node effects room, Main flow is one card (in from Harvest, out to Emit UI), and the two steps the edges
        // reach show as ghosts in front of it: Harvest → plan0, plan1 → Emit UI.
        var graph = vm.ArchitectureGraph!;
        var main = Link(vm, ArchRoomLinkKind.Door, RunFlow);
        Assert.Equal("in from Harvest · out to Emit UI", main.CardMetaText);
        var harvest = graph.Vertices.OfType<ArchRoomLinkVertex>().Single(l => l.Kind == ArchRoomLinkKind.Ghost && l.StepId == "step:sub:src/core:run0");
        var emit = graph.Vertices.OfType<ArchRoomLinkVertex>().Single(l => l.Kind == ArchRoomLinkKind.Ghost && l.StepId == "step:sub:src/core:run1");
        Assert.Contains(graph.Edges.OfType<StagingEdge>(), e => ReferenceEquals(e.Source, harvest) && e.Target is ArchStepVertex { NodeId: "step:sub:src/core:plan0" });
        Assert.Contains(graph.Edges.OfType<StagingEdge>(), e => ReferenceEquals(e.Target, emit) && e.Source is ArchStepVertex { NodeId: "step:sub:src/core:plan1" });
        Assert.All(new[] { harvest, emit }, g => Assert.Contains(graph.Edges.OfType<StagingEdge>(), e => ReferenceEquals(e.Source, g) && ReferenceEquals(e.Target, main)));
        Assert.Contains("Harvest calls into this room", main.ToolTip);
        // Hovered, each edge shows its label, then the step on the other side.
        Assert.Contains(graph.Edges.OfType<StagingEdge>(), e => ReferenceEquals(e.Source, harvest) && e.Reason == "standard · from Harvest (Main flow)");
        Assert.Contains(graph.Edges.OfType<StagingEdge>(), e => ReferenceEquals(e.Target, emit) && e.Reason == "prompts UI · to Emit UI (Main flow)");
        // No card on another.
        var cards = graph.Vertices.OfType<IArchPositionedVertex>().ToList();
        foreach (var a in cards)
        {
            foreach (var b in cards.Where(b => !ReferenceEquals(a, b)))
            {
                var (aw, ah) = Size(a);
                var (bw, bh) = Size(b);
                Assert.False(a.SavedX < b.SavedX + bw && b.SavedX < a.SavedX + aw && a.SavedY < b.SavedY + bh && b.SavedY < a.SavedY + ah,
                    $"{a.DisplayTitle} at {a.SavedX},{a.SavedY} overlaps {b.DisplayTitle} at {b.SavedX},{b.SavedY}");
            }
        }
        static (double, double) Size(IArchPositionedVertex v) => v is ArchRoomLinkVertex l ? l.CardSize : (ArchLevel1Layout.StepCardWidth, ArchLevel1Layout.HeightOf(v));
        Assert.Contains("1 connected room", vm.ViewCaptionText);
    }

    [Fact]
    public async Task A_room_connected_to_the_top_and_bottom_of_a_column_gets_one_card_that_serves_both_without_a_jump()
    {
        var map = new WorkspaceSymbolMapPayload(new[]
        {
            new FileSymbolOutline("src/Core/Engine.cs", new[] { new OutlineSymbol("Engine", "class", 1, 30) })
        });
        var (repo, coreId) = await SeedAsync(map, (record, core) =>
        {
            // run0..run2 stand in a column; run0 hands over to Plan, and Plan hands back into run2.
            var steps = Enumerable.Range(0, 3)
                .Select(i => new ArchStepNode($"step:sub:src/core:run{i}", core, $"run {i}", "s", FlowId: RunFlow, SavedX: 0, SavedY: i * 200))
                .ToList();
            steps.Add(new ArchStepNode("step:sub:src/core:plan0", core, "plan 0", "s", FlowId: PlanFlow, SavedX: 0, SavedY: 1000));
            var edges = new List<ArchStepEdge>
            {
                new("e:out", "step:sub:src/core:run0", "step:sub:src/core:plan0"),
                new("e:in", "step:sub:src/core:plan0", "step:sub:src/core:run2")
            };
            return WithLevel1(record, core, new ArchLevel1Graph(core, steps, edges,
                LayoutVersion: ArchLevel1Layout.Version,
                Flows: new[] { new ArchLevel1Flow(RunFlow, "Run pipeline", IsMain: true), new ArchLevel1Flow(PlanFlow, "Plan drafting") }));
        });
        var harness = CreateHarness(enableArchDag: true, repo: repo);
        using var vm = harness.ViewModel;
        await vm.RefreshWithSymbolMapAsync(map);
        vm.ZoomInSubsystem(coreId);

        var graph = vm.ArchitectureGraph!;
        var plan = Link(vm, ArchRoomLinkKind.Door, PlanFlow);
        // Beside the column (both edges short and clear of run1), not above run0 with a jump for run2.
        Assert.DoesNotContain(graph.Vertices.OfType<ArchRoomLinkVertex>(), l => l.Kind == ArchRoomLinkKind.Jump);
        // plan 0 is one ghost both edges reach (run0 hands over to it, it hands back into run2), the card behind it.
        var ghost = Link(vm, ArchRoomLinkKind.Ghost, PlanFlow);
        Assert.Contains(graph.Edges.OfType<StagingEdge>(), e => ReferenceEquals(e.Target, ghost) && e.Source is ArchStepVertex { NodeId: "step:sub:src/core:run0" });
        Assert.Contains(graph.Edges.OfType<StagingEdge>(), e => ReferenceEquals(e.Source, ghost) && e.Target is ArchStepVertex { NodeId: "step:sub:src/core:run2" });
        Assert.Contains(graph.Edges.OfType<StagingEdge>(), e => ReferenceEquals(e.Source, ghost) && ReferenceEquals(e.Target, plan));
        Assert.True(ghost.SavedX >= ArchLevel1Layout.StepCardWidth, $"ghost at {ghost.SavedX},{ghost.SavedY}");
        Assert.True(plan.SavedX >= ghost.SavedX + ArchRoomLinkVertex.GhostWidth, $"card at {plan.SavedX},{plan.SavedY}");
    }

    [Fact]
    public async Task Lobby_ShowsDoorsGhostsAndLabels_NavigatesViaDoorGhostAndBreadcrumb_AndScopedMenusListRooms()
    {
        var (vm, coreId) = await RoomsHarnessAsync();
        using var _vm = vm;
        vm.ZoomInSubsystem(coreId);

        // Run pipeline hands over and nothing hands over to it: it is the lobby, though listed second.
        Assert.Equal("Run pipeline", vm.Breadcrumb[^1].Label);
        Assert.Equal(new[] { "step:sub:src/core:run0", "step:sub:src/core:run1", "step:sub:src/core:run2", "step:sub:src/core:run3" },
            vm.ArchitectureGraph!.Vertices.OfType<ArchStepVertex>().Select(s => s.NodeId).OrderBy(id => id));

        var door = Link(vm, ArchRoomLinkKind.Door, PlanFlow);
        Assert.Equal("Plan drafting", door.Title);
        Assert.Equal("out to plan 0", door.CardMetaText);
        Assert.NotNull(door.FlowColorHex);
        var ghost = Link(vm, ArchRoomLinkKind.Ghost, PlanFlow);
        StagingEdge HandOver() => vm.ArchitectureGraph!.Edges.OfType<StagingEdge>().Single(e => e.Target is ArchRoomLinkVertex { Kind: ArchRoomLinkKind.Ghost });
        Assert.Equal("step:sub:src/core:run3", ((ArchStepVertex)HandOver().Source).NodeId);
        Assert.Equal("hand over", HandOver().ConditionLabel);

        // Ghost sits under run3; door sits below the ghost; Export is in Other rooms.
        var run3 = vm.ArchitectureGraph.Vertices.OfType<ArchStepVertex>().Single(s => s.NodeId == "step:sub:src/core:run3");
        Assert.True(ghost.SavedY >= run3.SavedY + ArchLevel1Layout.HeightOf(run3));
        Assert.True(ghost.SavedX < run3.SavedX + ArchLevel1Layout.StepCardWidth && run3.SavedX < ghost.SavedX + ArchRoomLinkVertex.GhostWidth);
        Assert.True(door.SavedY >= ghost.SavedY + ArchRoomLinkVertex.GhostHeight, $"door at {door.SavedY}, ghost at {ghost.SavedY}");
        Assert.Equal("2 steps · starts at export 0", Link(vm, ArchRoomLinkKind.Other, ExportFlow).CardMetaText);
        Assert.Contains("1 connected room", vm.ViewCaptionText);

        // Hand-over label to ghost shows only while the ghost is selected.
        Assert.True(HandOver().IsLabelHidden);
        vm.SelectNode("step:sub:src/core:run3");
        Assert.True(HandOver().IsLabelHidden);
        vm.SelectNode(ghost.NodeId);
        Assert.False(HandOver().IsLabelHidden);
        vm.SelectNode(null);
        Assert.True(HandOver().IsLabelHidden);

        // Go-to on a ghost opens its room and blinks the step.
        ghost.OpenCommand!.Execute(null);
        Assert.Equal("Plan drafting", vm.Breadcrumb[^1].Label);
        var located = Assert.Single(vm.ArchitectureGraph!.PendingLocate!);
        Assert.Equal(ghost.StepId, ((ArchStepVertex)located).NodeId);
        Assert.True(vm.ArchitectureGraph.PendingLocateBlinks);

        // Back to lobby, then open via door: entered step selected, lobby card points back, no Other strip.
        vm.Breadcrumb[^2].NavigateCommand!.Execute(null);
        vm.OpenNode(Link(vm, ArchRoomLinkKind.Door, PlanFlow).NodeId);
        Assert.Equal(new[] { "Run pipeline", "Plan drafting" }, vm.Breadcrumb.Skip(vm.Breadcrumb.Count - 2).Select(c => c.Label));
        Assert.Equal("step:sub:src/core:plan0", vm.SelectedNodeId);
        Assert.DoesNotContain(vm.ArchitectureGraph!.Vertices.OfType<ArchStepVertex>(), s => s.FlowId != PlanFlow);
        var back = Link(vm, ArchRoomLinkKind.Door, RunFlow);
        Assert.Equal("in from run 3", back.CardMetaText);
        var run3Ghost = Link(vm, ArchRoomLinkKind.Ghost, RunFlow);
        Assert.Equal("step:sub:src/core:run3", run3Ghost.StepId);
        Assert.Contains(vm.ArchitectureGraph.Edges.OfType<StagingEdge>(), e => ReferenceEquals(e.Source, run3Ghost) && e.Target is ArchStepVertex { NodeId: "step:sub:src/core:plan0" });
        Assert.Contains(vm.ArchitectureGraph.Edges.OfType<StagingEdge>(), e => ReferenceEquals(e.Source, run3Ghost) && ReferenceEquals(e.Target, back));
        Assert.DoesNotContain(vm.ArchitectureGraph.Vertices.OfType<ArchRoomLinkVertex>(), l => l.Kind == ArchRoomLinkKind.Other);

        // Lobby crumb and lobby card both return to lobby (card selects handing-over step).
        vm.Breadcrumb[^2].NavigateCommand!.Execute(null);
        Assert.Equal("Run pipeline", vm.Breadcrumb[^1].Label);
        vm.OpenNode(Link(vm, ArchRoomLinkKind.Door, PlanFlow).NodeId);
        vm.OpenNode(Link(vm, ArchRoomLinkKind.Door, RunFlow).NodeId);
        Assert.Equal("Run pipeline", vm.Breadcrumb[^1].Label);
        Assert.Equal("step:sub:src/core:run3", vm.SelectedNodeId);

        // Jumping to a step in another room opens it; lobby crumb lists every room + overviews; leaf room has no menu.
        vm.NavigateToNode("step:sub:src/core:export1", coreId);
        Assert.Equal("Export", vm.Breadcrumb[^1].Label);
        Assert.Contains(vm.ArchitectureGraph!.Vertices.OfType<ArchStepVertex>(), s => s.NodeId == "step:sub:src/core:export1");
        var lobby = LobbyCrumb(vm);
        Assert.Equal("Run pipeline", lobby.Label);
        var lobbyMenu = lobby.Siblings!.Select(a => a.Label).ToList();
        Assert.Contains(lobbyMenu, l => l.TrimStart().StartsWith("Plan drafting · 4 steps", StringComparison.Ordinal));
        Assert.Contains(lobbyMenu, l => l.TrimStart().StartsWith("Export ·", StringComparison.Ordinal));
        Assert.Contains(ArchNavigation.FlowsOverviewLabel, lobbyMenu);
        Assert.Contains(ArchNavigation.AllFlowsLabel, lobbyMenu);
        Assert.Null(vm.Breadcrumb[^1].Siblings);

        // Every room crumb lists only the rooms nested inside it.
        var graph = vm.CurrentArchitecture!.Subsystems.Single(s => s.Id == coreId).Level1Graph!;
        var tree = ArchRoomTree.From(graph)!;
        foreach (var room in tree.Rooms.Where(r => !r.IsMain))
        {
            vm.NavigateToNode(graph.Steps.First(s => string.Equals(s.FlowId, room.FlowId, StringComparison.OrdinalIgnoreCase)).Id, coreId);
            Assert.Equal(room.Title, vm.Breadcrumb[^1].Label);
            var inside = tree.Rooms.Where(r => IsInside(tree, r, room)).Select(r => r.Title).ToList();
            var menu = vm.Breadcrumb[^1].Siblings?.Select(a => a.Label.TrimStart()).ToList() ?? new List<string>();
            Assert.Equal(inside.Count, menu.Count);
            Assert.All(inside, title => Assert.Contains(menu, l => l.StartsWith(title + " ·", StringComparison.Ordinal)));
            Assert.DoesNotContain(ArchNavigation.FlowsOverviewLabel, menu);
        }

        static bool IsInside(ArchRoomTree tree, ArchRoom candidate, ArchRoom room)
        {
            for (string? parent = candidate.ParentFlowId; parent != null; parent = tree.Find(parent)?.ParentFlowId)
            {
                if (parent == room.FlowId) return true;
            }
            return false;
        }
    }

    [Fact]
    public async Task Pinning_a_room_is_one_pin_that_a_run_reads_as_the_rooms_steps()
    {
        var (vm, coreId) = await RoomsHarnessAsync();
        using var _vm = vm;
        vm.ZoomInSubsystem(coreId);
        vm.SelectNode(Link(vm, ArchRoomLinkKind.Door, PlanFlow).NodeId);
        var pin = vm.Inspector.Actions.Single(a => a.Label == "Pin room");

        pin.Command.Execute(null);

        string roomPin = ArchRoomPins.IdFor(coreId, PlanFlow);
        Assert.Equal(new[] { roomPin }, vm.CurrentArchitecture!.SelectedNodeIds!);
        Assert.Equal("Core ▸ Plan drafting (room)", ArchRoomPins.Label(vm.CurrentArchitecture, roomPin));
        var scope = ArchRunScopeBuilder.Build(true, vm.CurrentArchitecture, null)!;
        Assert.Equal(new[] { "step:sub:src/core:plan0", "step:sub:src/core:plan1", "step:sub:src/core:plan2", "step:sub:src/core:plan3" }, scope.SelectedNodeIds.Order(StringComparer.Ordinal));
        Assert.Equal(new[] { "src/Core/Engine.cs" }, scope.SeededFilePaths);
        Assert.Contains("Room: Core ▸ Plan drafting (4 steps", scope.ArchitecturalScopeText);
        // The room's steps show pinned; one of them alone cannot be unpinned (the room covers it).
        vm.OpenNode(Link(vm, ArchRoomLinkKind.Door, PlanFlow).NodeId);
        Assert.All(vm.ArchitectureGraph!.Vertices.OfType<ArchStepVertex>(), s => Assert.True(s.IsScopePinned));
        vm.TogglePinScope("step:sub:src/core:plan1");
        Assert.Equal(new[] { roomPin }, vm.CurrentArchitecture!.SelectedNodeIds!);
        vm.Breadcrumb[^2].NavigateCommand!.Execute(null);

        // Pinned rooms unpin as one.
        vm.SelectNode(Link(vm, ArchRoomLinkKind.Door, PlanFlow).NodeId);
        vm.Inspector.Actions.Single(a => a.Label == "Unpin room").Command.Execute(null);
        Assert.Empty(vm.CurrentArchitecture!.SelectedNodeIds ?? Array.Empty<string>());
    }

    [Fact]
    public async Task A_door_carries_the_plan_mark_of_its_room()
    {
        var plan = new PlanRecord() with
        {
            Tasks = new[] { new PlannedTask() with { Id = Guid.NewGuid(), Order = 1, Title = "Engine tweak", ExpectedFiles = new[] { "src/Core/Engine.cs" } } }
        };
        var (vm, coreId) = await RoomsHarnessAsync(plan);
        using var _vm = vm;
        vm.ZoomInSubsystem(coreId);

        var door = Link(vm, ArchRoomLinkKind.Door, PlanFlow);
        Assert.Equal(ArchStatusBadgeKind.Planned, door.StatusBadgeKind);
        Assert.Equal("Planned: #2", door.StatusBadgeText);
        Assert.Equal(ArchStatusBadgeKind.None, Link(vm, ArchRoomLinkKind.Other, ExportFlow).StatusBadgeKind);
    }
}
