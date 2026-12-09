using System;
using System.Collections.Generic;
using System.Linq;
using WonderBuild.Architecture;
using WonderBuild.Architecture.Level0;
using WonderBuild.Architecture.Staleness;
using WonderBuild.Presentation.Abstractions;

namespace WonderBuild.Presentation.Architecture;

/// <summary>Pure lookups over a <see cref="WorkspaceArchitectureRecord"/> shared by the Architecture tab's collaborators.</summary>
internal static class ArchRecordQueries
{
    public static ArchSubsystemNode? FindSubsystem(WorkspaceArchitectureRecord architecture, string? subsystemId) =>
        string.IsNullOrWhiteSpace(subsystemId)
            ? null
            : architecture.Subsystems.FirstOrDefault(s => string.Equals(s.Id, subsystemId, StringComparison.OrdinalIgnoreCase));

    public static (ArchSubsystemNode Parent, ArchStepNode Step)? FindStep(WorkspaceArchitectureRecord arch, string nodeId)
    {
        foreach (var sub in arch.Subsystems)
        {
            var step = sub.Level1Graph?.Steps.FirstOrDefault(s => string.Equals(s.Id, nodeId, StringComparison.OrdinalIgnoreCase));
            if (step != null) return (sub, step);
        }
        return null;
    }

    public static bool NodeExists(WorkspaceArchitectureRecord arch, string nodeId) =>
        FindSubsystem(arch, nodeId) != null || ArchSubsystemGrouping.FindGroup(arch, nodeId) != null || FindStep(arch, nodeId) != null;

    /// <summary>
    /// The record with every flow's edges given unique ids (<see cref="ArchStepEdge.WithUniqueIds"/>); the same instance
    /// when no flow has two edges with one id.
    /// </summary>
    public static WorkspaceArchitectureRecord WithUniqueEdgeIds(WorkspaceArchitectureRecord architecture)
    {
        bool changed = false;
        var subs = architecture.Subsystems.Select(s =>
        {
            if (s.Level1Graph is not { } l1) return s;
            var edges = ArchStepEdge.WithUniqueIds(l1.Edges);
            if (ReferenceEquals(edges, l1.Edges)) return s;
            changed = true;
            return s with { Level1Graph = l1 with { Edges = edges } };
        }).ToList();
        return changed ? architecture with { Subsystems = subs } : architecture;
    }

    public static WorkspaceArchitectureRecord WithLevel1Graph(WorkspaceArchitectureRecord architecture, string subsystemId, ArchLevel1Graph level1)
    {
        var updatedSubs = architecture.Subsystems
            .Select(s => string.Equals(s.Id, subsystemId, StringComparison.OrdinalIgnoreCase) ? s with { Level1Graph = level1 } : s)
            .ToList();
        return architecture with { Subsystems = updatedSubs, UpdatedAtUtc = DateTime.UtcNow };
    }

    /// <summary>The group <paramref name="subsystemId"/> is drawn inside, or null.</summary>
    public static string? GroupIdOf(WorkspaceArchitectureRecord? architecture, string? subsystemId) =>
        string.IsNullOrWhiteSpace(subsystemId) || architecture == null
            ? null
            : ArchSubsystemGrouping.GroupOfMember(ArchSubsystemGrouping.EffectiveGroups(architecture)).TryGetValue(subsystemId, out var g) ? g : null;

    public static string TitleOf(WorkspaceArchitectureRecord? arch, string nodeId)
    {
        if (arch == null) return nodeId;
        return FindSubsystem(arch, nodeId)?.Title
               ?? ArchSubsystemGrouping.FindGroup(arch, nodeId)?.Title
               ?? FindStep(arch, nodeId)?.Step.Title
               ?? nodeId;
    }

    /// <summary>
    /// The project dependencies a line from <paramref name="sourceId"/> to <paramref name="targetId"/> stands for: the one
    /// between two projects or, where an end is a group, every one between its members and the other end.
    /// </summary>
    public static List<ArchSubsystemEdge> DependenciesBetween(WorkspaceArchitectureRecord arch, string sourceId, string targetId)
    {
        var groupOfMember = ArchSubsystemGrouping.GroupOfMember(ArchSubsystemGrouping.EffectiveGroups(arch));
        bool Ends(string end, string id) =>
            string.Equals(id, end, StringComparison.OrdinalIgnoreCase) ||
            string.Equals(ArchSubsystemGrouping.NodeOf(id, groupOfMember), end, StringComparison.OrdinalIgnoreCase);
        return arch.SubsystemEdges.Where(e => Ends(sourceId, e.SourceId) && Ends(targetId, e.TargetId)).ToList();
    }

    /// <summary>The Level 0 edges touching <paramref name="subsystemId"/>; the extraction prompt lists them as neighbors.</summary>
    public static List<ArchSubsystemEdge> NeighborEdgesOf(WorkspaceArchitectureRecord architecture, string subsystemId) =>
        architecture.SubsystemEdges
            .Where(e => string.Equals(e.SourceId, subsystemId, StringComparison.OrdinalIgnoreCase) ||
                        string.Equals(e.TargetId, subsystemId, StringComparison.OrdinalIgnoreCase))
            .ToList();

    public static string BuildStatusSummary(WorkspaceArchitectureRecord arch, ArchEvaluationReport report)
    {
        int primary = arch.Subsystems.Count(s => s.Tier == ArchSubsystemTier.Primary);
        int foundations = arch.Subsystems.Count(s => s.Tier == ArchSubsystemTier.SharedFoundation);
        int tests = arch.Subsystems.Count(s => s.Tier == ArchSubsystemTier.TestSuite);
        int divCount = report.Level0Divergences.Count + report.SubsystemResults.Values.Sum(r => r.Level1Divergences.Count);
        return divCount > 0
            ? $"{primary} projects · {foundations} foundations · {tests} test suites · {divCount} divergence(s)"
            : $"{primary} projects · {foundations} foundations · {tests} test suites · 0 LLM tokens";
    }

