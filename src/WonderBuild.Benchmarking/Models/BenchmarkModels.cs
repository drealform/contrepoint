using System;
using System.Collections.Generic;
using System.Text.Json.Serialization;
using WonderBuild.Core.Models;

namespace WonderBuild.Benchmarking.Models;

[JsonConverter(typeof(JsonStringEnumConverter<BenchmarkCategory>))]
public enum BenchmarkCategory
{
    Hydration,
    PlanGoal,
    PlanChangeSet,
    CodingSingle,
    CodingBatch
}

[JsonConverter(typeof(JsonStringEnumConverter<BenchmarkJudgeMode>))]
public enum BenchmarkJudgeMode
{
    DedicatedProfile,
    SelfJudge,
    MechanicalOnly
}

[JsonConverter(typeof(JsonStringEnumConverter<RubricVerdict>))]
public enum RubricVerdict
{
    Pass,
    Partial,
    Fail
}

public sealed record BenchmarkRubricCriterion(
    [property: JsonPropertyName("id")] string Id,
    [property: JsonPropertyName("description")] string Description,
    [property: JsonPropertyName("weight")] double Weight = 1.0);

public sealed record BenchmarkTargetSpec(
    [property: JsonPropertyName("id")] string Id,
    [property: JsonPropertyName("path")] string FilePath,
    [property: JsonPropertyName("symbol")] string TargetSymbol,
    [property: JsonPropertyName("action")] MutationAction Action,
    [property: JsonPropertyName("anchor")] string SearchAnchor,
    [property: JsonPropertyName("desc")] string Description,
    [property: JsonPropertyName("needs")] IReadOnlyList<string>? DependsOn = null,
    [property: JsonPropertyName("provides")] IReadOnlyList<string>? Provides = null,
    [property: JsonPropertyName("consumes")] IReadOnlyList<string>? Consumes = null);

public sealed record BenchmarkMechanicalExpectations(
    [property: JsonPropertyName("required_files")] IReadOnlyList<string>? RequiredFiles = null,
    [property: JsonPropertyName("optional_files")] IReadOnlyList<string>? OptionalFiles = null,
    [property: JsonPropertyName("forbidden_files")] IReadOnlyList<string>? ForbiddenFiles = null,
    [property: JsonPropertyName("required_usage_symbols")] IReadOnlyList<string>? RequiredUsageSymbols = null,
    [property: JsonPropertyName("max_extra_files")] int? MaxExtraFiles = null,
    [property: JsonPropertyName("min_tasks")] int? MinTasks = null,
    [property: JsonPropertyName("max_tasks")] int? MaxTasks = null,
    [property: JsonPropertyName("expected_missing_files")] IReadOnlyList<string>? ExpectedMissingFiles = null,
    [property: JsonPropertyName("expected_target_files")] IReadOnlyList<string>? ExpectedTargetFiles = null,
    [property: JsonPropertyName("forbidden_target_files")] IReadOnlyList<string>? ForbiddenTargetFiles = null,
    [property: JsonPropertyName("min_challenges")] int? MinChallenges = null,
    [property: JsonPropertyName("forbidden_actions")] IReadOnlyList<MutationAction>? ForbiddenActions = null,
    [property: JsonPropertyName("require_dependencies")] bool RequireDependencies = false,
    [property: JsonPropertyName("required_code_tokens")] IReadOnlyList<string>? RequiredCodeTokens = null,
    [property: JsonPropertyName("forbidden_code_tokens")] IReadOnlyList<string>? ForbiddenCodeTokens = null);

public sealed record BenchmarkFixture(
    [property: JsonPropertyName("id")] string Id,
    [property: JsonPropertyName("title")] string Title,
    [property: JsonPropertyName("category")] BenchmarkCategory Category,
    [property: JsonPropertyName("language")] string Language,
    [property: JsonPropertyName("description")] string Description,
    [property: JsonPropertyName("user_prompt")] string UserPrompt,
    [property: JsonPropertyName("workspace_knowledge")] string? WorkspaceKnowledge = null,
    [property: JsonPropertyName("file_inventory")] IReadOnlyList<string>? FileInventory = null,
    [property: JsonPropertyName("symbol_outline")] string? SymbolOutline = null,
    [property: JsonPropertyName("hydrated_files")] IReadOnlyDictionary<string, string>? HydratedFiles = null,
    [property: JsonPropertyName("architectural_notes")] string? ArchitecturalNotes = null,
    [property: JsonPropertyName("synthesis_targets")] IReadOnlyList<BenchmarkTargetSpec>? SynthesisTargets = null,
    [property: JsonPropertyName("is_quick_mode")] bool IsQuickMode = false,
    [property: JsonPropertyName("golden_answer")] string GoldenAnswer = "",
    [property: JsonPropertyName("judge_notes")] string? JudgeNotes = null,
    [property: JsonPropertyName("mechanical")] BenchmarkMechanicalExpectations? Mechanical = null,
    [property: JsonPropertyName("rubric")] IReadOnlyList<BenchmarkRubricCriterion>? Rubric = null)
{
    public bool SupportsSemanticJudge =>
        Category != BenchmarkCategory.Hydration && Rubric is { Count: > 0 };
}

