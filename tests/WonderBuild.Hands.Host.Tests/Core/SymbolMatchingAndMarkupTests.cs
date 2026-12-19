using WonderBuild.Hands.Host.Core;
using WonderBuild.Hands.Host.Core.Locator;
using Range = WonderBuild.Hands.Host.Core.Range;

namespace WonderBuild.Hands.Host.Tests.Core;

/// <summary>symbolMatching.test.ts and markupLocator.test.ts, ported.</summary>
public sealed class SymbolMatchingAndMarkupTests
{
    private static Range Lines(int from, int to) => new(new Position(from, 0), new Position(to, 1));

    private static SymbolNode Sym(string name, SymbolKind kind, int from, int to, params SymbolNode[] children) =>
        new(name, kind, Lines(from, to), Lines(from, from), children);

    // One file holding the interface and two of its implementations (CoreHaven/HavenEffects.cs).
    private static readonly SymbolNode[] Tree =
    [
        Sym("CoreHaven", SymbolKind.Namespace, 0, 40,
            Sym("IHavenEffect", SymbolKind.Interface, 1, 4,
                Sym("Apply(HavenState, float)", SymbolKind.Method, 3, 3)),
            Sym("StormEffect", SymbolKind.Class, 6, 15,
                Sym("Apply(HavenState, float)", SymbolKind.Method, 8, 14)),
            Sym("SafetyEffect", SymbolKind.Class, 17, 30,
                Sym("SafetyEffect()", SymbolKind.Constructor, 18, 18),
                Sym("Apply(HavenState, float)", SymbolKind.Method, 20, 29))),
    ];

    private static int[] StartLines(IEnumerable<SymbolNode> symbols) => symbols.Select(s => s.Range.Start.Line).ToArray();

    [Fact]
    public void AQualifiedNameKeepsOnlyTheMemberOfTheNamedType() =>
        Assert.Equal([20], StartLines(SymbolMatching.FindSymbolsByName(Tree, "SafetyEffect.Apply")));

    [Fact]
    public void ABareNameKeepsEveryMatchTheInterfaceFirst() =>
        Assert.Equal([3, 8, 20], StartLines(SymbolMatching.FindSymbolsByName(Tree, "Apply")));

    [Fact]
    public void AQualifierNoParentCarriesKeepsEveryMatch()
    {
        Assert.Equal(3, SymbolMatching.FindSymbolsByName(Tree, "CoreHaven.Apply").Count);
        Assert.Equal(3, SymbolMatching.FindSymbolsByName(Tree, "SaftyEffect.Apply").Count);
    }

    [Fact]
    public void ATypeAndItsConstructorStayTogetherForTheSizeRule()
    {
        Assert.Equal([SymbolKind.Class, SymbolKind.Constructor], SymbolMatching.FindSymbolsByName(Tree, "SafetyEffect.SafetyEffect").Select(s => s.Kind));
        Assert.Equal([SymbolKind.Class, SymbolKind.Constructor], SymbolMatching.FindSymbolsByName(Tree, "CoreHaven.SafetyEffect").Select(s => s.Kind));
    }

    [Fact]
    public void AnExplicitInterfaceImplementationCountsAsInTheInterface()
    {
        SymbolNode[] withExplicit =
        [
            Sym("IHavenEffect", SymbolKind.Interface, 0, 3, Sym("Apply(HavenState)", SymbolKind.Method, 1, 1)),
            Sym("QuietEffect", SymbolKind.Class, 5, 12, Sym("IHavenEffect.Apply(HavenState)", SymbolKind.Method, 6, 11)),
        ];
        Assert.Equal([1, 6], StartLines(SymbolMatching.FindSymbolsByName(withExplicit, "IHavenEffect.Apply")));
    }

    private static readonly TextSnapshot Haven = new(string.Join('\n',
        "interface IHavenEffect",                                // 0
        "{",                                                     // 1
        "    List<YieldPayload> Apply(HavenState state);",       // 2
        "}",                                                     // 3
        "class StormEffect : IHavenEffect",                      // 4
        "{",                                                     // 5
        "    public List<YieldPayload> Apply(HavenState state)", // 6
        "    {",                                                 // 7
        "        state.AddStorm();",                             // 8
        "        return new();",                                 // 9
        "    }",                                                 // 10
        "}",                                                     // 11
        "class SafetyEffect : IHavenEffect",                     // 12
        "{",                                                     // 13
        "    public List<YieldPayload> Apply(HavenState state)", // 14
        "    {",                                                 // 15
        "        state.AddSafety();",                            // 16
        "        return new();",                                 // 17
        "    }",                                                 // 18
        "}"), "HavenEffects.cs", "csharp");

