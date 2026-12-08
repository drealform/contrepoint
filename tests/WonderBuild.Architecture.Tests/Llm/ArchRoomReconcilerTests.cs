using WonderBuild.Architecture;
using WonderBuild.Architecture.Llm;

using WonderBuild.Architecture.Level1;
namespace WonderBuild.Architecture.Tests.Llm;

/// <summary>Expand into a room adds one room under a step; Remap this room replaces only that room's steps.</summary>
public sealed class ArchRoomReconcilerTests
{
    private static ArchAnchor At(string file, string symbol) => new(file, symbol, "method", string.Empty);

    private static ArchLevel1Graph OneFlow() => new("sub:core",
        new[]
        {
            new ArchStepNode("step:run", "sub:core", "Run", "r", Anchors: new[] { At("src/Run.cs", "Runner.Run") }, SavedX: 1, SavedY: 2),
            new ArchStepNode("step:save", "sub:core", "Save", "s", Anchors: new[] { At("src/Save.cs", "Saver.Save") })
        },
        new[] { new ArchStepEdge("edge:step:run->step:save", "step:run", "step:save") });

    [Fact]
    public void Expanding_a_step_adds_one_room_under_it_and_a_one_flow_graph_becomes_its_lobby()
    {
        var incoming = new ArchLevel1Graph("sub:core",
            new[]
            {
                // Anchored where the step is: stays its own step (a room shows the inside of the step's code).
                new ArchStepNode("step:run", "sub:core", "Start retry", "a", Anchors: new[] { At("src/Run.cs", "Runner.Run") }, FlowId: "flow:x"),
                new ArchStepNode("step:check", "sub:core", "Check drift", "b", Anchors: new[] { At("src/Retry.cs", "Retry.Check") }, FlowId: "flow:x")
            },
            new[] { new ArchStepEdge("e1", "step:run", "step:check"), new ArchStepEdge("e2", "step:check", "step:save") },
            MappedFiles: new[] { "src/Retry.cs" },
            Flows: new[] { new ArchLevel1Flow("flow:x", "Retry loop") });

        var (graph, roomId) = ArchPatchReconciler.AppendRoom(OneFlow(), incoming, "step:run", "Run");

        Assert.NotNull(roomId);
        var main = graph.SafeFlows.Single(f => f.IsMain);
        Assert.Equal("Main flow", main.Title);
        var room = graph.SafeFlows.Single(f => f.Id == roomId);
        Assert.Equal(("Retry loop", "step:run"), (room.Title, room.ParentStepId));
        Assert.Equal(new[] { "step:run", "step:save", "step:run-2", "step:check" }, graph.Steps.Select(s => s.Id));
        Assert.Equal(new[] { main.Id, main.Id, roomId, roomId }, graph.Steps.Select(s => s.FlowId));
        // The mapped steps keep everything; the room's edges are remapped, and one may link back into the lobby.
        Assert.Equal(1, graph.Steps[0].SavedX);
        Assert.Contains(graph.Edges, e => e.PairKey == "step:run-2->step:check");
        Assert.Contains(graph.Edges, e => e.PairKey == "step:check->step:save");
        Assert.Contains("src/Retry.cs", graph.MappedFiles!);
        // The tree hangs the room from the step it expands.
        Assert.Equal("step:run", ArchRoomTree.From(graph)!.Find(roomId)!.ParentStepId);
    }

