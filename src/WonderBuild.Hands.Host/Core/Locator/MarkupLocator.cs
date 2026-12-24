using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;

namespace WonderBuild.Hands.Host.Core.Locator;

/// <summary>A markup element's range, or why none was found.</summary>
public sealed record MarkupLocation(Range? Range, string Reason);

/// <summary>
/// Locates whole elements in markup files that have no language-server symbols (core/locator/markupLocator.ts). No
/// element tree is built: the element starts at the replacement's own opening tag (or the nearest same-name tag above a
/// unique anchor) and ends where the nesting depth of that one tag name returns to zero.
/// </summary>
public static class MarkupLocator
{
    public static readonly IReadOnlySet<string> MarkupLanguages = new HashSet<string>(StringComparer.Ordinal) { "xml", "xaml", "axaml", "html", "svg" };

    // HTML void elements never close; they are left out of the balance so adding a <br> is not an unclosed tag.
    private static readonly HashSet<string> VoidElements = new(StringComparer.Ordinal)
    {
        "area", "base", "br", "col", "embed", "hr", "img", "input", "link", "meta", "source", "track", "wbr",
    };

    private const string TagName = "[A-Za-z_][A-Za-z0-9_.:-]*";
    private const string Attributes = "(?:[^>\"']|\"[^\"]*\"|'[^']*')*?";
    private static readonly Regex AnyTag = new($"<(/)?({TagName}){Attributes}(/)?>", RegexOptions.CultureInvariant);
    private static readonly Regex Comment = new(@"<!--[\s\S]*?-->", RegexOptions.CultureInvariant);
    private static readonly Regex TagNameAtStart = new($"^<({TagName})", RegexOptions.CultureInvariant);
    private static readonly Regex Spaces = new(JsText.Space + "+", RegexOptions.CultureInvariant);

    private static string BlankComments(string text) => Comment.Replace(text, c => new string(' ', c.Length));

    public static bool IsMarkupDocument(TextSnapshot document) => MarkupLanguages.Contains(document.LanguageId);

    /// <param name="firstOfSeveral">An anchor found in several places counts as its first one (a guess: Arm &amp; Locate only).</param>
    public static MarkupLocation LocateMarkupElement(TextSnapshot document, string targetSymbol, string? anchor = null, string? replacement = null,
        bool firstOfSeveral = false)
    {
        string? openingLine = replacement?.Split('\n').Select(JsText.Trim).FirstOrDefault(l => l.Length > 0);
        string? tagName = TagNameOf(openingLine) ?? TagNameOf($"<{JsText.Trim(targetSymbol)}");
        var anchorSpan = NormalizedTextScanner.FindUniqueAnchorLines(document, anchor, firstOfSeveral);

        int? startLine = tagName != null ? FindLineByOpeningTag(document, openingLine) ?? FindStartFromAnchor(document, tagName, anchorSpan) : null;
        var end = tagName != null && startLine != null ? FindElementEnd(document, startLine.Value, tagName) : null;
        if (startLine == null || end == null)
        {
            // Partial edits (no whole-element replacement) often name the target by x:Name, x:Class or a binding rather than a
            // tag; their verbatim anchor alone locates them when it matches once. The tag-balance check guards the result.
            if (replacement == null && anchorSpan is { } span)
            {
                return new MarkupLocation(
                    new Range(span.Start, 0, span.End, document.LineAt(span.End).Text.Length),
                    $"Resolved '{targetSymbol}' by its unique anchor (L{span.Start + 1}-L{span.End + 1})");
            }
            if (tagName == null) return new MarkupLocation(null, $"'{targetSymbol}' does not name a markup element and the anchor does not match once.");
            return startLine == null
                ? new MarkupLocation(null, $"No unique <{tagName}> start: the replacement's opening tag and the anchor do not single one out.")
                : new MarkupLocation(null, $"<{tagName}> at L{startLine.Value + 1} has no matching closing tag.");
        }

        // The anchor is verbatim text the edit replaces, so the scope must hold all of it (e.g. a comment just above the tag).
        int first = startLine.Value, last = end.Line, lastChar = end.Character;
        if (anchorSpan is { } a && a.Start <= end.Line && a.End >= startLine.Value)
        {
            first = Math.Min(first, a.Start);
            if (a.End > last) (last, lastChar) = (a.End, document.LineAt(a.End).Text.Length);
        }
        return new MarkupLocation(new Range(first, 0, last, lastChar), $"Resolved <{tagName}> by tag depth (L{first + 1}-L{last + 1})");
    }

