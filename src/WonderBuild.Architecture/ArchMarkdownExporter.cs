using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;

using WonderBuild.Architecture.Level0;
using WonderBuild.Architecture.Level1;
namespace WonderBuild.Architecture;

/// <summary>
/// Deterministic Markdown + Mermaid snapshot of the map (0 tok), for <c>ARCHITECTURE.md</c>, docs or pasting into an
/// external chat: Level 0 (all subsystems, or one group's members) or one Level 1 flow, with forbidden rules and
/// invariants. Test suites are left out. Ids are re-numbered so the diagram never depends on
/// internal id syntax.
/// </summary>
public static class ArchMarkdownExporter
{
    /// <summary>Level 0, or the members of <paramref name="groupId"/> when given (group boxes as subgraphs otherwise).</summary>
    public static string ExportLevel0(WorkspaceArchitectureRecord architecture, string? groupId = null)
    {
        ArgumentNullException.ThrowIfNull(architecture);

        var group = groupId == null ? null : ArchSubsystemGrouping.FindGroup(architecture, groupId);
        var memberFilter = group == null ? null : new HashSet<string>(group.MemberIds, StringComparer.OrdinalIgnoreCase);
        var subs = architecture.Subsystems
            .Where(s => s.Tier != ArchSubsystemTier.TestSuite && (memberFilter == null || memberFilter.Contains(s.Id)))
            .OrderBy(s => s.Title, StringComparer.OrdinalIgnoreCase)
            .ToList();
        var ids = Numbered(subs.Select(s => s.Id), "s");

        var sb = new StringBuilder();
        sb.AppendLine(group == null ? "# Architecture" : $"# Architecture: {group.Title}");
        sb.AppendLine();
        sb.AppendLine("```mermaid");
        sb.AppendLine("flowchart LR");

        var grouped = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (group == null)
        {
            int g = 0;
            foreach (var box in ArchSubsystemGrouping.EffectiveGroups(architecture))
            {
                var members = box.MemberIds.Where(ids.ContainsKey).ToList();
                if (members.Count == 0) continue;
                sb.AppendLine($"  subgraph g{++g}[\"{Label(box.Title)}\"]");
                foreach (var m in members)
                {
                    sb.AppendLine("    " + SubsystemNode(subs.First(s => string.Equals(s.Id, m, StringComparison.OrdinalIgnoreCase)), ids));
                    grouped.Add(m);
                }
                sb.AppendLine("  end");
            }
        }
        foreach (var sub in subs.Where(s => !grouped.Contains(s.Id))) sb.AppendLine("  " + SubsystemNode(sub, ids));

        var forbidden = ArchForbiddenEdges.Describe(architecture);
        foreach (var edge in architecture.SubsystemEdges
                     .Where(e => ids.ContainsKey(e.SourceId) && ids.ContainsKey(e.TargetId))
                     .OrderBy(e => ids[e.SourceId], StringComparer.Ordinal).ThenBy(e => ids[e.TargetId], StringComparer.Ordinal))
        {
            sb.AppendLine($"  {ids[edge.SourceId]} --> {ids[edge.TargetId]}");
        }
        foreach (var rule in forbidden.Where(r => ids.ContainsKey(r.SourceId) && ids.ContainsKey(r.TargetId)))
        {
            sb.AppendLine($"  {ids[rule.SourceId]} --x|avoid| {ids[rule.TargetId]}");
        }
        sb.AppendLine("```");

        var rules = forbidden.Where(r => memberFilter == null || memberFilter.Contains(r.SourceId) || memberFilter.Contains(r.TargetId)).ToList();
        if (rules.Count > 0)
        {
            sb.AppendLine();
            sb.AppendLine("## Dependencies to avoid");
            foreach (var r in rules) sb.AppendLine($"- {r.Text}");
        }

        AppendNotes(sb, subs.Select(s => (s.Title, s.InvariantNote)));
        return sb.ToString();
    }

