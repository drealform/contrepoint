using System.Collections.Generic;

namespace WonderBuild.Hands.Host.Core.Locator;

/// <summary>
/// Where a located range came from (core/locator/types.ts). Markup: a whole markup element located structurally by tag
/// depth (no language-server symbols); trusted like AST. Anchor: a partial edit in a file kind that never returns
/// symbols, located by its anchor matching exactly once. <see cref="ResolutionSources.Name"/> gives the core's text
/// ("AST", "BRACE_HEURISTIC"...), which messages and the wire use.
/// </summary>
public enum ResolutionSource
{
    Ast,
    Markup,
    Anchor,
    BraceHeuristic,
    SignatureOnly,
    None,
}

public static class ResolutionSources
{
    /// <summary>The source as the core spells it: "AST", "MARKUP", "ANCHOR", "BRACE_HEURISTIC", "SIGNATURE_ONLY", "NONE".</summary>
    public static string Name(this ResolutionSource source) => source switch
    {
        ResolutionSource.Ast => "AST",
        ResolutionSource.Markup => "MARKUP",
        ResolutionSource.Anchor => "ANCHOR",
        ResolutionSource.BraceHeuristic => "BRACE_HEURISTIC",
        ResolutionSource.SignatureOnly => "SIGNATURE_ONLY",
        _ => "NONE",
    };
}

/// <summary>The outcome of locating a symbol (the language server's answer, or a fallback).</summary>
public sealed record SymbolResolutionResult
{
    public Range? Range { get; init; }
    public required ResolutionSource Source { get; init; }
    public required bool IsDegradedSignatureOnly { get; init; }
    public required string Reason { get; init; }

    /// <summary>Why the language server could not supply the range, when a fallback source was used instead.</summary>
    public string? AstFailureReason { get; init; }

    /// <summary>
    /// BraceHeuristic only: the closing brace was never found, so the range ends where the next declaration (or the
    /// parent's closing brace) starts. Arm &amp; Locate still selects it, with a warning to check it before pasting.
    /// </summary>
    public bool? BoundsGuessed { get; init; }

    /// <summary>Set when the language server returned the document's symbols and the target is not among them (e.g. it is being created).</summary>
    public IReadOnlyList<SymbolNode>? SymbolsWithoutTarget { get; init; }

    /// <summary>The language server returned no symbols at all for the document on every attempt.</summary>
    public bool? NoDocumentSymbols { get; init; }

    public SymbolKind? SymbolKind { get; init; }
    public SymbolNode? DocumentSymbol { get; init; }

    /// <summary>
    /// The type was chosen although the anchor pointed at its same-name member (a constructor): the replacement is only
    /// accepted if every other member of the type survives the edit.
    /// </summary>
    public bool? PreserveMembers { get; init; }

    /// <summary>
    /// The plan's qualified name chose this symbol, but its anchor occurs once, inside a same-name member of another type
    /// (that member's name, e.g. "StormEffect.Apply"). The name wins; the user is warned.
    /// </summary>
    public string? AnchorInOtherSymbol { get; init; }
}

/// <summary>The range a change replaces, deletes or inserts before, and how it was found.</summary>
public sealed record TargetRangeResolution
{
    public Range? Range { get; init; }
    public required ResolutionSource Source { get; init; }
    public required bool IsDegradedSignatureOnly { get; init; }
    public string? Reason { get; init; }
    public Range? SymbolContainerRange { get; init; }
    public SymbolKind? SymbolKind { get; init; }
    public SymbolNode? DocumentSymbol { get; init; }

    /// <summary>Set when the named target was absent and the anchor identified the existing declaration actually edited.</summary>
    public string? ResolvedTargetSymbol { get; init; }

    /// <summary>See <see cref="SymbolResolutionResult.PreserveMembers"/>.</summary>
    public bool? PreserveMembers { get; init; }

    /// <summary>Messages for the user about a weaker match (approximate anchor, enclosing scope); the editor shows them. Null when the core left them out.</summary>
    public IReadOnlyList<string>? Warnings { get; init; }
}

/// <summary>What the language-server symbol lookup is asked for; the editor runs the lookup, the core decides with its result.</summary>
/// <param name="FullSymbolReplacement">The whole-symbol replacement ("" for a whole-symbol delete); null for partial edits.</param>
public sealed record SymbolLookupRequest(string TargetSymbol, string? Anchor = null, string? FullSymbolReplacement = null);

/// <param name="ExactOnly">Only a line-by-line whitespace-normalized match of the whole anchor counts: no token or partial fallback.</param>
public sealed record AnchorSearchOptions(bool Strict = false, bool ExactOnly = false);

/// <summary>A matched span; <see cref="MatchCount"/> null reads as 1.</summary>
public sealed record MatchSpan(Position StartPos, Position EndPos, bool? IsPartialFallback = null, int? MatchCount = null);

public sealed record DeclarationMatch(int Line, int CandidateCount, string DisambiguatedBy, MatchSpan? MatchedSpan = null);
