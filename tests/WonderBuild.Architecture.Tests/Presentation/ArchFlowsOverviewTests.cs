using WonderBuild.Architecture;
using WonderBuild.Architecture.Staleness;
using WonderBuild.Presentation.Architecture;
using WonderBuild.Presentation.Architecture.Graph;
using WonderBuild.Presentation.Staging.ViewModels.Graph;

namespace WonderBuild.Architecture.Tests.Presentation;

/// <summary>The hand-over arrows of the Flows overview (<see cref="ArchGraphProjector.ProjectFlowsOverview"/>).</summary>
public sealed class ArchFlowsOverviewTests
{
    private static readonly ArchEvaluationReport NoReport =
        new(true, new Dictionary<string, ArchSubsystemStalenessResult>(), Array.Empty<ArchDivergenceEdge>());

    /// <summary>Two flows of two steps each; <paramref name="handOvers"/> are (from step, to step) pairs.</summary>
    private static StagingGraph Overview(params (string From, string To)[] handOvers)
    {
        var steps = new List<ArchStepNode>();
        var edges = new List<ArchStepEdge>();
        foreach (var flow in new[] { "a", "b" })
        {
            steps.Add(new ArchStepNode($"step:{flow}0", "sub:x", $"{flow} 0", "s", FlowId: $"flow:{flow}"));
            steps.Add(new ArchStepNode($"step:{flow}1", "sub:x", $"{flow} 1", "s", FlowId: $"flow:{flow}"));
            edges.Add(new ArchStepEdge($"e:{flow}", $"step:{flow}0", $"step:{flow}1", "ok"));
        }
        int i = 0;
        foreach (var (from, to) in handOvers) edges.Add(new ArchStepEdge($"h:{i++}", from, to, "hand over"));
        var graph = new ArchLevel1Graph("sub:x", steps, edges,
            Flows: new[] { new ArchLevel1Flow("flow:a", "A", IsMain: true), new ArchLevel1Flow("flow:b", "B") });
        var sub = new ArchSubsystemNode("sub:x", "X", "", Array.Empty<string>(), "src/X", Level1Graph: graph);
        return ArchGraphProjector.ProjectFlowsOverview(sub, NoReport, _ => { });
    }

    private static (string From, string To, string Label) Arrow(StagingGraph graph)
    {
        var edge = Assert.Single(graph.Edges.OfType<StagingEdge>());
        return (((ArchFlowCardVertex)edge.Source).Title, ((ArchFlowCardVertex)edge.Target).Title, edge.ConditionLabel);
    }

    [Fact]
    public void Hand_overs_both_ways_are_one_arrow_the_way_most_go()
    {
        Assert.Equal(("B", "A", "3 hand-overs · 2 back"),
            Arrow(Overview(("step:a1", "step:b0"), ("step:a0", "step:b1"), ("step:b1", "step:a0"), ("step:b0", "step:a1"), ("step:b1", "step:a1"))));
    }

    [Fact]
    public void A_tie_points_from_the_earlier_room_and_one_way_has_no_back_count()
    {
        Assert.Equal(("A", "B", "1 hand-over · 1 back"), Arrow(Overview(("step:b1", "step:a0"), ("step:a1", "step:b0"))));
        Assert.Equal(("B", "A", "2 hand-overs"), Arrow(Overview(("step:b1", "step:a0"), ("step:b0", "step:a0"))));
    }
}
