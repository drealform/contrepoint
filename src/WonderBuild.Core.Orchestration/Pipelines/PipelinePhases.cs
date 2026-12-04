using System;
using WonderBuild.Core.Orchestration.Schemas;

namespace WonderBuild.Core.Orchestration.Pipelines;

/// <summary>
/// Pipeline phase identifiers shared by prompt compositions and LLM call records, so a call can be attributed to the
/// composition of the phase that made it.
/// </summary>
public static class PipelinePhases
{
    public const string Discovery = "Phase 0";
    public const string Planning = "Phase 1";
    public const string Synthesis = "Phase 2";

    /// <summary>
    /// The terminal Phase 1 pass after missing files were loaded. Only its prompt composition carries this id (saved in
    /// task logs); its LLM call is still attributed to <see cref="Planning"/> through <see cref="ForSchema"/>.
    /// </summary>
    public const string PlanningPass2 = "Phase 1 (Pass 2)";

    /// <summary>Display names of the phases' prompt compositions (Prompt Composition tab).</summary>
    public const string DiscoveryName = "Phase 0: Hydration";
    public const string PlanningName = "Phase 1: Design";
    public const string PlanningPass2Name = "Phase 1: Design (Pass 2)";
    public const string SynthesisName = "Phase 2: Coding";

    private const string LegacySynthesisPrefix = "Phase 2: Synthesis (";

    /// <summary>
    /// The current display name for a composition's saved phase name: runs saved before the rename (2026-11-20) keep
    /// their old names in the history.
    /// </summary>
    public static string DisplayName(string phaseName) => phaseName switch
    {
        "Phase 0: Workspace Discovery" => DiscoveryName,
        "Phase 1: Architectural Planning" => PlanningName,
        "Phase 1: Terminal Planning Pass" => PlanningPass2Name,
        _ when phaseName.StartsWith("Phase 2: Batch Synthesis", StringComparison.Ordinal) => SynthesisName,
        _ when phaseName.StartsWith(LegacySynthesisPrefix, StringComparison.Ordinal) =>
            $"{SynthesisName} ({phaseName[LegacySynthesisPrefix.Length..]}",
        _ => phaseName
    };

    /// <summary>
    /// The phase that requests the given structured-output schema, or null for a free-form (consultation) call.
    /// </summary>
    public static string? ForSchema(string? schemaName) => schemaName switch
    {
        nameof(FileRequisitionSchema) => Discovery,
        nameof(TaskOutlineSchema) => Planning,
        nameof(MutationCodeResult) or nameof(BatchMutationCodeResultSchema) => Synthesis,
        _ => null
    };
}
