using System;
using System.Collections.Generic;

namespace WonderBuild.Architecture;

/// <summary>
/// The text keys a step edge is stored and compared under. The stored formats stay as they are:
/// <list type="bullet">
/// <item>a pair, "a->b" (<see cref="ArchStepEdge.PairKey"/>; <see cref="ArchLevel1Graph.RemovedEdgeKeys"/> and
/// <see cref="ArchLevel1Graph.AllowedDivergenceKeys"/> hold them);</item>
/// <item>a branch of a pair, "a->b|error" or "a->b|normal" (<see cref="ArchStepEdge.BranchKey"/>; a deleted branch in
/// <see cref="ArchLevel1Graph.RemovedEdgeKeys"/>).</item>
/// </list>
/// Parse and rewrite them here, never by hand.
/// </summary>
public static class ArchEdgeKeys
{
    private const string Arrow = "->";

    /// <summary>"a->b".</summary>
    public static string Pair(string sourceStepId, string targetStepId) => $"{sourceStepId}{Arrow}{targetStepId}";

    /// <summary>The ends of a pair or branch key, and its branch ("error", "normal"; null for a pair). False for another text.</summary>
    public static bool TryParse(string? key, out string sourceStepId, out string targetStepId, out string? branch)
    {
        sourceStepId = targetStepId = string.Empty;
        branch = null;
        if (string.IsNullOrEmpty(key)) return false;
        string pair = key;
        int bar = key.LastIndexOf('|');
        if (bar >= 0)
        {
            branch = key[(bar + 1)..];
            pair = key[..bar];
        }
        int arrow = pair.IndexOf(Arrow, StringComparison.Ordinal);
        if (arrow <= 0 || arrow + Arrow.Length >= pair.Length || pair.IndexOf(Arrow, arrow + Arrow.Length, StringComparison.Ordinal) >= 0) return false;
        sourceStepId = pair[..arrow];
        targetStepId = pair[(arrow + Arrow.Length)..];
        return true;
    }

    /// <summary>
    /// The key with its ends renamed by <paramref name="rename"/> (a step taken into another, a step given a new id); null
    /// when both ends become one step. Another text is returned as it is.
    /// </summary>
    public static string? Rewrite(string key, Func<string, string> rename) => Rewrite(key, (end, _) => rename(end));

    /// <summary>
    /// <see cref="Rewrite(string, Func{string, string})"/> where an end's new id depends on the other end:
    /// <paramref name="rename"/> gets the end, then the other end (as stored).
    /// </summary>
    public static string? Rewrite(string key, Func<string, string, string> rename)
    {
        if (!TryParse(key, out var source, out var target, out var branch)) return key;
        string from = rename(source, target), to = rename(target, source);
        if (string.Equals(from, to, StringComparison.OrdinalIgnoreCase)) return null;
        return branch == null ? Pair(from, to) : $"{Pair(from, to)}|{branch}";
    }

    /// <summary>Whether the key has an end in <paramref name="stepIds"/>.</summary>
    public static bool Touches(string key, IReadOnlySet<string> stepIds) =>
        TryParse(key, out var source, out var target, out _) && (stepIds.Contains(source) || stepIds.Contains(target));

    /// <summary>The key two edges are the same edge under while merging: both ends (any case) and the branch.</summary>
    internal static (string Source, string Target, bool Error) MergeKey(string sourceStepId, string targetStepId, bool isErrorBranch) =>
        (sourceStepId.ToLowerInvariant(), targetStepId.ToLowerInvariant(), isErrorBranch);

    internal static (string Source, string Target, bool Error) MergeKey(ArchStepEdge edge) =>
        MergeKey(edge.SourceStepId, edge.TargetStepId, edge.IsErrorBranch);
}

/// <summary>Ids in a map that must not collide: a taken id counts up ("x", "x-2", "x-3").</summary>
public static class ArchGraphIds
{
    /// <summary><paramref name="baseId"/>, or the first free "baseId-N", added to <paramref name="taken"/>.</summary>
    public static string Unique(string baseId, ISet<string> taken)
    {
        string id = baseId;
        for (int n = 2; !taken.Add(id); n++) id = $"{baseId}-{n}";
        return id;
    }
}