public sealed record BenchmarkCheckOutcome(
    string Name,
    bool Passed,
    double Weight,
    string Detail);

public sealed record BenchmarkMechanicalResult(
    bool ParsedCleanly,
    bool RequiredRepairOrTruncation,
    double MechanicalScore,
    double? QualityScoreCap,
    IReadOnlyList<BenchmarkCheckOutcome> Checks,
    IReadOnlyList<string> DriftFlags);

public sealed record BenchmarkCriterionGrade(
    string CriterionId,
    string Description,
    double Weight,
    RubricVerdict Verdict,
    string Reason);

public sealed record BenchmarkJudgeResult(
    bool Succeeded,
    double? SemanticScore,
    IReadOnlyList<BenchmarkCriterionGrade> Grades,
    IReadOnlyList<string> DriftFlags,
    string Summary,
    int InputTokens,
    int OutputTokens,
    double ElapsedSeconds,
    string? Error = null);

public sealed record BenchmarkCaseResult(
    string FixtureId,
    string FixtureTitle,
    BenchmarkCategory Category,
    string Language,
    bool TransportSucceeded,
    string? TransportError,
    double ElapsedSeconds,
    double TtftSeconds,
    double GenerationTokensPerSec,
    int SubjectInputTokens,
    int SubjectOutputTokens,
    int SubjectCachedTokens,
    double SpeedScore,
    BenchmarkMechanicalResult Mechanical,
    BenchmarkJudgeResult? Judge,
    double QualityScore,
    IReadOnlyList<string> AllDriftFlags,
    string RawSubjectResponse,
    string GoldenAnswer,
    double? QualityBeforeRejudge = null,
    // A change set whose first pass asked for files the case does not need: that first answer. RawSubjectResponse
    // then holds the terminal pass the app runs next, which is the answer scored.
    string? FirstPassResponse = null);

public sealed record BenchmarkCategoryScore(
    string GroupName,
    int CaseCount,
    int PassedCleanCount,
    double QualityScore,
    double SpeedScore,
    double MedianElapsedSeconds);

public sealed record BenchmarkRunRecord(
    string Id,
    DateTime ExecutedAtUtc,
    string SubjectProfileName,
    string SubjectProviderId,
    string SubjectModelName,
    string? ReasoningEffort,
    BenchmarkJudgeMode JudgeMode,
    string? JudgeProfileName,
    string? JudgeModelName,
    bool IsSelfJudged,
    double OverallQualityScore,
    double OverallSpeedScore,
    int ReliableCount,
    int TotalCount,
    double MedianElapsedSeconds,
    double MedianTtftSeconds,
    double MedianTokensPerSec,
    int TotalSubjectInputTokens,
    int TotalSubjectOutputTokens,
    int TotalJudgeInputTokens,
    int TotalJudgeOutputTokens,
    string RoleFitAdvisory,
    IReadOnlyList<BenchmarkCategoryScore> CategoryScores,
    IReadOnlyList<BenchmarkCaseResult> Cases,
    bool IsPartial = false,
    int JudgeFailedCount = 0,
    string? PersistenceWarning = null,
    string? JudgeReasoningEffort = null,
    IReadOnlyList<string>? RejudgedCaseIds = null);

public sealed record BenchmarkRunComparison(
    BenchmarkRunRecord Baseline,
    BenchmarkRunRecord Current,
    double QualityDelta,
    double SpeedDelta,
    double MedianLatencyDeltaSeconds,
    IReadOnlyList<string> Flags,
    IReadOnlyList<BenchmarkCaseDelta> CaseDeltas,
    IReadOnlyList<string>? OnlyInBaseline = null,
    IReadOnlyList<string>? OnlyInCurrent = null);

public sealed record BenchmarkCaseDelta(
    string FixtureId,
    string FixtureTitle,
    double BaselineQuality,
    double CurrentQuality,
    double QualityDelta,
    double BaselineElapsedSeconds,
    double CurrentElapsedSeconds,
    IReadOnlyList<string> NewDriftFlags);

public sealed record BenchmarkProgress(
    int CompletedCases,
    int TotalCases,
    string CurrentFixtureId,
    string CurrentStage,
    string StatusMessage,
    BenchmarkCaseResult? LatestCaseResult = null);
