using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using static WonderBuild.Hands.Host.Core.Locator.NormalizedTextScanner;

namespace WonderBuild.Hands.Host.Core.Locator;

/// <summary>
/// Finds a symbol's declaration line by text when the language server cannot (core/locator/signatureDisambiguator.ts):
/// declaration-like lines naming it, told apart by the anchor, shared words and the enclosing type.
/// </summary>
public static class SignatureDisambiguator
{
    private static readonly Regex ControlFlow = new(
        $"^{JsText.Space}*(if|else|for|foreach|while|switch|catch|using|lock|return|new|await|throw|yield){JsText.Boundary}", RegexOptions.CultureInvariant);

    private static readonly Regex BodylessModifier = new($"{JsText.Boundary}(abstract|extern|partial|interface){JsText.Boundary}", RegexOptions.CultureInvariant);

    /// <summary>
    /// Extracts bags of alphanumeric words from a string to compute resilient overlap scores even when the LLM outputs
    /// mangled syntax.
    /// </summary>
    private static List<string> ExtractWordTokens(string text) =>
        IdentifierTokens(JsText.ToLower(text)).Where(w => w.Length > 1).ToList();

    /// <summary>The anchor as the declaration search reads it (the model's snippet cleaned up).</summary>
    public static string SanitizeAnchor(string anchorText) => SanitizeLlmSnippet(anchorText);

    public static DeclarationMatch? ResolveDeclarationLine(TextSnapshot document, string targetSymbol, string? anchorText = null)
    {
        try
        {
            string baseId = ExtractBaseIdentifier(targetSymbol);
            string cleanAnchor = !string.IsNullOrEmpty(anchorText) ? SanitizeLlmSnippet(anchorText) : "";
            var anchorSpan = cleanAnchor.Length > 0
                ? FindNormalizedAnchorRange(document, cleanAnchor, 0, document.LineCount - 1)
                : null;

            if (baseId.Length == 0)
            {
                if (anchorSpan != null)
                {
                    return new DeclarationMatch(anchorSpan.StartPos.Line, 1, "anchor-only-no-symbol", anchorSpan);
                }
                return null;
            }

            string? parentQualifier = ExtractParentQualifier(targetSymbol);

            var declRegex = JsText.Pattern(
                $"{JsText.Boundary}(?:(?:{IgnoreCase("public|private|protected|internal|static|async|virtual|override|abstract|sealed|partial|export|default|function|def|fn|func|class|struct|interface|record|enum")}){JsText.Boundary}[^;={{}}()]*{JsText.Boundary})?{IgnoreCase(JsText.Escape(baseId))}{JsText.Space}*(?:<[^>]*>)?{JsText.Space}*(?:\\(|\\{{|:|{JsText.End})");

            var candidates = new List<int>();
            var looseSubstringMatches = new List<int>();

            for (int i = 0; i < document.LineCount; i++)
            {
                string trimmed = JsText.Trim(document.LineAt(i).Text);
                if (trimmed.Length == 0 || trimmed.StartsWith("//", StringComparison.Ordinal) || trimmed.StartsWith("/*", StringComparison.Ordinal) || trimmed.StartsWith('*'))
                {
                    continue;
                }

                if (JsText.ToLower(trimmed).Contains(baseId, StringComparison.Ordinal))
                {
                    looseSubstringMatches.Add(i);
                }

                if (ControlFlow.IsMatch(trimmed)) continue;
                if (trimmed.EndsWith(");", StringComparison.Ordinal) && !BodylessModifier.IsMatch(trimmed))
                {
                    continue;
                }
                if (JsText.IsMatch(declRegex, trimmed, "signatureDisambiguator"))
                {
                    candidates.Add(i);
                }
            }

            // Safety Net 1: If strict declaration regex found nothing, fall back to anchorSpan or loose identifier match
            if (candidates.Count == 0)
            {
                if (anchorSpan != null)
                {
                    return new DeclarationMatch(anchorSpan.StartPos.Line, 1, "anchor-direct-fallback", anchorSpan);
                }
                if (looseSubstringMatches.Count > 0)
                {
                    return new DeclarationMatch(looseSubstringMatches[0], looseSubstringMatches.Count, "loose-substring-fallback");
                }
                return null;
            }

            if (candidates.Count == 1)
            {
                return new DeclarationMatch(candidates[0], 1, "unique-symbol");
            }

            // Disambiguation 1: Anchor matched a specific span in the file
            if (anchorSpan != null)
            {
                int anchorLine = anchorSpan.StartPos.Line;
                int exactIndex = candidates.FindIndex(c => Math.Abs(c - anchorLine) <= 2);
                if (exactIndex >= 0)
                {
                    return new DeclarationMatch(candidates[exactIndex], candidates.Count, "normalized-anchor-span");
                }
                var precedingCandidates = candidates.Where(c => c <= anchorLine).ToList();
                if (precedingCandidates.Count > 0)
                {
                    return new DeclarationMatch(precedingCandidates[^1], candidates.Count, "enclosing-anchor-scope");
                }
            }

            // Disambiguation 2: Token overlap & parameter scoring (resilient against multi-line garbage anchors)
            var anchorWords = new HashSet<string>(ExtractWordTokens($"{targetSymbol} {cleanAnchor}"), StringComparer.Ordinal);
            // The qualifier is escaped: it may hold '$' (an identifier character in JavaScript), which a pattern reads as the end.
            var enclosingType = !string.IsNullOrEmpty(parentQualifier)
                ? JsText.Pattern($"{JsText.Boundary}(class|struct|interface|record){JsText.Space}+{JsText.Escape(parentQualifier)}{JsText.Boundary}")
                : null;

            int bestLine = candidates[0];
            int bestScore = -1;

            foreach (int candLine in candidates)
            {
                int score = 0;
                string multiLineHeader = string.Join(" ",
                    document.LineAt(candLine).Text,
                    candLine + 1 < document.LineCount ? document.LineAt(candLine + 1).Text : "",
                    candLine + 2 < document.LineCount ? document.LineAt(candLine + 2).Text : "");

                foreach (string word in ExtractWordTokens(multiLineHeader))
                {
                    if (word != baseId && anchorWords.Contains(word))
                    {
                        score += 15; // Boost for every shared parameter type, parameter name, or modifier
                    }
                }

                // Check enclosing class qualifier if present
                if (enclosingType != null)
                {
                    for (int up = candLine - 1; up >= Math.Max(0, candLine - 150); up--)
                    {
                        string upText = JsText.ToLower(document.LineAt(up).Text);
                        if (JsText.IsMatch(enclosingType, upText, "signatureDisambiguator"))
                        {
                            score += 50;
                            break;
                        }
                    }
                }

                if (score > bestScore)
                {
                    bestScore = score;
                    bestLine = candLine;
                }
            }

            return new DeclarationMatch(bestLine, candidates.Count, bestScore > 0 ? $"word-overlap-score({bestScore})" : "first-candidate-fallback");
        }
        catch (Exception err)
        {
            Logger.Warn("signatureDisambiguator", $"Could not search for the declaration of '{targetSymbol}': {err.Message}");
            return null;
        }
    }