    [Fact]
    public void Remapping_a_room_replaces_its_steps_keeps_returned_ones_and_leaves_the_rest_alone()
    {
        var (graph, roomId) = ArchPatchReconciler.AppendRoom(OneFlow(),
            new ArchLevel1Graph("sub:core",
                new[]
                {
                    new ArchStepNode("step:a", "sub:core", "A", "a", Anchors: new[] { At("src/Retry.cs", "Retry.A") }, FlowId: "flow:x"),
                    new ArchStepNode("step:b", "sub:core", "B", "b", Anchors: new[] { At("src/Retry.cs", "Retry.B") }, FlowId: "flow:x")
                },
                new[] { new ArchStepEdge("e1", "step:a", "step:b"), new ArchStepEdge("e2", "step:b", "step:save") },
                Flows: new[] { new ArchLevel1Flow("flow:x", "Retry loop") }),
            "step:run", "Run");
        graph = graph with { Steps = graph.Steps.Select(s => s.Id == "step:a" ? s with { SavedX = 50, SavedY = 60 } : s).ToList() };

        // The answer keeps A (by its anchor, under a new id), drops B, adds C.
        var answer = new ArchLevel1Graph("sub:core",
            new[]
            {
                new ArchStepNode("step:a2", "sub:core", "A again", "a", Anchors: new[] { At("src/Retry.cs", "Retry.A") }, FlowId: "flow:y"),
                new ArchStepNode("step:c", "sub:core", "C", "c", Anchors: new[] { At("src/Retry.cs", "Retry.C") }, FlowId: "flow:y")
            },
            new[] { new ArchStepEdge("e3", "step:a2", "step:c") },
            Flows: new[] { new ArchLevel1Flow("flow:y", "Retry loop") });

        var next = ArchPatchReconciler.ReplaceRoom(graph, answer, roomId!);

        Assert.Equal(new[] { "step:run", "step:save", "step:a", "step:c" }, next.Steps.Select(s => s.Id));
        var a = next.Steps.Single(s => s.Id == "step:a");
        Assert.Equal(("A again", 50.0, roomId), (a.Title, a.SavedX!.Value, a.FlowId));
        Assert.Equal(roomId, next.Steps.Single(s => s.Id == "step:c").FlowId);
        Assert.DoesNotContain(next.Edges, e => e.SourceStepId == "step:b" || e.TargetStepId == "step:b");
        Assert.Contains(next.Edges, e => e.PairKey == "step:a->step:c");
        Assert.Contains(next.Edges, e => e.PairKey == "step:run->step:save");
        // The room keeps its door.
        Assert.Equal("step:run", next.SafeFlows.Single(f => f.Id == roomId).ParentStepId);
    }

    private static ArchLevel1Graph TwoRooms(params ArchStepNode[] extra) => new("sub:core",
        new[]
        {
            new ArchStepNode("step:m1", "sub:core", "M1", "m", FlowId: "f:main"),
            new ArchStepNode("step:r1", "sub:core", "R1", "r", FlowId: "f:room"),
            new ArchStepNode("step:r2", "sub:core", "R2", "r", FlowId: "f:room")
        }.Concat(extra).ToList(),
        new[] { new ArchStepEdge("e1", "step:m1", "step:r1") },
        Flows: new[] { new ArchLevel1Flow("f:main", "Main", IsMain: true), new ArchLevel1Flow("f:room", "Retry") });

    private static WorkspaceArchitectureRecord RecordWithPins(ArchLevel1Graph graph, params string[] pins) =>
        new("ws", null, new[] { new ArchSubsystemNode("sub:core", "Core", "", Array.Empty<string>(), "src/Core", Level1Graph: graph) },
            Array.Empty<ArchSubsystemEdge>(), SelectedNodeIds: pins);

    [Fact]
    public void RoomPin_ExpandsLiveSteps_StaysWhileRoomExists_AndClearsWhenRoomIsGone()
    {
        string pin = ArchRoomPins.IdFor("sub:core", "f:room");
        var record = RecordWithPins(TwoRooms(), pin, "step:m1");
        Assert.Equal(new[] { "step:r1", "step:r2", "step:m1" }, ArchRoomPins.Expand(record, record.SelectedNodeIds));

        var grown = RecordWithPins(TwoRooms(new ArchStepNode("step:r3", "sub:core", "R3", "r", FlowId: "f:room")), pin);
        Assert.Equal(new[] { "step:r1", "step:r2", "step:r3" }, ArchRoomPins.Expand(grown, grown.SelectedNodeIds));
        Assert.Equal("Core ▸ Retry (room)", ArchRoomPins.Label(grown, pin));

        var onlyPin = RecordWithPins(TwoRooms(), pin);
        Assert.Equal(new[] { pin }, ArchPatchReconciler.ApplyToRecord(onlyPin, TwoRooms()).SelectedNodeIds);

        var oneFlow = new ArchLevel1Graph("sub:core", new[] { new ArchStepNode("step:m1", "sub:core", "M1", "m") }, Array.Empty<ArchStepEdge>());
        Assert.Empty(ArchPatchReconciler.ApplyToRecord(onlyPin, oneFlow).SelectedNodeIds!);
        Assert.Empty(ArchRoomPins.Expand(RecordWithPins(oneFlow), new[] { pin }));
    }

    private static ArchStepNode RoomStep(string id, string flow, params string[] symbols) =>
        new(id, "sub", id, "s", Anchors: symbols.Select(s => new ArchAnchor("a.cs", s, "method", string.Empty)).ToList(), FlowId: flow);

