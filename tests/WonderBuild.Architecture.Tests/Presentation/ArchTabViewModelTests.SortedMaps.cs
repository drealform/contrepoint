using WonderBuild.Architecture;
using WonderBuild.Core.Ipc;
using WonderBuild.Presentation.Architecture;
using WonderBuild.Presentation.Architecture.Graph;
using WonderBuild.Presentation.Staging.ViewModels.Graph;

namespace WonderBuild.Architecture.Tests.Presentation;

/// <summary>Two real flows (a game's board and its kernel) laid out by Sort: side steps, jumps and portals.</summary>
public sealed partial class ArchTabFlowLayoutTests : ArchTabTestBase
{
    /// <summary>
    /// A board flow: start → a decision that switches to the map, the haven (each comes back to it) or the encounter, then
    /// a turn loop of five steps; four portals out to other projects.
    /// </summary>
    private static ArchLevel1Graph BoardFlow(string core)
    {
        ArchStepNode S(string id, string title, ArchStepKind kind = ArchStepKind.Step) => new($"step:{id}", core, title, "s", kind);
        var steps = new List<ArchStepNode>
        {
            S("bootstrap", "Initialize Board & Event Channels"),
            S("route", "Switch Active Game Phase", ArchStepKind.Decision),
            S("map", "Render Map & Select Encounter", ArchStepKind.Boundary),
            S("haven", "Run Haven Worker & Yield Loop", ArchStepKind.Boundary),
            S("sync", "Sync Combat Hand, Dice & Enemies"),
            S("socket", "Socket Dice or Reroll via Silence", ArchStepKind.Decision),
            S("validate", "Validate & Route Card Deployment", ArchStepKind.Decision),
            S("execute", "Execute Card Strike, Void & Effects", ArchStepKind.Boundary),
            S("end", "Advance Turn & Show Run Outcome", ArchStepKind.Boundary)
        };
        ArchStepEdge E(string from, string to, string? label = null) => new($"e:{from}-{to}", $"step:{from}", $"step:{to}", label);
        var edges = new List<ArchStepEdge>
        {
            E("bootstrap", "route"), E("route", "map", "GamePhase is Map"), E("route", "haven", "GamePhase is Haven"),
            E("route", "sync", "GamePhase is Encounter"), E("map", "route", "Node edge selected"), E("haven", "route", "Haven exited"),
            E("sync", "socket"), E("socket", "validate"), E("validate", "execute", "Target and cost valid"), E("execute", "end"),
            E("end", "sync", "Next turn continues")
        };
        var portals = new[] { "corea", "coreb", "corec", "cored" }
            .Select((p, i) => new ArchExternalPortal($"portal:{core}:{i}", $"sub:{p}", null, $"Core{p[^1]} ▸ Does things {i}"))
            .ToList();
        return new ArchLevel1Graph(core, steps, edges, Portals: portals);
    }

    /// <summary>A kernel flow: a turn with a reroll detour, a telemetry step two steps call, and a loop back to the turn.</summary>
    private static ArchLevel1Graph KernelFlow(string core)
    {
        ArchStepNode S(string id, string title, ArchStepKind kind = ArchStepKind.Step) => new($"step:{id}", core, title, "s", kind);
        var steps = new List<ArchStepNode>
        {
            S("init", "Initialize Master Deck & Stains"), S("reset", "Reset Encounter State"), S("roll", "Draw Hand & Roll Atoma Dice"),
            S("reroll", "Execute Silence Reroll", ArchStepKind.Decision), S("slot", "Validate & Slot Atoma Dice", ArchStepKind.Decision),
            S("resolve", "Resolve Card Effects & Elements"), S("enemy", "Execute Shadowmind Intent & Misery"),
            S("telemetry", "Broadcast Core Event Telemetry", ArchStepKind.Boundary), S("teardown", "Teardown Encounter Resonances")
        };
        ArchStepEdge E(string from, string to, string? label = null) => new($"e:{from}-{to}", $"step:{from}", $"step:{to}", label);
        var edges = new List<ArchStepEdge>
        {
            E("init", "reset", "Encounter started"), E("reset", "roll"), E("roll", "reroll", "Player requests reroll"),
            E("roll", "slot", "Player slots Atoma die"), E("reroll", "slot", "Reroll succeeded"), E("reroll", "telemetry"),
            E("slot", "resolve", "IsReadyToResolve() is true"), E("resolve", "telemetry"), E("resolve", "enemy", "Enemy turn executes"),
            E("enemy", "roll", "PlayerState.IsDefeated is false"), E("enemy", "teardown", "Encounter won or defeated")
        };
        return new ArchLevel1Graph(core, steps, edges);
    }