    /// <summary>One subsystem's Level 1 flow; null when it has none.</summary>
    public static string? ExportLevel1(WorkspaceArchitectureRecord architecture, string subsystemId)
    {
        ArgumentNullException.ThrowIfNull(architecture);
        var sub = architecture.Subsystems.FirstOrDefault(s => string.Equals(s.Id, subsystemId, StringComparison.OrdinalIgnoreCase));
        if (sub?.Level1Graph is not { } l1) return null;

        var ids = Numbered(l1.Steps.Select(s => s.Id), "n");
        var titles = architecture.Subsystems.ToDictionary(s => s.Id, s => s.Title, StringComparer.OrdinalIgnoreCase);
        var sb = new StringBuilder();
        sb.AppendLine($"# {sub.Title}: flow");
        if (!string.IsNullOrWhiteSpace(sub.Summary))
        {
            sb.AppendLine();
            sb.AppendLine(sub.Summary.Trim());
        }
        sb.AppendLine();
        sb.AppendLine("```mermaid");
        sb.AppendLine("flowchart TD");
        // A subsystem mapped as several flows: one subgraph per flow; steps in no flow stand outside.
        // Distinct ids: a map saved before flow ids were made unique may hold two flows with one id.
        var flows = l1.SafeFlows.DistinctBy(fl => fl.Id, StringComparer.OrdinalIgnoreCase).ToList();
        var flowOf = flows.ToDictionary(f => f.Id, f => f, StringComparer.OrdinalIgnoreCase);
        int f = 0;
        foreach (var flow in flows)
        {
            var members = l1.Steps.Where(s => string.Equals(s.FlowId, flow.Id, StringComparison.OrdinalIgnoreCase)).ToList();
            if (members.Count == 0) continue;
            sb.AppendLine($"  subgraph f{++f}[\"{Label(flow.Title)}\"]");
            foreach (var step in members) sb.AppendLine("    " + StepNode(step, ids));
            sb.AppendLine("  end");
        }
        foreach (var step in l1.Steps.Where(s => s.FlowId == null || !flowOf.ContainsKey(s.FlowId))) sb.AppendLine("  " + StepNode(step, ids));

        int p = 0;
        foreach (var portal in l1.Portals ?? Array.Empty<ArchExternalPortal>())
        {
            string node = $"p{++p}";
            string target = titles.TryGetValue(portal.TargetSubsystemId, out var t) ? t : portal.TargetSubsystemId;
            sb.AppendLine($"  {node}([\"{Label(target)}\"])");
            // FromStepId is this flow's step; TargetStepId is a step of the other project. A portal mapped before
            // FromStepId existed stays unconnected.
            if (portal.FromStepId != null && ids.TryGetValue(portal.FromStepId, out var local))
            {
                sb.AppendLine(portal.IsIncoming ? $"  {node} -.-> {local}" : $"  {local} -.-> {node}");
            }
        }

        foreach (var edge in l1.Edges.Where(e => ids.ContainsKey(e.SourceStepId) && ids.ContainsKey(e.TargetStepId)))
        {
            string text = ArchStepEdge.DisplayLabelOf(edge.ConditionLabel, edge.IsParallel);
            string arrow = edge.IsErrorBranch ? "-.->" : "-->";
            sb.AppendLine(text.Length == 0
                ? $"  {ids[edge.SourceStepId]} {arrow} {ids[edge.TargetStepId]}"
                // INVARIANT: edge text is quoted; unquoted, brackets in a condition ("New (non-duplicate) event") break the parse.
                : $"  {ids[edge.SourceStepId]} {arrow}|\"{Label(text)}\"| {ids[edge.TargetStepId]}");
        }
        sb.AppendLine("```");

        // A map of two or more flows reads as rooms: the lobby, then each room under the step that enters it.
        if (ArchRoomTree.From(l1) is { } rooms)
        {
            var stepTitles = l1.Steps.GroupBy(s => s.Id, StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.First().Title, StringComparer.OrdinalIgnoreCase);
            sb.AppendLine();
            sb.AppendLine("## Rooms");
            foreach (var room in rooms.Rooms)
            {
                string indent = new(' ', Math.Max(0, room.Depth - (room.ParentFlowId == null && !room.IsMain ? 1 : 0)) * 2);
                string where = room.IsMain
                    ? "lobby"
                    : room.ParentStepId != null && stepTitles.TryGetValue(room.ParentStepId, out var from) ? $"entered from {from}" : "nothing hands over to it";
                sb.AppendLine($"{indent}- **{room.Title}** ({room.StepCount} step{(room.StepCount == 1 ? string.Empty : "s")}, {where})");
            }
        }

        sb.AppendLine();
        sb.AppendLine("## Steps");
        string? heading = null;
        // Flow order, then the steps in no flow; within a flow the graph's order.
        foreach (var step in l1.Steps.OrderBy(s => s.FlowId != null && flowOf.ContainsKey(s.FlowId) ? flows.IndexOf(flowOf[s.FlowId]) : flows.Count))
        {
            if (flows.Count > 0)
            {
                string title = step.FlowId != null && flowOf.TryGetValue(step.FlowId, out var flow) ? flow.Title : "Other steps";
                if (!string.Equals(title, heading, StringComparison.Ordinal))
                {
                    heading = title;
                    sb.AppendLine();
                    sb.AppendLine($"### {title}");
                }
            }
            string anchors = string.Join(", ", step.SafeAnchors.Select(a =>
                string.IsNullOrEmpty(a.SymbolPath) ? $"`{a.RelativeFilePath}`" : $"`{a.RelativeFilePath}` : `{a.SymbolPath}`"));
            string where = anchors.Length > 0 ? $" ({anchors})" : string.Empty;
            sb.AppendLine($"- **{step.Title}**{where}: {step.BehaviorSummary}".TrimEnd(' ', ':'));
            if (!string.IsNullOrWhiteSpace(step.InvariantNote)) sb.AppendLine($"  - Invariant: {step.InvariantNote.Trim()}");
        }

        AppendNotes(sb, new[] { (sub.Title, sub.InvariantNote) });
        return sb.ToString();
    }

