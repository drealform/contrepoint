using System.Linq;
using WonderBuild.Presentation.Common;
using Xunit;

namespace WonderBuild.Presentation.Tests;

/// <summary>Inspect's Before/After compares the anchor with the new code as a diff tool does: lines, then words.</summary>
public sealed class TextDiffTests
{
    private static string[] Words(DiffLine line) => line.Changes.Select(s => line.Text.Substring(s.Start, s.Length)).ToArray();

    [Fact]
    public void A_reworded_line_marks_only_the_words_that_changed_on_each_side()
    {
        var diff = TextDiff.Compare(
            "/// <summary>Gets the broker's address; only with a real broker.</summary>",
            "/// <summary>Gets the Kafka broker's bootstrap address when running against a real broker.</summary>");

        var before = Assert.Single(diff.Before);
        var after = Assert.Single(diff.After);
        Assert.Equal(DiffLineKind.Changed, before.Kind);
        Assert.Equal(DiffLineKind.Changed, after.Kind);
        Assert.Equal(new[] { "; only with" }, Words(before));
        Assert.Equal(new[] { "Kafka", "bootstrap", "when running against" }, Words(after));
    }

    [Fact]
    public void Indentation_alone_is_no_change()
    {
        var diff = TextDiff.Compare("    if (x)\n        Run();", "if (x)\n\tRun();\n");

        Assert.False(diff.HasChanges);
        Assert.All(diff.After, l => Assert.Equal(DiffLineKind.Same, l.Kind));
    }

    [Fact]
    public void Added_and_removed_lines_sit_beside_fillers_so_the_sides_stay_aligned()
    {
        var diff = TextDiff.Compare("a();\nold();\nc();", "a();\nc();\nnew1();\nnew2();");

        Assert.Equal(diff.Before.Count, diff.After.Count);
        Assert.Equal(
            new[] { DiffLineKind.Same, DiffLineKind.Removed, DiffLineKind.Same, DiffLineKind.Filler, DiffLineKind.Filler },
            diff.Before.Select(l => l.Kind));
        Assert.Equal(
            new[] { DiffLineKind.Same, DiffLineKind.Filler, DiffLineKind.Same, DiffLineKind.Added, DiffLineKind.Added },
            diff.After.Select(l => l.Kind));
        Assert.Equal("a();\n\nc();\nnew1();\nnew2();", SideBySideDiff.TextOf(diff.After));
    }

    [Fact]
    public void A_deleted_block_is_all_removed()
    {
        var diff = TextDiff.Compare("Log(x);\nLog(y);", string.Empty);

        Assert.All(diff.Before, l => Assert.Equal(DiffLineKind.Removed, l.Kind));
        Assert.All(diff.After, l => Assert.Equal(DiffLineKind.Filler, l.Kind));
    }

    [Fact]
    public void A_changed_line_inside_a_block_is_paired_with_its_new_version()
    {
        var diff = TextDiff.Compare("var a = 1;\nvar b = 2;\nreturn a;", "var a = 1;\nvar b = 3;\nreturn a;");

        Assert.Equal(DiffLineKind.Changed, diff.Before[1].Kind);
        Assert.Equal(new[] { "2" }, Words(diff.Before[1]));
        Assert.Equal(new[] { "3" }, Words(diff.After[1]));
        Assert.Equal(DiffLineKind.Same, diff.After[2].Kind);
    }
}