    /// <summary>A combat flow: a detour of three labelled steps (play a card) beside the direct way (end the turn).</summary>
    private static ArchLevel1Graph CombatFlow(string core)
    {
        ArchStepNode S(string id, string title, ArchStepKind kind = ArchStepKind.Step) => new($"step:{id}", core, title, "s", kind);
        var steps = new List<ArchStepNode>
        {
            S("load", "Load & Start Encounter"), S("start", "Start Player Turn & Trigger Resonances"),
            S("validate", "Validate Card & Slot Requirements", ArchStepKind.Decision),
            S("execute", "Execute Card Effects & Telemetry Resonances", ArchStepKind.Boundary),
            S("payload", "Process Payload Against Shadowmind"),
            S("end", "End Player Turn & Execute Shadowmind Intents", ArchStepKind.Boundary),
            S("evaluate", "Evaluate Win or Defeat Condition", ArchStepKind.Decision)
        };
        ArchStepEdge E(string from, string to, string? label = null) => new($"e:{from}-{to}", $"step:{from}", $"step:{to}", label);
        var edges = new List<ArchStepEdge>
        {
            E("load", "start"), E("start", "validate", "Player plays card"), E("validate", "execute", "Requirements satisfied"),
            E("execute", "payload", "Damage payload emitted"), E("payload", "evaluate", "Shadowmind defeated"),
            E("start", "end", "Player ends turn"), E("end", "evaluate"), E("evaluate", "start", "Unresolved")
        };
        return new ArchLevel1Graph(core, steps, edges);
    }

    /// <summary>The combat flow as remapped: two ways from the turn to the outcome, three portals on two of its steps.</summary>
    private static ArchLevel1Graph CombatWithPortals(string core)
    {
        ArchStepNode S(string id, string title, ArchStepKind kind = ArchStepKind.Step) => new($"step:{id}", core, title, "s", kind);
        var steps = new List<ArchStepNode>
        {
            S("load", "Load & Start Encounter"), S("begin", "Begin Player Turn & Trigger Resonances"),
            S("validate", "Validate Card & Die Slot Requirements", ArchStepKind.Decision),
            S("cards", "Execute Card Effects & Telemetry Resonances", ArchStepKind.Boundary),
            S("end", "End Player Turn & Transition to Enemy Phase"),
            S("shadow", "Execute Shadowmind Intents & Patterns", ArchStepKind.Boundary),
            S("evaluate", "Evaluate Win or Defeat Conditions", ArchStepKind.Decision)
        };
        ArchStepEdge E(string from, string to, string? label = null) => new($"e:{from}-{to}", $"step:{from}", $"step:{to}", label);
        var edges = new List<ArchStepEdge>
        {
            E("load", "begin"), E("begin", "validate", "Player plays card in PlayerActive"), E("validate", "cards", "All slot & card requirements satisfied"),
            E("cards", "evaluate", "CurrentAnomaly depleted (OnDefeat)"), E("begin", "end", "Player ends turn"), E("end", "shadow"),
            E("shadow", "evaluate"), E("evaluate", "begin", "Encounter not resolved")
        };
        var portals = new[]
        {
            new ArchExternalPortal($"portal:{core}:1", "sub:godot", null, "Godot UI ▸ Card Effects & Intent Dispatch", IsIncoming: true, FromStepId: "step:cards"),
            new ArchExternalPortal($"portal:{core}:2", "sub:corekernel", null, "CoreKernel ▸ Mutate CitadelChassis, Cards & Dice", FromStepId: "step:cards"),
            new ArchExternalPortal($"portal:{core}:3", "sub:corekernel", null, "CoreKernel ▸ Apply Shadowmind Intents & ElementPool", FromStepId: "step:shadow")
        };
        return new ArchLevel1Graph(core, steps, edges, Portals: portals);
    }

