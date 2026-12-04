using WonderBuild.Architecture;
using WonderBuild.Presentation.Architecture;

namespace WonderBuild.Architecture.Tests;

/// <summary>Which flow a Map the rest or Map this area opens on, and which new step it selects.</summary>
public sealed class ArchLlmActionsNewFlowsTests
{
    private static ArchStepNode Step(string id, string? flow) => new($"step:{id}", "sub:core", id, id, FlowId: flow);

    private static readonly HashSet<string> Before = new(StringComparer.OrdinalIgnoreCase) { "step:a", "step:b" };

    [Fact]
    public void A_new_room_comes_before_a_mapped_flow_a_lone_step_joined()
    {
        // The lobby comes first in the graph; a lone new step joined it, and three new steps made a room.
        var graph = new ArchLevel1Graph("sub:core",
            new[] { Step("a", "f:main"), Step("b", "f:main"), Step("lone", "f:main"), Step("x", "f:new"), Step("y", "f:new"), Step("z", "f:new") },
            Array.Empty<ArchStepEdge>(),
            Flows: new[] { new ArchLevel1Flow("f:main", "Main", IsMain: true), new ArchLevel1Flow("f:new", "New") });

        var (flows, first) = ArchLlmActions.NewFlowsOf(graph, Before);

        Assert.Equal(new[] { "f:new", "f:main" }, flows.Select(f => f.Id));
        Assert.Equal("step:x", first);
    }

    [Fact]
    public void A_one_flow_map_has_no_new_flow_but_its_new_step_is_still_selected()
    {
        var graph = new ArchLevel1Graph("sub:core", new[] { Step("a", null), Step("b", null), Step("lone", null) }, Array.Empty<ArchStepEdge>());

        var (flows, first) = ArchLlmActions.NewFlowsOf(graph, Before);

        Assert.Empty(flows);
        Assert.Equal("step:lone", first);
    }
}