    [Fact]
    public void Taking_steps_into_a_room_step_moves_edges_anchors_portals_notes_pins_and_allowances()
    {
        static ArchStepNode Step(string id, string symbol, string? note = null) =>
            new(id, "sub", id, "s", Anchors: new[] { new ArchAnchor("a.cs", symbol, "method", string.Empty) }, InvariantNote: note);

        // 1. Plain lobby take-in: internal edges dropped, external edges/anchors/portals moved to host.
        var plain = new ArchLevel1Graph("sub",
            new[] { Step("a", "A"), Step("b", "B"), Step("c", "C"), Step("d", "D") },
            new[]
            {
                new ArchStepEdge("e1", "a", "b"), new ArchStepEdge("e2", "b", "c", "go"), new ArchStepEdge("e3", "a", "c"),
                new ArchStepEdge("e4", "d", "b", "in"), new ArchStepEdge("e5", "b", "a")
            },
            Portals: new[] { new ArchExternalPortal("p", "sub:x", null, "X ▸ y", FromStepId: "b") });
        var nextPlain = ArchPatchReconciler.TakeIntoRoomStep(plain, "a", new[] { "b" });
        Assert.Equal(new[] { "a", "c", "d" }, nextPlain.Steps.Select(s => s.Id));
        Assert.Equal(new[] { "A", "B" }, nextPlain.Steps.Single(s => s.Id == "a").SafeAnchors.Select(x => x.SymbolPath));
        Assert.Equal(new[] { ("a", "c"), ("d", "a") }, nextPlain.Edges.Select(e => (e.SourceStepId, e.TargetStepId)));
        Assert.Equal("go", nextPlain.Edges[0].ConditionLabel);
        Assert.Equal("a", nextPlain.Portals!.Single().FromStepId);

        // 2. User-edited edge, notes, duplicate portals, allowances, and pins are preserved.
        var edited = new ArchLevel1Graph("sub",
            new[] { Step("a", "A", "Host note."), Step("b", "B", "Taken note."), Step("c", "C") },
            new[] { new ArchStepEdge("e:bc", "b", "c", "model"), new ArchStepEdge("e:ac", "a", "c", "user", IsUserEdited: true) },
            Portals: new[]
            {
                new ArchExternalPortal("p:a", "sub:x", null, "X ▸ y", FromStepId: "a"),
                new ArchExternalPortal("p:b", "sub:x", null, "X ▸ y", FromStepId: "b")
            },
            AllowedDivergenceKeys: new[] { "b->c", "c->b", "a->b" });
        var nextEdited = ArchPatchReconciler.TakeIntoRoomStep(edited, "a", new[] { "b" });
        var keptEdge = Assert.Single(nextEdited.Edges);
        Assert.Equal(("e:ac", "a", "c", "user"), (keptEdge.Id, keptEdge.SourceStepId, keptEdge.TargetStepId, keptEdge.ConditionLabel));
        Assert.Equal("p:a", Assert.Single(nextEdited.Portals!).Id);
        Assert.Equal(new[] { "a->c", "c->a" }, nextEdited.AllowedDivergenceKeys);
        Assert.Equal("Host note.\nTaken note.", nextEdited.Steps.Single(s => s.Id == "a").InvariantNote);

        var pinRecord = new WorkspaceArchitectureRecord("ws", "C:/Fake", Array.Empty<ArchSubsystemNode>(), Array.Empty<ArchSubsystemEdge>(),
            SelectedNodeIds: new[] { "b", "x", "a" });
        Assert.Equal(new[] { "a", "x" }, ArchPatchReconciler.MovePinsToRoomStep(pinRecord, "a", new[] { "b" }).SelectedNodeIds);

        // 3. When a room step inside the room maps the taken step's code, edges and allowances re-point to it.
        var hosted = new ArchLevel1Graph("sub",
            new[] { RoomStep("a", "main", "A"), RoomStep("b", "main", "B"), RoomStep("c", "main", "C"), RoomStep("inner-a", "r", "A"), RoomStep("inner-b", "r", "B.Run") },
            new[] { new ArchStepEdge("e1", "a", "b"), new ArchStepEdge("e2", "b", "c", "next") },
            Flows: new[] { new ArchLevel1Flow("main", "Main", IsMain: true), new ArchLevel1Flow("r", "Room", ParentStepId: "a") },
            AllowedDivergenceKeys: new[] { "b->c" });
        var nextHosted = ArchPatchReconciler.TakeIntoRoomStep(hosted, "a", new[] { "b" });
        Assert.DoesNotContain(nextHosted.Steps, s => s.Id == "b");
        var hostedEdge = Assert.Single(nextHosted.Edges);
        Assert.Equal(("inner-b", "c", "next"), (hostedEdge.SourceStepId, hostedEdge.TargetStepId, hostedEdge.ConditionLabel));
        Assert.Equal(new[] { "inner-b->c" }, nextHosted.AllowedDivergenceKeys);
        Assert.Equal(new[] { "A", "B" }, nextHosted.Steps.Single(s => s.Id == "a").SafeAnchors.Select(x => x.SymbolPath));
    }

