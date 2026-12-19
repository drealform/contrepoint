using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;

namespace WonderBuild.Hands.Host.Core.Locator;

/// <summary>Lines startLine..endLine (0-based, inclusive).</summary>
public readonly record struct LineSpan(int Start, int End);

/// <summary>
/// Text normalization and the anchor search (core/locator/normalizedTextScanner.ts): an anchor is matched line by line
/// ignoring indentation and spacing, then, failing that, by a punctuation-agnostic token match.
/// </summary>
public static class NormalizedTextScanner
{
    /// <summary>line.replace(/\s+/g, ' ').trim(): whitespace runs to one space, trimmed.</summary>
    public static string NormalizeLine(string line)
    {
        var b = new StringBuilder(line.Length);
        bool space = false;
        foreach (char c in line)
        {
            if (JsText.IsSpace(c))
            {
                space = true;
                continue;
            }
            if (space && b.Length > 0) b.Append(' ');
            space = false;
            b.Append(c);
        }
        return b.ToString();
    }

    private static readonly Regex DoubledQuoteAfterEquals = new($"={JsText.Space}*\"\"(?=[^\"\\t\\n\\v\\f\\r \\u00A0\\u1680\\u2000-\\u200A\\u2028\\u2029\\u202F\\u205F\\u3000\\uFEFF>])", RegexOptions.CultureInvariant);

