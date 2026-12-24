using System.Text.RegularExpressions;
using WonderBuild.Hands.Host.Core;
using WonderBuild.Hands.Host.Core.Locator;
using Range = WonderBuild.Hands.Host.Core.Range;

namespace WonderBuild.Hands.Host.Tests.Core;

/// <summary>
/// Fixes to bugs the C# locator inherited from the TypeScript core: the anchor search's empty range, the balanced-block
/// scan inside literals, the enclosing type's qualifier, the markup start above an anchor, pattern timeouts, and the final
/// sigma after Other_Lowercase/Other_Uppercase characters.
/// </summary>
[Collection(CoreLoggerCollection.Name)] // swaps Logger.Sink
public sealed class LocatorFixesTests
{
    private static TextSnapshot Doc(string language, params string[] lines) => new(string.Join("\n", lines), "/w/File", language);

    [Fact]
    public void AnchorSearchWithAnEndLineFarBelowZeroFindsNothing()
    {
        var doc = Doc("csharp", "a", "b", "a", "b");
        Assert.Null(NormalizedTextScanner.FindNormalizedAnchorRange(doc, "a\nb", 0, int.MinValue));
        Assert.Null(NormalizedTextScanner.FindNormalizedAnchorRange(doc, "a\nb", 3, 1));
    }

    public static TheoryData<string, string[], int> BlocksWithLiterals() => new()
    {
        // A line that looks like the parent's closing brace, inside a block comment (the TypeScript scan clamped there).
        { "csharp", ["    void Run()", "    {", "        /*", "}", "        */", "        Go();", "    }"], 6 },
        // A sibling-looking declaration inside a template literal.
        { "typescript", ["  render() {", "    const t = `", "export const x = 1;", "`;", "    return t;", "  }"], 5 },
        // A C# raw string holding braces and a declaration.
        { "csharp", ["    string Json()", "    {", "        return \"\"\"", "{ \"a\": 1 }", "public class X", "\"\"\";", "    }"], 6 },
        // A C# verbatim string ending in a backslash (no escape in it).
        { "csharp", ["    string Dir()", "    {", "        return @\"C:\\dir\\\";", "    }"], 3 },
        // A Go raw string ending in a backslash (no escape in it).
        { "go", ["func pattern() string {", "\treturn `C:\\`", "}"], 2 },
        // A C++ digit separator (not a character literal).
        { "cpp", ["int big() {", "    return 1'000;", "}"], 2 },
        // A JavaScript regular expression holding a closing brace.
        { "javascript", ["function f(s) {", "  return /}/.test(s);", "}"], 2 },
        // A CSS url with '//' (CSS has no line comments).
        { "css", [".a { background: url(//cdn/x.png); }"], 0 },
        // A half-typed (unterminated) string ends at its line: it no longer hides the method's closing brace.
        { "csharp", ["    void Run()", "    {", "        var s = \"abc;", "    }", "    public void Next() { }"], 3 },
        { "typescript", ["  run() {", "    const c = 'x;", "  }", "  public next() { }"], 2 },
        // A stray backtick outside JS/TS and Go opens no string.
        { "csharp", ["    void Run()", "    {", "        Go(`);", "    }", "    public void Next() { }"], 3 },
        // A Rust string may span lines.
        { "rust", ["fn run() {", "    let s = \"a", "}", "\";", "}"], 4 },
    };

    [Theory]
    [MemberData(nameof(BlocksWithLiterals))]
    public void BalancedBlockScanSkipsLiteralsAndCommentsAsTheCodeScanDoes(string language, string[] lines, int endLine)
    {
        var result = BraceScanner.ScanBalancedBlock(Doc(language, lines), 0);
        Assert.Equal(ResolutionSource.BraceHeuristic, result.Source);
        Assert.Null(result.BoundsGuessed);
        Assert.Equal(0, result.Range!.Start.Line);
        Assert.Equal(endLine, result.Range.End.Line);
    }

