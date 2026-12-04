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

/// <summary>Phase names a caller sets on its dispatches explicitly (most are derived from the output schema).</summary>
public static class LlmDispatchPhases
{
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
/// Detailed diagnostic record for a single LLM API attempt or streaming execution.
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
    bool WasCancelled = false
)
{
    public double EffectiveTotalElapsedSeconds => Math.Max(0.001, TotalElapsedMs / 1000.0);
    public double CacheHitPercentage => InputTokens > 0 ? Math.Min(100.0, (CachedTokens / (double)InputTokens) * 100.0) : 0.0;
}