    private static SymbolNode Node(string name, SymbolKind kind, int from, int to, params SymbolNode[] children)
    {
        Range Span(int a, int b) => new(new Position(a, 0), new Position(b, Haven.LineAt(b).Text.Length));
        return new SymbolNode(name, kind, Span(from, to), Span(from, from), children);
    }

    private static SymbolResolutionResult Located(string targetSymbol, string anchor)
    {
        SymbolNode[] symbols =
        [
            Node("IHavenEffect", SymbolKind.Interface, 0, 3, Node("Apply(HavenState)", SymbolKind.Method, 2, 2)),
            Node("StormEffect", SymbolKind.Class, 4, 11, Node("Apply(HavenState)", SymbolKind.Method, 6, 10)),
            Node("SafetyEffect", SymbolKind.Class, 12, 19, Node("Apply(HavenState)", SymbolKind.Method, 14, 18)),
        ];
        var match = SymbolMatching.MatchSymbolInTree(Haven, symbols, new SymbolLookupRequest(targetSymbol, anchor, "x"));
        Assert.Equal(SymbolTreeMatchKind.Found, match.Kind);
        return match.Result!;
    }

    [Fact]
    public void ARepeatedAnchorLocatesTheNamedClassWithNoWarning()
    {
        var result = Located("SafetyEffect.Apply", "public List<YieldPayload> Apply(HavenState state)");
        Assert.Equal(14, result.Range?.Start.Line);
        Assert.Null(result.AnchorInOtherSymbol);
    }

    [Fact]
    public void AnAnchorOnlyInAnotherClassReportsThatClass()
    {
        var result = Located("SafetyEffect.Apply", "state.AddStorm();");
        Assert.Equal(14, result.Range?.Start.Line);
        Assert.Equal("StormEffect.Apply", result.AnchorInOtherSymbol);
    }

    [Fact]
    public void AnAnchorInTheNamedClassGivesNoWarning() =>
        Assert.Null(Located("SafetyEffect.Apply", "state.AddSafety();").AnchorInOtherSymbol);

    // markupLocator.test.ts

    private static readonly string Xaml = string.Join('\n',
        "<ResourceDictionary xmlns:graph=\"clr-namespace:Graph\">",              // 0
        "    <DataTemplate DataType=\"{x:Type graph:PlanRootVertex}\">",          // 1
        "        <StackPanel>",                                                 // 2
        "            <Button Content=\"Run\" Command=\"{Binding Run}\"/>",          // 3
        "            <Button Content=\"Stop\">",                                  // 4
        "                <Button.ToolTip>Stops when a &gt; b</Button.ToolTip>", // 5
        "            </Button>",                                                // 6
        "        </StackPanel>",                                                // 7
        "    </DataTemplate>",                                                  // 8
        "    <!-- <DataTemplate DataType=\"{x:Type graph:Other}\"> -->",          // 9
        "    <DataTemplate DataType=\"{x:Type graph:LeafVertex}\">",              // 10
        "        <Button Content=\"Open\"/>",                                     // 11
        "    </DataTemplate>",                                                  // 12
        "</ResourceDictionary>");                                               // 13

    private static TextSnapshot XamlDoc() => EditPlanTests.Mock(Xaml, "/Views/Graph.xaml", "xml");

    private static (int?, int?) LinesOf(Range? r) => (r?.Start.Line, r?.End.Line);

    [Fact]
    public void FindsTheElementByTheReplacementsOpeningTag()
    {
        string replacement = "<DataTemplate DataType=\"{x:Type graph:PlanRootVertex}\">\n    <TextBlock Text=\"Root\"/>\n</DataTemplate>";
        Assert.Equal((1, 8), LinesOf(MarkupLocator.LocateMarkupElement(XamlDoc(), "DataTemplate", null, replacement).Range));
    }

