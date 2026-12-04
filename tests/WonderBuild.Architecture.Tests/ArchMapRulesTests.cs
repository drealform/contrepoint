using WonderBuild.Architecture;

using WonderBuild.Architecture.Level1;
namespace WonderBuild.Architecture.Tests;

/// <summary>The map's rules in one place: edge keys, the one entry point for map changes, the room-tree cache.</summary>
public sealed class ArchMapRulesTests
{
    private const string Main = "flow:sub:main", Room = "flow:sub:retry";

    private static ArchStepNode S(string id, string? flow = null) =>
        new(id, "sub", id, "s", Anchors: new[] { new ArchAnchor("a.cs", id.ToUpperInvariant(), "method", string.Empty) }, FlowId: flow);

    private static WorkspaceArchitectureRecord RecordWith(ArchLevel1Graph graph, params string[] pins) => new(
        "ws", "C:/Fake",
        new[] { new ArchSubsystemNode("sub", "Core", "Core", new[] { "src/**" }, "src", Level1Graph: graph) },
        Array.Empty<ArchSubsystemEdge>(),
        SelectedNodeIds: pins);

    [Theory]
    [InlineData("a->b", "a", "b", null)]
    [InlineData("a->b|error", "a", "b", "error")]
    [InlineData("step:x->step:y|normal", "step:x", "step:y", "normal")]
    public void Edge_keys_parse_pairs_and_branches(string key, string source, string target, string? branch)
    {
        Assert.True(ArchEdgeKeys.TryParse(key, out var s, out var t, out var b));
        Assert.Equal((source, target, branch), (s, t, b));
    }

    [Fact]
    public void Edge_keys_rewrite_their_ends_and_drop_a_pair_that_becomes_one_step()
    {
        string Rename(string id) => id == "b" ? "a" : id == "c" ? "z" : id;
        Assert.Equal("z->d|error", ArchEdgeKeys.Rewrite("c->d|error", Rename));
        Assert.Null(ArchEdgeKeys.Rewrite("a->b", Rename));
        Assert.Equal("not a key", ArchEdgeKeys.Rewrite("not a key", Rename));
        Assert.False(ArchEdgeKeys.TryParse("a->b->c", out _, out _, out _));
    }

    [Fact]
    public void A_map_change_normalizes_the_map_and_drops_pins_that_point_at_nothing()
    {
        var graph = new ArchLevel1Graph("sub",
            new[] { S("a", Main), S("b", Main), S("r1", Room), S("r2", Room) },
            new[] { new ArchStepEdge("e1", "a", "b"), new ArchStepEdge("e2", "r1", "r2") },
            Flows: new[] { new ArchLevel1Flow(Main, "Main flow", IsMain: true), new ArchLevel1Flow(Room, "Retry", ParentStepId: "a") });
        var record = RecordWith(graph, "b", "r1", ArchRoomPins.IdFor("sub", Room), "sub");

        // The room's steps go (by hand, not through RemoveRoom): one flow is left, so it is no longer a flow of its own.
        var next = ArchPatchReconciler.UpdateLevel1(record, "sub", g => g with
        {
            Steps = g.Steps.Where(s => s.FlowId != Room).ToList(),
            Edges = g.Edges.Where(e => e.SourceStepId != "r1").ToList()
        });

        var map = next.Subsystems.Single().Level1Graph!;
        Assert.Null(map.Flows);
        Assert.All(map.Steps, s => Assert.Null(s.FlowId));
        // The step pin of a gone step and the room pin of a gone room go; the others stay.
        Assert.Equal(new[] { "b", "sub" }, next.SelectedNodeIds);
        // Nothing changed: the same record.
        Assert.Same(record, ArchPatchReconciler.UpdateLevel1(record, "sub", g => g));
    }

    [Fact]
    public void Expand_with_a_neighbour_is_one_change_that_moves_its_pin_and_its_deleted_pairs_to_the_step()
    {
        var graph = new ArchLevel1Graph("sub",
            new[] { S("a"), S("b"), S("c") },
            new[] { new ArchStepEdge("e1", "a", "b") },
            RemovedEdgeKeys: new[] { "b->c", "c->b|error" });
        var record = RecordWith(graph, "b");
        var room = new ArchLevel1Graph("sub", new[] { S("x"), S("y"), S("z") }, new[] { new ArchStepEdge("i1", "x", "y"), new ArchStepEdge("i2", "y", "z") });

        var (next, roomId, gone) = ArchPatchReconciler.ExpandRoom(record, "sub", "a", "A", room, new[] { "b" });

        Assert.NotNull(roomId);
        Assert.False(gone);
        var map = next.Subsystems.Single().Level1Graph!;
        Assert.DoesNotContain(map.Steps, s => s.Id == "b");
        Assert.Equal(new[] { "a" }, next.SelectedNodeIds);
        Assert.Equal(new[] { "a->c", "c->a|error" }, map.RemovedEdgeKeys);
        Assert.Equal("a", map.SafeFlows.Single(f => f.Id == roomId).ParentStepId);
    }

    [Fact]
    public void Expand_with_an_answer_too_small_for_a_room_changes_nothing_not_even_the_neighbour()
    {
        var graph = new ArchLevel1Graph("sub", new[] { S("a"), S("b") }, new[] { new ArchStepEdge("e1", "a", "b") });
        var record = RecordWith(graph, "b");
        var room = new ArchLevel1Graph("sub", new[] { S("x"), S("y") }, new[] { new ArchStepEdge("i1", "x", "y") });

        var (next, roomId, gone) = ArchPatchReconciler.ExpandRoom(record, "sub", "a", "A", room, new[] { "b" });
        var (_, _, goneMissing) = ArchPatchReconciler.ExpandRoom(record, "sub", "missing", "M", room);

        Assert.Same(record, next);
        Assert.Null(roomId);
        Assert.False(gone);          // too few steps, not a deleted step
        Assert.True(goneMissing);
    }

    [Fact]
    public void A_maps_room_tree_is_built_once_per_map()
    {
        var graph = new ArchLevel1Graph("sub",
            new[] { S("a", Main), S("r1", Room) },
            Array.Empty<ArchStepEdge>(),
            Flows: new[] { new ArchLevel1Flow(Main, "Main flow", IsMain: true), new ArchLevel1Flow(Room, "Retry", ParentStepId: "a") });

        var tree = ArchRoomTree.From(graph);
        Assert.NotNull(tree);
        Assert.Same(tree, ArchRoomTree.From(graph));
        // Another map (a change makes a new record) gets its own.
        Assert.NotSame(tree, ArchRoomTree.From(graph with { Steps = graph.Steps.ToList() }));
        Assert.Null(ArchRoomTree.From(graph with { Flows = null, Steps = new[] { S("a") } }));
    }
}
