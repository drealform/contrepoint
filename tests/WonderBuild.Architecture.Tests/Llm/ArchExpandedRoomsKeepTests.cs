using WonderBuild.Architecture;
using WonderBuild.Architecture.Llm;

using WonderBuild.Architecture.Level1;
namespace WonderBuild.Architecture.Tests.Llm;

/// <summary>Rooms made with Expand into a room through a whole-flow remap, and Remove this room.</summary>
public sealed class ArchExpandedRoomsKeepTests
{
    private const string Main = "flow:sub:main", Room = "flow:sub:retry", Inner = "flow:sub:inner";

    private static ArchAnchor At(string symbol) => new("src/Engine.cs", symbol, "method", string.Empty);

    private static ArchStepNode S(string id, string flow, params string[] symbols) =>
        new(id, "sub", id, "s", Anchors: symbols.Select(At).ToList(), FlowId: flow, SavedX: 1, SavedY: 2);

    /// <summary>Lobby a → b → c; the room "Retry" (r1 → r2) was expanded from a, and r2 hands back to c.</summary>
    private static ArchLevel1Graph Expanded(params string[] hostAnchors) => new("sub",
        new[]
        {
            S("a", Main, hostAnchors.Length > 0 ? hostAnchors : new[] { "A" }), S("b", Main, "B"), S("c", Main, "C"),
            S("r1", Room, "R1"), S("r2", Room, "R2")
        },
        new[]
        {
            new ArchStepEdge("e1", "a", "b"), new ArchStepEdge("e2", "b", "c"),
            new ArchStepEdge("e3", "r1", "r2", "next"), new ArchStepEdge("e4", "r2", "c", "done")
        },
        Flows: new[] { new ArchLevel1Flow(Main, "Main flow", IsMain: true), new ArchLevel1Flow(Room, "Retry", ParentStepId: "a") });

    /// <summary>A remap answer: one flow, steps by the given ids and first anchors, a → b → c.</summary>
    private static ArchLevel1Graph Answer(params (string Id, string[] Symbols)[] steps) => new("sub",
        steps.Select(s => new ArchStepNode(s.Id, "sub", s.Id, "s", Anchors: s.Symbols.Select(At).ToList())).ToList(),
        steps.Zip(steps.Skip(1), (x, y) => new ArchStepEdge($"m:{x.Id}", x.Id, y.Id)).ToList());

    [Fact]
    public void A_remap_keeps_the_whole_room_when_one_of_its_steps_was_edited_by_the_user()
    {
        var existing = Expanded();
        existing = existing with { Steps = existing.Steps.Select(s => s.Id == "r1" ? s with { Title = "My retry", IsUserPinned = true } : s).ToList() };

        var merged = ArchPatchReconciler.MergeLevel1(existing, Answer(("a", new[] { "A" }), ("b", new[] { "B" }), ("c", new[] { "C" })));

        // Both steps stay in the room (the edited one with its edit), and the room still hangs from a.
        Assert.Contains(merged.Steps, s => s.Id == "r1" && s.FlowId == Room && s.Title == "My retry");
        Assert.Contains(merged.Steps, s => s.Id == "r2" && s.FlowId == Room);
        Assert.Equal("a", merged.SafeFlows.Single(f => f.Id == Room).ParentStepId);
    }

    [Fact]
    public void A_one_flow_remap_with_every_step_new_keeps_the_room_beside_a_main_flow()
    {
        // No answer step keeps an old id or first anchor; "launch" shares a's second anchor, so the room hangs from it.
        var merged = ArchPatchReconciler.MergeLevel1(Expanded("A", "A2"),
            Answer(("launch", new[] { "A2" }), ("p", new[] { "B2" }), ("q", new[] { "C2" })));

        var room = merged.SafeFlows.Single(f => f.Id == Room);
        Assert.Equal("launch", room.ParentStepId);
        Assert.Equal(new[] { "r1", "r2" }, merged.Steps.Where(s => s.FlowId == Room).Select(s => s.Id));
        // The new steps are the lobby's: the map has two flows, not one flattened one.
        var main = merged.SafeFlows.Single(f => f.IsMain);
        Assert.All(merged.Steps.Where(s => s.Id is "launch" or "p" or "q"), s => Assert.Equal(main.Id, s.FlowId));
    }

