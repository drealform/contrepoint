using WonderBuild.Architecture;

using WonderBuild.Architecture.Level1;
namespace WonderBuild.Architecture.Tests;

/// <summary>The rooms of a multi-flow Level 1 graph: which flow is the lobby, which step enters each room, which rooms stand alone.</summary>
public sealed class ArchRoomTreeTests
{
    private static ArchStepNode Step(string id, string flow) => new($"step:{id}", "sub:core", id, id, FlowId: flow);
    private static ArchStepEdge Edge(string from, string to) => new($"e:{from}-{to}", $"step:{from}", $"step:{to}");

    private static ArchLevel1Graph Graph(IEnumerable<ArchStepNode> steps, IEnumerable<ArchStepEdge> edges, params ArchLevel1Flow[] flows) =>
        new("sub:core", steps.ToList(), edges.ToList(), Flows: flows);

    [Fact]
    public void A_graph_of_one_flow_has_no_rooms()
    {
        var graph = Graph(new[] { Step("a", "f:one") }, Array.Empty<ArchStepEdge>(), new ArchLevel1Flow("f:one", "One"), new ArchLevel1Flow("f:two", "Two"));
        Assert.Null(ArchRoomTree.From(graph));
        Assert.Null(ArchRoomTree.From(null));
    }

    [Fact]
    public void The_lobby_is_the_flow_handing_over_to_most_and_rooms_hang_from_the_step_with_most_hand_overs()
    {
        // "side" is listed first but only receives; "main" hands over to side twice from m2 and once from m1, and to deep.
        var graph = Graph(
            new[] { Step("s1", "f:side"), Step("s2", "f:side"), Step("m1", "f:main"), Step("m2", "f:main"), Step("d1", "f:deep"), Step("x1", "f:alone") },
            new[] { Edge("m1", "m2"), Edge("m1", "s1"), Edge("m2", "s1"), Edge("m2", "s2"), Edge("s2", "d1"), Edge("s1", "s2") },
            new ArchLevel1Flow("f:side", "Side"), new ArchLevel1Flow("f:main", "Main"), new ArchLevel1Flow("f:deep", "Deep"), new ArchLevel1Flow("f:alone", "Alone"));

        var tree = ArchRoomTree.From(graph)!;

        Assert.Equal("f:main", tree.Main.FlowId);
        var side = tree.Find("f:side")!;
        Assert.Equal("step:m2", side.ParentStepId);
        Assert.Equal("f:main", side.ParentFlowId);
        Assert.Equal(1, side.Depth);
        var deep = tree.Find("f:deep")!;
        Assert.Equal("step:s2", deep.ParentStepId);
        Assert.Equal(2, deep.Depth);
        Assert.Equal(new[] { "f:alone" }, tree.TopLevelRooms.Select(r => r.FlowId));
        Assert.Equal(new[] { "f:main", "f:side", "f:deep", "f:alone" }, tree.Rooms.Select(r => r.FlowId));
        Assert.Equal(new[] { "Main", "Side", "Deep" }, tree.PathTo("f:deep").Select(r => r.Title));
        Assert.Equal(new[] { "Main", "Alone" }, tree.PathTo("f:alone").Select(r => r.Title));
    }

    [Fact]
    public void Stored_main_and_parent_win_over_the_derived_ones()
    {
        var graph = Graph(
            new[] { Step("a1", "f:a"), Step("a2", "f:a"), Step("b1", "f:b"), Step("c1", "f:c") },
            new[] { Edge("a1", "b1"), Edge("a2", "c1") },
            new ArchLevel1Flow("f:a", "A"),
            new ArchLevel1Flow("f:b", "B", IsMain: true),
            new ArchLevel1Flow("f:c", "C", ParentStepId: "step:b1"));

        var tree = ArchRoomTree.From(graph)!;

        Assert.Equal("f:b", tree.Main.FlowId);
        Assert.Equal("step:b1", tree.Find("f:c")!.ParentStepId);
        // A hands over to B (the lobby) only: nothing enters it, so it stands alone.
        Assert.Null(tree.Find("f:a")!.ParentFlowId);
    }

    [Fact]
    public void Steps_in_no_flow_are_the_lobbys_and_a_stored_parent_cycle_cannot_hang_rooms_in_the_air()
    {
        var graph = Graph(
            new[] { Step("m1", "f:main"), new ArchStepNode("step:loose", "sub:core", "loose", "l"), Step("x1", "f:x"), Step("y1", "f:y") },
            new[] { Edge("m1", "x1") },
            new ArchLevel1Flow("f:main", "Main"),
            new ArchLevel1Flow("f:x", "X"),
            new ArchLevel1Flow("f:y", "Y", ParentStepId: "step:y1"));   // its own step: ignored

        var tree = ArchRoomTree.From(graph)!;

        Assert.Equal("f:main", tree.RoomOfStep("step:loose")!.FlowId);
        Assert.Equal(2, tree.Main.StepCount);
        Assert.Contains("step:loose", tree.StepIdsOf("f:main"));
        Assert.Null(tree.Find("f:y")!.ParentFlowId);
        Assert.Equal(1, tree.Find("f:y")!.Depth);
    }
}
