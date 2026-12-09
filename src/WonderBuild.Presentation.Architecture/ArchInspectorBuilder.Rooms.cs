using System;
using System.Collections.Generic;
using System.Linq;
using WonderBuild.Architecture;
using WonderBuild.Architecture.Level1;
using WonderBuild.Presentation.Architecture.Graph;
using WonderBuild.Presentation.Common;

namespace WonderBuild.Presentation.Architecture;

internal sealed partial class ArchInspectorBuilder
{
    /// <summary>Pin room / Unpin room: every step of the room in (or out of) the run scope, as a group pins its members.</summary>
    private ArchActionItem PinRoomAction(WorkspaceArchitectureRecord arch, string subsystemId, ArchRoom room)
    {
        bool pinned = ArchRoomTree.IsRoomPinned(arch, subsystemId, room.FlowId);
        string flowId = room.FlowId;
        return new ArchActionItem(
            pinned ? "Unpin room" : "Pin room",
            new RelayCommand(() => _actions.TogglePinRoom(subsystemId, flowId)),
            pinned
                ? $"Takes the {ArchGraphProjector.Plural(room.StepCount, "step")} of {room.Title} out of the next runs' scope."
                : $"Scopes the next runs to the {ArchGraphProjector.Plural(room.StepCount, "step")} of {room.Title} (their anchored code is seeded, as for pinned steps).") { Section = ArchActionSection.NextRun };
    }

    /// <summary>
    /// "Map focus…" (a project's) or "Room focus…" (a room's): opens the note editor on the optional focus text the next
    /// mapping calls send. 0 tok.
    /// </summary>
    private ArchActionItem MapFocusAction(string subsystemId, string? flowId, string? current)
    {
        string focusId = ArchMapFocus.IdFor(subsystemId, flowId);
        string label = flowId == null ? "Map focus…" : "Room focus…";
        string tip = flowId == null
            ? "Optional: what Map flow, Remap and Map the rest should focus on (for example a part to make its own room, or code to leave out). Empty: fully automatic."
            : "Optional: what Remap this room should focus on. Empty: fully automatic.";
        return new ArchActionItem(label, new RelayCommand(() => _actions.RequestEdit(focusId)),
            string.IsNullOrWhiteSpace(current) ? tip : $"{tip}\nNow: {current}") { Section = ArchActionSection.Map, IsSecondary = true };
    }

    /// <summary>An unmapped area: its files (each opens in the editor) and Map this area.</summary>
    private ArchInspectorModel BuildAreaInspector(WorkspaceArchitectureRecord arch, ArchRoomLinkVertex link)
    {
        var found = AreaOf(arch, link);
        var actions = new List<ArchActionItem>();
        if (found is { } f && _llm.MapAreaAction(f.Sub, f.Area) is { } map) actions.Add(map);
        var files = (found?.Area.Files ?? Array.Empty<string>()).Take(MaxRoomStepsListed).Select(file =>
            new ArchInspectorLink(System.IO.Path.GetFileName(file), System.IO.Path.GetDirectoryName(file)?.Replace('\\', '/') ?? string.Empty,
                new AsyncRelayCommand(() => _actions.LocateAnchorAsync(file, string.Empty)))).ToList();
        return new ArchInspectorModel
        {
            NodeId = link.NodeId,
            KindLabel = "Unmapped area",
            Title = link.RoomTitle,
            Subtitle = link.CardMetaText,
            Details = new[]
            {
                "Code no step covers and no step's code reaches, grouped by its references (else its folder).",
                "Map this area asks the model once for its steps, as a room beside the lobby; nothing mapped changes."
            },
            Actions = actions,
            Sections = files.Count > 0
                ? new[] { new ArchInspectorSection("Files", files, link.FileCount > files.Count ? $"+{link.FileCount - files.Count} more" : null) }
                : Array.Empty<ArchInspectorSection>()
        };
    }

    /// <summary>The most steps a room link's inspector lists.</summary>
    private const int MaxRoomStepsListed = 12;

    /// <summary>
    /// A door, back link or other-room card: which room it leads to, where it enters, the room's steps (each selects
    /// itself in that room), and Go in / Go back.
    /// </summary>
    /// <summary>The project and unmapped area an area card stands for; null when the area is gone (mapped since).</summary>
    private (ArchSubsystemNode Sub, ArchUnmappedArea Area)? AreaOf(WorkspaceArchitectureRecord arch, ArchRoomLinkVertex link)
    {
        if (link.AreaId == null || ArchRecordQueries.FindSubsystem(arch, link.SubsystemId) is not { } sub) return null;
        var area = _llm.RoomSignalsOf(sub).Areas.FirstOrDefault(a => string.Equals(a.Id, link.AreaId, StringComparison.OrdinalIgnoreCase));
        return area == null ? null : (sub, area);
    }

