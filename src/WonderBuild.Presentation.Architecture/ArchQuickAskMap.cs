using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using WonderBuild.Architecture;

using WonderBuild.Architecture.Level1;
namespace WonderBuild.Presentation.Architecture;

/// <summary>
/// The map data a Quick Ask about an architecture node gets (0 tok to build): the node's project flow as a compact list
/// (every step and edge, hand edits, hops to other projects), the focus step's flow in and out ("none" when empty), what
/// its code calls and is called by, the project's Level 0 links, and how the map is made. Answers questions about the
/// map ("why has this step no outgoing edge?", "what runs two steps later?") that the code alone cannot.
/// </summary>
public static class ArchQuickAskMap
{
    /// <summary>How a flow is made, so a missing edge can be read correctly.</summary>
    public const string HowMapped =
        "How this map is made: an LLM pass draws the steps and edges from the project's code outline; the editor's call data " +
        "then checks them (a call the map does not show is a divergence). An edge marked \"by hand\" was corrected by the user, " +
        "and a removed edge stays removed. So a step with no outgoing edge is one whose code the mapper saw call no other step.";

    private const int MaxConnections = 12;

    /// <summary>
    /// The map text for a step (<paramref name="focusStepId"/> set) or a project (null); null when there is nothing to
    /// add (an unknown project). <paramref name="connections"/> is the step's call evidence, when it has code;
    /// <paramref name="callCheck"/> says whether that call data is complete.
    /// </summary>
    public static string? Build(
        WorkspaceArchitectureRecord architecture,
        ArchSubsystemNode project,
        string? focusStepId,
        ArchStepConnectionList? connections = null,
        ArchCallCheckStatus? callCheck = null)
    {
        ArgumentNullException.ThrowIfNull(architecture);
        ArgumentNullException.ThrowIfNull(project);

        var sb = new StringBuilder();
        if (project.Level1Graph is { } flow)
        {
            AppendFlow(sb, architecture, project, flow, focusStepId);
            if (focusStepId != null) AppendFocus(sb, flow, focusStepId, connections, callCheck);
        }
        else
        {
            sb.AppendLine($"{project.Title} has no mapped flow yet (Level 1 not mapped).");
        }

        AppendLevel0Links(sb, architecture, project);
        if (project.Level1Graph != null) sb.AppendLine(HowMapped);
        string text = sb.ToString().Trim();
        return text.Length == 0 ? null : text;
    }

    private static void AppendFlow(StringBuilder sb, WorkspaceArchitectureRecord architecture, ArchSubsystemNode project, ArchLevel1Graph flow, string? focusStepId)
    {
        var titles = flow.Steps.ToDictionary(s => s.Id, s => s.Title, StringComparer.OrdinalIgnoreCase);
        string Title(string id) => titles.TryGetValue(id, out var t) ? t : id;

        sb.AppendLine($"Flow map of {project.Title} ({flow.Steps.Count} steps, {flow.Edges.Count} edges):");
        sb.AppendLine("Steps:");
        foreach (var step in flow.Steps)
        {
            string mark = string.Equals(step.Id, focusStepId, StringComparison.OrdinalIgnoreCase) ? "  ← this step" : string.Empty;
            sb.AppendLine($"- {step.Title} ({step.Kind}){mark}");
        }

        sb.AppendLine(flow.Edges.Count == 0 ? "Edges: none." : "Edges (→ = calls or runs next):");
        foreach (var edge in flow.Edges)
        {
            var notes = new List<string>();
            if (!string.IsNullOrWhiteSpace(edge.ConditionLabel)) notes.Add($"\"{edge.ConditionLabel}\"");
            if (edge.IsErrorBranch) notes.Add("error path");
            if (edge.IsParallel) notes.Add("in parallel");
            if (edge.IsUserEdited) notes.Add("by hand");
            string suffix = notes.Count > 0 ? $" [{string.Join(", ", notes)}]" : string.Empty;
            sb.AppendLine($"- {Title(edge.SourceStepId)} → {Title(edge.TargetStepId)}{suffix}");
        }

        if (flow.RemovedEdgeKeys is { Count: > 0 } removed)
        {
            // A key is a pair ("a->b") or one branch of it ("a->b|error", "a->b|normal").
            var pairs = removed.Select(k =>
                {
                    int bar = k.LastIndexOf('|');
                    string branch = bar > 0 ? k[(bar + 1)..] : string.Empty;
                    return (Ends: (bar > 0 ? k[..bar] : k).Split("->", 2), Branch: branch);
                })
                .Where(p => p.Ends.Length == 2)
                .Select(p => $"{Title(p.Ends[0])} → {Title(p.Ends[1])}{(p.Branch.Length > 0 ? $" ({p.Branch} branch)" : string.Empty)}");
            sb.AppendLine($"Edges removed by hand: {string.Join("; ", pairs)}");
        }

        if (flow.Portals is { Count: > 0 } portals)
        {
            var projects = architecture.Subsystems.ToDictionary(s => s.Id, s => s.Title, StringComparer.OrdinalIgnoreCase);
            sb.AppendLine("Hops to other projects:");
            foreach (var portal in portals)
            {
                string other = projects.TryGetValue(portal.TargetSubsystemId, out var t) ? t : portal.TargetSubsystemId;
                sb.AppendLine($"- {(portal.IsIncoming ? "from" : "to")} {other}: {portal.Label}");
            }
        }
    }

