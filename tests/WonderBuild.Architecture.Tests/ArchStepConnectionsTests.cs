using WonderBuild.Architecture;
using WonderBuild.Architecture.Level1;
using WonderBuild.Core.Ipc;

namespace WonderBuild.Architecture.Tests;

public sealed class ArchStepConnectionsTests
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

    private static readonly ArchLevel1Graph Flow = new("sub:core", new[]
    {
        Step("weave", "Weave map", "src/Map/MapGraph.cs", "MapGraph.Weave"),
        Step("rebuild", "Rebuild run", "src/Run/RunManager.cs", "RunManager.Rebuild"),
        Step("start", "Start run", "src/Run/RunManager.cs", "RunManager.Start")
    }, Array.Empty<ArchStepEdge>());

    private static ArchStepNode Step(string id, string title, string file, string symbol) =>
        new(id, "sub:core", title, "b", ArchStepKind.Step, new[] { new ArchAnchor(file, symbol, "method", "sig") });

    [Fact]
    public void Without_call_data_steps_list_the_types_they_use_and_who_uses_theirs()
    {
        var types = ArchStepConnections.IndexUniqueTypes(Outlines);

        var rebuild = ArchStepConnections.For(Flow, "rebuild", Outlines, types, exactCallEdges: null);
        Assert.False(rebuild.FromCalls);
        var uses = Assert.Single(rebuild.Outgoing);
        Assert.Equal(("MapGraph", "src/Map/MapGraph.cs", "weave", "Weave map"), (uses.Symbol, uses.File, uses.StepId, uses.StepTitle));

        var weave = ArchStepConnections.For(Flow, "weave", Outlines, types, exactCallEdges: null);
        var usedBy = Assert.Single(weave.Incoming);
        Assert.Equal(("rebuild", "src/Run/RunManager.cs"), (usedBy.StepId, usedBy.File));
        Assert.Empty(ArchStepConnections.For(Flow, "start", Outlines, types, null).Outgoing); // Start() uses nothing
    }

    [Fact]
    public void With_call_data_steps_list_exact_calls_both_ways_attributed_to_steps()
    {
        var calls = new[]
        {
            new ArchSymbolCallEdge("src/Run/RunManager.cs", "RunManager.Rebuild", "src/Map/MapGraph.cs", "MapGraph.Weave", 15),
            new ArchSymbolCallEdge("src/Run/RunManager.cs", "RunManager.Rebuild", "src/Run/RunManager.cs", "RunManager.Start", 16),
            new ArchSymbolCallEdge("src/Run/RunManager.cs", "RunManager.Rebuild", "src/Run/RunManager.cs", "RunManager.Rebuild", 17) // self
        };
        var types = ArchStepConnections.IndexUniqueTypes(Outlines);

        var rebuild = ArchStepConnections.For(Flow, "rebuild", Outlines, types, calls);
        Assert.True(rebuild.FromCalls);
        Assert.Equal(new[] { ("start", "RunManager.Start", 16), ("weave", "MapGraph.Weave", 15) },
            rebuild.Outgoing.Select(c => (c.StepId!, c.Symbol, c.Line)).OrderBy(c => c.Item1).ToArray());
        Assert.Empty(rebuild.Incoming);

        var weave = ArchStepConnections.For(Flow, "weave", Outlines, types, calls);
        Assert.Equal("Rebuild run", Assert.Single(weave.Incoming).StepTitle);
    }

    [Fact]
    public void With_call_data_steps_still_list_the_uncovered_code_they_use()
    {
        // Rebuild also takes a Clock, declared in a file no step anchors.
        var outlines = new Dictionary<string, FileSymbolOutline>(Outlines, StringComparer.OrdinalIgnoreCase)
        {
            ["src/Run/RunManager.cs"] = new("src/Run/RunManager.cs", new[]
            {
                new OutlineSymbol("RunManager", "class", 1, 60, new[]
                {
                    new OutlineSymbol("Start()", "method", 3, 10),
                    new OutlineSymbol("Rebuild(MapGraph graph, Clock clock)", "method", 12, 30)
                })
            }),
            ["src/Util/Clock.cs"] = new("src/Util/Clock.cs", new[] { new OutlineSymbol("Clock", "class", 1, 10) })
        };
        // As the editor really answers: only calls into this flow's own anchors.
        var calls = new[] { new ArchSymbolCallEdge("src/Run/RunManager.cs", "RunManager.Rebuild", "src/Map/MapGraph.cs", "MapGraph.Weave", 15) };

        var rebuild = ArchStepConnections.For(Flow, "rebuild", outlines, ArchStepConnections.IndexUniqueTypes(outlines), calls);

        Assert.True(rebuild.FromCalls);
        Assert.Equal(new[] { ("src/Map/MapGraph.cs", "MapGraph.Weave", (string?)"weave"), ("src/Util/Clock.cs", "Clock", null) },
            rebuild.Outgoing.Select(c => (c.File, c.Symbol, c.StepId)).ToArray());
        // The type use is not passed off as a call.
        Assert.Equal(new[] { false, true }, rebuild.Outgoing.Select(c => c.IsTypeUse).ToArray());
    }
}