    [Fact]
    public async Task Sort_keeps_portals_out_of_the_band_between_two_rows_and_clear_of_every_card()
    {
        var graph = await SortedAsync(CombatWithPortals);
        var portals = graph.Vertices.OfType<ArchPortalVertex>().ToList();
        Assert.Equal(3, portals.Count);
        var cards = graph.Vertices.OfType<IArchPositionedVertex>().Where(v => v is ArchStepVertex or ArchPortalVertex).ToList();
        (double W, double H) Size(IArchPositionedVertex v) =>
            v is ArchPortalVertex ? (ArchLevel1Layout.PortalCardWidth, ArchLevel1Layout.PortalCardHeight) : (ArchLevel1Layout.StepCardWidth, ArchLevel1Layout.HeightOf(v));
        const double clearance = 20;
        foreach (var portal in portals)
        {
            var (pw, ph) = Size(portal);
            foreach (var other in cards.Where(c => !ReferenceEquals(c, portal)))
            {
                var (ow, oh) = Size(other);
                bool near = portal.SavedX - clearance < other.SavedX + ow && other.SavedX < portal.SavedX + pw + clearance &&
                            portal.SavedY - clearance < other.SavedY + oh && other.SavedY < portal.SavedY + ph + clearance;
                Assert.False(near, $"{portal.DisplayTitle} at {portal.SavedX},{portal.SavedY} is on {other.DisplayTitle} at {other.SavedX},{other.SavedY}");
            }
        }
        // The Shadowmind step is on the side row above: its portal goes above it, not into the band below.
        var shadow = Step(graph, "shadow");
        var apply = portals.Single(p => p.DisplayTitle.Contains("Apply Shadowmind", StringComparison.Ordinal));
        Assert.True(shadow.SavedY >= 0 || apply.SavedY < shadow.SavedY, $"shadow at {shadow.SavedY}, its portal at {apply.SavedY}");
    }

    /// <summary>The user's CoreCombat map (main flow plus a room expanded from Execute Card Effects), as saved.</summary>
    internal static ArchLevel1Graph RealCombatRooms(string core)
    {
        var steps = new List<ArchStepNode>
        {
            new("step:load-and-start-encounter", core, "Load & Start Encounter", "s", ArchStepKind.Step, FlowId: "flow:sub:corecombat:main_flow", SavedX: 0, SavedY: 196),
            new("step:start-player-turn", core, "Begin Player Turn & Trigger Resonances", "s", ArchStepKind.Step, FlowId: "flow:sub:corecombat:main_flow", SavedX: 350, SavedY: 196),
            new("step:validate-card-and-slots", core, "Validate Card & Die Slot Requirements", "s", ArchStepKind.Decision, FlowId: "flow:sub:corecombat:main_flow", SavedX: 846.8, SavedY: 196),
            new("step:execute-card-effects-and-telemetry", core, "Execute Card Effects & Telemetry Resonances", "s", ArchStepKind.Boundary, FlowId: "flow:sub:corecombat:main_flow", SavedX: 1363.8, SavedY: 196),
            new("step:end-player-turn-and-run-enemy-patterns", core, "End Player Turn & Transition to Enemy Phase", "s", ArchStepKind.Step, FlowId: "flow:sub:corecombat:main_flow", SavedX: 849.8, SavedY: 0),
            new("step:execute-shadowmind-patterns", core, "Execute Shadowmind Intents & Patterns", "s", ArchStepKind.Boundary, FlowId: "flow:sub:corecombat:main_flow", SavedX: 1349.6, SavedY: 0),
            new("step:evaluate-encounter-outcome", core, "Evaluate Win or Defeat Conditions", "s", ArchStepKind.Decision, FlowId: "flow:sub:corecombat:main_flow", SavedX: 2076.4, SavedY: 105),
            new("step:mutate-chassis-dice-and-hand", core, "Mutate Chassis Dice, Hand & Gear", "s", ArchStepKind.Step, FlowId: "flow:sub:corecombat:card_effects___payload_resolution", SavedX: 0, SavedY: 470),
            new("step:apply-silence-and-misery-states", core, "Apply Silence & Misery Adjustments", "s", ArchStepKind.Step, FlowId: "flow:sub:corecombat:card_effects___payload_resolution", SavedX: 350, SavedY: 470),
            new("step:schedule-delayed-and-activate-resonances", core, "Schedule Delayed Effects & Activate Resonances", "s", ArchStepKind.Step, FlowId: "flow:sub:corecombat:card_effects___payload_resolution", SavedX: 700, SavedY: 470),
            new("step:trigger-card-execution-resonances", core, "Trigger Card-Execution Resonances", "s", ArchStepKind.Step, FlowId: "flow:sub:corecombat:card_effects___payload_resolution", SavedX: 1050, SavedY: 470),
            new("step:process-shadowmind-elemental-payload", core, "Process Shadowmind Elemental Payload", "s", ArchStepKind.Step, FlowId: "flow:sub:corecombat:card_effects___payload_resolution", SavedX: 1567, SavedY: 470),
            new("step:check-shadowmind-anomaly-depletion", core, "Check Anomaly Depletion & Purge Shadowmind", "s", ArchStepKind.Decision, FlowId: "flow:sub:corecombat:card_effects___payload_resolution", SavedX: 1917, SavedY: 470),
        };
        var edges = new List<ArchStepEdge>
        {
            new("e0", "step:load-and-start-encounter", "step:start-player-turn", null),
            new("e1", "step:start-player-turn", "step:validate-card-and-slots", "Player plays card in PlayerActive"),
            new("e2", "step:validate-card-and-slots", "step:execute-card-effects-and-telemetry", "All slot & card requirements satisfied"),
            new("e3", "step:execute-card-effects-and-telemetry", "step:evaluate-encounter-outcome", "Shadowmind anomaly reaches zero"),
            new("e4", "step:start-player-turn", "step:end-player-turn-and-run-enemy-patterns", "Player ends turn"),
            new("e5", "step:end-player-turn-and-run-enemy-patterns", "step:execute-shadowmind-patterns", null),
            new("e6", "step:execute-shadowmind-patterns", "step:evaluate-encounter-outcome", null),
            new("e7", "step:evaluate-encounter-outcome", "step:start-player-turn", "Encounter not resolved"),
            new("e8", "step:validate-card-and-slots", "step:mutate-chassis-dice-and-hand", null),
            new("e9", "step:mutate-chassis-dice-and-hand", "step:apply-silence-and-misery-states", null),
            new("e10", "step:apply-silence-and-misery-states", "step:schedule-delayed-and-activate-resonances", null),
            new("e11", "step:schedule-delayed-and-activate-resonances", "step:trigger-card-execution-resonances", null),
            new("e12", "step:trigger-card-execution-resonances", "step:process-shadowmind-elemental-payload", "When card or resonance deals elemental payload"),
            new("e13", "step:process-shadowmind-elemental-payload", "step:check-shadowmind-anomaly-depletion", null),
            new("e14", "step:check-shadowmind-anomaly-depletion", "step:evaluate-encounter-outcome", "CurrentAnomaly depleted (OnDefeated fired)"),
            new("e15", "step:check-shadowmind-anomaly-depletion", "step:end-player-turn-and-run-enemy-patterns", "Shadowmind survives and player ends turn"),
        };
        var portals = new[]
        {
            new ArchExternalPortal("portal:sub:corecombat:1", "sub:godot", null, "Godot UI ▸ Card Effects & Intent Dispatch", IsIncoming: true, FromStepId: "step:execute-card-effects-and-telemetry"),
            new ArchExternalPortal("portal:sub:corecombat:2", "sub:corekernel", null, "CoreKernel ▸ Mutate CitadelChassis, Cards & Dice", IsIncoming: false, FromStepId: "step:execute-card-effects-and-telemetry"),
            new ArchExternalPortal("portal:sub:corecombat:3", "sub:corekernel", null, "CoreKernel ▸ Apply Shadowmind Intents & ElementPool", IsIncoming: false, FromStepId: "step:execute-shadowmind-patterns"),
        };
        var flows = new[]
        {
            new ArchLevel1Flow("flow:sub:corecombat:main_flow", "Main flow", ParentStepId: null, IsMain: true),
            new ArchLevel1Flow("flow:sub:corecombat:card_effects___payload_resolution", "Card Effects & Payload Resolution", ParentStepId: "step:execute-card-effects-and-telemetry", IsMain: false),
        };
        return new ArchLevel1Graph(core, steps, edges, Portals: portals, LayoutVersion: ArchLevel1Layout.Version, Flows: flows);
    }

