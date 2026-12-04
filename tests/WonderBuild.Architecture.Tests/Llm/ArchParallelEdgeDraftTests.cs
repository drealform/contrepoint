using WonderBuild.Architecture;
using WonderBuild.Architecture.Llm;
using WonderBuild.Core.Ipc;

namespace WonderBuild.Architecture.Tests.Llm;

/// <summary>An edge the model flags runsInParallel reaches the graph as <see cref="ArchStepEdge.IsParallel"/>; one without the flag stays false.</summary>
public sealed class ArchParallelEdgeDraftTests
{
    [Fact]
    public void RunsInParallel_IsParsed_AndKeptByTheValidator()
    {
        const string reply = """
            {"steps":[
                {"id":"step:a","title":"Save","behaviorSummary":"saves","kind":"Step","anchors":[{"relativeFilePath":"src/A.cs","symbolPath":"A.Save"}]},
                {"id":"step:b","title":"Index","behaviorSummary":"indexes","kind":"Step","anchors":[{"relativeFilePath":"src/A.cs","symbolPath":"A.Index"}]},
                {"id":"step:c","title":"Report","behaviorSummary":"reports","kind":"Step","anchors":[{"relativeFilePath":"src/A.cs","symbolPath":"A.Report"}]}],
             "edges":[
                {"sourceStepId":"step:a","targetStepId":"step:b","conditionLabel":"fire-and-forget","runsInParallel":true},
                {"sourceStepId":"step:a","targetStepId":"step:c"}]}
            """;
        var (draft, error) = ArchLevel1ExtractionService.ParseDraft(reply);
        Assert.Null(error);

        var map = new WorkspaceSymbolMapPayload(new[]
        {
            new FileSymbolOutline("src/A.cs", new[]
            {
                new OutlineSymbol("A", "class", 1, 12, new[]
                {
                    new OutlineSymbol("Save", "method", 2, 4), new OutlineSymbol("Index", "method", 5, 7), new OutlineSymbol("Report", "method", 8, 10)
                })
            })
        });
        var result = ArchAnchorValidator.ValidateAndBuild("sub:core", draft!, map, new[] { "src/A.cs" }, "abc1234", "main", _ => null);

        var parallel = Assert.Single(result.Graph.Edges, e => e.TargetStepId == "step:b");
        Assert.True(parallel.IsParallel);
        Assert.Equal("fire-and-forget", parallel.ConditionLabel);
        Assert.False(Assert.Single(result.Graph.Edges, e => e.TargetStepId == "step:c").IsParallel);
    }

    [Fact]
    public void DisplayLabel_LeadsWithTheParallelMark_OnlyForAParallelEdge()
    {
        Assert.Equal("on save", ArchStepEdge.DisplayLabelOf("on save", isParallel: false));
        Assert.Equal(string.Empty, ArchStepEdge.DisplayLabelOf(null, isParallel: false));
        Assert.Equal($"{ArchStepEdge.ParallelMark} on save", ArchStepEdge.DisplayLabelOf("on save", isParallel: true));
        Assert.Equal(ArchStepEdge.ParallelMark, ArchStepEdge.DisplayLabelOf(" ", isParallel: true));
    }
}
