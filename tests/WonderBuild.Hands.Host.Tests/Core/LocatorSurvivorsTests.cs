using WonderBuild.Hands.Host.Core;
using WonderBuild.Hands.Host.Core.Locator;
using Range = WonderBuild.Hands.Host.Core.Range;

namespace WonderBuild.Hands.Host.Tests.Core;

/// <summary>
/// Cases for mutants of the locator area the oracle fixtures cannot reach: lone surrogates (JSON carries them to the core
/// as U+FFFD), null arguments, and helpers no probe calls. Every expected value was read, before the TypeScript core was
/// removed, from the core as the host ran it (core/text, core/textMatcher, core/symbolPath and core/locator/* called
/// directly) or, for JsText, from the String.prototype methods of the JavaScript engine that ran it.
/// </summary>
public sealed class LocatorSurvivorsTests
{
    // JavaScript: s.replace(/\s+/g, ' ').
    [Theory]
    [InlineData("\t a", " a")]
    [InlineData("a ", "a ")]
    [InlineData("  ", " ")]
    [InlineData("a\t\tb ", "a b ")]
    public void CollapseSpacesIsJavaScriptsReplace(string text, string expected) => Assert.Equal(expected, JsText.CollapseSpaces(text));

    // JavaScript: s.toLowerCase(). A lone low surrogate or a cased letter's absence before the sigma, an astral case-ignorable
    // mark or a lone high surrogate after it, and astral symbols around the enclosed-letter blocks (not cased in the engine that ran the core).
    [Theory]
    [InlineData("\uDC00\u03A3", "\uDC00\u03C3")]
    [InlineData("\U0001F600\u03A3", "\U0001F600\u03C3")]
    [InlineData("A\u03A3\U0001D17Ba", "a\u03C3\U0001D17Ba")]
    [InlineData("A\u03A3\uD800", "a\u03C2\uD800")]
    [InlineData("\U0001F12F\u03A3", "\U0001F12F\u03C3")]
    [InlineData("\U0001F14A\u03A3", "\U0001F14A\u03C3")]
    [InlineData("\U0001F16A\u03A3", "\U0001F16A\u03C3")]
    [InlineData("\U0001F18A\u03A3", "\U0001F18A\u03C3")]
    public void ToLowerReadsTheFinalSigmaAsTheCoreDid(string text, string expected) => Assert.Equal(expected, JsText.ToLower(text));

    // core/locator/normalizedTextScanner extractBaseIdentifier: a lone surrogate is no identifier character.
    [Theory]
    [InlineData("ab\uD800", "ab")]
    [InlineData("a\uDC00b", "b")]
    public void ExtractBaseIdentifierSkipsLoneSurrogates(string raw, string expected) => Assert.Equal(expected, NormalizedTextScanner.ExtractBaseIdentifier(raw));

    // core/textMatcher isSemanticMatch: a missing text is empty.
    [Theory]
    [InlineData(null, "Stryker was here!")]
    [InlineData("Stryker was here!", null)]
    [InlineData(null, null)]
    public void IsSemanticMatchReadsMissingTextAsEmpty(string? actual, string? expected) => Assert.False(TextMatcher.IsSemanticMatch(actual, expected));

    // core/text TextSnapshot.positionAt on "ab\ncd\r\nef".
    [Theory]
    [InlineData(3, 1, 0)]
    [InlineData(7, 2, 0)]
    [InlineData(2, 0, 2)]
    [InlineData(6, 1, 2)]
    [InlineData(0, 0, 0)]
    [InlineData(9, 2, 2)]
    [InlineData(100, 2, 2)]
    public void PositionAtFindsTheLineAnOffsetStarts(int offset, int line, int character)
    {
        var snapshot = new TextSnapshot("ab\ncd\r\nef", "/w/a.cs", "csharp");
        Assert.Equal(new Position(line, character), snapshot.PositionAt(offset));
    }

    // core/text Position.isEqual and Range.isEmpty.
    [Fact]
    public void PositionsAreEqualOnlyWithLineAndCharacter()
    {
        Assert.True(new Position(1, 2).IsEqual(new Position(1, 2)));
        Assert.False(new Position(1, 2).IsEqual(new Position(1, 3)));
        Assert.False(new Position(1, 2).IsEqual(new Position(2, 2)));
        Assert.True(new Range(1, 2, 1, 2).IsEmpty);
        Assert.False(new Range(1, 2, 1, 3).IsEmpty);
        Assert.False(new Range(1, 2, 2, 2).IsEmpty);
    }

    // core/symbolPath findSymbolAtPath(undefined, 'A'): undefined.
    [Fact]
    public void FindSymbolAtPathWithoutSymbolsFindsNone() => Assert.Null(SymbolPath.FindSymbolAtPath<SymbolNode>(null, "A"));

    // core/locator/symbolMatching findSymbolsByName on a tree where a symbol has no children list.
    [Fact]
    public void FindSymbolsByNameReadsAMissingChildrenListAsNone()
    {
        var symbols = new List<SymbolNode>
        {
            new("A", SymbolKind.Class, new Range(0, 0, 9, 0), new Range(0, 0, 0, 1), Children: null),
            new("B", SymbolKind.Class, new Range(10, 0, 19, 0), new Range(10, 0, 10, 1),
                [new SymbolNode("A", SymbolKind.Method, new Range(11, 0, 12, 0), new Range(11, 0, 11, 1))]),
        };
        Assert.Equal([("A", 0), ("A", 11)], SymbolMatching.FindSymbolsByName(symbols, "A").Select(s => (s.Name, s.Range.Start.Line)));
    }
}
