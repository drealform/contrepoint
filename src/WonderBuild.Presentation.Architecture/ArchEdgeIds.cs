using System;
using WonderBuild.Architecture;

namespace WonderBuild.Presentation.Architecture;

/// <summary>
/// Ids of the Architecture canvas' selectable edges, set on <see cref="WonderBuild.Presentation.Staging.ViewModels.Graph.StagingEdge.ArchEdgeId"/>:
/// <c>dep:A-&gt;B</c> a Level 0 dependency (A and B are subsystem or group ids), <c>div:Level:A-&gt;B</c> a divergence,
/// <c>flow:edgeId</c> a Level 1 transition. Node ids never contain "-&gt;", so the pair splits safely.
/// </summary>
internal static class ArchEdgeIds
{
    public const string DependencyPrefix = "dep:";
    public const string DivergencePrefix = "div:";
    public const string FlowPrefix = "flow:";

    public static string Dependency(string sourceId, string targetId) => $"{DependencyPrefix}{sourceId}->{targetId}";

    public static string Divergence(ArchDivergenceEdge divergence) => $"{DivergencePrefix}{divergence.Level}:{divergence.EdgeKey}";

    public static string Flow(string stepEdgeId) => $"{FlowPrefix}{stepEdgeId}";

    public static bool IsEdgeId(string? id) =>
        id != null &&
        (id.StartsWith(DependencyPrefix, StringComparison.Ordinal) ||
         id.StartsWith(DivergencePrefix, StringComparison.Ordinal) ||
         id.StartsWith(FlowPrefix, StringComparison.Ordinal));

    /// <summary>The two ends of a <c>dep:</c> id.</summary>
    public static bool TryParseDependency(string id, out string sourceId, out string targetId) =>
        TrySplitPair(id.StartsWith(DependencyPrefix, StringComparison.Ordinal) ? id[DependencyPrefix.Length..] : null, out sourceId, out targetId);

    /// <summary>The level ("L0", "L1-Exact") and the divergence's edge key ("A-&gt;B") of a <c>div:</c> id.</summary>
    public static bool TryParseDivergence(string id, out string level, out string edgeKey)
    {
        level = edgeKey = string.Empty;
        if (!id.StartsWith(DivergencePrefix, StringComparison.Ordinal)) return false;
        string body = id[DivergencePrefix.Length..];
        int colon = body.IndexOf(':');
        if (colon <= 0) return false;
        level = body[..colon];
        edgeKey = body[(colon + 1)..];
        return edgeKey.Contains("->", StringComparison.Ordinal);
    }

    /// <summary>The <see cref="ArchStepEdge.Id"/> of a <c>flow:</c> id.</summary>
    public static bool TryParseFlow(string id, out string stepEdgeId)
    {
        stepEdgeId = id.StartsWith(FlowPrefix, StringComparison.Ordinal) ? id[FlowPrefix.Length..] : string.Empty;
        return stepEdgeId.Length > 0;
    }

    private static bool TrySplitPair(string? body, out string sourceId, out string targetId)
    {
        sourceId = targetId = string.Empty;
        if (string.IsNullOrEmpty(body)) return false;
        int arrow = body.IndexOf("->", StringComparison.Ordinal);
        if (arrow <= 0 || arrow + 2 >= body.Length) return false;
        sourceId = body[..arrow];
        targetId = body[(arrow + 2)..];
        return true;
    }
}