    [Fact]
    public void BalancedBlockScanStillStopsAtABoundaryInCode()
    {
        var result = BraceScanner.ScanBalancedBlock(Doc("csharp", "    void Run()", "    {", "        Go();", "}", "    }"), 0);
        Assert.True(result.BoundsGuessed);
        Assert.Equal(2, result.Range!.End.Line);
    }

    // Two declarations of Save that open alike: the outer class's, and a nested class's (lines 3 and 10, 1-based).
    private static readonly string[] TwoSaves =
    [
        "class Store", "{", "    public void Save(Board board)", "    {", "        Write(board);", "        Write(board);", "    }", "",
        "    class Local", "    {", "        public void Save(Board board)", "        {", "            Write(board, path);", "        }", "    }",
        "}",
    ];

    /// <summary>
    /// fixes-1.1.0 item 6: an anchor matching two declarations alike says no more than the name, so the declaration match
    /// reports it as ambiguous: the first, with the refusal direct apply gives and the others Arm &amp; Locate names.
    /// </summary>
    [Fact]
    public void AnAnchorMatchingTwoDeclarationsIsAmbiguous()
    {
        var doc = Doc("csharp", TwoSaves);
        var match = SignatureDisambiguator.ResolveDeclarationLine(doc, "Save", "public void Save(Board board)");
        Assert.Equal("ambiguous-anchor", match!.DisambiguatedBy);
        Assert.Equal(2, match.AmbiguousAnchorCount);

        var result = SymbolLocator.LocateSymbolRange(doc, new SymbolLookupRequest("Save", "public void Save(Board board)", null),
            new SymbolResolutionResult { Source = ResolutionSource.None, IsDegradedSignatureOnly = false, Reason = "no AST" },
            new SymbolFallbackOptions { SymbolProviderKnown = false });
        Assert.True(result.Ambiguous);
        Assert.Equal((2, 6), (result.Range?.Start.Line, result.Range?.End.Line));
        Assert.Equal([10], result.OtherPlaces?.Lines);
        Assert.StartsWith("Ambiguous anchor: it matches 2 places in 'Save' (lines 3, 11)", result.Reason);
    }

    /// <summary>An anchor found twice inside the same declaration still names one: it is taken, not refused.</summary>
    [Fact]
    public void AnAnchorFoundTwiceInOneDeclarationStillPicksIt()
    {
        var match = SignatureDisambiguator.ResolveDeclarationLine(Doc("csharp", TwoSaves), "Save", "Write(board);");
        Assert.Equal(2, match!.Line);
        Assert.Equal(0, match.AmbiguousAnchorCount);
    }

    /// <summary>An anchor found once picks its declaration as before.</summary>
    [Fact]
    public void AnAnchorFoundOnceStillPicksItsDeclaration()
    {
        var match = SignatureDisambiguator.ResolveDeclarationLine(Doc("csharp", TwoSaves), "Save", "Write(board, path);");
        Assert.Equal(10, match!.Line);
        Assert.Equal(0, match.AmbiguousAnchorCount);
    }

    /// <summary>1.1.0 items 4 and 6: without symbols, a name several lines declare is flagged: the first, never the likeliest one.</summary>
    [Theory]
    [InlineData("Save", null)]
    [InlineData("Save(Board board, string path)", null)]
    [InlineData("Missing.Save", "")]
    public void SeveralDeclarationsNothingTellsApartAreAmbiguous(string target, string? anchor)
    {
        var result = Locate(Doc("csharp", "class Store", "{", "    public void Save(Board board) { }", "    public void Save(Board board, string path) { }", "}"), target, anchor);
        Assert.True(result.Ambiguous);
        Assert.Equal(2, result.Range?.Start.Line);
        Assert.Equal([3], result.OtherPlaces?.Lines);
        Assert.Contains("is declared on 2 lines and nothing tells which one is meant", result.Reason);
    }

