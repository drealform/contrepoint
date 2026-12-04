using WonderBuild.Architecture;
using WonderBuild.Architecture.Staleness;
using WonderBuild.Core.Ipc;

namespace WonderBuild.Architecture.Tests;

/// <summary>L1-Lite reports a step's anchored code depending on another step's type, not whatever shares the file.</summary>
public sealed class ArchLevel1LiteDivergenceTests
{
    private static readonly Dictionary<string, FileSymbolOutline> Outlines = new(StringComparer.OrdinalIgnoreCase)
    {
        ["src/Map/MapGraph.cs"] = new("src/Map/MapGraph.cs", new[]
        {
            new OutlineSymbol("MapGraph", "class", 1, 40, new[] { new OutlineSymbol("Weave()", "method", 3, 20) })
        }),
        ["src/Run/RunManager.cs"] = new("src/Run/RunManager.cs", new[]
        {
            new OutlineSymbol("RunManager", "class", 1, 60, new[]
            {
                new OutlineSymbol("Start()", "method", 3, 10),
                new OutlineSymbol("Rebuild(MapGraph graph)", "method", 12, 30)
            })
        })
    };

    private static ArchStepNode Step(string id, string file, string symbol) =>
        new(id, "sub:core", id, "b", ArchStepKind.Step, new[] { new ArchAnchor(file, symbol, "method", "sig") });

    private static IReadOnlyList<ArchDivergenceEdge> Evaluate(params ArchStepEdge[] edges) =>
        ArchStalenessEvaluator.EvaluateLevel1Divergences(
            new ArchLevel1Graph("sub:core", new[]
            {
                Step("weave", "src/Map/MapGraph.cs", "MapGraph.Weave"),
                Step("start", "src/Run/RunManager.cs", "RunManager.Start"),
                Step("rebuild", "src/Run/RunManager.cs", "RunManager.Rebuild")
            }, edges),
            Outlines);

    [Fact]
    public void Only_the_step_whose_anchored_symbol_uses_the_type_diverges_not_every_step_in_the_file()
    {
        var divergence = Assert.Single(Evaluate());
        Assert.Equal(("rebuild", "weave"), (divergence.SourceNodeId, divergence.TargetNodeId));
        Assert.Equal("L1-Lite", divergence.Level);
    }

    [Fact]
    public void A_pair_the_flow_joins_in_either_direction_or_by_a_path_is_not_a_divergence()
    {
        Assert.Empty(Evaluate(new ArchStepEdge("e1", "weave", "rebuild")));                                        // reverse edge
        Assert.Empty(Evaluate(new ArchStepEdge("e1", "rebuild", "start"), new ArchStepEdge("e2", "start", "weave"))); // path
        Assert.Single(Evaluate(new ArchStepEdge("e1", "start", "weave")));                                         // unrelated edge
    }
}
