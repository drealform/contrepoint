using System;
using System.Collections.Generic;
using System.Text.Json.Serialization;
using WonderBuild.Core.Llm.Schemas;
using WonderBuild.Core.Prompts;

namespace WonderBuild.Core.Orchestration.Schemas;

/// <summary>
/// The planning call's answer (docs/plan-feature.md): a plan root (difficulty, approach, challenges) over the tasks
/// the goal is sliced into. Field order is deliberate: the model weighs the goal before it slices it.
/// </summary>
/// <remarks>
/// Converters sit on the enum types, not on these properties: a property-level converter drops the field's type and
/// enum from the tool schema the model is given.
/// </remarks>
public sealed record PlanDraftSchema(
    [property: JsonPropertyName("level"), SchemaPrompt(PromptIds.SchemaPlanLevel)]
    PlanLevel ChallengeLevel,
    [property: JsonPropertyName("notes"), SchemaPrompt(PromptIds.SchemaPlanNotes)]
    string Approach,
    [property: JsonPropertyName("risks"), SchemaPrompt(PromptIds.SchemaPlanRisks)]
    IReadOnlyList<PlanChallengeItem>? Challenges,
    [property: JsonPropertyName("tasks"), SchemaPrompt(PromptIds.SchemaPlanTasks)]
    IReadOnlyList<PlanDraftTask>? Tasks
) : IStructuredPayload;

public sealed record PlanChallengeItem(
    [property: JsonPropertyName("category")]
    PlanChallengeCategory Category,
    [property: JsonPropertyName("description"), SchemaPrompt(PromptIds.SchemaPlanRiskDescription)]
    string Description,
    [property: JsonPropertyName("severity")]
    ChallengeSeverity Severity = ChallengeSeverity.Major
);

public sealed record PlanDraftTask(
    [property: JsonPropertyName("id"), SchemaPrompt(PromptIds.SchemaPlanTaskId)]
    string Id,
    [property: JsonPropertyName("title"), SchemaPrompt(PromptIds.SchemaPlanTaskTitle)]
    string Title,
    [property: JsonPropertyName("prompt"), SchemaPrompt(PromptIds.SchemaPlanTaskPrompt)]
    string Prompt,
    [property: JsonPropertyName("files"), SchemaPrompt(PromptIds.SchemaPlanTaskFiles)]
    IReadOnlyList<string>? Files,
    [property: JsonPropertyName("needs"), SchemaPrompt(PromptIds.SchemaPlanTaskNeeds)]
    IReadOnlyList<string>? Needs,
    [property: JsonPropertyName("level"), SchemaPrompt(PromptIds.SchemaPlanTaskLevel)]
    PlanLevel ChallengeLevel,
    // What to try once the task is applied. No default, so the tool schema requires it; an answer without it (an older
    // or terse one) still reads, as null: the reader does not enforce constructor parameters.
    [property: JsonPropertyName("check"), SchemaPrompt(PromptIds.SchemaPlanTaskCheck)]
    string? Check,
    [property: JsonPropertyName("creates"), SchemaPrompt(PromptIds.SchemaPlanTaskCreates)]
    IReadOnlyList<string>? Creates = null
);

/// <summary>A plan's or a task's difficulty; the same names as Phase 1's ChallengeLevel, read strictly.</summary>
[JsonConverter(typeof(StrictEnumConverter<PlanLevel>))]
public enum PlanLevel
{
    Trivial,
    Low,
    Moderate,
    High,
    Complex
}

/// <summary>A plan challenge's category: Phase 1's categories plus Alternative (decision 23), read strictly.</summary>
[JsonConverter(typeof(StrictEnumConverter<PlanChallengeCategory>))]
public enum PlanChallengeCategory
{
    Security,
    EdgeCase,
    Architecture,
    Performance,
    Clarification,
    Concurrency,
    Logic,
    ExceptionHandling,

    // A clearly different approach worth considering.
    Alternative
}

/// <summary>
/// Reads enum names ignoring case and rejects anything else, numbers included, so an unknown value fails the parse
/// instead of defaulting (Phase 1's readers are lenient). On the enum type it keeps the enum in the tool schema.
/// </summary>
public sealed class StrictEnumConverter<TEnum> : JsonStringEnumConverter<TEnum> where TEnum : struct, Enum
{
    public StrictEnumConverter() : base(namingPolicy: null, allowIntegerValues: false)
    {
    }
}
