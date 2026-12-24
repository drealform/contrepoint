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

        if (astResult.Range != null && !astResult.Ambiguous)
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

        // INVARIANT: several symbols of the name are never told apart by a weaker search of the text.
        if (astResult.Ambiguous) return astResult;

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
                Reason = $"Failed to locate '{targetSymbol}' via AST or normalized signature scan. " +
                         "Copy the change's code, paste it at the right place and Mark Done, or regenerate it.",
                SymbolsWithoutTarget = astResult.SymbolsWithoutTarget,
            };
        }

        // INVARIANT: the text fallbacks never pick the first of several places silently: an anchor (or, without one, a name)
        // found more than once is flagged Ambiguous, so direct apply refuses it and Arm & Locate names the other places.
        string? refusal = null;
        OtherPlaces? others = null;
        int anchorMatches = Math.Max(declMatch.MatchedSpan?.MatchCount ?? 1, declMatch.AmbiguousAnchorCount);
        if (anchorMatches > 1 || declMatch.SeveralDeclarations)
        {
            refusal = anchorMatches > 1 && !string.IsNullOrEmpty(anchor)
                ? NormalizedTextScanner.AmbiguousAnchorMessage(document, SignatureDisambiguator.SanitizeAnchor(anchor), anchorMatches, targetSymbol)
                : $"'{targetSymbol}' is declared on {declMatch.CandidateCount} lines and nothing tells which one is meant. " +
                  "Copy the change's code, paste it at the right place and Mark Done, or regenerate it.";
            others = declMatch.Others ?? NormalizedTextScanner.OtherMatches(document, SignatureDisambiguator.SanitizeAnchor(anchor!), anchorMatches);
            Logger.Warn("symbolLocator", refusal);

            // In markup the anchor is a line of the element, not the element: the first match's element is looked up by its tag.
            if (declMatch.MatchedSpan != null && MarkupLocator.IsMarkupDocument(document))
            {
                var first = MarkupLocator.LocateMarkupElement(document, targetSymbol, anchor, fullSymbolReplacement, firstOfSeveral: true);
                return Flagged(new SymbolResolutionResult
                {
                    Range = first.Range,
                    Source = first.Range != null ? ResolutionSource.Markup : ResolutionSource.None,
                    IsDegradedSignatureOnly = false,
                    Reason = first.Reason,
                    AstFailureReason = astResult.Reason,
                    SymbolsWithoutTarget = astResult.SymbolsWithoutTarget,
                });
            }
        }

        SymbolResolutionResult Flagged(SymbolResolutionResult result) =>
            refusal == null ? result : result with { Ambiguous = true, Reason = refusal, OtherPlaces = others };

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
                    return Flagged(braceRes with { AstFailureReason = astResult.Reason, SymbolsWithoutTarget = astResult.SymbolsWithoutTarget });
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

        return Flagged(new SymbolResolutionResult
        {
            Range = sigRange,
            Source = ResolutionSource.SignatureOnly,
            IsDegradedSignatureOnly = declMatch.MatchedSpan == null,
            Reason = reason,
            AstFailureReason = astResult.Reason,
            SymbolsWithoutTarget = astResult.SymbolsWithoutTarget,
        });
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
