using System.Collections.Generic;
using System.Text.Json.Serialization;
using WonderBuild.Core.Llm.Schemas;
using WonderBuild.Core.Prompts;

namespace WonderBuild.Benchmarking.Models;

/// <summary>
/// Structured JSON reply returned by the Layer 2 rubric judge. Never registered as a tool in
/// <see cref="UnifiedToolRegistry"/> so normal runs keep their T0 prompt-cache prefix unchanged.
/// </summary>
public sealed record BenchmarkJudgeSchema(
    [property: JsonPropertyName("criteria"), SchemaPrompt(PromptIds.SchemaBenchmarkCriteria)]
    IReadOnlyList<BenchmarkJudgeCriterionItem> Criteria,
    [property: JsonPropertyName("drift_flags"), SchemaPrompt(PromptIds.SchemaBenchmarkDriftFlags)]
    IReadOnlyList<string>? DriftFlags,
    [property: JsonPropertyName("summary"), SchemaPrompt(PromptIds.SchemaBenchmarkSummary)]
    string Summary
) : IStructuredPayload;

public sealed record BenchmarkJudgeCriterionItem(
    [property: JsonPropertyName("id"), SchemaPrompt(PromptIds.SchemaBenchmarkCriterionId)]
    string Id,
    [property: JsonPropertyName("verdict"), SchemaPrompt(PromptIds.SchemaBenchmarkCriterionVerdict)]
    RubricVerdict Verdict,
    [property: JsonPropertyName("reason"), SchemaPrompt(PromptIds.SchemaBenchmarkCriterionReason)]
    string Reason);