    /// <summary>Grounded Quick Ask context for an architecture subsystem or Level 1 step; null for any other id.</summary>
    public static ArchQuickAskContext? BuildQuickAskContext(WorkspaceArchitectureRecord architecture, string nodeId)
    {
        var sub = architecture.Subsystems.FirstOrDefault(s => string.Equals(s.Id, nodeId, StringComparison.OrdinalIgnoreCase));
        if (sub != null)
        {
            var sb = new System.Text.StringBuilder();
            sb.AppendLine($"Architecture Subsystem: {sub.Title} ({sub.Id})");
            if (!string.IsNullOrWhiteSpace(sub.Summary)) sb.AppendLine($"Summary: {sub.Summary}");
            if (!string.IsNullOrWhiteSpace(sub.InvariantNote)) sb.AppendLine($"Pinned Invariant: {sub.InvariantNote}");
            if (sub.FolderPatterns.Count > 0) sb.AppendLine($"Folders: {string.Join(", ", sub.FolderPatterns)}");
            var edges = architecture.SubsystemEdges
                .Where(e => string.Equals(e.SourceId, sub.Id, StringComparison.OrdinalIgnoreCase) || string.Equals(e.TargetId, sub.Id, StringComparison.OrdinalIgnoreCase))
                .Take(10)
                .ToList();
            if (edges.Count > 0)
            {
                sb.AppendLine("Connected Subsystems:");
                foreach (var e in edges) sb.AppendLine($"- {e.SourceId} -> {e.TargetId} ({e.ReferenceCount} refs)");
            }

            // Mapped: the first anchored files in full, the rest as an outline. Unmapped: its folders as an outline (it
            // has no anchors to read).
            var anchored = sub.Level1Graph != null
                ? sub.Level1Graph.Steps.SelectMany(st => st.SafeAnchors).Select(a => a.RelativeFilePath).Distinct(StringComparer.OrdinalIgnoreCase).ToList()
                : new List<string>();
            var files = anchored.Take(QuickAskFullFiles).ToList();
            IReadOnlyList<string> outline = anchored.Count > 0
                ? anchored.Skip(QuickAskFullFiles).Take(QuickAskOutlineFiles).ToList()
                : sub.FolderPatterns;
            string? heading = anchored.Count > 0 ? "Outline of its other anchored files" : "Outline of its folders";
            return new ArchQuickAskContext(sub.Id, sub.Title, sub.Summary, sb.ToString().Trim(), files,
                outline.Count > 0 ? outline : null, outline.Count > 0 ? heading : null);
        }

        foreach (var parent in architecture.Subsystems)
        {
            var step = parent.Level1Graph?.Steps.FirstOrDefault(st => string.Equals(st.Id, nodeId, StringComparison.OrdinalIgnoreCase));
            if (step == null) continue;

            var sb = new System.Text.StringBuilder();
            sb.AppendLine($"Architecture Step: {parent.Title} ▸ {step.Title} ({step.Kind})");
            if (!string.IsNullOrWhiteSpace(step.BehaviorSummary)) sb.AppendLine($"Behavior: {step.BehaviorSummary}");
            if (!string.IsNullOrWhiteSpace(step.InvariantNote)) sb.AppendLine($"Pinned Invariant: {step.InvariantNote}");
            if (step.SafeAnchors.Count > 0)
            {
                sb.AppendLine("Code Anchors:");
                foreach (var a in step.SafeAnchors) sb.AppendLine($"- {a.RelativeFilePath} : {a.SymbolPath}");
            }

            var files = step.SafeAnchors.Select(a => a.RelativeFilePath).Distinct(StringComparer.OrdinalIgnoreCase).ToList();

            // Its own files go in full; the steps it calls or is called from, as an outline (their contracts).
            var neighborIds = parent.Level1Graph!.Edges
                .Where(e => string.Equals(e.SourceStepId, step.Id, StringComparison.OrdinalIgnoreCase) || string.Equals(e.TargetStepId, step.Id, StringComparison.OrdinalIgnoreCase))
                .Select(e => string.Equals(e.SourceStepId, step.Id, StringComparison.OrdinalIgnoreCase) ? e.TargetStepId : e.SourceStepId)
                .ToHashSet(StringComparer.OrdinalIgnoreCase);
            var outline = parent.Level1Graph.Steps
                .Where(s => neighborIds.Contains(s.Id))
                .SelectMany(s => s.SafeAnchors)
                .Select(a => a.RelativeFilePath)
                .Where(f => !files.Contains(f, StringComparer.OrdinalIgnoreCase))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .Take(QuickAskOutlineFiles)
                .ToList();
            return new ArchQuickAskContext(step.Id, $"{parent.Title} ▸ {step.Title}", step.BehaviorSummary, sb.ToString().Trim(), files,
                outline.Count > 0 ? outline : null, outline.Count > 0 ? "Outline of the neighboring steps' files" : null);
        }

        return null;
    }

    /// <summary>The most anchored files a subsystem's Quick Ask sends in full.</summary>
    public const int QuickAskFullFiles = 6;

    /// <summary>The most files a node's Quick Ask outlines by path (a folder pattern is capped by size instead).</summary>
    public const int QuickAskOutlineFiles = 40;
}
