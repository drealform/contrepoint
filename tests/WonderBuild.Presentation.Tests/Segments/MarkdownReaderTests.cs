using System.Collections.Generic;
using System.Linq;
using WonderBuild.Presentation.Segments;
using Xunit;

namespace WonderBuild.Presentation.Tests.Segments;

public sealed class MarkdownReaderTests
{
    [Theory]
    [InlineData("Use **bold** here", "Use |B:bold| here")]
    [InlineData("**Note:** text", "B:Note:| text")]
    [InlineData("an *italic* word", "an |I:italic| word")]
    [InlineData("***both***", "BI:both")]
    [InlineData("**a *nested* one**", "B:a |BI:nested|B: one")]
    [InlineData("run `dotnet build` now", "run |C:dotnet build| now")]
    [InlineData("**`Foo.cs`** is bold code", "BC:Foo.cs| is bold code")]
    [InlineData("**.NET 10** and (**x**)", "B:.NET 10| and (|B:x|)")]
    [InlineData("**Yes**/**No**", "B:Yes|/|B:No")]
    [InlineData("これは**太字**です", "これは|B:太字|です")]
    [InlineData("pass **kwargs and **bold**", "pass **kwargs and |B:bold")]
    [InlineData("`` `a` ``", "C:`a`")]
    public void Pairs_that_hug_their_words_are_styled(string line, string expected) => Assert.Equal(expected, Show(line));

    [Theory]
    [InlineData("2 ** 3")]
    [InlineData("2**3**4")]
    [InlineData("def f(*args, **kwargs): return g(*args, **kwargs)")]
    [InlineData("{**a, **b}")]
    [InlineData("{**a,**b}")]
    [InlineData("src/**/*.cs and tests/**/*.cs")]
    [InlineData("**/*.cs and **/*.ts")]
    [InlineData("**/*.cs,**/*.ts")]
    [InlineData("**/bin/** and **/obj/**")]
    [InlineData("*.cs and *.ts")]
    [InlineData("*.cs|*.ts")]
    [InlineData("int *a, *b;")]
    [InlineData("T *a = *b;")]
    [InlineData("a * b * c")]
    [InlineData("SELECT * FROM t")]
    [InlineData("/** a comment */")]
    [InlineData("C:\\*.log and C:\\*.txt")]
    [InlineData("__init__ and _private_ and snake_case_name")]
    [InlineData("a lone ` backtick")]
    [InlineData("still **writing")]
    [InlineData("a **** b")]
    [InlineData("handlers[i](x) and [not a link]")]
    [InlineData("![picture](a/b.png)")]
    [InlineData("#region Fields")]
    [InlineData("#1 is C#")]
    [InlineData(">>> x = 1")]
    [InlineData(">= 3")]
    [InlineData("-5 degrees")]
    [InlineData("+ added line")]
    [InlineData("    indented")]
    [InlineData("<b>html</b>")]
    public void What_is_not_surely_Markdown_stays_as_written(string line)
    {
        var block = Assert.Single(MarkdownReader.ReadAll(line));
        Assert.Equal(MarkdownBlockKind.Text, block.Kind);
        Assert.Equal(line, string.Concat(block.Runs.Select(run => run.Text)));
        Assert.All(block.Runs, run => Assert.Equal(MarkdownStyle.None, run.Style));
    }

    [Theory]
    [InlineData("`2 ** 3 ** 4`", "C:2 ** 3 ** 4")]
    [InlineData("`**a**` and **b**", "C:**a**| and |B:b")]
    public void Stars_inside_code_are_code(string line, string expected) => Assert.Equal(expected, Show(line));

    [Theory]
    [InlineData("see [the docs](https://a.b/c_(d)) now", "see |the docs|A: (https://a.b/c_(d))| now")]
    [InlineData("[Foo.cs](src/Foo.cs)", "Foo.cs|A: (src/Foo.cs)")]
    [InlineData("[https://a.b](https://a.b)", "A:https://a.b")]
    public void A_link_shows_its_address(string line, string expected) => Assert.Equal(expected, Show(line));

    [Fact]
    public void Lists_nest_and_keep_their_numbers()
    {
        var blocks = MarkdownReader.ReadAll("1. one\n   - inner\n     more\n\n2. two\n- [ ] open\n- [x] done\n3. [X] both");
        Assert.Equal(["0 1. one", "1 • inner\nmore", "0 2. two", "0 ☐ open", "0 ☑ done", "0 3. ☑ both"],
            blocks.Select(b => $"{b.Level} {b.Marker} {Text(b)}"));
        Assert.All(blocks, b => Assert.Equal(MarkdownBlockKind.Item, b.Kind));
        Assert.Equal([false, false, true, false, false, false], blocks.Select(b => b.HasGapBefore));
    }

    [Fact]
    public void A_paragraph_of_an_item_stays_under_it()
    {
        var blocks = MarkdownReader.ReadAll("1. one\n\n   more of it\n\nafter");
        Assert.Equal([(MarkdownBlockKind.Item, "1.", "one"), (MarkdownBlockKind.Item, "  ", "more of it"), (MarkdownBlockKind.Text, "", "after")],
            blocks.Select(b => (b.Kind, b.Marker, Text(b))));
    }