    /// <summary>Open (non-self-closing, non-void) minus closing tags; comments are ignored.</summary>
    public static int MarkupTagBalance(string text)
    {
        int balance = 0;
        foreach (Match match in AnyTag.Matches(BlankComments(text)))
        {
            bool closing = match.Groups[1].Success;
            string name = match.Groups[2].Value;
            bool selfClosing = match.Groups[3].Success;
            if (!selfClosing && !VoidElements.Contains(JsText.ToLower(name))) balance += closing ? -1 : 1;
        }
        return balance;
    }

    private static string? TagNameOf(string? line)
    {
        if (string.IsNullOrEmpty(line)) return null;
        var match = TagNameAtStart.Match(line);
        return match.Success ? match.Groups[1].Value : null;
    }

    private static int? FindLineByOpeningTag(TextSnapshot document, string? openingLine)
    {
        if (openingLine == null || !openingLine.StartsWith('<')) return null;
        string Collapse(string s) => Spaces.Replace(JsText.Trim(s), " ");
        string wanted = Collapse(openingLine);
        var hits = new List<int>();
        for (int i = 0; i < document.LineCount; i++)
        {
            if (Collapse(document.LineAt(i).Text) == wanted) hits.Add(i);
        }
        return hits.Count == 1 ? hits[0] : null;
    }

    /// <summary>
    /// The first same-name tag inside the anchor, else the nearest one above it whose element contains the anchor's start.
    /// A same-name element above that closes before the anchor (a sibling) is passed over for the one enclosing it.
    /// </summary>
    private static int? FindStartFromAnchor(TextSnapshot document, string tagName, LineSpan? span)
    {
        if (span is not { } s) return null;

        var opening = JsText.Pattern($"<{JsText.Escape(tagName)}(?={JsText.Space.Replace("]", "/>]")}|{JsText.End})");
        for (int line = s.Start; line <= s.End; line++)
        {
            if (JsText.IsMatch(opening, document.LineAt(line).Text, "markupLocator")) return line;
        }
        for (int line = s.Start - 1; line >= 0; line--)
        {
            if (!JsText.IsMatch(opening, document.LineAt(line).Text, "markupLocator")) continue;
            var end = FindElementEnd(document, line, tagName);
            if (end != null && end.Line >= s.Start) return line;
        }
        return null;
    }

    private static Position? FindElementEnd(TextSnapshot document, int startLine, string tagName)
    {
        int startOffset = document.OffsetAt(new Position(startLine, 0));
        string text = BlankComments(document.GetText().Substring(startOffset));
        var tag = JsText.Pattern($"<(/)?{JsText.Escape(tagName)}(?={JsText.Space.Replace("]", "/>]")}){Attributes}(/)?>");

        int depth = 0;
        try
        {
            foreach (Match match in tag.Matches(text))
            {
                bool closing = match.Groups[1].Success;
                bool selfClosing = match.Groups[2].Success;
                if (depth == 0 && closing) return null;
                if (!closing && !selfClosing) depth++;
                else if (closing) depth--;
                if (depth == 0) return document.PositionAt(startOffset + match.Index + match.Length);
            }
        }
        catch (RegexMatchTimeoutException)
        {
            // A tag search that runs out of time finds no end: the element is not located.
            JsText.LogTimeout(tag, text, "markupLocator");
        }
        return null;
    }
}
