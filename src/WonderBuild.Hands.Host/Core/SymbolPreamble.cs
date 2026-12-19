using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;

namespace WonderBuild.Hands.Host.Core;

/// <summary>
/// A whole-symbol replace covers the language server's span of the symbol, which starts at its attributes, decorators or
/// doc comment (its "preamble"), above the declaration line the plan's anchor names (core/symbolPreamble.ts). The
/// replacement must therefore carry that preamble too, changed or not. This check catches a replacement that silently
/// drops it, without per-language rules: the preamble is whatever the span holds above the declaration line.
/// </summary>
public static class SymbolPreamble
{
    private static readonly Regex Spaces = new(JsText.Space + "+", RegexOptions.CultureInvariant);

    /// <summary>
    /// Language servers disagree on whether a symbol's range covers its doc comment (Roslyn starts at the attributes). A
    /// whole-symbol action owns its doc comment, so the span is extended up over the doc comments directly above it: '///'
    /// lines and whole '/** ... */' blocks. An ordinary block comment, a '//' or '#' comment, a blank or any other line
    /// stops the extension, so a comment is never taken in part.
    /// </summary>
    public static int StartIncludingDocComment(Func<int, string> lineAt, int spanStartLine)
    {
        int start = spanStartLine;
        while (start > 0)
        {
            string above = JsText.Trim(lineAt(start - 1));
            if (above.StartsWith("///", StringComparison.Ordinal))
            {
                start--;
                continue;
            }

            if (!above.EndsWith("*/", StringComparison.Ordinal)) break;
            int? opener = BlockCommentOpener(lineAt, start - 1);
            if (opener == null || !JsText.Trim(lineAt(opener.Value)).StartsWith("/**", StringComparison.Ordinal)) break;
            start = opener.Value;
        }
        return start;
    }

    /// <summary>The line that opens the block comment ending on closingLine, or null when it cannot be told for sure.</summary>
    private static int? BlockCommentOpener(Func<int, string> lineAt, int closingLine)
    {
        for (int line = closingLine; line >= 0; line--)
        {
            string text = JsText.Trim(lineAt(line));
            if (text.StartsWith("/*", StringComparison.Ordinal)) return line;
            if (line < closingLine && text.Contains("*/", StringComparison.Ordinal)) return null;
        }
        return null;
    }

    private static string Normalize(string line) => Spaces.Replace(JsText.Trim(line), " ");

    private static string[] SplitLines(string text) => text.Split('\n').Select(l => l.EndsWith('\r') ? l.Substring(0, l.Length - 1) : l).ToArray();

    private static string? FirstNonBlankLine(string? text) =>
        text == null ? null : SplitLines(text).Select(Normalize).FirstOrDefault(line => line.Length > 0);

    /// <summary>
    /// The original preamble lines the replacement omits entirely, or null when there is nothing to refuse: no preamble, no
    /// locatable declaration line, or a replacement that keeps (or rewrites) its preamble.
    /// </summary>
    public static List<string>? FindOmittedPreamble(string originalSpan, string? anchor, string replacement)
    {
        string? declaration = FirstNonBlankLine(anchor);
        if (string.IsNullOrEmpty(declaration)) return null;

        var originalLines = SplitLines(originalSpan).Select(Normalize).ToList();
        int declarationIndex = originalLines.FindIndex(line => line.Contains(declaration, StringComparison.Ordinal));
        if (declarationIndex <= 0) return null;

        var preamble = originalLines.Take(declarationIndex).Where(line => line.Length > 0).ToList();
        if (preamble.Count == 0) return null;

        var replacementLines = SplitLines(replacement).Select(Normalize).Where(line => line.Length > 0).ToList();
        if (preamble.Any(line => replacementLines.Contains(line))) return null;

        // A replacement that writes its own preamble (new attributes or doc text) before the declaration is a deliberate change.
        int replacementDeclaration = replacementLines.FindIndex(line => line.Contains(declaration, StringComparison.Ordinal));
        if (replacementDeclaration > 0) return null;

        return preamble;
    }

    /// <summary>
    /// The line of originalSpan (counted from its first line) holding the declaration the anchor names; null when it is
    /// not found or is the span's first line. Arm &amp; Locate starts its selection there when the replacement omits the
    /// whole preamble, so the preamble stays as it is instead of being overwritten.
    /// </summary>
    public static int? DeclarationLineOffset(string originalSpan, string? anchor)
    {
        string? declaration = FirstNonBlankLine(anchor);
        if (string.IsNullOrEmpty(declaration)) return null;
        int index = SplitLines(originalSpan).Select(Normalize).ToList().FindIndex(line => line.Contains(declaration, StringComparison.Ordinal));
        return index > 0 ? index : null;
    }

    /// <summary>Arm &amp; Locate's warning when it keeps an omitted preamble by selecting from the declaration down.</summary>
    public static string KeptPreambleWarning(string? symbol, IReadOnlyList<string> omitted)
    {
        string shown = string.Join(" ", omitted.Take(3));
        string more = omitted.Count > 3 ? $" (+{omitted.Count - 3} more)" : "";
        return $"Contrepoint: the replacement for '{symbol ?? "symbol"}' starts at its declaration and leaves out its " +
            $"attributes/doc comment ({shown}{more}). The selection starts at the declaration, so they stay unchanged.";
    }

    /// <summary>The refusal reason for an omitted preamble, short enough for a status line.</summary>
    public static string OmittedPreambleReason(string? symbol, IReadOnlyList<string> omitted)
    {
        string shown = string.Join(" ", omitted.Take(3));
        string more = omitted.Count > 3 ? $" (+{omitted.Count - 3} more)" : "";
        return $"Refused: the replacement for '{symbol ?? "symbol"}' omits its attributes/doc comment ({shown}{more}). " +
            "A whole-symbol replace must repeat them, changed or not.";
    }
}
