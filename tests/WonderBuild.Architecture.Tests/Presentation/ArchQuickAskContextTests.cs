using WonderBuild.Architecture;
using WonderBuild.Presentation.Architecture;

namespace WonderBuild.Architecture.Tests.Presentation;

/// <summary>What a Quick Ask on an architecture node outlines: the node's own code, never the whole scope.</summary>
public sealed class ArchQuickAskContextTests
{
    private static ArchAnchor Anchor(string file) => new(file, "T.M", "Method", "h");

    private static ArchStepNode Step(string id, params string[] files) =>
        new(id, "sub:a", id, "does " + id, Anchors: files.Select(Anchor).ToList());

    private static WorkspaceArchitectureRecord Record(params ArchSubsystemNode[] subs) =>
        new("ws", "C:/ws", subs, Array.Empty<ArchSubsystemEdge>());

    [Fact]
    public void An_unmapped_project_outlines_its_folders()
    {
        var sub = new ArchSubsystemNode("sub:a", "A", "The A project.", new[] { "src/A/**" }, "src/A");

        var ctx = ArchRecordQueries.BuildQuickAskContext(Record(sub), "sub:a")!;

        Assert.Empty(ctx.AnchoredFiles);
        Assert.Equal(new[] { "src/A/**" }, ctx.OutlinePatterns);
        Assert.Equal("Outline of its folders", ctx.OutlineHeading);
    }

    [Fact]
    public void A_mapped_project_sends_its_first_files_in_full_and_outlines_the_rest()
    {
        var steps = Enumerable.Range(1, 8).Select(i => Step($"s{i}", $"src/A/F{i}.cs")).ToList();
        var sub = new ArchSubsystemNode("sub:a", "A", "The A project.", new[] { "src/A/**" }, "src/A")
            with { Level1Graph = new ArchLevel1Graph("sub:a", steps, Array.Empty<ArchStepEdge>()) };

        var ctx = ArchRecordQueries.BuildQuickAskContext(Record(sub), "sub:a")!;

        Assert.Equal(ArchRecordQueries.QuickAskFullFiles, ctx.AnchoredFiles.Count);
        Assert.Equal(new[] { "src/A/F7.cs", "src/A/F8.cs" }, ctx.OutlinePatterns);
    }

    [Fact]
    public void A_step_outlines_its_neighbors_files_not_its_own()
    {
        var steps = new[] { Step("s1", "src/A/In.cs"), Step("s2", "src/A/Me.cs"), Step("s3", "src/A/Out.cs", "src/A/Me.cs"), Step("s4", "src/A/Far.cs") };
        var edges = new[] { new ArchStepEdge("e1", "s1", "s2"), new ArchStepEdge("e2", "s2", "s3"), new ArchStepEdge("e3", "s3", "s4") };
        var sub = new ArchSubsystemNode("sub:a", "A", "The A project.", new[] { "src/A/**" }, "src/A")
            with { Level1Graph = new ArchLevel1Graph("sub:a", steps, edges) };

        var ctx = ArchRecordQueries.BuildQuickAskContext(Record(sub), "s2")!;

        Assert.Equal(new[] { "src/A/Me.cs" }, ctx.AnchoredFiles);
        Assert.Equal(new[] { "src/A/In.cs", "src/A/Out.cs" }, ctx.OutlinePatterns);
        Assert.Equal("Outline of the neighboring steps' files", ctx.OutlineHeading);
    }
}
