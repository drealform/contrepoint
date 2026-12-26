using System;
using System.Collections.Generic;
using WonderBuild.Hands.Host.Core.Locator;

namespace WonderBuild.Hands.Host.Core;

/// <summary>
/// The Brain's change as the core reads it (LocateMutationPayload of the Hands protocol). <see cref="Action"/> is the
/// action as sent: the core reads it (any case, trimmed) and refuses an unknown one with its own message.
/// <see cref="Anchor"/> null is an anchor left out of the message. <see cref="RefuseIfEdited"/>: Arm &amp; Locate too refuses
/// code edited since the change was generated (the user's setting); off, it selects the code and warns.
/// </summary>
public sealed record LocateMutationPayload(
    string MutationId,
    string FilePath,
    string Action,
    string? TargetSymbol = null,
    string? Anchor = null,
    string? ExpectedReplacement = null,
    string? ArmSessionToken = null,
    string? BaselineText = null,
    bool RefuseIfEdited = false)
{
    /// <summary>The fields the conflict check reads.</summary>
    public DriftCheckedChange Drift => new(Action, TargetSymbol, BaselineText);
}

/// <summary>
/// Everything the core needs to locate a change and plan its edit, with no callback into the editor: the document, the
/// language server's symbols for it (already fetched), and the change.
/// </summary>
/// <param name="Symbols">The document's symbol tree; empty or null when the language server returned none.</param>
/// <param name="Mode">Arm: Arm &amp; Locate (non-strict locating); Direct: direct apply (strict). See <see cref="PlanMode"/>.</param>
/// <param name="SymbolProviderKnown">
/// The language server has returned symbols for this file kind before; null reads as "symbols were given". An editor
/// whose server is still loading waits for it before calling; the core then treats no symbols as "this kind has none".
/// </param>
public sealed record LocateAndPlanInput(
    TextSnapshot Document,
    IReadOnlyList<SymbolNode>? Symbols,
    LocateMutationPayload Payload,
    PlanMode Mode,
    bool? SymbolProviderKnown = null);

/// <param name="Resolution">How the target was located; null when locating itself refused.</param>
public sealed record LocateAndPlanResult(EditPlanResult Plan, TargetRangeResolution? Resolution);

/// <summary>Locates a change and plans its edit (core/locateAndPlan.ts): <c>locator/locateAndPlan</c>.</summary>
public static class LocateAndPlan
{
    public static LocateAndPlanResult Run(LocateAndPlanInput input)
    {
        var document = input.Document;
        var payload = input.Payload;
        var mode = input.Mode;
        var request = AnchorMatcher.SymbolLookupFor(payload, document.FileName);

        SymbolResolutionResult? symbolResult = null;
        if (request != null)
        {
            symbolResult = SymbolLocator.LocateSymbolRange(document, request, AstResultFrom(document, input.Symbols, request),
                new SymbolFallbackOptions { SymbolProviderKnown = input.SymbolProviderKnown ?? (input.Symbols is { Count: > 0 }) });
        }

        TargetRangeResolution resolution;
        try
        {
            resolution = AnchorMatcher.ResolveTargetRange(document, payload, strict: mode == PlanMode.Direct, symbolResult);
        }
        catch (Exception err)
        {
            return new LocateAndPlanResult(new EditPlanRefusal(RefusalStage.Locator, err.Message), null);
        }
        return new LocateAndPlanResult(EditPlan.PlanEdit(document, payload, resolution, mode), resolution);
    }

    /// <summary>The language server's answer for the requested symbol, as the editor's lookup reports it after its retries.</summary>
    private static SymbolResolutionResult AstResultFrom(TextSnapshot document, IReadOnlyList<SymbolNode>? symbols, SymbolLookupRequest request)
    {
        if (symbols == null || symbols.Count == 0)
        {
            return new SymbolResolutionResult
            {
                Source = ResolutionSource.None,
                IsDegradedSignatureOnly = false,
                Reason = "LSP returned 0 document symbols.",
                NoDocumentSymbols = true,
            };
        }
        var match = SymbolMatching.MatchSymbolInTree(document, symbols, request);
        if (match.Result is { } found) return found;
        return new SymbolResolutionResult
        {
            Source = ResolutionSource.None,
            IsDegradedSignatureOnly = false,
            Reason = $"Symbol '{request.TargetSymbol}' not found in AST.",
            SymbolsWithoutTarget = symbols,
        };
    }
}
