using System;
using System.Linq;
using WonderBuild.Architecture;

namespace WonderBuild.Presentation.Architecture;

/// <summary>
/// The optional focus text the user gives a mapping call: per project (<see cref="ArchSubsystemNode.MapFocus"/>, sent
/// by Map flow, Remap flow, Map the rest and Map the called files) or per room (<see cref="ArchLevel1Flow.MapFocus"/>,
/// sent by Remap this room). The shells edit it with their note editor, opened through
/// <see cref="ArchTabViewModel.EditRequested"/> with a focus id (<see cref="IdFor"/>) instead of a node id.
/// </summary>
public static class ArchMapFocus
{
    /// <summary>The prefix of a focus id: "mapfocus:sub:core" (project) or "mapfocus:sub:core|flow:…" (room).</summary>
    public const string Prefix = "mapfocus:";

    /// <summary>The longest focus text kept; longer text is cut.</summary>
    public const int MaxLength = 600;

    public static string IdFor(string subsystemId, string? flowId = null) =>
        flowId == null ? Prefix + subsystemId : $"{Prefix}{subsystemId}|{flowId}";

    public static bool TryParse(string? id, out string subsystemId, out string? flowId)
    {
        subsystemId = string.Empty;
        flowId = null;
        if (id == null || !id.StartsWith(Prefix, StringComparison.Ordinal)) return false;
        string rest = id[Prefix.Length..];
        int bar = rest.IndexOf('|');
        subsystemId = bar < 0 ? rest : rest[..bar];
        flowId = bar < 0 ? null : rest[(bar + 1)..];
        return subsystemId.Length > 0;
    }

    /// <summary>The stored focus text of <paramref name="focusId"/>, or null.</summary>
    public static string? Get(WorkspaceArchitectureRecord? record, string focusId)
    {
        if (record == null || !TryParse(focusId, out var subId, out var flowId)) return null;
        var sub = record.Subsystems.FirstOrDefault(s => string.Equals(s.Id, subId, StringComparison.OrdinalIgnoreCase));
        return flowId == null
            ? sub?.MapFocus
            : sub?.Level1Graph?.SafeFlows.FirstOrDefault(f => string.Equals(f.Id, flowId, StringComparison.OrdinalIgnoreCase))?.MapFocus;
    }

    /// <summary>"CoreHaven" or "CoreHaven ▸ Plan drafting": what the editor says the focus is for.</summary>
    public static string TitleOf(WorkspaceArchitectureRecord? record, string focusId)
    {
        if (record == null || !TryParse(focusId, out var subId, out var flowId)) return string.Empty;
        var sub = record.Subsystems.FirstOrDefault(s => string.Equals(s.Id, subId, StringComparison.OrdinalIgnoreCase));
        string title = sub?.Title ?? subId;
        string? room = flowId == null ? null : sub?.Level1Graph?.SafeFlows.FirstOrDefault(f => string.Equals(f.Id, flowId, StringComparison.OrdinalIgnoreCase))?.Title;
        return room == null ? title : $"{title} ▸ {room}";
    }

    /// <summary>The record with <paramref name="focusId"/>'s text set (blank clears it); the same instance when nothing changes.</summary>
    public static WorkspaceArchitectureRecord Set(WorkspaceArchitectureRecord record, string focusId, string? text)
    {
        ArgumentNullException.ThrowIfNull(record);
        if (!TryParse(focusId, out var subId, out var flowId)) return record;
        string? value = string.IsNullOrWhiteSpace(text) ? null : text.Trim();
        if (value is { Length: > MaxLength }) value = value[..MaxLength];
        bool changed = false;
        var subsystems = record.Subsystems.Select(s =>
        {
            if (!string.Equals(s.Id, subId, StringComparison.OrdinalIgnoreCase)) return s;
            if (flowId == null)
            {
                if (string.Equals(s.MapFocus, value, StringComparison.Ordinal)) return s;
                changed = true;
                return s with { MapFocus = value };
            }
            if (s.Level1Graph is not { } l1) return s;
            var flows = l1.SafeFlows.Select(f =>
            {
                if (!string.Equals(f.Id, flowId, StringComparison.OrdinalIgnoreCase) || string.Equals(f.MapFocus, value, StringComparison.Ordinal)) return f;
                changed = true;
                return f with { MapFocus = value };
            }).ToList();
            return changed ? s with { Level1Graph = l1 with { Flows = flows } } : s;
        }).ToList();
        return changed ? record with { Subsystems = subsystems, UpdatedAtUtc = DateTime.UtcNow } : record;
    }
}