    [Fact]
    public async Task Sort_keeps_the_portals_of_the_users_combat_map_clear_of_its_rows()
    {
        // The map as saved, with the room expanded from Execute Card Effects; the lobby (Main flow) sorted.
        var graph = await SortedAsync(RealCombatRooms);
        var portals = graph.Vertices.OfType<ArchPortalVertex>().ToList();
        Assert.Equal(3, portals.Count);
        var steps = graph.Vertices.OfType<ArchStepVertex>().ToList();
        const double clearance = 20;
        foreach (var portal in portals)
        {
            foreach (var other in steps.Cast<IArchPositionedVertex>().Concat(portals.Where(p => !ReferenceEquals(p, portal))))
            {
                double ow = other is ArchPortalVertex ? ArchLevel1Layout.PortalCardWidth : ArchLevel1Layout.StepCardWidth;
                double oh = other is ArchPortalVertex ? ArchLevel1Layout.PortalCardHeight : ArchLevel1Layout.HeightOf(other);
                bool near = portal.SavedX - clearance < other.SavedX + ow && other.SavedX < portal.SavedX + ArchLevel1Layout.PortalCardWidth + clearance &&
                            portal.SavedY - clearance < other.SavedY + oh && other.SavedY < portal.SavedY + ArchLevel1Layout.PortalCardHeight + clearance;
                Assert.False(near, $"{portal.DisplayTitle} at {portal.SavedX},{portal.SavedY} is on {other.DisplayTitle} at {other.SavedX},{other.SavedY}");
            }
        }
    }

