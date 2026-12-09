using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

using WonderBuild.Architecture.Anchors;
using WonderBuild.Architecture.Runs;
using WonderBuild.Architecture.Staleness;
namespace WonderBuild.Architecture.Level0;

/// <summary>Edge, divergence and badge aggregation of <see cref="ArchSubsystemGrouping"/>.</summary>
public static partial class ArchSubsystemGrouping
{
    /// <summary>The node a subsystem is drawn as: its group's id, or its own id when it is ungrouped.</summary>
    public static string NodeOf(string subsystemId, IReadOnlyDictionary<string, string> groupOfMember) =>
        groupOfMember.TryGetValue(subsystemId, out var g) ? g : subsystemId;

    /// <summary>
    /// Level 0 edges with grouped members folded into their group: one edge per node pair, reference counts summed,
    /// contracts unioned (first 12, ordinal), edges inside a group hidden.
    /// Edges between ungrouped subsystems keep their own instance.
    /// </summary>
    public static IReadOnlyList<ArchSubsystemEdge> AggregateEdges(
        IReadOnlyList<ArchSubsystemEdge> edges,
        IReadOnlyDictionary<string, string> groupOfMember)
    {
        var order = new List<string>();
        var byKey = new Dictionary<string, List<ArchSubsystemEdge>>(StringComparer.OrdinalIgnoreCase);
        var ends = new Dictionary<string, (string S, string T)>(StringComparer.OrdinalIgnoreCase);
        foreach (var e in edges)
        {
            string s = NodeOf(e.SourceId, groupOfMember);
            string t = NodeOf(e.TargetId, groupOfMember);
            if (string.Equals(s, t, StringComparison.OrdinalIgnoreCase)) continue;
            string key = $"{s}->{t}";
            if (!byKey.TryGetValue(key, out var list))
            {
                byKey[key] = list = new List<ArchSubsystemEdge>();
                ends[key] = (s, t);
                order.Add(key);
            }
            list.Add(e);
        }

        var result = new List<ArchSubsystemEdge>(order.Count);
        foreach (var key in order)
        {
            var list = byKey[key];
            var (s, t) = ends[key];
            if (list.Count == 1 && string.Equals(list[0].SourceId, s, StringComparison.OrdinalIgnoreCase) &&
                string.Equals(list[0].TargetId, t, StringComparison.OrdinalIgnoreCase))
            {
                result.Add(list[0]);
                continue;
            }

            result.Add(new ArchSubsystemEdge(
                Id: $"edge:{key}",
                SourceId: s,
                TargetId: t,
                ReferenceCount: list.Sum(e => e.ReferenceCount),
                ReferencedContracts: list.SelectMany(e => e.ReferencedContracts ?? Array.Empty<string>())
                    .Distinct(StringComparer.Ordinal).OrderBy(c => c, StringComparer.Ordinal).Take(12).ToList()));
        }
        return result;
    }

    /// <summary>
    /// Level 0 divergences folded the same way: one per node pair, a rule hint when any folded divergence is,
    /// divergences inside a group hidden. A pair of ungrouped subsystems keeps its own instance.
    /// </summary>
    public static IReadOnlyList<ArchDivergenceEdge> AggregateDivergences(
        IReadOnlyList<ArchDivergenceEdge> divergences,
        IReadOnlyDictionary<string, string> groupOfMember)
    {
        var order = new List<string>();
        var byKey = new Dictionary<string, List<ArchDivergenceEdge>>(StringComparer.OrdinalIgnoreCase);
        var ends = new Dictionary<string, (string S, string T)>(StringComparer.OrdinalIgnoreCase);
        foreach (var d in divergences)
        {
            string s = NodeOf(d.SourceNodeId, groupOfMember);
            string t = NodeOf(d.TargetNodeId, groupOfMember);
            if (string.Equals(s, t, StringComparison.OrdinalIgnoreCase)) continue;
            string key = $"{s}->{t}";
            if (!byKey.TryGetValue(key, out var list))
            {
                byKey[key] = list = new List<ArchDivergenceEdge>();
                ends[key] = (s, t);
                order.Add(key);
            }
            list.Add(d);
        }

        var result = new List<ArchDivergenceEdge>(order.Count);
        foreach (var key in order)
        {
            var list = byKey[key];
            var (s, t) = ends[key];
            if (list.Count == 1 && list[0].EdgeKey.Equals(key, StringComparison.OrdinalIgnoreCase))
            {
                result.Add(list[0]);
                continue;
            }

            bool forbidden = list.Any(d => d.IsForbidden);
            var lead = list.FirstOrDefault(d => d.IsForbidden) ?? list[0];
            string reason = list.Count == 1 ? lead.Reason : $"{lead.Reason} (+{list.Count - 1} more)";
            result.Add(new ArchDivergenceEdge(s, t, lead.Level, reason, IsForbidden: forbidden));
        }
        return result;
    }

