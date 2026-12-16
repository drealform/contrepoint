using System;
using System.Collections.Generic;
using WonderBuild.Core.Llm.Schemas;

namespace WonderBuild.Core.Llm.PromptCache;

public sealed record PrefixProofRecord(
    int SessionPrefixBytes = 0,
    string SessionPrefixHash = "",
    int RunPrefixBytes = 0,
    string RunPrefixHash = "",
    int TotalBytes = 0,
    int EstimatedSessionTokens = 0,
    int EstimatedRunTokens = 0,
    int EstimatedTotalTokens = 0
)
{
    // Alias for XAML and Diagnostics console bindings
    public int SessionPrefixLength => SessionPrefixBytes;

    // Parameterless constructor for LiteDB BsonMapper
    public PrefixProofRecord() : this(0, "", 0, "", 0, 0, 0, 0)
    {
    }
}

public sealed record PromptSegmentItem(
    string Id = "",
    string Name = "",
    string Content = "",
    int Bytes = 0,
    int EstimatedTokens = 0,
    double PercentOfTotal = 0.0,
    string CacheStatus = "",
    string AccentColorHex = "#FFFFFF",
    int OrderIndex = 0,
    double FluidHeight = 0.0
)
{
    // Foundation-Up: Volatile/Prompt layers at top (0..3); Cached bedrock at bottom (4..6).
    // "R" is the combined run context of records persisted before it was split into RC (source code) and RA (AST & structure).
    public int LogicalOrder => Id?.ToUpperInvariant() switch
    {
        "T1" => 0,
        "RC" => 1,
        "R"  => 1,
        "RA" => 2,
        "H0" => 3,
        "L1" => 4,
        "L0" => 5,
        "T0" => 6,
        _    => 99
    };

    public const double MinLabelFluidHeight = 16.0;

    public bool IsCachedTier => LogicalOrder is >= 4 and < 99;

    public bool IsRunContext => Id?.ToUpperInvariant() is "R" or "RA" or "RC";

    // Suppress label pill when rendered stratum height cannot fit the text pill (~15px);
    // fallback to PercentOfTotal >= 8.0 when FluidHeight has not yet been layout-calculated.
    public bool HasVisibleLabel => FluidHeight > 0.0
        ? FluidHeight >= MinLabelFluidHeight
        : PercentOfTotal >= 8.0;

    public string TierColorHex => Id?.ToUpperInvariant() switch
    {
        // Top Tiers: Volatile Distillate
        "T1" => "#FACC15", // Luminous Solar Gold (User Prompt & Directives)
        "RC" => "#38BDF8", // Luminous Sky Azure (Run Context: Source Code)
        "R"  => "#38BDF8", // Luminous Sky Azure (legacy combined Run Context)
        "RA" => "#2DD4BF", // Luminous Aqua Teal (Run Context: AST & Structure)
        "H0" => "#C084FC", // Luminous Amethyst Orchid (Conversation Journal)

        // Bottom Tiers: Cached Foundation Bedrock
        "L1" => "#1E3A8A", // Deep Imperial Cobalt (Workspace Knowledge)
        "L0" => "#0F4A42", // Deep Verdigris / Forest Earth (System Instruction)
        "T0" => "#1E293B", // Deep Obsidian Slate (Apparatus / Tools Header)
        _    => AccentColorHex
    };

    public string AlchemicalSigil => Id?.ToUpperInvariant() switch
    {
        "T1" => "\U0001F71A", // Opus Directivum
        "RC" => "\U0001F704", // Materia Praesens
        "R"  => "\U0001F704", // Materia Praesens
        "RA" => "\U0001F70D", // Schema Structurae
        "H0" => "\U0001F761", // Chronica Actorum
        "L1" => "\U0001F703", // Corpus Scientia
        "L0" => "\U0001F701", // Prima Mandatum
        "T0" => "\U0001F71B", // Apparatus Sigils
        _    => "\U0001F76E"
    };

    public string AlchemicalName => Id?.ToUpperInvariant() switch
    {
        "T1" => "Opus Directivum",
        "RC" => "Materia Praesens",
        "R"  => "Materia Praesens",
        "RA" => "Schema Structurae",
        "H0" => "Chronica Actorum",
        "L1" => "Corpus Scientia",
        "L0" => "Prima Mandatum",
        "T0" => "Apparatus Sigils",
        _    => Name
    };

    public PromptSegmentItem() : this("", "", "", 0, 0, 0.0, "", "#FFFFFF", 0, 0.0)
    {
    }
}

public sealed record PromptCompositionRecord(
    PrefixProofRecord? Proof = null,
    IReadOnlyList<PromptSegmentItem>? Segments = null,
    int ExpectedCacheableTokens = 0,
    int ActualCachedTokens = 0,
    string CacheVerdict = "Awaiting Execution",
    string CacheVerdictDetail = "",
    bool IsCacheHit = false,
    string PhaseId = "",
    string PhaseName = "",
    string CallSummary = ""
) : IStructuredPayload
{
    public PrefixProofRecord Proof { get; init; } = Proof ?? new PrefixProofRecord();
    public IReadOnlyList<PromptSegmentItem> Segments { get; init; } = Segments ?? Array.Empty<PromptSegmentItem>();

    /// <summary>
    /// What the phase's call used, set when its response completed (the provider's figures, or the transport's estimate
    /// for a provider that reports none); 0 while it runs, when it failed, and in records saved before these existed.
    /// </summary>
    public int InputTokens { get; init; }
    public int OutputTokens { get; init; }

    /// <summary>The phase's finished calls counted in these figures (a phase can make several, e.g. Phase 2 per change).</summary>
    public int Calls { get; init; }

    /// <summary>The part of <see cref="ActualCachedTokens"/> a kept proxy chat already held: Brain's estimate, not the provider's.</summary>
    public int HeldByChatTokens { get; init; }

    /// <summary>The pipeline's own note on this phase's cache (its [P0 CACHE] / [P2 CACHE] line, or why nothing caches); empty when none.</summary>
    public string CacheNote { get; init; } = "";

    /// <summary>The context window of the profile the run used; 0 when not recorded.</summary>
    public int ContextWindow { get; init; }

    // Forwarding accessors for XAML bindings
    public string SessionPrefixHash => Proof.SessionPrefixHash;
    public int SessionPrefixLength => Proof.SessionPrefixBytes;
    public int SessionPrefixBytes => Proof.SessionPrefixBytes;

    // Parameterless constructor for LiteDB BsonMapper
    public PromptCompositionRecord() : this(
        new PrefixProofRecord(),
        Array.Empty<PromptSegmentItem>(),
        0,
        0,
        "Awaiting Execution",
        "",
        false,
        "",
        "",
        "")
    {
    }
}