    [Fact]
    public async Task The_portals_of_the_users_combat_map_as_saved_stand_in_one_row_and_no_link_runs_through_a_card()
    {
        // Not sorted: the steps where the user left them. Execute Card Effects has a link in (Godot UI) and a link out
        // (CoreKernel), and Execute Shadowmind right above it takes the side over it: both go under it, side by side,
        // instead of one stacked under the other with its link through it.
        var graph = (await OpenedViewAsync(RealCombatRooms)).ArchitectureGraph!;
        var portals = graph.Vertices.OfType<ArchPortalVertex>().ToList();
        Assert.Equal(3, portals.Count);
        var godot = portals.Single(p => p.DisplayTitle.Contains("Godot UI", StringComparison.Ordinal));
        var mutate = portals.Single(p => p.DisplayTitle.Contains("Mutate CitadelChassis", StringComparison.Ordinal));
        var execute = Step(graph, "execute-card-effects-and-telemetry");
        Assert.Equal(godot.SavedY, mutate.SavedY);
        Assert.True(godot.SavedY > execute.SavedY, $"Godot UI at {godot.SavedY}, the step at {execute.SavedY}");

        var cards = graph.Vertices.OfType<IArchPositionedVertex>()
            .Where(v => v is ArchStepVertex or ArchPortalVertex && v.SavedX.HasValue && v.SavedY.HasValue)
            .ToList();
        foreach (var portal in portals)
        {
            var box = ArchCanvasGeometry.RectOf(portal);
            var joined = graph.Edges.Where(e => ReferenceEquals(e.Source, portal) || ReferenceEquals(e.Target, portal))
                .Select(e => ReferenceEquals(e.Source, portal) ? e.Target : e.Source)
                .OfType<ArchStepVertex>()
                .Select(ArchCanvasGeometry.RectOf)
                .ToList();
            foreach (var other in cards.Where(c => !ReferenceEquals(c, portal)))
            {
                var otherBox = ArchCanvasGeometry.RectOf(other);
                Assert.False(box.Overlaps(otherBox), $"{portal.DisplayTitle} is on {other.DisplayTitle}");
                foreach (var step in joined.Where(s => !(Math.Abs(s.X - otherBox.X) < 0.5 && Math.Abs(s.Y - otherBox.Y) < 0.5)))
                {
                    Assert.False(ArchCanvasGeometry.LinkCrosses(step, box, otherBox), $"{portal.DisplayTitle}'s link runs through {other.DisplayTitle}");
                }
            }
        }
    }

    [Fact]
    public async Task Sort_leaves_room_for_the_label_between_two_side_steps()
    {
        var graph = await SortedAsync(CombatFlow);
        var validate = Step(graph, "validate");
        var execute = Step(graph, "execute");
        var payload = Step(graph, "payload");
        Assert.Equal(validate.SavedY, execute.SavedY);
        Assert.Equal(execute.SavedY, payload.SavedY);
        Assert.True(execute.SavedX - (validate.SavedX + ArchLevel1Layout.StepCardWidth) >= ArchLevel1Layout.LabelWidth("Requirements satisfied") + 20,
            $"validate {validate.SavedX}, execute {execute.SavedX}");
        Assert.True(payload.SavedX - (execute.SavedX + ArchLevel1Layout.StepCardWidth) >= ArchLevel1Layout.LabelWidth("Damage payload emitted") + 20,
            $"execute {execute.SavedX}, payload {payload.SavedX}");
    }

    /// <summary>The board flow mapped as rooms: the main flow, Haven UI modals (both ways with the haven) and card presentation.</summary>
    private static ArchLevel1Graph BoardRooms(string core)
    {
        string main = $"flow:{core}:main", haven = $"flow:{core}:haven-ui", cards = $"flow:{core}:cards";
        var board = BoardFlow(core);
        ArchStepNode S(string id, string title, string flow, ArchStepKind kind = ArchStepKind.Step) => new($"step:{id}", core, title, "s", kind, FlowId: flow);
        var steps = board.Steps.Select(s => s with { FlowId = main }).Concat(new[]
        {
            S("prompt", "Prompt Haven Inspection Modal", haven), S("resolve", "Resolve Haven Inspection Selection", haven, ArchStepKind.Decision),
            S("summary", "Render Haven Cycle Summary", haven), S("ack", "Acknowledge Haven Summary", haven),
            S("blueprint", "Load Card Blueprint Resource", cards, ArchStepKind.Boundary), S("fan", "Animate Card Fan & Hover State", cards),
            S("dock", "Dock or Extract Die in Socket", cards), S("pile", "Populate & Close Card Pile Modal", cards)
        }).ToList();
        ArchStepEdge E(string from, string to, string? label = null) => new($"e:{from}-{to}", $"step:{from}", $"step:{to}", label);
        var edges = board.Edges.Concat(new[]
        {
            E("haven", "prompt", "Interactive Haven node inspected"), E("prompt", "resolve"), E("resolve", "haven", "Effect chosen or dismissed"),
            E("haven", "summary", "Haven cycle ended"), E("summary", "ack"), E("ack", "route", "Summary acknowledged"),
            E("sync", "fan", "Update hand card fan layout"), E("socket", "dock", "Dock or extract die in UI socket"),
            E("dock", "socket", "User drags or triggers die extraction"), E("sync", "pile", "Player opens deck or discard pile")
        }).ToList();
        return board with
        {
            Steps = steps,
            Edges = edges,
            Flows = new[] { new ArchLevel1Flow(main, "Main flow", IsMain: true), new ArchLevel1Flow(haven, "Haven UI Modals"), new ArchLevel1Flow(cards, "Card Presentation") }
        };
    }