    /// <summary>
    /// The group card's badges: worst member staleness with summed step counts, summed staged changes and files,
    /// union of planned task numbers, Blast Radius / Active File when any member has it, members in scope, whether
    /// every member is pinned, and the card opacity (full when any member is at full opacity).
    /// </summary>
    public static ArchGroupBadges AggregateBadges(
        ArchSubsystemGroup group,
        ArchEvaluationReport report,
        IReadOnlyDictionary<string, ArchLiveContextOverlay> overlays,
        ArchCanvasFilterResult? filter,
        IReadOnlyList<string>? selectedNodeIds)
    {
        ArgumentNullException.ThrowIfNull(group);
        var worst = ArchNodeStaleness.Clean;
        int broken = 0, drifted = 0, edited = 0, unmapped = 0, staged = 0, stagedFiles = 0, inScope = 0;
        var planned = new SortedSet<int>();
        bool blast = false, active = false;
        double opacity = 0;
        var pins = new HashSet<string>(selectedNodeIds ?? Array.Empty<string>(), StringComparer.OrdinalIgnoreCase);

        foreach (var id in group.MemberIds)
        {
            if (report.SubsystemResults.TryGetValue(id, out var st))
            {
                if (Rank(st.OverallStaleness) > Rank(worst)) worst = st.OverallStaleness;
                broken += st.BrokenStepCount;
                drifted += st.DriftedStepCount;
                edited += st.EditedStepCount;
                unmapped += st.UnmappedFiles.Count;
            }

            if (overlays.TryGetValue(id, out var ov))
            {
                staged += ov.StagedChangeCount;
                stagedFiles += ov.StagedFileCount;
                foreach (var n in ov.PlannedTaskNumbers) planned.Add(n);
                blast |= ov.IsBlastRadius;
                active |= ov.IsActiveFile;
            }

            if (filter != null && filter.CoverageByNodeId.TryGetValue(id, out var cov))
            {
                if (cov.CoverageKind is ArchScopeCoverageKind.Full or ArchScopeCoverageKind.Partial or ArchScopeCoverageKind.SplitScope)
                {
                    inScope++;
                }
                opacity = Math.Max(opacity, cov.CardOpacity);
            }
            else
            {
                opacity = 1.0;
            }
        }

        var parts = new List<string>();
        if (broken > 0) parts.Add($"{broken} stale");
        if (drifted > 0) parts.Add($"{drifted} drifted");
        // New unmapped files are drift too (a member is Drifted by them alone): the text says so, as a project card's does.
        if (unmapped > 0) parts.Add($"{unmapped} unmapped");
        if (edited > 0) parts.Add($"{edited} edited");
        return new ArchGroupBadges(
            worst,
            parts.Count == 0 ? "Clean" : string.Join(" · ", parts),
            staged,
            stagedFiles,
            planned.ToList(),
            blast,
            active,
            inScope,
            group.MemberIds.Count > 0 && group.MemberIds.All(pins.Contains),
            group.MemberIds.Count == 0 ? 1.0 : opacity,
            unmapped);
    }

    private static int Rank(ArchNodeStaleness s) => s switch
    {
        ArchNodeStaleness.Broken => 4,
        ArchNodeStaleness.Drifted => 3,
        ArchNodeStaleness.Edited => 2,
        _ => 0
    };
}
