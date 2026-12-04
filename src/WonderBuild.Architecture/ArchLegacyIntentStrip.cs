using System;
using System.Collections.Generic;
using System.Linq;

using WonderBuild.Architecture.Level0;
using WonderBuild.Architecture.Level1;
namespace WonderBuild.Architecture;

/// <summary>
/// Removes what is left of the Intent nodes from a stored map (pure), once, where a stored record enters the tab (the
/// refresh's repository load): Intent subsystems, Intent steps, the edges whose end went, and the pins, group members,
/// avoid rules and portal targets that name a removed node. Every real node, a step's other data and the flows'
/// mapped files stay as they are. Plan here / Task here on a real node replaces them.
/// </summary>
/// <remarks>
/// <para>
/// The <c>IsIntent</c> flags are gone from the model (an older record's <c>"IsIntent"</c> is ignored on load), so the
/// leftovers are found by shape:
/// </para>
/// <list type="bullet">
/// <item>a subsystem with no folder patterns and no root path: every real project has both (the builder always sets
/// them, and Bind to code gave a bound Intent the discovered project's);</item>
/// <item>a step of kind <see cref="ArchStepKind.Intent"/>, which stays in the enum so such a record still loads;</item>
/// <item>a planned transition Connect drew between two steps: id <c>e:intent-…</c> and label "planned" (the model's
/// transitions are all <c>edge:…</c>; one Bind to code made real kept its id but lost the label, so it stays);</item>
/// <item>a Level 0 planned edge needs no rule: one touching a removed subsystem goes here, and the rest are replaced
/// by what the code references on the refresh that loads the map.</item>
/// </list>
/// <para>Idempotent: a record with nothing to remove is returned as the same instance.</para>
/// </remarks>
public static class ArchLegacyIntentStrip
{
    /// <summary>The status line said once when a load removed planned nodes.</summary>
    public static string StatusText(int removedNodes) =>
        $"Removed {removedNodes} planned node{(removedNodes == 1 ? string.Empty : "s")} (Intent nodes are gone; use Plan here on a real node)";

    /// <summary>
    /// <paramref name="record"/> without its Intent nodes and planned transitions, and how many nodes (subsystems and
    /// steps) went (0 when only transitions went). The same instance, with 0, when there is nothing to remove.
    /// </summary>
    public static (WorkspaceArchitectureRecord Record, int RemovedNodes) Apply(WorkspaceArchitectureRecord record)
    {
        ArgumentNullException.ThrowIfNull(record);

        var removed = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        bool hasPlannedEdges = false;
        foreach (var sub in record.Subsystems)
        {
            if (IsLegacyIntentSubsystem(sub))
            {
                removed.Add(sub.Id);
                continue;
            }
            foreach (var step in sub.Level1Graph?.Steps ?? Array.Empty<ArchStepNode>())
            {
                if (IsLegacyIntentStep(step)) removed.Add(step.Id);
            }
            hasPlannedEdges |= sub.Level1Graph?.Edges.Any(IsLegacyPlannedEdge) == true;
        }
        // Planned transitions alone still need a strip, though no node goes (so no notice).
        if (removed.Count == 0 && !hasPlannedEdges) return (record, 0);

        var subsystems = record.Subsystems
            .Where(s => !removed.Contains(s.Id))
            .Select(s => s.Level1Graph is { } l1 ? s with { Level1Graph = StripLevel1(l1, removed) } : s)
            .ToList();

        var edges = record.SubsystemEdges
            .Where(e => !removed.Contains(e.SourceId) && !removed.Contains(e.TargetId))
            .ToList();

        // Pins of the removed nodes go, and room pins that no longer resolve with them.
        var pins = record.SelectedNodeIds == null ? null : ArchRoomPins.Prune(subsystems, record.SelectedNodeIds.Where(id => !removed.Contains(id)));
        var forbidden = record.ForbiddenLevel0Edges?
            .Where(key => !removed.Any(id => key.StartsWith(id + "->", StringComparison.OrdinalIgnoreCase) ||
                                             key.EndsWith("->" + id, StringComparison.OrdinalIgnoreCase)))
            .ToList();
        // A group keeps at least two members (ArchSubsystemGrouping); one left is no group.
        var groups = record.SubsystemGroups?
            .Select(g => g with { MemberIds = g.MemberIds.Where(id => !removed.Contains(id)).ToList() })
            .Where(g => g.MemberIds.Count >= 2)
            .ToList();

        var stripped = record with
        {
            Subsystems = subsystems,
            SubsystemEdges = edges,
            SelectedNodeIds = pins,
            ForbiddenLevel0Edges = forbidden,
            SubsystemGroups = groups,
            UpdatedAtUtc = DateTime.UtcNow
        };
        return (stripped, removed.Count);
    }

    /// <summary>An Intent subsystem of an older map: no folder patterns and no root path (no real project lacks both).</summary>
    public static bool IsLegacyIntentSubsystem(ArchSubsystemNode subsystem) =>
        string.IsNullOrWhiteSpace(subsystem.RootPath) &&
        (subsystem.FolderPatterns ?? Array.Empty<string>()).All(string.IsNullOrWhiteSpace);

#pragma warning disable CS0618 // The legacy kind exists only so old records load and this strip finds them.
    private static bool IsLegacyIntentStep(ArchStepNode step) => step.Kind == ArchStepKind.Intent;
#pragma warning restore CS0618

    /// <summary>
    /// A planned transition Connect drew: only Connect made <c>e:intent-</c> ids, and Bind to code cleared "planned" on
    /// the ones it made real, so both together mark one still planned.
    /// </summary>
    private static bool IsLegacyPlannedEdge(ArchStepEdge edge) =>
        edge.Id.StartsWith("e:intent-", StringComparison.OrdinalIgnoreCase) &&
        string.Equals(edge.ConditionLabel, "planned", StringComparison.OrdinalIgnoreCase);

    private static ArchLevel1Graph StripLevel1(ArchLevel1Graph l1, HashSet<string> removed)
    {
        bool KeepEdge(ArchStepEdge e) =>
            !IsLegacyPlannedEdge(e) && !removed.Contains(e.SourceStepId) && !removed.Contains(e.TargetStepId);

        bool touched = l1.Steps.Any(s => removed.Contains(s.Id)) ||
                       l1.Edges.Any(e => !KeepEdge(e)) ||
                       l1.Portals?.Any(p => removed.Contains(p.TargetSubsystemId) ||
                                            (p.TargetStepId != null && removed.Contains(p.TargetStepId))) == true;
        if (!touched) return l1;

        return l1 with
        {
            Steps = l1.Steps.Where(s => !removed.Contains(s.Id)).ToList(),
            Edges = l1.Edges.Where(KeepEdge).ToList(),
            // A hop to a removed project leads nowhere; a hop to a removed step falls back to its project.
            Portals = l1.Portals?
                .Where(p => !removed.Contains(p.TargetSubsystemId))
                .Select(p => p.TargetStepId != null && removed.Contains(p.TargetStepId) ? p with { TargetStepId = null } : p)
                .ToList()
        };
    }
}