    [Fact]
    public async Task A_connected_room_card_is_not_put_on_top_of_the_flows_own_edges()
    {
        var graph = await SortedAsync(BoardRooms);
        // Every edge between two steps, as drawn (the router's curve): none runs under or close by a room card or ghost, nor
        // hides its label under one.
        var stepEdges = graph.Edges.OfType<StagingEdge>().Where(e => e.Source is ArchStepVertex && e.Target is ArchStepVertex).ToList();
        foreach (var room in graph.Vertices.OfType<ArchRoomLinkVertex>().Where(l => l.Kind is ArchRoomLinkKind.Door or ArchRoomLinkKind.Ghost))
        {
            var (w, h) = room.CardSize;
            foreach (var edge in stepEdges)
            {
                Assert.True(ArchCanvasGeometry.CardClearOfEdge(edge, new ArchCanvasRect(room.SavedX!.Value, room.SavedY!.Value, w, h)),
                    $"{room.RoomTitle} at {room.SavedX},{room.SavedY} sits on {edge.Source.DisplayTitle} → {edge.Target.DisplayTitle}");
            }
        }
        // Still beside the steps it connects to, not pushed far off.
        var havenUi = graph.Vertices.OfType<ArchRoomLinkVertex>().Single(l => l.Kind == ArchRoomLinkKind.Door && l.RoomTitle == "Haven UI Modals");
        var haven = Step(graph, "haven");
        double dx = havenUi.SavedX!.Value + havenUi.CardSize.Width / 2 - (haven.SavedX!.Value + ArchLevel1Layout.StepCardWidth / 2);
        double dy = havenUi.SavedY!.Value + havenUi.CardSize.Height / 2 - (haven.SavedY!.Value + ArchLevel1Layout.HeightOf(haven) / 2);
        Assert.True(Math.Sqrt(dx * dx + dy * dy) < 600, $"Haven UI Modals at {havenUi.SavedX},{havenUi.SavedY}, haven at {haven.SavedX},{haven.SavedY}");
        // The project cards keep room for their edge under their step.
        var end = Step(graph, "end");
        Assert.All(graph.Vertices.OfType<ArchPortalVertex>(), p =>
            Assert.True(p.SavedY >= end.SavedY + ArchLevel1Layout.HeightOf(end) + 70, $"{p.DisplayTitle} at {p.SavedY}"));
    }

    private async Task<StagingGraph> SortedAsync(Func<string, ArchLevel1Graph> flow) => (await SortedViewAsync(flow)).ArchitectureGraph!;

    private async Task<ArchTabViewModel> SortedViewAsync(Func<string, ArchLevel1Graph> flow)
    {
        var vm = await OpenedViewAsync(flow);
        vm.ResetLayout();
        return vm;
    }

    /// <summary>The flow opened with its steps where they were saved (not sorted).</summary>
    private async Task<ArchTabViewModel> OpenedViewAsync(Func<string, ArchLevel1Graph> flow)
    {
        var map = new WorkspaceSymbolMapPayload(new[]
        {
            new FileSymbolOutline("src/Core/Engine.cs", new[] { new OutlineSymbol("Engine", "class", 1, 30) })
        });
        var (repo, coreId) = await SeedAsync(map, (record, core) => WithLevel1(record, core, flow(core)));
        var harness = CreateHarness(enableArchDag: true, repo: repo);
        var vm = harness.ViewModel;
        await vm.RefreshWithSymbolMapAsync(map);
        vm.ZoomInSubsystem(coreId);
        return vm;
    }

