using System;
using System.Collections.Generic;
using System.Linq;

using WonderBuild.Architecture.Anchors;
namespace WonderBuild.Architecture.Level1;

/// <summary>
/// The ids of Level 1 steps.
/// <para>
/// INVARIANT: a stored step id is <c>step:{subsystemId}:{slug}</c> (<see cref="For"/>), so no two projects of a
/// workspace hold one id. Pins, lookups and edits name a step by its id alone and rely on that.
/// </para>
/// <para>
/// The model works inside one project: it is shown and returns the short form <c>step:{slug}</c>
/// (<see cref="ForModel"/>), and every id it returns is turned into the stored form where its answer is validated.
/// Maps saved before ids carried their project are rewritten once, where a stored record enters the tab
/// (<see cref="Migrate"/>).
/// </para>
/// </summary>
public static class ArchStepIds
{
    public const string Prefix = "step:";

    /// <summary>
    /// The stored id of <paramref name="id"/> in <paramref name="subsystemId"/>: an id in the short form, in the stored
    /// form already, or any other text (a title) gives <c>step:{subsystemId}:{slug}</c>. The same id when given its result.
    /// </summary>
    public static string For(string subsystemId, string id)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(subsystemId);
        ArgumentNullException.ThrowIfNull(id);
        return ArchSymbolUtilities.CreateSlugId($"{Prefix}{subsystemId}", LocalOf(subsystemId, id));
    }

    /// <summary>The short form the model is shown: <c>step:{slug}</c>, without the project.</summary>
    public static string ForModel(string subsystemId, string id)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(subsystemId);
        ArgumentNullException.ThrowIfNull(id);
        return Prefix + LocalOf(subsystemId, id);
    }

    /// <summary>True when <paramref name="id"/> names a step at all: something is left once the prefixes are gone.</summary>
    public static bool HasName(string subsystemId, string? id) =>
        !string.IsNullOrWhiteSpace(id) && LocalOf(subsystemId, id).Trim('/', ' ').Length > 0;

    /// <summary>True when <paramref name="id"/> is in the stored form for <paramref name="subsystemId"/>.</summary>
    public static bool IsStored(string subsystemId, string id) =>
        string.Equals(For(subsystemId, id), id, StringComparison.OrdinalIgnoreCase);

    // The id without "step:" and without its project.
    private static string LocalOf(string subsystemId, string id)
    {
        string text = id.Trim();
        if (text.StartsWith(Prefix, StringComparison.OrdinalIgnoreCase)) text = text[Prefix.Length..];
        string project = subsystemId + ":";
        if (text.StartsWith(project, StringComparison.OrdinalIgnoreCase)) text = text[project.Length..];
        return text;
    }

    /// <summary>
    /// <paramref name="record"/> with every step id in the stored form, and everything that names a step by its id
    /// following it: transitions (and their ids, where made from the step ids), portals (the step they leave from, and
    /// the other project's step they lead to), the step a room hangs from, deleted and allowed pairs, and pins. A pin of
    /// an id two projects held goes to the first of them. Two ids of one flow that become the same count up. The same
    /// instance when every id is in the stored form already.
    /// </summary>
    public static WorkspaceArchitectureRecord Migrate(WorkspaceArchitectureRecord record)
    {
        ArgumentNullException.ThrowIfNull(record);

        var renamesBySubsystem = new Dictionary<string, Dictionary<string, string>>(StringComparer.OrdinalIgnoreCase);
        foreach (var sub in record.Subsystems)
        {
            if (sub.Level1Graph is not { } graph) continue;
            var taken = new HashSet<string>(
                graph.Steps.Where(s => IsStored(sub.Id, s.Id)).Select(s => s.Id), StringComparer.OrdinalIgnoreCase);
            Dictionary<string, string>? renames = null;
            foreach (var step in graph.Steps)
            {
                if (IsStored(sub.Id, step.Id) || renames?.ContainsKey(step.Id) == true) continue;
                (renames ??= new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase))[step.Id] =
                    ArchGraphIds.Unique(For(sub.Id, step.Id), taken);
            }
            if (renames != null) renamesBySubsystem.TryAdd(sub.Id, renames);
        }
        if (renamesBySubsystem.Count == 0) return record;

        var subsystems = record.Subsystems
            .Select(sub => sub.Level1Graph is { } graph ? sub with { Level1Graph = Rename(sub.Id, graph, renamesBySubsystem) } : sub)
            .ToList();
        var pins = record.SelectedNodeIds?
            .Select(pin => renamesBySubsystem.Values.Select(r => r.TryGetValue(pin, out var to) ? to : null).FirstOrDefault(to => to != null) ?? pin)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();
        return record with { Subsystems = subsystems, SelectedNodeIds = pins, UpdatedAtUtc = DateTime.UtcNow };
    }

    private static ArchLevel1Graph Rename(
        string subsystemId, ArchLevel1Graph graph, Dictionary<string, Dictionary<string, string>> renamesBySubsystem)
    {
        renamesBySubsystem.TryGetValue(subsystemId, out var own);
        string Own(string id) => own != null && own.TryGetValue(id, out var to) ? to : id;
        string? Target(ArchExternalPortal portal) =>
            portal.TargetStepId != null && renamesBySubsystem.TryGetValue(portal.TargetSubsystemId, out var theirs) &&
            theirs.TryGetValue(portal.TargetStepId, out var to)
                ? to
                : portal.TargetStepId;

        var portals = graph.Portals?
            .Select(p => p with { FromStepId = p.FromStepId == null ? null : Own(p.FromStepId), TargetStepId = Target(p) })
            .ToList();
        if (own == null) return portals == null || portals.SequenceEqual(graph.Portals!) ? graph : graph with { Portals = portals };

        return graph with
        {
            Steps = graph.Steps.Select(s => own.ContainsKey(s.Id) ? s with { Id = Own(s.Id) } : s).ToList(),
            Edges = ArchStepEdge.WithUniqueIds(graph.Edges.Select(e => RenameEdge(e, Own)).ToList()),
            Portals = portals,
            Flows = graph.Flows?.Select(f => f.ParentStepId == null ? f : f with { ParentStepId = Own(f.ParentStepId) }).ToList(),
            RemovedEdgeKeys = graph.RemovedEdgeKeys?.Select(k => ArchEdgeKeys.Rewrite(k, Own)).OfType<string>().ToList(),
            AllowedDivergenceKeys = graph.AllowedDivergenceKeys?.Select(k => ArchEdgeKeys.Rewrite(k, Own)).OfType<string>().ToList()
        };
    }

    // An id made from the step ids ("edge:a->b") follows them; any other id (an older map's) stays as it is.
    private static ArchStepEdge RenameEdge(ArchStepEdge edge, Func<string, string> rename)
    {
        string source = rename(edge.SourceStepId), target = rename(edge.TargetStepId);
        if (ReferenceEquals(source, edge.SourceStepId) && ReferenceEquals(target, edge.TargetStepId)) return edge;
        bool madeFromIds = string.Equals(
            edge.Id, ArchStepEdge.IdFor(edge.SourceStepId, edge.TargetStepId, edge.IsErrorBranch), StringComparison.OrdinalIgnoreCase);
        return edge with
        {
            Id = madeFromIds ? ArchStepEdge.IdFor(source, target, edge.IsErrorBranch) : edge.Id,
            SourceStepId = source,
            TargetStepId = target
        };
    }
}
