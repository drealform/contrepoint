using System;
using System.Collections.Generic;
using System.Diagnostics;
using WonderBuild.Core.Llm.PromptCache;
using WonderBuild.Core.Models;

namespace WonderBuild.Core.Orchestration.Pipelines.Stages;

/// <summary>The model, client and effort Phase 2 generates code with (the code-generation profile when one is set).</summary>
internal sealed record SynthesisModel(ModelProviderConfig Profile, ILlmClient Client, string? Effort, bool IsFallback);

/// <summary>
/// What Phase 2 produced, per target: the code, the anchor the synthesizer settled on, and the files it said it was
/// missing. Later passes overwrite earlier ones (a rebound's answer wins).
/// </summary>
internal sealed class SynthesisOutcome
{
    public SynthesisOutcome(SynthesisModel synthesisModel, RunSegment segment, Stopwatch duration)
    {
        SynthesisModel = synthesisModel;
        Segment = segment;
        Duration = duration;
    }

    public SynthesisModel SynthesisModel { get; }

    /// <summary>The run context Phase 2 was sent (its outline narrowed, unless it repeats Phase 1's for the prompt cache).</summary>
    public RunSegment Segment { get; set; }

    public Dictionary<string, string> Code { get; } = new(StringComparer.OrdinalIgnoreCase);
    public Dictionary<string, string> Anchors { get; } = new(StringComparer.OrdinalIgnoreCase);
    public Dictionary<string, IReadOnlyList<string>> MissingFiles { get; } = new(StringComparer.OrdinalIgnoreCase);
    /// <summary>The usages outside the plan the code step is shown (<see cref="Phases.PlannedCallerCheck"/>); null when none.</summary>
    public string? PlannedCallers { get; set; }
    /// <summary>TargetId → its review warning about callers outside the plan.</summary>
    public Dictionary<string, string> CallerWarnings { get; } = new(StringComparer.OrdinalIgnoreCase);
    /// <summary>TargetId → its review warning about a file it asked for that the workspace does not have.</summary>
    public Dictionary<string, string> MissingFileWarnings { get; } = new(StringComparer.OrdinalIgnoreCase);
    /// <summary>Phase 2's running time, from the start of the stage.</summary>
    public Stopwatch Duration { get; }

    /// <summary>Notes the anchor and missing files a synthesis result reports.</summary>
    public void Record(PromptExecutionProgress progress)
    {
        if (progress.StructuredPayload is not MutationCodeResult result || string.IsNullOrWhiteSpace(result.TargetId)) return;

        if (result.MissingFiles is { Count: > 0 } missing)
        {
            MissingFiles[result.TargetId] = missing;
        }

        if (result.Succeeded && !string.IsNullOrWhiteSpace(result.SearchAnchor))
        {
            Anchors[result.TargetId] = result.SearchAnchor.Trim();
        }
    }
}