    /// <summary>
    /// A pattern fragment matched as JavaScript's i flag (without u) matches it: each character outside an escape becomes
    /// the class of every UTF-16 unit with the same canonical form (JavaScript's Canonicalize, <see cref="JsText.Canonicalize"/>). .NET's IgnoreCase differs (it matches the Kelvin sign to
    /// 'k' and the long s to 's', JavaScript does not). Escapes ("\x") and the characters |()?*+ pass through unchanged.
    /// </summary>
    internal static string IgnoreCase(string pattern)
    {
        var b = new StringBuilder(pattern.Length * 4);
        for (int i = 0; i < pattern.Length; i++)
        {
            char c = pattern[i];
            if (c == '\\' && i + 1 < pattern.Length)
            {
                b.Append(c).Append(pattern[++i]);
                continue;
            }
            if (c is '|' or '(' or ')' or '?' or '*' or '+' or ':' or '<' or '>' or '=' or '!')
            {
                b.Append(c);
                continue;
            }
            var same = Equivalents(c);
            if (same.Count == 1)
            {
                AppendLiteral(b, c);
                continue;
            }
            b.Append('[');
            foreach (char e in same) AppendClassMember(b, e);
            b.Append(']');
        }
        return b.ToString();
    }

    private static void AppendLiteral(StringBuilder b, char c)
    {
        if (char.IsLetterOrDigit(c) || c == '_') b.Append(c);
        else b.Append("\\u").Append(((int)c).ToString("X4"));
    }

    private static void AppendClassMember(StringBuilder b, char c) => b.Append("\\u").Append(((int)c).ToString("X4"));

    private static readonly Lazy<Dictionary<char, List<char>>> ByCanonical = new(() =>
    {
        var map = new Dictionary<char, List<char>>();
        for (int u = 0; u <= 0xFFFF; u++)
        {
            char c = (char)u;
            char canonical = JsText.Canonicalize(c);
            if (!map.TryGetValue(canonical, out var list)) map[canonical] = list = new List<char>();
            list.Add(c);
        }
        return map;
    });

    private static List<char> Equivalents(char c) => ByCanonical.Value[JsText.Canonicalize(c)];
}
