namespace WonderBuild.Presentation.Tests;

public sealed class MutationBadgeFormatterTests
{
    // One badge per action: the glyph shows the target, the words the action, and deletes have their own glyphs.
    [Theory]
    [InlineData(MutationAction.CreateFile, "+ New file")]
    [InlineData(MutationAction.DeleteFile, "✕ Delete file")]
    [InlineData(MutationAction.ReplaceFile, "↻ Replace file")]
    [InlineData(MutationAction.InsertBefore, "↑ Insert before")]
    [InlineData(MutationAction.ReplaceSymbol, "☉ Replace symbol")]
    [InlineData(MutationAction.DeleteSymbol, "⊗ Delete symbol")]
    [InlineData(MutationAction.ReplaceBlock, "✂ Replace block")]
    [InlineData(MutationAction.DeleteBlock, "⌫ Delete block")]
    [InlineData(MutationAction.Manual, "✎ Manual")]
    public void FormatScopeBadge_NamesTheActionOnce(MutationAction action, string expected)
    {
        Assert.Equal(expected, MutationBadgeFormatter.FormatScopeBadge(action));
    }

    // File root (the graph only): a block or symbol change on the file itself; file actions and insert-before keep theirs.
    [Theory]
    [InlineData(MutationAction.ReplaceBlock, "▤ Replace at file root")]
    [InlineData(MutationAction.ReplaceSymbol, "▤ Replace at file root")]
    [InlineData(MutationAction.DeleteBlock, "▤ Delete at file root")]
    [InlineData(MutationAction.CreateFile, "+ New file")]
    [InlineData(MutationAction.InsertBefore, "↑ Insert before")]
    public void FormatScopeBadge_FileRoot_StillNamesTheAction(MutationAction action, string expected)
    {
        Assert.Equal(expected, MutationBadgeFormatter.FormatScopeBadge(action, showFileRoot: true));
    }

    [Theory]
    [InlineData(null, MutationAction.CreateFile, "[New File Creation]")]
    [InlineData("   \n   ", MutationAction.ReplaceBlock, "[Whole Target Scope]")]
    [InlineData("\r\n   public void Execute()  \r\n   { \r\n", MutationAction.ReplaceBlock, "public void Execute()")]
    public void FormatAnchorPreview_ReturnsFallbackOrFirstNonEmptyLine(string? anchor, MutationAction action, string expected)
    {
        Assert.Equal(expected, MutationBadgeFormatter.FormatAnchorPreview(anchor, action));
    }

    [Theory]
    [InlineData("line 1\nline 2", "line 1\nline 2")]
    [InlineData("line 1\nline 2\nline 3\nline 4", "line 1\nline 2... (+2 lines)")]
    public void FormatMultiLineAnchor_TrimsOrTruncatesWithCount(string anchor, string expected)
    {
        Assert.Equal(expected, MutationBadgeFormatter.FormatMultiLineAnchor(anchor, 2));
    }

    [Fact]
    public void FormatKindHelpers_CoverAllValuesAndNull()
    {
        Assert.Equal(string.Empty, MutationBadgeFormatter.FormatKindBadge(null));
        Assert.Equal(string.Empty, MutationBadgeFormatter.FormatKindLabel(null));
        Assert.Equal(string.Empty, MutationBadgeFormatter.FormatKindToolTip(null));
        Assert.False(string.IsNullOrWhiteSpace(MutationBadgeFormatter.KindColorHex(null)));

        Assert.Equal("⚹ Cf", MutationBadgeFormatter.FormatKindBadge(MutationKind.Config));

        var allKinds = Enum.GetValues<MutationKind>();
        var badges = allKinds.Select(k => MutationBadgeFormatter.FormatKindBadge(k)).ToArray();
        Assert.Equal(allKinds.Length, badges.Distinct().Count());
        Assert.Equal(allKinds.Length, badges.Select(b => b.Split(' ')[1]).Distinct().Count());

        foreach (var kind in allKinds)
        {
            Assert.False(string.IsNullOrWhiteSpace(MutationBadgeFormatter.FormatKindBadge(kind)));
            Assert.False(string.IsNullOrWhiteSpace(MutationBadgeFormatter.FormatKindLabel(kind)));
            Assert.Contains($"rank {(int)kind}/8", MutationBadgeFormatter.FormatKindToolTip(kind));
            Assert.StartsWith("#", MutationBadgeFormatter.KindColorHex(kind));
        }
    }
}
