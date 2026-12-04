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
}
