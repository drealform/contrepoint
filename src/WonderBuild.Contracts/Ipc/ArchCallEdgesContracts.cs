using System.Collections.Generic;
using System.Text.Json.Serialization;
using WonderBuild.Core.Attributes;

namespace WonderBuild.Core.Ipc;

/// <summary>One anchored symbol whose callers Hands should resolve for L1-Exact Reflexion Divergence.</summary>
[GenerateTypeScript]
public sealed record ArchCallEdgeTarget(
    [property: JsonPropertyName("filePath")] string FilePath,
    [property: JsonPropertyName("symbolPath")] string SymbolPath
);

/// <summary>
/// Batched request asking Hands for exact caller → target symbol edges over a subsystem's anchored symbols.
/// <see cref="BudgetMs"/> bounds the host's work: targets are resolved in order, no new target starts once it is spent,
/// and the one in flight is abandoned at the deadline; the targets not resolved come back in
/// <see cref="ArchCallEdgesPayload.SkippedTargets"/>. A request without it gets <see cref="DefaultBudgetMs"/>.
/// </summary>
[GenerateTypeScript]
public sealed record ArchCallEdgesRequest(
    [property: JsonPropertyName("targets")] IReadOnlyList<ArchCallEdgeTarget> Targets,
    [property: JsonPropertyName("maxReferencesPerTarget")] int MaxReferencesPerTarget = 50,
    [property: JsonPropertyName("budgetMs")] int BudgetMs = ArchCallEdgesRequest.DefaultBudgetMs
)
{
    /// <summary>The hosts' time budget for a request that names none (Hands uses the same value).</summary>
    public const int DefaultBudgetMs = 8000;
}

/// <summary>One exact call/reference edge from <see cref="CallerSymbol"/> at 1-based <see cref="Line"/> to <see cref="TargetSymbol"/>.</summary>
[GenerateTypeScript]
public sealed record ArchCallEdge(
    [property: JsonPropertyName("callerFile")] string CallerFile,
    [property: JsonPropertyName("callerSymbol")] string CallerSymbol,
    [property: JsonPropertyName("targetFile")] string TargetFile,
    [property: JsonPropertyName("targetSymbol")] string TargetSymbol,
    [property: JsonPropertyName("line")] int Line
);

/// <summary>
/// The edges of every target resolved within the budget. <see cref="Truncated"/> is true when the budget ran out
/// first; the targets not resolved then are in <see cref="SkippedTargets"/> (as <c>file:symbol</c>, like
/// <see cref="UnresolvedTargets"/>), and the edges are a partial answer, not a final one.
/// </summary>
[GenerateTypeScript]
public sealed record ArchCallEdgesPayload(
    [property: JsonPropertyName("edges")] IReadOnlyList<ArchCallEdge> Edges,
    [property: JsonPropertyName("unresolvedTargets")] IReadOnlyList<string> UnresolvedTargets
)
{
    [JsonPropertyName("truncated")]
    public bool Truncated { get; init; }

    [JsonPropertyName("skippedTargets")]
    public IReadOnlyList<string> SkippedTargets { get; init; } = System.Array.Empty<string>();
}
