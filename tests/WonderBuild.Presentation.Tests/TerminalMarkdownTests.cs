using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using WonderBuild.Brain.Terminal;
using WonderBuild.Presentation.Segments;
using Xunit;

namespace WonderBuild.Presentation.Tests;

public sealed class TerminalMarkdownTests
{
    [Fact]
    public void Code_keeps_its_stars_and_a_region_its_sign()
    {
        Assert.Equal(["use a ** b ** c", "#region Fields"], Rows("use `a ** b ** c`\n#region Fields"));
    }

    [Fact]
    public void Every_wrapped_row_carries_its_own_colour()
    {
        var rows = MarkdownReader.ReadAll("**one two three four**").SelectMany(b => MarkdownRows.Of(b, 10)).ToList();
        Assert.True(rows.Count > 1);
        Assert.All(rows, row =>
        {
            Assert.StartsWith(Term.Bold, row);
            Assert.EndsWith(Term.Reset, row);
        });
    }

    [Fact]
    public void Items_wrap_under_their_text_and_nest()
    {
        Assert.Equal(["12. one two", "    three", "   • four"], Rows("12. one two three\n    - four", 12));
        Assert.Equal(["    kept in"], Rows("text\n    kept in").Skip(1));
    }

    [Fact]
    public void Quotes_dividers_gaps_and_tables()
    {
        Assert.Equal(["│ said", "", "──────────", "a │ b", "──┼──", "1 │ 2"], Rows("> said\n\n---\n|a|b|\n|-|-|\n|1|2|", 10));
        Assert.Equal(["|aaaaaaaaa|b", "bbbbbbbb|"], Rows("|aaaaaaaaa|bbbbbbbbb|\n|-|-|", 12).Take(2));
    }

    private static List<string> Rows(string answer, int width = 40) =>
        MarkdownReader.ReadAll(answer).SelectMany(b => MarkdownRows.Of(b, width)).Select(row => Regex.Replace(row, "\x1b\\[[0-9;]*m", "")).ToList();
}