    private static string StepNode(ArchStepNode step, IReadOnlyDictionary<string, string> ids)
    {
        string label = Label(step.Title);
        return step.Kind == ArchStepKind.Decision ? $"{ids[step.Id]}{{\"{label}\"}}" : $"{ids[step.Id]}[\"{label}\"]";
    }

    private static string SubsystemNode(ArchSubsystemNode sub, IReadOnlyDictionary<string, string> ids)
    {
        string label = Label(sub.Title);
        return sub.Tier == ArchSubsystemTier.SharedFoundation
            ? $"{ids[sub.Id]}[(\"{label}\")]"
            : $"{ids[sub.Id]}[\"{label}\"]";
    }

    private static void AppendNotes(StringBuilder sb, IEnumerable<(string Title, string? Invariant)> nodes)
    {
        var lines = nodes
            .Where(n => !string.IsNullOrWhiteSpace(n.Invariant))
            .Select(n => $"- **{n.Title}**: {n.Invariant!.Trim()}")
            .ToList();
        if (lines.Count == 0) return;
        sb.AppendLine();
        sb.AppendLine("## Invariants");
        foreach (var line in lines) sb.AppendLine(line);
    }

    private static Dictionary<string, string> Numbered(IEnumerable<string> ids, string prefix)
    {
        var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var id in ids) map.TryAdd(id, $"{prefix}{map.Count + 1}");
        return map;
    }

    /// <summary>Mermaid-safe label text (quotes, brackets and pipes would end the label).</summary>
    private static string Label(string text) =>
        text.Replace("\"", "#quot;").Replace("|", "#124;").Replace("\r", " ").Replace("\n", " ").Trim();
}