    [Fact]
    public async Task A_flow_with_no_rooms_has_no_list_on_its_project_crumb_and_its_portals_name_the_project_first()
    {
        var vm = await SortedViewAsync(BoardFlow);
        // The workspace crumb's ▾ lists the projects; the project crumb does not list them again.
        Assert.True(vm.Breadcrumb[^1].Siblings is null or { Count: 0 });
        Assert.NotNull(vm.Breadcrumb[0].Siblings);

        var portal = vm.ArchitectureGraph!.Vertices.OfType<ArchPortalVertex>().OrderBy(p => p.SavedX).First();
        Assert.Equal("Corea", portal.ProjectTitle);
        Assert.Equal("Does things 0", portal.PortalAction);
        Assert.StartsWith("Calls into another project, Corea: Does things 0.", portal.PortalToolTip);
    }

    [Fact]
    public async Task Show_on_a_jump_selects_where_it_leads_brings_it_into_view_and_blinks_it()
    {
        var vm = await SortedViewAsync(BoardFlow);
        var graph = vm.ArchitectureGraph!;
        var jump = graph.Vertices.OfType<ArchRoomLinkVertex>().Single(l => l.Kind == ArchRoomLinkKind.Jump);
        graph.TakePendingLocate();

        jump.OpenCommand!.Execute(null);

        Assert.Equal(Step(graph, "sync").NodeId, vm.SelectedNodeId);
        var located = Assert.Single(graph.PendingLocate!);
        Assert.Same(Step(graph, "sync"), located);
        Assert.True(graph.PendingLocateBlinks);
        graph.TakePendingLocate();
        Assert.False(graph.PendingLocateBlinks);
    }

    private static ArchStepVertex Step(StagingGraph graph, string id) =>
        graph.Vertices.OfType<ArchStepVertex>().Single(s => s.NodeId == WonderBuild.Architecture.Level1.ArchStepIds.For(s.SubsystemId, id));

    private static bool Overlap(IArchPositionedVertex a, (double W, double H) sa, IArchPositionedVertex b, (double W, double H) sb) =>
        a.SavedX < b.SavedX + sb.W && b.SavedX < a.SavedX + sa.W && a.SavedY < b.SavedY + sb.H && b.SavedY < a.SavedY + sa.H;

    [Fact]
    public async Task Sort_puts_a_step_that_only_comes_back_right_after_the_decision_it_comes_from_with_no_jump()
    {
        var graph = await SortedAsync(BoardFlow);
        var route = Step(graph, "route");
        var sync = Step(graph, "sync");
        // Map above the row, Haven below, both between the decision and the next row step.
        foreach (var (id, above) in new[] { ("map", true), ("haven", false) })
        {
            var side = Step(graph, id);
            Assert.True(side.SavedX > route.SavedX && side.SavedX < sync.SavedX, $"{id} at {side.SavedX} (route {route.SavedX}, sync {sync.SavedX})");
            Assert.Equal(above, side.SavedY < route.SavedY);
        }
        // Their ways back to the decision are short edges: the only jump is the turn's loop back.
        var jump = Assert.Single(graph.Vertices.OfType<ArchRoomLinkVertex>(), l => l.Kind == ArchRoomLinkKind.Jump);
        Assert.Equal(Step(graph, "sync").NodeId, jump.JumpTargetId);
    }

    [Fact]
    public async Task Sort_puts_the_portals_of_one_step_side_by_side_and_jump_cards_on_the_clear_side()
    {
        var graph = await SortedAsync(BoardFlow);
        var portals = graph.Vertices.OfType<ArchPortalVertex>().OrderBy(p => p.SavedX).ToList();
        Assert.Equal(4, portals.Count);
        var end = Step(graph, "end");
        Assert.All(portals, p => Assert.True(p.SavedY > end.SavedY, $"{p.DisplayTitle} at {p.SavedY}"));
        for (int i = 1; i < portals.Count; i++)
        {
            Assert.True(portals[i].SavedX >= portals[i - 1].SavedX + ArchLevel1Layout.PortalCardWidth, $"{portals[i - 1].SavedX} then {portals[i].SavedX}");
        }
        // Centred on their step.
        Assert.Equal(end.SavedX!.Value + ArchLevel1Layout.StepCardWidth / 2,
            (portals[0].SavedX!.Value + portals[^1].SavedX!.Value + ArchLevel1Layout.PortalCardWidth) / 2, 1);
        // The portals take the space under the last step: its loop-back jump goes over it, clear of every card.
        var jump = graph.Vertices.OfType<ArchRoomLinkVertex>().Single(l => l.Kind == ArchRoomLinkKind.Jump);
        Assert.True(jump.SavedY < end.SavedY, $"jump at {jump.SavedY}");
        var size = (ArchRoomLinkVertex.JumpWidth, ArchRoomLinkVertex.JumpHeight);
        Assert.DoesNotContain(graph.Vertices.OfType<ArchStepVertex>(), s => Overlap(jump, size, s, (ArchLevel1Layout.StepCardWidth, ArchLevel1Layout.HeightOf(s))));
    }

