using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Text.Json.Serialization;
using WonderBuild.Core.Context;
using WonderBuild.Core.Models;
using WonderBuild.Core.Prompts;

// Phase 1 (submit_change_set): the change set the planner returns, and its parts.
namespace WonderBuild.Core.Orchestration.Schemas
{
    [JsonConverter(typeof(FlexibleChallengeLevelConverter))]
    public enum ChallengeLevel
    {
        Trivial,
        Low,
        Moderate,
        High,
        Complex
    }

    [JsonConverter(typeof(FlexibleChallengeCategoryConverter))]
    public enum ChallengeCategory
    {
        Security,
        EdgeCase,
        Architecture,
        Performance,
        Clarification,
        Concurrency,
        Logic,
        ExceptionHandling
    }

    public sealed record ChallengeItem(
        [property: JsonPropertyName("category")] ChallengeCategory Category,
        [property: JsonPropertyName("description"), JsonConverter(typeof(StringOrStringArrayConverter))] string Description,
        [property: JsonPropertyName("severity")] ChallengeSeverity Severity = ChallengeSeverity.Major
    );

    public sealed record FileToCurate(
        [property: JsonPropertyName("path")] string FilePath,
        [property: JsonPropertyName("mutations")] IReadOnlyList<CodeMutation> Mutations
    );

    public sealed record TargetChangeItem(
        [property: JsonPropertyName("id"), SchemaPrompt(PromptIds.SchemaMutationId)] string Id,
        [property: JsonPropertyName("path"), SchemaPrompt(PromptIds.SchemaMutationPath)] string FilePath,
        [property: JsonPropertyName("desc"), JsonConverter(typeof(StringOrStringArrayConverter)), SchemaPrompt(PromptIds.SchemaMutationDesc)] string Description,
        [property: JsonPropertyName("symbol"), SchemaPrompt(PromptIds.SchemaMutationSymbol)] string TargetSymbol,
        [property: JsonPropertyName("action"), JsonConverter(typeof(FlexibleMutationActionConverter)), SchemaPrompt(PromptIds.SchemaMutationAction)] MutationAction Action,
        [property: JsonPropertyName("anchor"), SchemaPrompt(PromptIds.SchemaMutationAnchor)]
        string SearchAnchor,
        [property: JsonPropertyName("level"), SchemaPrompt(PromptIds.SchemaMutationLevel)] ChallengeLevel ChallengeLevel = ChallengeLevel.Moderate,
        [property: JsonIgnore] int ExecutionOrder = 1,
        [property: JsonPropertyName("needs"), SchemaPrompt(PromptIds.SchemaMutationNeeds)] IReadOnlyList<string>? DependsOn = null,
        [property: JsonPropertyName("provides"), SchemaPrompt(PromptIds.SchemaMutationProvides)] IReadOnlyList<string>? Provides = null,
        [property: JsonPropertyName("consumes"), SchemaPrompt(PromptIds.SchemaMutationConsumes)] IReadOnlyList<string>? Consumes = null,
        [property: JsonPropertyName("kind"), SchemaPrompt(PromptIds.SchemaMutationKind)] MutationKind? Kind = null
    );

    public sealed record AlternativeOption(
        [property: JsonPropertyName("id")] string Id,
        [property: JsonPropertyName("title")] string Title,
        [property: JsonPropertyName("description"), JsonConverter(typeof(StringOrStringArrayConverter))] string Description,
        [property: JsonPropertyName("recommended")] bool IsRecommended,
        [property: JsonPropertyName("changes")] IReadOnlyList<TargetChangeItem> TargetChanges
    );

    public sealed record TargetMutationsDagSchema(
        [property: JsonPropertyName("changes")] IReadOnlyList<TargetChangeItem>? TargetChanges = null,
        [property: JsonPropertyName("options")] IReadOnlyList<AlternativeOption>? Alternatives = null
    ) : IStructuredPayload;

    public sealed record TaskOutlineSchema : IStructuredPayload
    {
        [JsonPropertyName("missing_files")]
        [SchemaPrompt(PromptIds.SchemaChangeSetMissingFiles)]
        public IReadOnlyList<string>? MissingFiles { get; init; }

        [JsonPropertyName("level")]
        public ChallengeLevel ChallengeLevel { get; init; } = ChallengeLevel.Moderate;

        [JsonPropertyName("notes")]
        [JsonConverter(typeof(StringOrStringArrayConverter))]
        [SchemaPrompt(PromptIds.SchemaChangeSetNotes)]
        public string ArchitecturalNotes { get; init; } = string.Empty;

        [JsonPropertyName("risks")]
        [SchemaPrompt(PromptIds.SchemaChangeSetRisks)]
        public IReadOnlyList<ChallengeItem>? Challenges { get; init; }

        [JsonPropertyName("options")]
        public IReadOnlyList<AlternativeOption>? Alternatives { get; init; }

        [JsonPropertyName("changes")]
        public IReadOnlyList<TargetChangeItem>? TargetChanges { get; init; }

        [JsonConstructor]
        public TaskOutlineSchema(
            IReadOnlyList<string>? missingFiles = null,
            ChallengeLevel challengeLevel = ChallengeLevel.Moderate,
            string? architecturalNotes = null,
            IReadOnlyList<ChallengeItem>? challenges = null,
            IReadOnlyList<AlternativeOption>? alternatives = null,
            IReadOnlyList<TargetChangeItem>? targetChanges = null)
        {
            MissingFiles = missingFiles;
            ChallengeLevel = challengeLevel;
            ArchitecturalNotes = architecturalNotes ?? string.Empty;
            Challenges = challenges;
            Alternatives = alternatives;
            TargetChanges = targetChanges;
        }

        public TaskOutlineSchema(
            ChallengeLevel ChallengeLevel,
            string ArchitecturalNotes = "",
            IReadOnlyList<ChallengeItem>? Challenges = null,
            IReadOnlyList<AlternativeOption>? Alternatives = null,
            IReadOnlyList<TargetChangeItem>? TargetChanges = null,
            IReadOnlyList<string>? MissingFiles = null)
        {
            this.MissingFiles = MissingFiles;
            this.ChallengeLevel = ChallengeLevel;
            this.ArchitecturalNotes = ArchitecturalNotes ?? string.Empty;
            this.Challenges = Challenges;
            this.Alternatives = Alternatives;
            this.TargetChanges = TargetChanges;
        }
    }

    public sealed record DraftChangeSetRootPayload(
        [property: JsonPropertyName("level")] ChallengeLevel ChallengeLevel,
        [property: JsonPropertyName("notes")] string ArchitecturalNotes
    ) : IStructuredPayload;
}
