using System;

namespace WonderBuild.Hands.Host.Core.Locator;

public sealed record SymbolFallbackOptions
{
    /// <summary>The editor's language server has returned symbols for this file kind before (so none now means "not ready").</summary>
    public bool SymbolProviderKnown { get; init; }
}

/// <summary>Locates a symbol from the language server's answer or, without one, by fallbacks (core/locator/symbolLocator.ts).</summary>
public static class SymbolLocator
{
    /// <summary>
    /// Locates a symbol given the language server's answer (astResult): that range when it has one, else, in order, a
    /// markup element by tag depth, a unique anchor in a file kind without symbols, a balanced brace block from the
    /// declaration line, or the declaration line itself (flagged as degraded).
    /// </summary>
    public static SymbolResolutionResult LocateSymbolRange(
        TextSnapshot document,
        SymbolLookupRequest request,
        SymbolResolutionResult astResult,
        SymbolFallbackOptions options)
    {
        string targetSymbol = request.TargetSymbol;
        string? anchor = request.Anchor;
        string? fullSymbolReplacement = request.FullSymbolReplacement;

        if (astResult.Range != null)
        {
            return astResult;
        }

        Logger.Warn("symbolLocator", $"LSP AST failed for '{targetSymbol}': {astResult.Reason}");

        // Markup has no language-server symbols in most setups; a whole element is still located structurally.
        if (MarkupLocator.IsMarkupDocument(document))
        {
            var markup = MarkupLocator.LocateMarkupElement(document, targetSymbol, anchor, fullSymbolReplacement);
            if (markup.Range != null)
            {
                Logger.Info("symbolLocator", markup.Reason);
                return new SymbolResolutionResult
                {
                    Range = markup.Range,
                    Source = ResolutionSource.Markup,
                    IsDegradedSignatureOnly = false,
                    Reason = markup.Reason,
                    AstFailureReason = astResult.Reason,
                };
            }
            Logger.Warn("symbolLocator", $"Markup element lookup failed for '{targetSymbol}': {markup.Reason}");
        }

        var anchored = LocateBySymbolFreeAnchor(document, astResult, options.SymbolProviderKnown, anchor, fullSymbolReplacement);
        if (anchored != null)
        {
            Logger.Info("symbolLocator", anchored.Reason);
            return anchored;
        }

        // 2. Locate exact declaration line (overload & multi-class aware)
        var declMatch = SignatureDisambiguator.ResolveDeclarationLine(document, targetSymbol, anchor);
        if (declMatch == null)
        {
            return new SymbolResolutionResult
            {
                Source = ResolutionSource.None,
                IsDegradedSignatureOnly = false,
                Reason = $"Failed to locate '{targetSymbol}' via AST or normalized signature scan.",
                SymbolsWithoutTarget = astResult.SymbolsWithoutTarget,
            };
        }

        // INVARIANT: the text fallbacks never pick the first of several places: an anchor (or, without one, a name) found
        // more than once is refused, never guessed.
        if ((declMatch.MatchedSpan?.MatchCount ?? 1) > 1
            || (declMatch.DisambiguatedBy == "loose-substring-fallback" && declMatch.CandidateCount > 1))
        {
            string ambiguous = declMatch.MatchedSpan != null && !string.IsNullOrEmpty(anchor)
                ? NormalizedTextScanner.AmbiguousAnchorMessage(document, SignatureDisambiguator.SanitizeAnchor(anchor), declMatch.MatchedSpan.MatchCount!.Value, targetSymbol)
                : $"'{targetSymbol}' is named on {declMatch.CandidateCount} lines and nothing tells which one is meant. " +
                  "Copy the change's code, paste it at the right place and Mark Done, or regenerate it.";
            Logger.Warn("symbolLocator", ambiguous);
            return new SymbolResolutionResult
            {
                Source = ResolutionSource.None,
                IsDegradedSignatureOnly = false,
                Reason = ambiguous,
                AstFailureReason = astResult.Reason,
                SymbolsWithoutTarget = astResult.SymbolsWithoutTarget,
            };
        }

        // 3. Brace balancing from the declaration line (C-family languages). Direct apply never trusts it (AnchorMatcher's
        // trusted sources); Arm & Locate selects it, and warns when its end is a guess (BoundsGuessed).
        // INVARIANT: not from a matched anchor span: that line is the anchor, not a declaration, and its span is kept below.
        if (declMatch.MatchedSpan == null && BraceScanner.BraceLanguages.Contains(document.LanguageId))
        {
            try
            {
                var braceRes = BraceScanner.ScanBalancedBlock(document, declMatch.Line);
                if (braceRes.Range != null)
                {
                    Logger.Info("symbolLocator", $"Brace heuristic SUCCEEDED: {braceRes.Reason}");
                    return braceRes with { AstFailureReason = astResult.Reason, SymbolsWithoutTarget = astResult.SymbolsWithoutTarget };
                }
            }
            catch (Exception err)
            {
                Logger.Error("symbolLocator", $"Brace heuristic error: Error: {err.Message}");
            }
        }

        // 4. Safe Fallback: Select disambiguated signature line or preserved anchor span and warn user
        var sigRange = declMatch.MatchedSpan != null
            ? new Range(declMatch.MatchedSpan.StartPos, declMatch.MatchedSpan.EndPos)
            : new Range(new Position(declMatch.Line, 0), document.LineAt(declMatch.Line).Range.End);

        string ambiguityInfo = declMatch.CandidateCount > 1
            ? $" ({declMatch.CandidateCount} candidates found; disambiguated via {declMatch.DisambiguatedBy})"
            : "";

        string reason = declMatch.MatchedSpan != null
            ? $"LSP unavailable ({astResult.Reason}). Matched full anchor span from L{declMatch.MatchedSpan.StartPos.Line + 1} to L{declMatch.MatchedSpan.EndPos.Line + 1}."
            : $"LSP unavailable ({astResult.Reason}). Selected signature at L{declMatch.Line + 1}{ambiguityInfo}.";

        Logger.Warn("symbolLocator", reason);

        return new SymbolResolutionResult
        {
            Range = sigRange,
            Source = ResolutionSource.SignatureOnly,
            IsDegradedSignatureOnly = declMatch.MatchedSpan == null,
            Reason = reason,
            AstFailureReason = astResult.Reason,
            SymbolsWithoutTarget = astResult.SymbolsWithoutTarget,
        };
    }

    /// <summary>
    /// A file kind that has never returned symbols this session (e.g. scene, config or data files) has no symbol scope to
    /// honor: a partial edit is located by its anchor when that matches exactly once. Whole-symbol replacements and kinds
    /// whose language server merely is not ready never take this path.
    /// </summary>
    private static SymbolResolutionResult? LocateBySymbolFreeAnchor(
        TextSnapshot document,
        SymbolResolutionResult astResult,
        bool symbolProviderKnown,
        string? anchor,
        string? fullSymbolReplacement)
    {
        if (astResult.NoDocumentSymbols != true || fullSymbolReplacement != null || symbolProviderKnown)
        {
            return null;
        }
        if (NormalizedTextScanner.FindUniqueAnchorLines(document, anchor) is not { } span) return null;

        return new SymbolResolutionResult
        {
            Range = new Range(span.Start, 0, span.End, document.LineAt(span.End).Text.Length),
            Source = ResolutionSource.Anchor,
            IsDegradedSignatureOnly = false,
            Reason = $"No symbols for this file kind; located by its unique anchor (L{span.Start + 1}-L{span.End + 1}).",
            AstFailureReason = astResult.Reason,
        };
    }
}