    [Fact]
    public void TracksNestingOfTheSameTagName()
    {
        string replacement = "<Button Content=\"Stop\">\n    <Button.ToolTip>Halts</Button.ToolTip>\n</Button>";
        var located = MarkupLocator.LocateMarkupElement(XamlDoc(), "Button", null, replacement);
        Assert.Equal((4, 6), LinesOf(located.Range));
        Assert.Equal("            </Button>".Length, located.Range?.End.Character);
    }

    [Fact]
    public void FallsBackToTheNearestSameNameTagAboveAUniqueAnchor()
    {
        var located = MarkupLocator.LocateMarkupElement(XamlDoc(), "Button", "<Button Content=\"Open\"/>", "<Button Content=\"Open\" IsDefault=\"True\"/>");
        Assert.Equal((11, 11), LinesOf(located.Range));
    }

    [Fact]
    public void WidensTheElementToAUniqueAnchorStartingWithACommentAboveTheTag()
    {
        var commented = EditPlanTests.Mock(string.Join('\n', "<Grid>", "    <!-- Pill -->", "    <Border Padding=\"4\">", "        <TextBlock Text=\"A\"/>", "    </Border>", "</Grid>"), "/Pill.xaml", "xml");
        var located = MarkupLocator.LocateMarkupElement(commented, "Border", "<!-- Pill -->\n    <Border Padding=\"4\">\n        <TextBlock Text=\"A\"/>");
        Assert.Equal((1, 4), LinesOf(located.Range));
    }

    [Fact]
    public void LocatesAPartialEditNamedByABindingThroughItsUniqueAnchor() =>
        Assert.Equal((3, 3), LinesOf(MarkupLocator.LocateMarkupElement(XamlDoc(), "Run", "<Button Content=\"Run\" Command=\"{Binding Run}\"/>").Range));

    [Theory]
    [InlineData("neither the opening tag nor the anchor is unique", "DataTemplate", "</DataTemplate>", "<DataTemplate>\n</DataTemplate>")]
    [InlineData("the target is not an element name", "{x:Type graph:PlanRootVertex}", null, null)]
    [InlineData("anchor-only fallback is not used for a whole-element replacement", "Run", "<Button Content=\"Run\" Command=\"{Binding Run}\"/>", "<Grid/>")]
    [InlineData("anchor-only fallback is not used for an ambiguous anchor", "Run", "</DataTemplate>", null)]
    public void RefusesWhenNothingSinglesOutOneElement(string name, string target, string? anchor, string? replacement) =>
        Assert.True(MarkupLocator.LocateMarkupElement(XamlDoc(), target, anchor, replacement).Range == null, name);

    [Fact]
    public void ResolvesAWholeXamlElementAsMarkupWhenTheLanguageServerHasNoSymbols()
    {
        string replacement = "<DataTemplate DataType=\"{x:Type graph:LeafVertex}\">\n    <Button Content=\"Open\" IsDefault=\"True\"/>\n</DataTemplate>";
        var result = AnchorMatcherTests.LocateSymbol(XamlDoc(), [], new SymbolLookupRequest("DataTemplate", null, replacement));
        Assert.Equal(ResolutionSource.Markup, result.Source);
        Assert.Equal((10, 12), LinesOf(result.Range));
    }

    [Fact]
    public void CountsUnclosedElementsSkippingSelfClosingCommentsVoidAndAttributeBrackets()
    {
        Assert.Equal(0, MarkupLocator.MarkupTagBalance(Xaml));
        Assert.Equal(0, MarkupLocator.MarkupTagBalance("<Grid Tag=\"a > b\"><Button/><!-- <Grid> --><br></Grid>"));
        Assert.Equal(1, MarkupLocator.MarkupTagBalance("<Grid><StackPanel></Grid>"));
    }

    [Fact]
    public void RejectsAnEditThatLeavesAnElementUnclosed()
    {
        string after = Xaml.Replace("            </Button>\n", "");
        var result = AstVerifier.VerifyPostEditIntegrity(new PostEditVerificationInput("xml", Xaml, after, [], [], "Button", "ReplaceBlock"));
        Assert.False(result.Valid);
        Assert.Contains("unclosed", result.Reason ?? "");
    }
}