    [Fact]
    public void TheOnlyDeclarationInTheNamedTypeIsTaken()
    {
        var doc = Doc("csharp", "class A", "{", "    void Run() { }", "}", "class B", "{", "    void Run() { }", "}");
        Assert.Equal(6, Locate(doc, "B.Run", null).Range!.Start.Line);
    }

    [Fact]
    public void ALineThatOnlyMentionsTheNameIsNotItsDeclaration()
    {
        var result = Locate(Doc("csharp", "class Store", "{", "    void Run() => Queue(board, Save);", "}"), "Save", null);
        Assert.Null(result.Range);
        Assert.Contains("Copy the change's code", result.Reason);
    }

    private static SymbolResolutionResult Locate(TextSnapshot doc, string target, string? anchor) =>
        SymbolLocator.LocateSymbolRange(doc, new SymbolLookupRequest(target, anchor, null),
            new SymbolResolutionResult { Source = ResolutionSource.None, IsDegradedSignatureOnly = false, Reason = "no AST" },
            new SymbolFallbackOptions { SymbolProviderKnown = false });

    [Fact]
    public void AQualifierWithADollarSignStillNamesItsType()
    {
        var doc = Doc("csharp", "class Other", "{", "    void Run() { }", "}", "class My$Type", "{", "    void Run() { }", "}");
        var match = SignatureDisambiguator.ResolveDeclarationLine(doc, "My$Type.Run");
        Assert.Equal(6, match!.Line);
    }

    [Fact]
    public void AMarkupStartAboveTheAnchorPassesOverASiblingForTheEnclosingElement()
    {
        var doc = Doc("xaml", "<Grid>", "  <Grid>", "  </Grid>", "  <Button x:Name=\"Go\"/>", "</Grid>");
        var location = MarkupLocator.LocateMarkupElement(doc, "Grid", "<Button x:Name=\"Go\"/>", "<Grid>\n  <Button x:Name=\"Stop\"/>\n</Grid>");
        Assert.Equal(new Range(0, 0, 4, 7), location.Range);
    }

    [Fact]
    public void APatternSearchThatTimesOutIsNoMatchAndIsLogged()
    {
        const string scope = "LocatorFixesTests.timeout";
        var lines = new List<string>();
        var previous = Logger.Sink;
        Logger.Sink = line =>
        {
            lock (lines) lines.Add(line);
        };
        bool matched;
        try
        {
            matched = JsText.IsMatch(new Regex("^(a+)+$", RegexOptions.None, TimeSpan.FromMilliseconds(10)), new string('a', 40) + "!", scope);
        }
        finally
        {
            Logger.Sink = previous;
        }
        Assert.False(matched);
        lock (lines) Assert.Contains(lines, l => l.Contains($"[WARN] [{scope}]", StringComparison.Ordinal)); // other tests log too
    }

    // Node 24: s.toLowerCase(). A capital sigma after an Other_Lowercase or Other_Uppercase character (cased, though not a
    // cased letter) is final, as Unicode's Final_Sigma says; the engine that ran the TypeScript core gave U+03C3 here. A
    // modifier letter (U+02B0) is case-ignorable as well, so it is skipped and the sigma is not final.
    [Theory]
    [InlineData("\u00AA\u03A3", "\u00AA\u03C2")]
    [InlineData("\u2160\u03A3", "\u2170\u03C2")]
    [InlineData("\u24B6\u03A3", "\u24D0\u03C2")]
    [InlineData("\U0001F130\u03A3", "\U0001F130\u03C2")]
    [InlineData("A\u00AA\u03A3", "a\u00AA\u03C2")]
    [InlineData("\u00BA\u03A3 x", "\u00BA\u03C2 x")]
    [InlineData("\u02B0\u03A3", "\u02B0\u03C3")]
    public void ASigmaAfterAnOtherCasedCharacterIsFinalAsInNode(string text, string expected) => Assert.Equal(expected, JsText.ToLower(text));
}
