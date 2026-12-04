using System;
using System.Collections.Generic;
using System.Linq;

namespace WonderBuild.Architecture.Level0;

/// <summary>A Level 0 dependency a refresh found that the map before it did not have (<see cref="ArchNewDependencies"/>).</summary>
public sealed record ArchNewDependency(string SourceId, string TargetId, IReadOnlyList<string> Contracts)
{
    public string Key => ArchForbiddenEdges.Key(SourceId, TargetId);
}

/// <summary>
/// Level 0 dependencies are allowed by default and come from the code, so drift is reported when it happens instead of
/// being kept as a state: after a refresh, a code dependency between two subsystems that already existed, which the
/// record before the refresh did not have, is new. The list lives for the session (never stored) until the user
/// dismisses an entry, marks it to avoid, or the code drops the dependency again.
/// </summary>
public static class ArchNewDependencies
{
    /// <summary>
    /// The entries to show after a refresh from <paramref name="before"/> to <paramref name="after"/>: the ones already
    /// <paramref name="shown"/> that the code still has and no rule names, then each new one. Null
    /// <paramref name="before"/> (first load, another workspace) adds nothing. A pair <paramref name="before"/> had a
    /// rule for is not new: removing a rule draws its edge again. <paramref name="releasedRules"/> are rules removed
    /// since <paramref name="before"/> was built; their pairs are not new either.
    /// </summary>
    public static IReadOnlyList<ArchNewDependency> Track(
        IReadOnlyList<ArchNewDependency> shown,
        WorkspaceArchitectureRecord? before,
        WorkspaceArchitectureRecord after,
        IEnumerable<string>? releasedRules = null)
    {
        ArgumentNullException.ThrowIfNull(shown);
        ArgumentNullException.ThrowIfNull(after);

        var codeEdges = after.SubsystemEdges
            .GroupBy(e => ArchForbiddenEdges.Key(e.SourceId, e.TargetId), StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);
        var ruledAfter = ArchForbiddenEdges.KeysOf(after);

        var result = new List<ArchNewDependency>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var entry in shown)
        {
            if (codeEdges.TryGetValue(entry.Key, out var edge) && !ruledAfter.Contains(entry.Key) && seen.Add(entry.Key))
            {
                result.Add(entry with { Contracts = edge.ReferencedContracts ?? Array.Empty<string>() });
            }
        }

        if (before == null) return result;

        var knownBefore = new HashSet<string>(
            before.SubsystemEdges.Select(e => ArchForbiddenEdges.Key(e.SourceId, e.TargetId)),
            StringComparer.OrdinalIgnoreCase);
        knownBefore.UnionWith(ArchForbiddenEdges.KeysOf(before));
        if (releasedRules != null) knownBefore.UnionWith(releasedRules);
        var subsystemsBefore = new HashSet<string>(
            before.Subsystems.Select(s => s.Id),
            StringComparer.OrdinalIgnoreCase);

        foreach (var (key, edge) in codeEdges.OrderBy(kvp => kvp.Key, StringComparer.OrdinalIgnoreCase))
        {
            if (knownBefore.Contains(key) || ruledAfter.Contains(key) || seen.Contains(key)) continue;
            // A project that appeared in this refresh brings its dependencies with it; only links between known ones are drift.
            if (!subsystemsBefore.Contains(edge.SourceId) || !subsystemsBefore.Contains(edge.TargetId)) continue;
            seen.Add(key);
            result.Add(new ArchNewDependency(edge.SourceId, edge.TargetId, edge.ReferencedContracts ?? Array.Empty<string>()));
        }

        return result;
    }

    /// <summary>"New dependency: Orchestration → Persistence (uses Store, IRepo)".</summary>
    public static string Describe(WorkspaceArchitectureRecord? record, ArchNewDependency dependency)
    {
        ArgumentNullException.ThrowIfNull(dependency);
        string Title(string id) =>
            record?.Subsystems.FirstOrDefault(s => string.Equals(s.Id, id, StringComparison.OrdinalIgnoreCase))?.Title ?? id;
        string uses = dependency.Contracts.Count > 0
            ? $" (uses {string.Join(", ", dependency.Contracts.Take(3))}{(dependency.Contracts.Count > 3 ? ", …" : string.Empty)})"
            : string.Empty;
        return $"New dependency: {Title(dependency.SourceId)} → {Title(dependency.TargetId)}{uses}";
    }
}
