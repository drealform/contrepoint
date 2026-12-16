using System;
using WonderBuild.Core.Llm;

namespace WonderBuild.Core.Telemetry;

/// <summary>How a call asked for its answer: a forced tool call, a JSON-schema response format, or free text.</summary>
public static class LlmOutputModes
{
    public const string Tools = "tools";
    public const string Json = "json";
    public const string Text = "text";
}

/// <summary>
/// Phase ids and names a caller sets on its dispatches. The ids (<see cref="Discovery"/>, <see cref="Design"/>,
/// <see cref="Synthesis"/>, <see cref="Plan"/>, <see cref="WarmUp"/>) go in <see cref="LlmDispatchTelemetry.PhaseId"/>; the rest are names.
/// </summary>
public static class LlmDispatchPhases
{
    /// <summary>Phase 0 of a run (Hydration): the file requisition call.</summary>
    public const string Discovery = "Phase 0";

    /// <summary>Phase 1 of a run (Design), its second pass included.</summary>
    public const string Design = "Phase 1";

    /// <summary>Phase 2 of a run (Coding), single or batch.</summary>
    public const string Synthesis = "Phase 2";

    /// <summary>The Plan mode call that slices a goal into tasks.</summary>
    public const string Plan = "Plan";

    /// <summary>A prompt-cache warm-up (RunContextWarmUp): in Health, never part of a task's run.</summary>
    public const string WarmUp = "WarmUp";

    /// <summary>A Quick Ask question (docs/quick-ask.md): logged and in Health, never part of a task's run.</summary>
    public const string QuickAsk = "QuickAsk";

    /// <summary>Compact Journal: the model summarises the session journal; never part of a task's run.</summary>
    public const string JournalCompaction = "JournalCompaction";

    /// <summary>A suggested commit message (docs/workspace-commits.md); never part of a task's run.</summary>
    public const string CommitMessage = "CommitMessage";

    /// <summary>On-demand Architecture DAG call: Level 1 extraction or patch, or Refine Subsystems (docs/reference.md, Architecture); never part of a task's run.</summary>
    public const string ArchitectureExtraction = "ArchitectureExtraction";
}

/// <summary>
/// Detailed diagnostic record for a single LLM API attempt or streaming execution. <c>PhaseName</c> is for display;
/// <c>PhaseId</c> is the run phase or Plan call the dispatch belongs to (an <see cref="LlmDispatchPhases"/> id, or a
/// consultation's prompt type), null for a call that named none.
/// </summary>
public sealed record LlmDispatchTelemetry(
    Guid DispatchId,
    DateTime TimestampUtc,
    string PhaseName,
    string ProfileName,
    string ModelName,
    string Endpoint,
    bool IsFallback,
    long TtfsMs,
    long TotalElapsedMs,
    int InputTokens,
    int OutputTokens,
    int CachedTokens,
    double IngestionTokensPerSec,
    double GenerationTokensPerSec,
    bool WasSuccessful,
    string? ErrorMessage,
    string? ReasoningEffort = null,
    string OutputMode = LlmOutputModes.Text,
    ProviderUsageLimits? UsageLimits = null,
    bool WasCancelled = false,
    string? PhaseId = null
)
{
    public double EffectiveTotalElapsedSeconds => Math.Max(0.001, TotalElapsedMs / 1000.0);
    public double CacheHitPercentage => InputTokens > 0 ? Math.Min(100.0, (CachedTokens / (double)InputTokens) * 100.0) : 0.0;
}