    [Fact]
    public async Task Sort_puts_a_dead_end_step_right_after_the_last_step_calling_it_clear_of_the_loop_back_jump()
    {
        var graph = await SortedAsync(KernelFlow);
        var resolve = Step(graph, "resolve");
        var enemy = Step(graph, "enemy");
        var telemetry = Step(graph, "telemetry");
        Assert.True(telemetry.SavedX > resolve.SavedX && telemetry.SavedX < enemy.SavedX, $"telemetry at {telemetry.SavedX}");
        // The loop back from enemy to roll is a jump beside enemy; the resolve → telemetry edge does not run through it.
        var jump = graph.Vertices.OfType<ArchRoomLinkVertex>().Single(l => l.Kind == ArchRoomLinkKind.Jump && l.JumpTargetId == Step(graph, "roll").NodeId);
        double fromX = resolve.SavedX!.Value + ArchLevel1Layout.StepCardWidth / 2, fromY = resolve.SavedY!.Value + ArchLevel1Layout.HeightOf(resolve) / 2;
        double toX = telemetry.SavedX!.Value + ArchLevel1Layout.StepCardWidth / 2, toY = telemetry.SavedY!.Value + ArchLevel1Layout.HeightOf(telemetry) / 2;
        Assert.False(ArchCanvasGeometry.SegmentCrosses(fromX, fromY, toX, toY, ArchCanvasGeometry.RectOf(jump)));
    }

    /// <summary>
    /// A lobby of four steps in a row, and a room two of whose steps both hand over into the second one (as the user's
    /// Lifecycle Event Processing map: one ghost lands above that step, the other below it).
    /// </summary>
    private static ArchLevel1Graph TwoGhostsIntoOneStep(string core)
    {
        string main = $"flow:{core}:main", room = $"flow:{core}:onfido";
        ArchStepNode S(string id, string title, string flow) => new($"step:{id}", core, title, "s", FlowId: flow);
        ArchStepEdge E(string from, string to, string? label = null) => new($"e:{from}-{to}", $"step:{from}", $"step:{to}", label);
        return new ArchLevel1Graph(core,
            new[]
            {
                S("receive", "Receive Lifecycle Message", main), S("lock", "Lock & Deduplicate Application", main),
                S("sync", "Sync Application State", main), S("notify", "Notify Downstream", main),
                S("verify", "Verify & Parse Onfido Webhook", room), S("persist", "Persist & Register Workflow Session", room),
                S("check", "Check Onfido Report", room)
            },
            new[]
            {
                E("receive", "lock", "rollout phase enabled"), E("lock", "sync", "new event receipt"), E("sync", "notify"),
                E("verify", "lock", "valid signature & known run"), E("persist", "lock", "register workflow event"),
                E("check", "verify"), E("verify", "persist")
            },
            Flows: new[] { new ArchLevel1Flow(main, "Main flow", IsMain: true), new ArchLevel1Flow(room, "Onfido Verification & Webhooks") });
    }

    [Fact]
    public async Task A_room_card_hangs_from_its_ghosts_with_links_that_cross_no_card()
    {
        var graph = await SortedAsync(TwoGhostsIntoOneStep);
        var card = graph.Vertices.OfType<ArchRoomLinkVertex>().Single(l => l.Kind == ArchRoomLinkKind.Door);
        var ghosts = graph.Vertices.OfType<ArchRoomLinkVertex>().Where(l => l.Kind == ArchRoomLinkKind.Ghost).ToList();
        Assert.Equal(2, ghosts.Count);
        var cardBox = ArchCanvasGeometry.RectOf(card);
        var others = graph.Vertices.OfType<IArchPositionedVertex>().Where(v => v.SavedX.HasValue && !ReferenceEquals(v, card)).ToList();
        Assert.DoesNotContain(others, v => ArchCanvasGeometry.RectOf(v).Overlaps(cardBox));
        // Each ghost's link to the card, as drawn, runs through no other card (not through the step both hand over into).
        foreach (var ghost in ghosts)
        {
            var path = ArchCanvasGeometry.EdgePath(ArchCanvasGeometry.RectOf(ghost), cardBox);
            var crossed = others.Where(v => !ReferenceEquals(v, ghost) && ArchCanvasGeometry.PathCrosses(path, ArchCanvasGeometry.RectOf(v))).ToList();
            Assert.True(crossed.Count == 0,
                $"{ghost.StepTitle} at {ghost.SavedX},{ghost.SavedY} → card at {card.SavedX},{card.SavedY} crosses {string.Join(", ", crossed.Select(v => v.DisplayTitle))}");
        }
    }
}