    [Fact]
    public void Remapping_and_keeping_a_room_follow_code_preserve_door_edges_and_remap_pair_keys()
    {
        // Edge into inner step follows moved code, or falls back to the door when dropped.
        var graph = new ArchLevel1Graph("sub",
            new[] { RoomStep("a", "main", "A"), RoomStep("o", "main", "O"), RoomStep("i1", "r", "I1"), RoomStep("i2", "r", "I2") },
            new[] { new ArchStepEdge("e1", "a", "o"), new ArchStepEdge("e2", "o", "i2", "calls") },
            Flows: new[] { new ArchLevel1Flow("main", "Main", IsMain: true), new ArchLevel1Flow("r", "Room", ParentStepId: "a") });
        var moved = ArchPatchReconciler.ReplaceRoom(graph,
            new ArchLevel1Graph("sub", new[] { RoomStep("n1", "r", "I1"), RoomStep("n2", "r", "Other", "I2") }, Array.Empty<ArchStepEdge>()), "r");
        Assert.DoesNotContain(moved.Steps, s => s.Id == "i2");
        Assert.Contains(moved.Edges, e => e.SourceStepId == "o" && e.TargetStepId == "n2" && e.ConditionLabel == "calls");

        var dropped = ArchPatchReconciler.ReplaceRoom(graph,
            new ArchLevel1Graph("sub", new[] { RoomStep("n1", "r", "I1") }, Array.Empty<ArchStepEdge>()), "r");
        Assert.Contains(dropped.Edges, e => e.SourceStepId == "o" && e.TargetStepId == "a" && e.ConditionLabel == "calls");

        // Existing user-edited edge on the door wins over fallback; allowed/removed keys follow the remapped inner step.
        var withDoor = new ArchLevel1Graph("sub",
            new[] { RoomStep("a", "main", "A"), RoomStep("o", "main", "O"), RoomStep("i1", "r", "I1"), RoomStep("i2", "r", "I2"), RoomStep("i3", "r", "I3") },
            new[] { new ArchStepEdge("e1", "o", "i2"), new ArchStepEdge("e2", "o", "a", "mine", IsUserEdited: true) },
            Flows: new[] { new ArchLevel1Flow("main", "Main", IsMain: true), new ArchLevel1Flow("r", "Room", ParentStepId: "a") },
            AllowedDivergenceKeys: new[] { "o->i3" },
            RemovedEdgeKeys: new[] { "i3->o" });
        var replacedDoor = ArchPatchReconciler.ReplaceRoom(withDoor,
            new ArchLevel1Graph("sub", new[] { RoomStep("n1", "r", "I1"), RoomStep("n3", "r", "Other", "I3") }, Array.Empty<ArchStepEdge>()), "r");
        var door = Assert.Single(replacedDoor.Edges, e => e.SourceStepId == "o" && e.TargetStepId == "a");
        Assert.Equal(("mine", true), (door.ConditionLabel, door.IsUserEdited));
        Assert.Equal(new[] { "o->n3" }, replacedDoor.AllowedDivergenceKeys);
        Assert.Equal(new[] { "n3->o" }, replacedDoor.RemovedEdgeKeys);

        // KeepExpandedRooms moves back-edges to the renamed host step, never to an inner step.
        var existing = new ArchLevel1Graph("sub",
            new[] { RoomStep("h", "main", "A", "B"), RoomStep("r1", "r", "A", "B"), RoomStep("r2", "r", "R2") },
            new[] { new ArchStepEdge("e1", "r1", "r2"), new ArchStepEdge("e2", "r2", "h", "back") },
            Flows: new[] { new ArchLevel1Flow("main", "Main", IsMain: true), new ArchLevel1Flow("r", "Room", ParentStepId: "h") },
            AllowedDivergenceKeys: new[] { "h->r2" });
        var merged = new ArchLevel1Graph("sub", new[] { RoomStep("h2", "main", "C", "A") }, Array.Empty<ArchStepEdge>(),
            Flows: new[] { new ArchLevel1Flow("main", "Main", IsMain: true) }, AllowedDivergenceKeys: new[] { "h->r2" });
        var kept = ArchPatchReconciler.KeepExpandedRooms(existing, new HashSet<string>(StringComparer.OrdinalIgnoreCase), merged);
        Assert.Equal("h2", kept.SafeFlows.Single(f => f.Id == "r").ParentStepId);
        Assert.Contains(kept.Edges, e => e.SourceStepId == "r2" && e.TargetStepId == "h2" && e.ConditionLabel == "back");
        Assert.DoesNotContain(kept.Edges, e => e.SourceStepId == "r2" && e.TargetStepId == "r1");
        Assert.Equal(new[] { "h2->r2" }, kept.AllowedDivergenceKeys);
    }
}
