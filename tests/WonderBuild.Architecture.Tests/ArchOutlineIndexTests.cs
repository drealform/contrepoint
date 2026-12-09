using WonderBuild.Architecture.Anchors;
using WonderBuild.Architecture.Llm;
using WonderBuild.Core.Ipc;

namespace WonderBuild.Architecture.Tests;

/// <summary>The one file-to-outline lookup of a symbol map, and the rule it keeps for a path two roots hold.</summary>
public sealed class ArchOutlineIndexTests
{
    private static FileSymbolOutline Engine(string path, int runStartsAt) => new(path, new[]
    {
        new OutlineSymbol("Engine", "class", 1, 40, new[] { new OutlineSymbol("Run()", "method", runStartsAt, runStartsAt + 5) })
    });

    private static int RunStart(FileSymbolOutline outline) => outline.Symbols[0].Children![0].StartLine;

    [Fact]
    public void Outlines_are_found_by_relative_path_whatever_the_case_or_separators()
    {
        var map = new WorkspaceSymbolMapPayload(new[] { Engine(@"C:\Repo\src\Core\Engine.cs", 3) }, WorkspaceRoot: "C:/Repo");

        var index = ArchOutlineIndex.For(map);

        Assert.Single(index);
        Assert.True(index.ContainsKey("src/Core/Engine.cs"));
        Assert.True(index.ContainsKey("SRC/core/engine.cs"));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void A_path_two_roots_hold_keeps_the_first_roots_outline_whatever_order_the_editor_lists_them(bool secondRootListedFirst)
    {
        var first = Engine("C:/RepoA/src/Core/Engine.cs", 3);
        var second = Engine("C:/RepoB/src/Core/Engine.cs", 20);
        var map = new WorkspaceSymbolMapPayload(
            secondRootListedFirst ? new[] { second, first } : new[] { first, second },
            WorkspaceRoot: "C:/RepoA",
            WorkspaceRoots: new[] { "C:/RepoA", "C:/RepoB" });

        Assert.Equal(3, RunStart(ArchOutlineIndex.For(map)["src/Core/Engine.cs"]));
    }

    [Fact]
    public void A_path_listed_twice_under_one_root_keeps_its_first_outline()
    {
        var map = new WorkspaceSymbolMapPayload(
            new[] { Engine("src/Core/Engine.cs", 3), Engine("src/Core/Engine.cs", 20) }, WorkspaceRoot: "C:/Repo");

        Assert.Equal(3, RunStart(ArchOutlineIndex.For(map)["src/Core/Engine.cs"]));
    }

    [Fact]
    public void The_index_is_built_once_per_map_and_is_empty_without_one()
    {
        var map = new WorkspaceSymbolMapPayload(new[] { Engine("src/Core/Engine.cs", 3) }, WorkspaceRoot: "C:/Repo");

        Assert.Same(ArchOutlineIndex.For(map), ArchOutlineIndex.For(map));
        // A copy is another map: equal content, its own index.
        Assert.NotSame(ArchOutlineIndex.For(map), ArchOutlineIndex.For(map with { }));
        Assert.Empty(ArchOutlineIndex.For(null));
    }

    // The text of a path two roots hold is read from the first root; the anchor's lines must come from that root's outline.
    [Fact]
    public void An_anchor_in_a_path_two_roots_hold_is_stamped_from_the_first_roots_outline()
    {
        var map = new WorkspaceSymbolMapPayload(
            new[] { Engine("C:/RepoA/src/Core/Engine.cs", 3), Engine("C:/RepoB/src/Core/Engine.cs", 20) },
            WorkspaceRoot: "C:/RepoA",
            WorkspaceRoots: new[] { "C:/RepoA", "C:/RepoB" });
        var draft = new ArchLevel1Draft(
            new[]
            {
                new ArchStepDraft("step:run", "Run", "Runs.", "Step", new[] { new ArchAnchorDraft("src/Core/Engine.cs", "Engine.Run") })
            },
            Array.Empty<ArchStepEdgeDraft>());

        var result = ArchAnchorValidator.ValidateAndBuild("sub:core", draft, map, new[] { "src/Core/Engine.cs" }, fileTextProvider: _ => null);

        Assert.Equal(3, result.Graph.Steps.Single().SafeAnchors.Single().LastKnownStartLine);
    }
}