    private static readonly Regex DoubledQuoteBeforeEnd = new($"(?<=[^\"\\t\\n\\v\\f\\r \\u00A0\\u1680\\u2000-\\u200A\\u2028\\u2029\\u202F\\u205F\\u3000\\uFEFF=])\"\"(?={JsText.Space.Replace("]", "/>]")})", RegexOptions.CultureInvariant);

    /// <summary>Strips markdown code fences and leading/trailing noise that LLMs sometimes inject.</summary>
    public static string SanitizeLlmSnippet(string? raw)
    {
        if (string.IsNullOrEmpty(raw)) return "";
        string cleaned = JsText.Trim(string.Join("\n", raw.Replace("\r\n", "\n").Split('\n')
            .Where(line => !JsText.Trim(line).StartsWith("```", StringComparison.Ordinal))));

        // Heal XML/XAML attribute doubled quotes from LLM verbatim escaping
        if (cleaned.Contains("=\"\"", StringComparison.Ordinal) || (cleaned.Contains('<') && cleaned.Contains("\"\"", StringComparison.Ordinal)))
        {
            cleaned = DoubledQuoteAfterEquals.Replace(cleaned, "=\"");
            cleaned = DoubledQuoteBeforeEnd.Replace(cleaned, "\"");
        }

        return cleaned;
    }

    /// <summary>Modifiers and keywords ExtractBaseIdentifier skips.</summary>
    private static readonly HashSet<string> IdentifierKeywords = new(StringComparer.Ordinal)
    {
        "public", "private", "protected", "internal", "static", "async", "virtual",
        "override", "abstract", "sealed", "partial", "readonly", "const", "export",
        "default", "function", "def", "fn", "func", "class", "struct", "interface",
        "record", "enum", "void", "task", "var", "let", "int", "string", "bool",
    };

    private static readonly Regex GenericArguments = new("<[^<>]*>", RegexOptions.CultureInvariant);

    /// <summary>
    /// Safely extracts the core method/symbol name even if the LLM passes "public async Task&lt;List&lt;int&gt;&gt; MyMethod&lt;T&gt;(int a) {",
    /// "Namespace.ClassName.MyMethod" or "MyMethod, OtherMethod" (compound hallucination). Lower case.
    /// </summary>
    public static string ExtractBaseIdentifier(string? raw)
    {
        if (string.IsNullOrEmpty(raw)) return "";
        try
        {
            string cleaned = JsText.Trim(SanitizeLlmSnippet(raw).Split('\n')[0]);

            // If LLM emitted comma-separated compound symbols outside parens, take the first one
            int parenIdx = cleaned.IndexOf('(');
            if (parenIdx != -1)
            {
                cleaned = JsText.Trim(cleaned.Substring(0, parenIdx));
            }
            else if (cleaned.Contains(','))
            {
                cleaned = JsText.Trim(cleaned.Split(',')[0]);
            }

            // Strip colon inheritance/type annotations (e.g. "MyClass : BaseClass" or TS "myFunc(): void")
            cleaned = JsText.Trim(cleaned.Split(':')[0]);

            // Iteratively strip balanced generic brackets <...> so "Task<List<int>> Foo<T>" -> "Task Foo"
            string prev = "";
            while (prev != cleaned)
            {
                prev = cleaned;
                cleaned = JsText.Trim(GenericArguments.Replace(cleaned, ""));
            }

            var tokens = IdentifierTokens(cleaned);
            if (tokens.Count == 0)
            {
                return JsText.ToLower(cleaned);
            }

            // Filter out common language modifiers/keywords in case the LLM passed "public class" or similar
            var meaningful = tokens.Where(t => !IdentifierKeywords.Contains(JsText.ToLower(t))).ToList();
            string chosen = meaningful.Count > 0 ? meaningful[^1] : tokens[^1];
            return JsText.ToLower(chosen);
        }
        catch (Exception err)
        {
            Logger.Warn("normalizedTextScanner", $"Could not read the identifier of '{raw}': {err.Message}");
            return JsText.ToLower(JsText.Trim(raw));
        }
    }

    public static string? ExtractParentQualifier(string? raw)
    {
        if (string.IsNullOrEmpty(raw)) return null;
        try
        {
            string cleaned = SanitizeLlmSnippet(raw).Split('(')[0].Split(':')[0];
            string prev = "";
            while (prev != cleaned)
            {
                prev = cleaned;
                cleaned = GenericArguments.Replace(cleaned, "");
            }
            // Only extract a parent qualifier if dot-notation was used (e.g. "MyClass.MyMethod")
            if (!cleaned.Contains('.')) return null;
            var parts = cleaned.Split('.').Select(JsText.Trim).Where(p => p.Length > 0).ToList();
            if (parts.Count >= 2)
            {
                var parentTokens = IdentifierTokens(parts[^2]);
                return parentTokens.Count > 0 ? JsText.ToLower(parentTokens[^1]) : null;
            }
        }
        catch (Exception err)
        {
            // Malformed input has no qualifier.
            Logger.Warn("normalizedTextScanner", $"Could not read the parent qualifier of '{raw}': {err.Message}");
        }
        return null;
    }

    /// <summary>
    /// text.match(/[\p{L}_$][\p{L}\p{N}_$]*/gu): identifier tokens, read by code point (a letter outside the BMP counts).
    /// </summary>
    internal static List<string> IdentifierTokens(string text)
    {
        var tokens = new List<string>();
        int i = 0;
        while (i < text.Length)
        {
            int width = CodePointWidth(text, i);
            if (!IsIdentifierStart(text, i))
            {
                i += width;
                continue;
            }
            int start = i;
            i += width;
            while (i < text.Length && IsIdentifierPart(text, i)) i += CodePointWidth(text, i);
            tokens.Add(text.Substring(start, i - start));
        }
        return tokens;
    }

    private static int CodePointWidth(string text, int i) =>
        char.IsHighSurrogate(text[i]) && i + 1 < text.Length && char.IsLowSurrogate(text[i + 1]) ? 2 : 1;

    private static UnicodeCategory CategoryAt(string text, int i) =>
        CodePointWidth(text, i) == 2
            ? CharUnicodeInfo.GetUnicodeCategory(char.ConvertToUtf32(text[i], text[i + 1]))
            : CharUnicodeInfo.GetUnicodeCategory(text[i]);

    private static bool IsLetter(UnicodeCategory c) => c is UnicodeCategory.UppercaseLetter or UnicodeCategory.LowercaseLetter
        or UnicodeCategory.TitlecaseLetter or UnicodeCategory.ModifierLetter or UnicodeCategory.OtherLetter;

    private static bool IsNumber(UnicodeCategory c) => c is UnicodeCategory.DecimalDigitNumber or UnicodeCategory.LetterNumber or UnicodeCategory.OtherNumber;

    private static bool IsIdentifierStart(string text, int i) => text[i] is '_' or '$' || IsLetter(CategoryAt(text, i));

    private static bool IsIdentifierPart(string text, int i)
    {
        if (text[i] is '_' or '$') return true;
        var category = CategoryAt(text, i);
        return IsLetter(category) || IsNumber(category);
    }

    private static bool IsTokenPunctuation(char c) => c is '(' or ')' or '[' or ']' or '{' or '}' or '<' or '>' or ',' or ':' or ';';

    /// <summary>
    /// Whitespace collapsed, no space beside ()[]{}&lt;&gt;,:;, trimmed and lower case: the line as the token fallback compares it.
    /// </summary>
    public static string NormalizeSignatureTokens(string text)
    {
        // \r\n and \n become spaces with every other whitespace run; the result has single spaces only.
        string normalized = NormalizeLine(text);
        var b = new StringBuilder(normalized.Length);
        for (int i = 0; i < normalized.Length; i++)
        {
            char c = normalized[i];
            if (c == ' ' && ((i > 0 && IsTokenPunctuation(normalized[i - 1])) || (i + 1 < normalized.Length && IsTokenPunctuation(normalized[i + 1]))))
            {
                continue;
            }
            b.Append(c);
        }
        return JsText.ToLower(b.ToString());
    }

    /// <summary>
    /// The lines (0-based) where the anchor matches between <paramref name="startLine"/> and <paramref name="endLine"/>, in
    /// order, at most <paramref name="max"/>: for the message that refuses an anchor matching more than one place. The
    /// caller passes the count its own search found as <paramref name="max"/> (or less), so a looser match the search falls
    /// back to once the counted ones are passed is never listed. Partial matches are not counted.
    /// </summary>
    public static List<int> AnchorMatchLines(TextSnapshot document, string anchorText, AnchorSearchOptions? options = null, int max = 8,
        int startLine = 0, int? endLine = null)
    {
        var lines = new List<int>();
        int last = Math.Min(endLine ?? document.LineCount - 1, document.LineCount - 1);
        int from = Math.Max(0, startLine);
        while (lines.Count < max && from <= last)
        {
            var span = FindNormalizedAnchorRange(document, anchorText, from, last, options);
            if (span == null || span.IsPartialFallback == true) break;
            lines.Add(span.StartPos.Line);
            from = span.StartPos.Line + 1;
        }
        return lines;
    }

    /// <summary>
    /// The refusal for an anchor that matches more than one place: the change does not say which one, and taking the first
    /// put code in the wrong place (2026-12-19: a task-menu item landed in the column menu, the first of five matches).
    /// </summary>
    public static string AmbiguousAnchorMessage(TextSnapshot document, string anchorText, int count, string where, AnchorSearchOptions? options = null,
        int startLine = 0, int? endLine = null)
    {
        var lines = AnchorMatchLines(document, anchorText, options, Math.Min(count, 8), startLine, endLine);
        string at = lines.Count > 1 ? $" (lines {string.Join(", ", lines.Select(l => l + 1))}{(count > lines.Count ? ", ..." : "")})" : "";
        return $"Ambiguous anchor: it matches {count} places in '{where}'{at}, so the change does not say where it goes. " +
               "Copy its code, paste it at the right place and Mark Done, or regenerate it.";
    }

    public static MatchSpan? FindNormalizedAnchorRange(
        TextSnapshot document,
        string anchorText,
        int startLine = 0,
        int? endLine = null,
        AnchorSearchOptions? options = null)
    {
        int lastLine = endLine ?? document.LineCount - 1;
        bool strict = options?.Strict == true;
        string cleaned = SanitizeLlmSnippet(anchorText);
        var normalizedAnchorLines = cleaned.Split('\n').Select(NormalizeLine).Where(l => l.Length > 0).ToList();

        if (normalizedAnchorLines.Count == 0)
        {
            return null;
        }

        int safeStart = Math.Max(0, startLine);
        int safeEnd = Math.Min(document.LineCount - 1, lastLine);
        // An empty range has no match; checked here because safeEnd - anchorLen + 1 below overflows when endLine is near int.MinValue.
        if (safeStart > safeEnd) return null;
        int anchorLen = normalizedAnchorLines.Count;
        var lines = new NormalizedLines(document);

        // 1. Strict line-by-line normalized match
        var exactMatches = new List<MatchSpan>();
        for (int currentLine = safeStart; currentLine <= safeEnd - anchorLen + 1; currentLine++)
        {
            string startLineText = lines.Normalized(currentLine);
            if (startLineText.Length == 0 || startLineText != normalizedAnchorLines[0])
            {
                continue;
            }

            bool matches = true;
            int matchedDocEndLine = currentLine;
            int anchorIdx = 0;

            for (int offset = 0; currentLine + offset <= safeEnd && anchorIdx < anchorLen; offset++)
            {
                string docLineText = lines.Normalized(currentLine + offset);
                if (docLineText.Length == 0) continue;

                if (docLineText != normalizedAnchorLines[anchorIdx])
                {
                    matches = false;
                    break;
                }

                matchedDocEndLine = currentLine + offset;
                anchorIdx++;
            }

            if (matches && anchorIdx == anchorLen)
            {
                exactMatches.Add(new MatchSpan(new Position(currentLine, 0), document.LineAt(matchedDocEndLine).Range.End, false));
            }
        }

        if (exactMatches.Count > 0)
        {
            return exactMatches[0] with { MatchCount = exactMatches.Count };
        }
        if (options?.ExactOnly == true)
        {
            return null;
        }

        // 2. Resilient Fallback: Punctuation-agnostic & substring match (handles trailing '{' omissions or slight LLM drift)
        var tokenAnchorLines = normalizedAnchorLines.Select(NormalizeSignatureTokens).Where(l => l.Length > 2).ToList(); // Ignore solitary '{' or '}' lines

        if (tokenAnchorLines.Count == 0)
        {
            return null;
        }

        if (strict)
        {
            // In strict mode (Direct Apply), require all token lines to match consecutively without guessing or partial line drops
            var strictTokenMatches = new List<MatchSpan>();
            for (int currentLine = safeStart; currentLine <= safeEnd; currentLine++)
            {
                string firstDocToken = lines.Tokens(currentLine);
                if (firstDocToken.Length <= 2) continue;
                if (!firstDocToken.Contains(tokenAnchorLines[0], StringComparison.Ordinal) && !tokenAnchorLines[0].Contains(firstDocToken, StringComparison.Ordinal))
                {
                    continue;
                }

                bool allTokenLinesMatched = true;
                int lastMatchedDocLine = currentLine;
                int docScanLine = currentLine + 1;
                int maxScanLimit = Math.Min(safeEnd, currentLine + Math.Max(normalizedAnchorLines.Count * 3, 30));

                for (int aIdx = 1; aIdx < tokenAnchorLines.Count; aIdx++)
                {
                    string aToken = tokenAnchorLines[aIdx];
                    bool foundNext = false;
                    for (int d = docScanLine; d <= maxScanLimit; d++)
                    {
                        string docToken = lines.Tokens(d);
                        if (docToken.Length <= 2) continue;
                        if (docToken.Contains(aToken, StringComparison.Ordinal) || aToken.Contains(docToken, StringComparison.Ordinal))
                        {
                            lastMatchedDocLine = d;
                            docScanLine = d + 1;
                            foundNext = true;
                            break;
                        }
                        break;
                    }
                    if (!foundNext)
                    {
                        allTokenLinesMatched = false;
                        break;
                    }
                }

                if (allTokenLinesMatched)
                {
                    int matchEnd = ExtendOverClosingLines(lines, normalizedAnchorLines, lastMatchedDocLine, safeEnd);
                    strictTokenMatches.Add(new MatchSpan(new Position(currentLine, 0), document.LineAt(matchEnd).Range.End, false));
                }
            }

            if (strictTokenMatches.Count == 0)
            {
                return null;
            }

            return strictTokenMatches[0] with { MatchCount = strictTokenMatches.Count };
        }

        for (int candidateIdx = 0; candidateIdx < tokenAnchorLines.Count; candidateIdx++)
        {
            string anchorTokenLine = tokenAnchorLines[candidateIdx];
            for (int currentLine = safeStart; currentLine <= safeEnd; currentLine++)
            {
                string docTokenLine = lines.Tokens(currentLine);
                if (docTokenLine.Length <= 2) continue;

                if (docTokenLine.Contains(anchorTokenLine, StringComparison.Ordinal) || anchorTokenLine.Contains(docTokenLine, StringComparison.Ordinal))
                {
                    int matchedStart = Math.Max(safeStart, currentLine - candidateIdx);

                    // Advance through document to track subsequence of anchor tokens, accounting for multiline expansion
                    int lastMatchedDocLine = matchedStart;
                    int docScanLine = matchedStart;
                    int matchedLineCount = 0;
                    int maxScanLimit = Math.Min(safeEnd, matchedStart + Math.Max(normalizedAnchorLines.Count * 4, 100));

                    for (int aIdx = candidateIdx; aIdx < tokenAnchorLines.Count; aIdx++)
                    {
                        string aToken = tokenAnchorLines[aIdx];
                        for (int d = docScanLine; d <= maxScanLimit; d++)
                        {
                            string docToken = lines.Tokens(d);
                            if (docToken.Length > 2 && (docToken.Contains(aToken, StringComparison.Ordinal) || aToken.Contains(docToken, StringComparison.Ordinal)))
                            {
                                lastMatchedDocLine = d;
                                docScanLine = d;
                                matchedLineCount++;
                                break;
                            }
                        }
                    }

                    bool isPartial = candidateIdx > 0 || matchedLineCount < tokenAnchorLines.Count;
                    int resolvedEnd = lastMatchedDocLine > matchedStart
                        ? ExtendOverClosingLines(lines, normalizedAnchorLines, lastMatchedDocLine, safeEnd)
                        : Math.Min(safeEnd, matchedStart + normalizedAnchorLines.Count - 1);

                    return new MatchSpan(new Position(matchedStart, 0), document.LineAt(resolvedEnd).Range.End, isPartial, 1);
                }
            }
        }

        return null;
    }

    /// <summary>
    /// The token fallback skips short lines ('}', ');'), so a match ends at the anchor's last token line. The anchor's
    /// closing lines after it belong to the span too: they are taken in order while the document's next non-blank lines
    /// equal them, or replacing the span would leave them behind (an extra '}').
    /// </summary>
    private static int ExtendOverClosingLines(NormalizedLines document, List<string> anchorLines, int lastMatchedLine, int safeEnd)
    {
        int first = anchorLines.Count;
        while (first > 0 && NormalizeSignatureTokens(anchorLines[first - 1]).Length <= 2) first--;

        int end = lastMatchedLine;
        int line = lastMatchedLine + 1;
        for (int i = first; i < anchorLines.Count; i++)
        {
            while (line <= safeEnd && document.Normalized(line).Length == 0) line++;
            if (line > safeEnd || document.Normalized(line) != anchorLines[i]) break;
            end = line++;
        }
        return end;
    }

    /// <summary>Lines of the anchor when it matches the document exactly once (strict whitespace-normalized match).</summary>
    public static LineSpan? FindUniqueAnchorLines(TextSnapshot document, string? anchor)
    {
        if (anchor == null || JsText.IsBlank(anchor)) return null;
        var span = FindNormalizedAnchorRange(document, anchor, 0, document.LineCount - 1, new AnchorSearchOptions(Strict: true));
        return span != null && (span.MatchCount ?? 1) == 1 ? new LineSpan(span.StartPos.Line, span.EndPos.Line) : null;
    }

    /// <summary>
    /// A document's lines normalized on first use, for one search (the core normalizes a line each time it reads it; the
    /// results are the same).
    /// </summary>
    private sealed class NormalizedLines(TextSnapshot document)
    {
        private readonly string?[] _normalized = new string?[document.LineCount];
        private readonly string?[] _tokens = new string?[document.LineCount];

        /// <summary>NormalizeLine of the line (the search reads only lines inside the document).</summary>
        public string Normalized(int line) => _normalized[line] ??= NormalizeLine(document.LineAt(line).Text);

        public string Tokens(int line) => _tokens[line] ??= NormalizeSignatureTokens(document.LineAt(line).Text);
    }
}