    private static void AppendFocus(
        StringBuilder sb, ArchLevel1Graph flow, string focusStepId, ArchStepConnectionList? connections, ArchCallCheckStatus? callCheck)
    {
        var titles = flow.Steps.ToDictionary(s => s.Id, s => s.Title, StringComparer.OrdinalIgnoreCase);
        string Title(string id) => titles.TryGetValue(id, out var t) ? t : id;
        bool Is(string id) => string.Equals(id, focusStepId, StringComparison.OrdinalIgnoreCase);

        var into = flow.Edges.Where(e => Is(e.TargetStepId)).Select(e => Title(e.SourceStepId)).Distinct().ToList();
        var outOf = flow.Edges.Where(e => Is(e.SourceStepId)).Select(e => Title(e.TargetStepId)).Distinct().ToList();
        sb.AppendLine($"This step's flow in: {(into.Count > 0 ? string.Join(", ", into) : "none")}.");
        sb.AppendLine($"This step's flow out: {(outOf.Count > 0 ? string.Join(", ", outOf) : "none")}.");

        if (connections == null) return;
        // INVARIANT: partial call data is labelled as such: it lists fewer calls than the code makes, and an unlabelled
        // "calls nothing" from it reads as evidence (a model explained away a real call because of it).
        bool partial = connections.FromCalls && callCheck is { IsComplete: false };
        string source = !connections.FromCalls ? "type references (no call data yet)"
            : partial ? $"the editor's call data (partial: {PartialText(callCheck!, flow, focusStepId)})"
            : "the editor's call data";
        sb.AppendLine($"What this step's code {(connections.FromCalls ? "calls" : "uses")}, from {source}: {Describe(connections.Outgoing)}");
        sb.AppendLine($"What {(connections.FromCalls ? "calls" : "uses")} this step's code: {Describe(connections.Incoming)}");
        if (partial)
        {
            sb.AppendLine("The call data is partial: where the code shows a call it does not list, trust the code.");
        }
    }

    private static string PartialText(ArchCallCheckStatus callCheck, ArchLevel1Graph flow, string focusStepId)
    {
        int count = callCheck.SkippedTargets.Count;
        string notChecked = count switch
        {
            0 => "the editor did not answer in time",
            1 => "1 anchor not checked in time",
            _ => $"{count} anchors not checked in time"
        };
        var step = flow.Steps.FirstOrDefault(s => string.Equals(s.Id, focusStepId, StringComparison.OrdinalIgnoreCase));
        bool thisStep = step != null && callCheck.SkippedAnyOf(step.SafeAnchors);
        return thisStep ? $"{notChecked}, including this step's" : notChecked;
    }

    private static string Describe(IReadOnlyList<ArchStepConnection> list)
    {
        if (list.Count == 0) return "nothing outside the step.";
        var shown = list.Take(MaxConnections).Select(c =>
            $"{c.Symbol} ({c.File}{(c.Line > 0 ? $":{c.Line}" : string.Empty)}){(c.StepTitle != null ? $" in step {c.StepTitle}" : " in no step")}");
        string more = list.Count > MaxConnections ? $"; and {list.Count - MaxConnections} more" : string.Empty;
        return string.Join("; ", shown) + more + ".";
    }

    private static void AppendLevel0Links(StringBuilder sb, WorkspaceArchitectureRecord architecture, ArchSubsystemNode project)
    {
        var titles = architecture.Subsystems.ToDictionary(s => s.Id, s => s.Title, StringComparer.OrdinalIgnoreCase);
        string Title(string id) => titles.TryGetValue(id, out var t) ? t : id;
        var live = architecture.SubsystemEdges.Where(e => e.ReferenceCount > 0).ToList();
        var uses = live.Where(e => string.Equals(e.SourceId, project.Id, StringComparison.OrdinalIgnoreCase)).Select(e => Title(e.TargetId)).ToList();
        var usedBy = live.Where(e => string.Equals(e.TargetId, project.Id, StringComparison.OrdinalIgnoreCase)).Select(e => Title(e.SourceId)).ToList();
        sb.AppendLine($"{project.Title} depends on (Level 0): {(uses.Count > 0 ? string.Join(", ", uses) : "none")}.");
        sb.AppendLine($"Depended on by: {(usedBy.Count > 0 ? string.Join(", ", usedBy) : "none")}.");
    }
}
