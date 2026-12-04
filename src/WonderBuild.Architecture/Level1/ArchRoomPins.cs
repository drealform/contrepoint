using System;
using System.Collections.Generic;
using System.Linq;

namespace WonderBuild.Architecture.Level1;

/// <summary>
/// A pinned room: one pin id (<c>room:&lt;subsystem&gt;|&lt;flow&gt;</c>) that stands for the room's steps as they are when
/// it is read, so a room remapped, expanded or extended after pinning stays pinned whole. Everything that reads pins
/// expands it first (<see cref="Expand"/>); the prompt-bar chip shows it as one entry (<see cref="Label"/>).
/// </summary>
public static class ArchRoomPins
{
    public const string Prefix = "room:";

    public static string IdFor(string subsystemId, string flowId) => $"{Prefix}{subsystemId}|{flowId}";

    public static bool IsRoomPin(string? id) => id != null && id.StartsWith(Prefix, StringComparison.Ordinal);

    /// <summary>
    /// The selected scope with only the pins that still point at something: a project, a step of a map, or a room that
    /// exists. Every change to the record's projects or maps prunes through here.
    /// </summary>
    public static IReadOnlyList<string> Prune(IReadOnlyList<ArchSubsystemNode> subsystems, IEnumerable<string>? pins)
    {
        var valid = new HashSet<string>(subsystems.Select(s => s.Id), StringComparer.OrdinalIgnoreCase);
        foreach (var sub in subsystems)
        {
            if (sub.Level1Graph == null) continue;
            foreach (var step in sub.Level1Graph.Steps) valid.Add(step.Id);
        }
        return (pins ?? Array.Empty<string>())
            .Where(id => valid.Contains(id) || (IsRoomPin(id) && Resolve(subsystems, id) != null))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    public static bool TryParse(string? id, out string subsystemId, out string flowId)
    {
        subsystemId = flowId = string.Empty;
        if (!IsRoomPin(id)) return false;
        string rest = id![Prefix.Length..];
        int bar = rest.IndexOf('|');
        if (bar <= 0 || bar == rest.Length - 1) return false;
        subsystemId = rest[..bar];
        flowId = rest[(bar + 1)..];
        return true;
    }

    /// <summary>The project and room a room pin names; null when either is gone (or the map has no rooms any more).</summary>
    public static (ArchSubsystemNode Subsystem, ArchRoomTree Tree, ArchRoom Room)? Resolve(WorkspaceArchitectureRecord? record, string? id) =>
        record == null ? null : Resolve(record.Subsystems, id);

    /// <summary>The same over a list of subsystems (a record being built).</summary>
    public static (ArchSubsystemNode Subsystem, ArchRoomTree Tree, ArchRoom Room)? Resolve(IEnumerable<ArchSubsystemNode> subsystems, string? id)
    {
        if (!TryParse(id, out var subId, out var flowId)) return null;
        var sub = subsystems.FirstOrDefault(s => string.Equals(s.Id, subId, StringComparison.OrdinalIgnoreCase));
        if (ArchRoomTree.From(sub?.Level1Graph) is not { } tree || tree.Find(flowId) is not { } room) return null;
        return (sub!, tree, room);
    }

    /// <summary>The ids of the steps a room pin stands for now (in graph order); empty when the room is gone.</summary>
    public static IReadOnlyList<string> StepIdsOf(WorkspaceArchitectureRecord? record, string id)
    {
        if (Resolve(record, id) is not { } found) return Array.Empty<string>();
        var ids = new HashSet<string>(found.Tree.StepIdsOf(found.Room.FlowId), StringComparer.OrdinalIgnoreCase);
        return found.Subsystem.Level1Graph!.Steps.Where(s => ids.Contains(s.Id)).Select(s => s.Id).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
    }

    /// <summary>
    /// <paramref name="ids"/> with every room pin replaced by its steps (order kept, duplicates dropped); a room pin
    /// whose room is gone expands to nothing. Ids that are not room pins pass through.
    /// </summary>
    public static IReadOnlyList<string> Expand(WorkspaceArchitectureRecord? record, IEnumerable<string>? ids)
    {
        var result = new List<string>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var id in ids ?? Array.Empty<string>())
        {
            if (string.IsNullOrWhiteSpace(id)) continue;
            foreach (var expanded in IsRoomPin(id) ? StepIdsOf(record, id) : new[] { id })
            {
                if (seen.Add(expanded)) result.Add(expanded);
            }
        }
        return result;
    }

    /// <summary>True when <paramref name="id"/> is a room pin whose room still exists.</summary>
    public static bool Exists(WorkspaceArchitectureRecord? record, string id) => Resolve(record, id) != null;

    /// <summary>"CoreHaven ▸ Plan drafting (room)"; the id itself when the room is gone.</summary>
    public static string Label(WorkspaceArchitectureRecord? record, string id) =>
        Resolve(record, id) is { } found ? $"{found.Subsystem.Title} ▸ {found.Room.Title} (room)" : id;
}