    private ArchInspectorModel BuildRoomLinkInspector(WorkspaceArchitectureRecord arch, ArchRoomLinkVertex link)
    {
        if (link.Kind == ArchRoomLinkKind.Area) return BuildAreaInspector(arch, link);
        // A ghost step: the real step's inspector, named as a step of its room, with Go to first.
        if (link.Kind == ArchRoomLinkKind.Ghost && link.StepId is { } ghostStepId &&
            ArchRecordQueries.FindSubsystem(arch, link.SubsystemId) is { } ghostSub &&
            ghostSub.Level1Graph?.Steps.FirstOrDefault(s => string.Equals(s.Id, ghostStepId, StringComparison.OrdinalIgnoreCase)) is { } ghostStep)
        {
            var real = BuildStepInspector(ghostSub, ghostStep, null);
            var ghostActions = new List<ArchActionItem>();
            if (link.OpenCommand != null) ghostActions.Add(new ArchActionItem("Go to", link.OpenCommand, $"Opens the {link.RoomTitle} room with this step selected."));
            ghostActions.AddRange(real.Actions);
            return new ArchInspectorModel
            {
                NodeId = link.NodeId,
                KindLabel = $"Step in {link.RoomTitle}",
                Title = real.Title,
                Subtitle = real.Subtitle,
                Members = real.Members,
                Details = real.Details,
                Actions = ghostActions,
                Sections = real.Sections
            };
        }
        var actions = new List<ArchActionItem>();
        if (link.OpenCommand != null)
        {
            actions.Add(new ArchActionItem(link.Kind switch
            {
                ArchRoomLinkKind.More => ArchNavigation.FlowsOverviewLabel,
                _ => OpenRoomLabel
            }, link.OpenCommand, link.ToolTip));
        }
        if (link.Kind == ArchRoomLinkKind.Jump)
        {
            return new ArchInspectorModel
            {
                NodeId = link.NodeId,
                KindLabel = "Jump",
                Title = link.Title,
                Details = new[]
                {
                    "This edge goes far across the flow, so it is drawn as a short edge to this card instead.",
                    string.IsNullOrWhiteSpace(link.JumpLabel) ? "No label." : $"Label: {link.JumpLabel}"
                },
                Actions = link.OpenCommand != null ? new[] { new ArchActionItem(ArchNavigation.ShowLabel, link.OpenCommand, "Selects where the edge leads, on this map.") } : Array.Empty<ArchActionItem>()
            };
        }
        if (link.Kind == ArchRoomLinkKind.More)
        {
            return new ArchInspectorModel
            {
                NodeId = link.NodeId,
                KindLabel = "Rooms",
                Title = link.Title,
                Details = new[] { "More rooms connect here than the canvas shows; the Flows overview and the flow menu list them all." },
                Actions = actions
            };
        }

        // The link's own project: a flow id is not unique across projects (older maps had unprefixed ones).
        var sub = ArchRecordQueries.FindSubsystem(arch, link.SubsystemId);
        var tree = ArchRoomTree.From(sub?.Level1Graph);

        var details = new List<string>
        {
            link.Kind switch
            {
                ArchRoomLinkKind.Door => string.Join(" ", new[]
                {
                    link.InFromTitle is { } inFrom ? $"{inFrom} in {link.RoomTitle} calls into this room." : null,
                    link.OutToTitle is { } outTo ? $"This room calls {outTo} in {link.RoomTitle}." : null
                }.OfType<string>().DefaultIfEmpty($"{link.RoomTitle} is connected to this room.")),
                _ => $"{link.RoomTitle} is a room nothing in the lobby hands over to; it starts at {link.StepTitle}."
            }
        };
        if (link.DirtyStepCount > 0) details.Add($"{ArchGraphProjector.Plural(link.DirtyStepCount, "step")} there need an update.");
        if (link.IsHere) details.Add("The file open in the editor is in this room.");
        if (link.HasStatusBadge) details.Add($"{link.StatusBadgeText}: the active plan changes code of this room.");
        if (sub != null && tree?.Find(link.RoomFlowId) is { } linked)
        {
            actions.Add(PinRoomAction(arch, sub.Id, linked));
            if (ArchRoomActions.Remove(_actions, sub.Id, linked) is { } removeRoom) actions.Add(removeRoom);
        }

        return new ArchInspectorModel
        {
            NodeId = link.NodeId,
            KindLabel = link.Kind == ArchRoomLinkKind.Other ? "Room" : "Connected room",
            Title = link.RoomTitle,
            Subtitle = link.CardMetaText,
            Details = details,
            Actions = actions,
            Sections = RoomStepsSection(sub, link.RoomFlowId, link.StepCount) is { } section
                ? new[] { section }
                : Array.Empty<ArchInspectorSection>()
        };
    }

    /// <summary>"Steps in this room": the room's first steps, each opening the room on it; null when it has none.</summary>
    private ArchInspectorSection? RoomStepsSection(ArchSubsystemNode? sub, string roomFlowId, int stepCount)
    {
        if (sub?.Level1Graph is not { } level1 || ArchRoomTree.From(level1) is not { } tree) return null;
        var ids = new HashSet<string>(tree.StepIdsOf(roomFlowId), StringComparer.OrdinalIgnoreCase);
        var links = new List<ArchInspectorLink>();
        foreach (var step in level1.Steps.Where(s => ids.Contains(s.Id)).Take(MaxRoomStepsListed))
        {
            string stepId = step.Id;
            links.Add(new ArchInspectorLink(step.Title, step.Kind == ArchStepKind.Step ? string.Empty : StepKindName(step.Kind),
                new RelayCommand(() => _navigation.OpenRoom(roomFlowId, stepId))));
        }
        return links.Count > 0
            ? new ArchInspectorSection("Steps in this room", links, stepCount > links.Count ? $"+{stepCount - links.Count} more" : null)
            : null;
    }
}
