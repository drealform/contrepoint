using System.Text;
using WonderBuild.Hands.Host.Editor;
using WonderBuild.Hands.Host.Locator;
using WonderBuild.Hands.Host.Rpc;
using Xunit;

namespace WonderBuild.Hands.Host.Tests;

/// <summary>
/// The host's anchor search (CoreLocator.FindAnchor and HasAnchor, the C# core's findNormalizedAnchorRange) on fixed
/// cases at the edges (line endings, fences, quotes, non-ASCII whitespace and case). Each expected range is the one the
/// TypeScript core gave (locator/findAnchor, read from it before it was removed). The seeded random documents and
/// anchors this file also checked against the core are frozen in the oracle fixtures: Fixtures/locator.json.gz, the
/// "anchor" probes, which <see cref="Core.Oracle.OracleReplayTests"/> asks of CoreLocator.FindAnchor too.
/// </summary>
public sealed class AnchorSearchTests
{
    private static readonly CoreLocator Locator = new();

    private static OpenDocument Doc(string text) => new("C:/w/File.cs", text, 1, "csharp", false);

    /// <summary>The host's answers against the core's: its range ("line:character-line:character"), or null when absent.</summary>
    private static void Check(string text, string anchor, string? expected)
    {
        string where = $"text={Show(text)} anchor={Show(anchor)}";
        var found = Locator.FindAnchor(Doc(text), anchor);
        string? actual = found is { } r ? $"{r.Start.Line}:{r.Start.Character}-{r.End.Line}:{r.End.Character}" : null;
        Assert.True(actual == expected, $"FindAnchor {actual ?? "null"} but core {expected ?? "null"}: {where}");
        Assert.True(Locator.HasAnchor(Doc(text), anchor) == (expected != null), $"HasAnchor but core {expected ?? "null"}: {where}");
    }

    private static string Show(string s)
    {
        var b = new StringBuilder("\"");
        foreach (char c in s.Length > 300 ? s.Substring(0, 300) + "..." : s)
        {
            if (c is >= ' ' and < (char)0x7F && c != '\\' && c != '"') b.Append(c);
            else b.Append($"\\u{(int)c:X4}");
        }
        return b.Append('"').ToString();
    }

    private const string Code = """
        namespace Demo
        {
            public sealed class Runner
            {
                private readonly List<int> _items = new();

                public void Run(int count, string name)
                {
                    for (int i = 0; i < count; i++)
                    {
                        _items.Add(i);
                    }
                }

                public int Count => _items.Count;
            }
        }
        """;

    [Theory]
    [InlineData("public void Run(int count, string name)", "6:0-6:47")]
    [InlineData("    public   void Run(int count,   string name)\n{\n    for (int i = 0; i < count; i++)", "6:0-8:43")]
    [InlineData("_items.Add(i);\n\n\n}", "10:0-11:13")]
    [InlineData("}", "11:0-11:13")]
    [InlineData("{\n    _items.Add(i);\n}", "9:0-11:13")]
    [InlineData("public int Count => _items.Count;\n}\n}", "14:0-16:1")]
    [InlineData("```csharp\npublic int Count => _items.Count;\n```", "14:0-14:41")]
    public void An_exact_anchor_is_found_as_the_core_finds_it(string anchor, string expected) => Check(Code, anchor, expected);

    [Theory]
    [InlineData("public void RUN(int count,string name) {", "6:0-6:47")]
    [InlineData("for(int i=0;i<count;i++)\nnot in the file", null)]
    [InlineData("this line is nowhere\nnor is this one", null)]
    [InlineData("x", null)]
    [InlineData("{\n}", null)]
    [InlineData("```\n```", null)]
    public void A_fuzzy_or_absent_anchor_agrees_with_the_core(string anchor, string? expected) => Check(Code, anchor, expected);

    [Theory]
    [InlineData("\n", "a", null)]
    [InlineData("", "abc", null)]
    [InlineData("abc", "abc", "0:0-0:3")]
    [InlineData("abc\r\ndef\rghi\nj", "def\nghi", "1:0-2:3")]
    [InlineData("abc\r\n\r\ndef\r\n", "abc\r\ndef", "0:0-2:3")]
    [InlineData("a\tb\vc\fd", "a b c d", "0:0-0:7")]
    [InlineData("a b", "a\rb", "0:0-0:3")]
    [InlineData("first\nfirst\nsecond", "first\nsecond", "1:0-2:6")]
    [InlineData("x = \"\"\ny", "x = \"\"", "0:0-0:6")]
    [InlineData("<Button Text=\"\"Go\"\" />", "<Button Text=\"\"Go\"\" />", null)]
    [InlineData("caf\u00E9 CAF\u00C9 \u00D7 \u00DF", "CAF\u00C9 caf\u00E9", "0:0-0:13")]
    [InlineData("a \u2014 b \u2192 c", "a\u2014b", null)]
    [InlineData("a\u00A0b", "a b", "0:0-0:3")]
    [InlineData("a\u2028b\nc", "a b", "0:0-0:3")]
    [InlineData("\uFEFFusing System;", "using System;", "0:0-0:14")]
    [InlineData("a\u0085b", "a b", null)]
    [InlineData("\u212Aelvin()", "kelvin()", "0:0-0:8")]
    [InlineData("\u0130stanbul()", "i\u0307stanbul()", "0:0-0:10")]
    [InlineData("\u0130stanbul()", "istanbul()", null)]
    [InlineData("\u03A3\u039F\u03A3()", "\u03C3\u03BF\u03C2()", "0:0-0:5")]
    [InlineData("emoji \uD83D\uDE00 here()", "EMOJI \uD83D\uDE00 HERE()", "0:0-0:15")]
    [InlineData("deseret \uD801\uDC00()", "DESERET \uD801\uDC28()", "0:0-0:12")]
    [InlineData("circled \u24B6()", "circled \u24D0()", "0:0-0:11")]
    [InlineData("warn \u26A0 here()", "WARN \u26A0 HERE()", "0:0-0:13")]
    [InlineData("\u4E2D\u6587 Call(x);", "\u4E2D\u6587 call(x)", "0:0-0:11")]
    [InlineData("foo ( a , b ) ;", "FOO(A,B);", "0:0-0:15")]
    [InlineData("ab\ncd", "ab", "0:0-0:2")]
    public void Edge_cases_agree_with_the_core(string text, string anchor, string? expected) => Check(text, anchor, expected);

    [Theory]
    [InlineData("")]
    [InlineData("   \n\t")]
    public void A_blank_anchor_is_refused_as_the_core_refuses_it(string anchor)
    {
        // The core refused it with the same message.
        var refused = Assert.Throws<RpcException>(() => Locator.HasAnchor(Doc(Code), anchor));
        Assert.Equal("The locator could not answer locator/findAnchor: Missing or invalid required parameter: 'anchor'", refused.Message);
    }
}