    [Fact]
    public void Headings_quotes_dividers_and_line_breaks()
    {
        var blocks = MarkdownReader.ReadAll("## A *title*\nfirst\nsecond\n\n> said\n> again\n> > deeper\n\n---\nend");
        Assert.Equal(
            [(MarkdownBlockKind.Heading, 2, "A title"), (MarkdownBlockKind.Text, 0, "first\nsecond"), (MarkdownBlockKind.Quote, 0, "said\nagain"),
             (MarkdownBlockKind.Quote, 1, "deeper"), (MarkdownBlockKind.Divider, 0, ""), (MarkdownBlockKind.Text, 0, "end")],
            blocks.Select(b => (b.Kind, b.Level, Text(b))));
    }

    [Fact]
    public void A_table_becomes_aligned_columns()
    {
        var table = Assert.Single(MarkdownReader.ReadAll("| Name | **Size** |\n|:--|--:|\n| `a|b` | 5 |\n| x \\| y | 1000 |\n| 漢 | |"));
        Assert.Equal(MarkdownBlockKind.Table, table.Kind);
        Assert.Equal("Name  │ Size\n──────┼─────\na|b   │    5\nx | y │ 1000\n漢    │", table.Table!.ToText());
    }

    [Theory]
    [InlineData("a | b\nc | d")]
    [InlineData("| a | b |\n|---|")]
    [InlineData("if (a || b)\n---|---|---|---")]
    public void Pipes_without_a_matching_rule_under_them_are_text(string text)
    {
        var block = Assert.Single(MarkdownReader.ReadAll(text));
        Assert.Equal(MarkdownBlockKind.Text, block.Kind);
        Assert.Equal(text, Text(block));
    }

    [Fact]
    public void A_row_with_more_cells_than_the_header_loses_none()
    {
        var table = Assert.Single(MarkdownReader.ReadAll("a | b\n---|---\n1 | 2 | 3"));
        Assert.Contains("3", table.Table!.ToText());
    }

    [Fact]
    public void A_narrow_view_wraps_long_cells_or_gives_up()
    {
        var table = Assert.Single(MarkdownReader.ReadAll("| Kind | What |\n|---|---|\n| one | some longer words here |")).Table!;
        var lines = table.ToLines(20, WonderBuild.Brain.Terminal.Term.WrapWords)!;
        Assert.All(lines, line => Assert.True(TextColumns.Width(line) <= 20, line));
        Assert.Equal(["Kind │ What", "─────┼──────────────", "one  │ some longer", "     │ words here"], lines);
        Assert.Null(table.ToLines(10, WonderBuild.Brain.Terminal.Term.WrapWords));
    }

    [Fact]
    public void Code_is_left_alone_and_an_open_fence_runs_to_the_end()
    {
        var blocks = MarkdownReader.ReadAll("text\n```cs\n# **x**\n\n| a |\n```\nmid\n```\nopen");
        Assert.Equal([MarkdownBlockKind.Text, MarkdownBlockKind.Fence, MarkdownBlockKind.Code, MarkdownBlockKind.Fence,
            MarkdownBlockKind.Text, MarkdownBlockKind.Fence, MarkdownBlockKind.Code], blocks.Select(b => b.Kind));
        Assert.Equal("# **x**\n\n| a |", blocks[2].Text);
    }

    [Fact]
    public void An_answer_read_in_parts_gives_the_same_lines_as_read_whole()
    {
        const string Answer = "# Title\n\n1. one\n   - inner\n\n| a | b |\n|---|---|\n| 1 | 2 |\n| 3 | 4 |\n\n```\ncode\n\n  more\n```\nend | of it\n";
        var reader = new MarkdownReader();
        var parts = new List<MarkdownBlock>();
        foreach (string line in Answer.Split('\n').SkipLast(1)) parts.AddRange(reader.Read(line + "\n", isEnd: false));
        Assert.DoesNotContain(parts, b => Text(b).Contains("end"));
        parts.AddRange(reader.Read(string.Empty, isEnd: true));

        static IEnumerable<string> Lines(IEnumerable<MarkdownBlock> blocks) =>
            blocks.SelectMany(b => $"{b.Text}{Text(b)}".Split('\n').Select(line => $"{b.Kind} {b.Level} {b.Marker} {line}"));
        Assert.Equal(Lines(MarkdownReader.ReadAll(Answer)), Lines(parts));
        Assert.Single(parts, b => b.Kind == MarkdownBlockKind.Table);
    }

    [Fact]
    public void Read_aloud_leaves_the_signs_out()
    {
        Assert.Equal("Title\n\nUse bold and code, see docs.\n2. second\nopen\n\na, b.\n1, 2.",
            MarkdownReader.ToSpokenText("## Title\n\nUse **bold** and `code`, see [docs](https://a.b).\n2. second\n- [ ] open\n\n| a | b |\n|---|---|\n| 1 | 2 |"));
    }

    private static string Show(string line) => string.Join("|", Assert.Single(MarkdownReader.ReadAll(line)).Runs.Select(run => Sign(run.Style) + run.Text));

    private static string Sign(MarkdownStyle style)
    {
        string sign = (style.HasFlag(MarkdownStyle.Bold) ? "B" : "") + (style.HasFlag(MarkdownStyle.Italic) ? "I" : "")
            + (style.HasFlag(MarkdownStyle.Code) ? "C" : "") + (style.HasFlag(MarkdownStyle.Address) ? "A" : "");
        return sign.Length == 0 ? sign : sign + ":";
    }

    private static string Text(MarkdownBlock block) => string.Concat(block.Runs.Select(run => run.Text));
}
