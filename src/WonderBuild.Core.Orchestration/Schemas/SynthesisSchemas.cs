using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Text.Json.Serialization;
using WonderBuild.Core.Context;
using WonderBuild.Core.Models;
using WonderBuild.Core.Prompts;

// Phase 2 (stage_synthesized_code, stage_batch_synthesized_code) and the assembled result of a task run.
namespace WonderBuild.Core.Orchestration.Schemas
{
    public sealed record MutationCodeResult(
        [property: JsonPropertyName("target_id")] string TargetId,
        [property: JsonPropertyName("code")] string ReplacementCode,
        [property: JsonPropertyName("anchor")] string? SearchAnchor = null,
        [property: JsonIgnore] bool Succeeded = true,
        [property: JsonIgnore] string? ErrorMessage = null,
        [property: JsonPropertyName("missing_files"), SchemaPrompt(PromptIds.SchemaSynthesisMissingFiles)] IReadOnlyList<string>? MissingFiles = null,
        [property: JsonIgnore] string? Warning = null
    ) : IStructuredPayload;

    public sealed record CodeMutation(
        [property: JsonPropertyName("id")] string Id,
        [property: JsonPropertyName("desc"), JsonConverter(typeof(StringOrStringArrayConverter))]
        string Description,
        [property: JsonPropertyName("anchor")] string SearchAnchor,
        [property: JsonPropertyName("code")] string ReplacementCode,
        [property: JsonPropertyName("symbol")]
        string TargetSymbol,
        [property: JsonPropertyName("action"), JsonConverter(typeof(FlexibleMutationActionConverter))] MutationAction Action = MutationAction.ReplaceBlock,
        [property: JsonPropertyName("level")] ChallengeLevel ChallengeLevel = ChallengeLevel.Moderate,
        [property: JsonPropertyName("order")] int ExecutionOrder = 1,
        [property: JsonPropertyName("needs")]
        IReadOnlyList<string>? DependsOn = null,
        [property: JsonPropertyName("provides")] IReadOnlyList<string>? Provides = null,
        [property: JsonPropertyName("consumes")] IReadOnlyList<string>? Consumes = null,
        [property: JsonPropertyName("warning")] string? Warning = null,
        [property: JsonPropertyName("kind")] MutationKind? Kind = null
    );

    public sealed record SovereignFlowResponse(
        [property: JsonPropertyName("level")] ChallengeLevel ChallengeLevel,
        [property: JsonPropertyName("risks")] IReadOnlyList<ChallengeItem> Challenges,
        [property: JsonPropertyName("notes"), JsonConverter(typeof(StringOrStringArrayConverter))] string ArchitecturalNotes,
        [property: JsonPropertyName("files")] IReadOnlyList<FileToCurate> FilesToCurate
    ) : IStructuredPayload;

    public sealed record BatchMutationCodeResultSchema(
        [property: JsonPropertyName("mutations")] IReadOnlyList<MutationCodeResult> Mutations
    ) : IStructuredPayload;
}