    [Fact]
    public void A_remap_step_with_a_room_steps_id_stays_in_the_lobby_and_the_room_stays_whole()
    {
        var merged = ArchPatchReconciler.MergeLevel1(Expanded(), Answer(("a", new[] { "A" }), ("r2", new[] { "X" }), ("c", new[] { "C" })));

        // The answer's "r2" is a lobby step of its own; the room keeps both its steps (its r2 renamed beside it).
        Assert.Contains(merged.Steps, s => s.SafeAnchors.Single().SymbolPath == "X" && s.FlowId != Room);
        Assert.Contains(merged.Steps, s => s.Id == "r1" && s.FlowId == Room);
        Assert.Contains(merged.Steps, s => s.SafeAnchors.Single().SymbolPath == "R2" && s.FlowId == Room);
    }

    [Fact]
    public void A_renamed_room_step_keeps_the_divergences_the_user_allowed_and_the_edges_removed()
    {
        // The user allowed r2 → c's divergence and removed r1 → r2; the answer's own "r2" takes the id, the room's is renamed.
        var existing = Expanded() with { AllowedDivergenceKeys = new[] { "r2->c" }, RemovedEdgeKeys = new[] { "r1->r2" } };

        var merged = ArchPatchReconciler.MergeLevel1(existing, Answer(("a", new[] { "A" }), ("r2", new[] { "X" }), ("c", new[] { "C" })));

        string renamed = merged.Steps.Single(s => s.FlowId == Room && s.SafeAnchors.Single().SymbolPath == "R2").Id;
        Assert.NotEqual("r2", renamed);
        Assert.Equal(new[] { $"{renamed}->c" }, merged.AllowedDivergenceKeys);
        Assert.Equal(new[] { $"r1->{renamed}" }, merged.RemovedEdgeKeys);
    }

    [Fact]
    public void A_remap_keeps_an_expanded_room_whose_step_comes_back_by_its_anchor()
    {
        // The model calls a "start" now; same first anchor, so it keeps the id a.
        var merged = ArchPatchReconciler.MergeLevel1(Expanded(), Answer(("start", new[] { "A" }), ("b", new[] { "B" }), ("c", new[] { "C" })));

        Assert.Contains(merged.Steps, s => s.Id == "r1" && s.FlowId == Room && s.SavedX == 1);
        Assert.Contains(merged.Steps, s => s.Id == "r2" && s.FlowId == Room);
        Assert.Equal("a", merged.SafeFlows.Single(f => f.Id == Room).ParentStepId);
        Assert.Contains(merged.Edges, e => e.SourceStepId == "r1" && e.TargetStepId == "r2" && e.ConditionLabel == "next");
        Assert.Contains(merged.Edges, e => e.SourceStepId == "r2" && e.TargetStepId == "c" && e.ConditionLabel == "done");
    }

    [Fact]
    public void A_remap_hangs_the_room_from_the_step_sharing_most_anchors_when_its_step_has_a_new_id()
    {
        // a had A and A2; the model's "launch" starts at A2 (another first anchor, so a new id).
        var merged = ArchPatchReconciler.MergeLevel1(Expanded("A", "A2"), Answer(("launch", new[] { "A2" }), ("b", new[] { "B" }), ("c", new[] { "C" })));

        Assert.Equal("launch", merged.SafeFlows.Single(f => f.Id == Room).ParentStepId);
        Assert.Contains(merged.Steps, s => s.Id == "r1");
    }

    [Fact]
    public void A_remap_keeps_a_room_steps_edge_to_its_host_when_the_host_has_a_new_id()
    {
        // r2 hands back to a; the model's "launch" took a's code (A2) and now hosts the room: the edge follows it there.
        var existing = Expanded("A", "A2");
        existing = existing with { Edges = existing.Edges.Append(new ArchStepEdge("e5", "r2", "a", "retry")).ToList() };

        var merged = ArchPatchReconciler.MergeLevel1(existing, Answer(("launch", new[] { "A2" }), ("b", new[] { "B" }), ("c", new[] { "C" })));

        Assert.Equal("launch", merged.SafeFlows.Single(f => f.Id == Room).ParentStepId);
        Assert.Contains(merged.Edges, e => e.SourceStepId == "r2" && e.TargetStepId == "launch" && e.ConditionLabel == "retry");
    }

    [Fact]
    public void A_remap_drops_a_room_whose_step_is_gone_and_lets_the_models_own_version_of_a_room_win()
    {
        var gone = ArchPatchReconciler.MergeLevel1(Expanded(), Answer(("b", new[] { "B" }), ("c", new[] { "C" })));
        Assert.DoesNotContain(gone.Steps, s => s.Id == "r1");
        Assert.DoesNotContain(gone.SafeFlows, f => f.Id == Room);

        // The model returns a step in the room itself: its version stands, the old room steps do not come back beside it.
        var answer = Answer(("a", new[] { "A" }), ("b", new[] { "B" }), ("c", new[] { "C" }));
        answer = answer with
        {
            Steps = answer.Steps.Select(s => s with { FlowId = Main }).Append(new ArchStepNode("n1", "sub", "n1", "s", Anchors: new[] { At("N1") }, FlowId: Room)).ToList(),
            Flows = new[] { new ArchLevel1Flow(Main, "Main flow", IsMain: true), new ArchLevel1Flow(Room, "Retry") }
        };
        var theirs = ArchPatchReconciler.MergeLevel1(Expanded(), answer);
        Assert.Equal(new[] { "n1" }, theirs.Steps.Where(s => s.FlowId == Room).Select(s => s.Id));
    }

    [Fact]
    public void A_remap_takes_a_step_taken_in_with_Expand_with_into_the_room_step_again()
    {
        // a took in "play" (its anchor P is a's second); the model returns play as its own step again.
        var merged = ArchPatchReconciler.MergeLevel1(Expanded("A", "P"),
            Answer(("a", new[] { "A" }), ("play", new[] { "P" }), ("b", new[] { "B" }), ("c", new[] { "C" })));

        Assert.DoesNotContain(merged.Steps, s => s.Id == "play");
        Assert.Contains(merged.Steps.Single(s => s.Id == "a").SafeAnchors, x => x.SymbolPath == "P");
        // The answer's a → play → b is now a → b.
        Assert.Contains(merged.Edges, e => e.SourceStepId == "a" && e.TargetStepId == "b");
    }

    [Fact]
    public void Removing_a_room_deletes_it_its_steps_and_the_rooms_inside_and_keeps_its_step()
    {
        var graph = Expanded();
        graph = graph with
        {
            Steps = graph.Steps.Append(S("i1", Inner, "I1")).ToList(),
            Flows = graph.SafeFlows.Append(new ArchLevel1Flow(Inner, "Inner", ParentStepId: "r1")).ToList()
        };
        var record = new WorkspaceArchitectureRecord("ws", "C:/ws", new[] { new ArchSubsystemNode("sub", "Sub", "s", Array.Empty<string>(), "src") with { Level1Graph = graph } },
            Array.Empty<ArchSubsystemEdge>(), SelectedNodeIds: new[] { "r1", "b", ArchRoomPins.IdFor("sub", Room) });

        var next = ArchPatchReconciler.RemoveRoom(record, "sub", Room);
        var left = next.Subsystems.Single().Level1Graph!;

        Assert.Equal(new[] { "a", "b", "c" }, left.Steps.Select(s => s.Id));
        Assert.Equal(new[] { "e1", "e2" }, left.Edges.Select(e => e.Id));
        // One flow left: the map is no longer seen as rooms.
        Assert.Empty(left.SafeFlows);
        Assert.Equal(new[] { "b" }, next.SelectedNodeIds);
        // The lobby cannot be removed.
        Assert.Same(graph, ArchPatchReconciler.RemoveRoom(graph, Main));
    }

    [Fact]
    public void Removing_a_flow_map_unmaps_the_project_drops_its_pins_and_keeps_its_focus_and_the_other_projects()
    {
        var other = new ArchSubsystemNode("other", "Other", "s", Array.Empty<string>(), "src2") with
        {
            Level1Graph = new ArchLevel1Graph("other", new[] { new ArchStepNode("o1", "other", "o1", "s") }, Array.Empty<ArchStepEdge>())
        };
        var record = new WorkspaceArchitectureRecord("ws", "C:/ws",
            new[] { new ArchSubsystemNode("sub", "Sub", "s", Array.Empty<string>(), "src") with { Level1Graph = Expanded(), MapFocus = "the retry path" }, other },
            Array.Empty<ArchSubsystemEdge>(), SelectedNodeIds: new[] { "sub", "r1", ArchRoomPins.IdFor("sub", Room) });

        var next = ArchPatchReconciler.RemoveFlowMap(record, "sub");

        var sub = next.Subsystems.Single(s => s.Id == "sub");
        Assert.Null(sub.Level1Graph);
        Assert.Equal("the retry path", sub.MapFocus);
        Assert.Same(other, next.Subsystems.Single(s => s.Id == "other"));
        // The project's own pin stays; its steps' and rooms' pins go with the map.
        Assert.Equal(new[] { "sub" }, next.SelectedNodeIds);
        // An unmapped project: nothing to remove.
        Assert.Same(next, ArchPatchReconciler.RemoveFlowMap(next, "sub"));
    }
}
