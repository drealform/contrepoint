using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using WonderBuild.Architecture;
using WonderBuild.Architecture.Anchors;
using WonderBuild.Architecture.Level0;
using WonderBuild.Architecture.Level1;
using WonderBuild.Presentation.Architecture.Graph;
using WonderBuild.Presentation.Staging.ViewModels.Graph;

namespace WonderBuild.Presentation.Architecture;

/// <summary>
/// A lens on the map: one set of files' footprint lit (the subsystems and steps the files belong to, and the files
/// themselves in the Files view) and every other card dimmed; cleared from its bar. Opened from a ▣ chip on a task card
/// in the plan graph (<see cref="Number"/> is the task's), or from the ⋯ menu for the uncommitted changes
/// (<see cref="Number"/> 0).
/// </summary>
/// <param name="NodeIds">Subsystem and step ids the files resolve to, plus <c>file:&lt;path&gt;</c> for each file.</param>
/// <param name="Files">Each file with the map parts it belongs to, when known (the uncommitted-files lens): lets the banner
/// say which files lie in the open project but in none of its steps.</param>
public sealed record ArchTaskLens(
    int Number,
    string Title,
    IReadOnlySet<string> NodeIds,
    IReadOnlyList<(string File, IReadOnlyList<ArchContextChip> Chips)>? Files = null)
{
    /// <summary>
    /// INVARIANT: the one rule for what the lens lights, used both to dim cards and to count them for the banner.
    /// Portals and the "+N more rooms" card are never dimmed and never counted; a group is lit when any member is; a
    /// door, back link, room card, flow card or lane title when any step of its room, or of a room behind it, is; an
    /// area card when any of its files is.
    /// </summary>
    public bool Lights(IArchPositionedVertex vertex, WorkspaceArchitectureRecord architecture) => vertex switch
    {
        ArchPortalVertex => true,
        ArchGroupVertex group => ArchSubsystemGrouping.FindGroup(architecture, group.NodeId)?.MemberIds.Any(NodeIds.Contains) == true,
        ArchRoomLinkVertex { Kind: ArchRoomLinkKind.More } => true,
        ArchRoomLinkVertex { Kind: ArchRoomLinkKind.Area } area => area.AreaFiles.Any(LightsFile),
        // A jump is lit with what it leads to: a ghost step with that step, another room with that room, a step with the
        // step (or, for a step that is a room, any step of its room).
        ArchRoomLinkVertex { Kind: ArchRoomLinkKind.Jump, JumpStepId: { } ghostStep } => NodeIds.Contains(ghostStep),
        ArchRoomLinkVertex { Kind: ArchRoomLinkKind.Jump, JumpToRoom: true } jump => LightsRoom(architecture, jump.SubsystemId, jump.RoomFlowId),
        ArchRoomLinkVertex { Kind: ArchRoomLinkKind.Jump, JumpTargetId: { } target } jump =>
            NodeIds.Contains(target) || HostedRoomOf(architecture, jump.SubsystemId, target) is { } hosted && LightsRoom(architecture, jump.SubsystemId, hosted),
        ArchRoomLinkVertex { Kind: ArchRoomLinkKind.Jump } => false,
        ArchRoomLinkVertex { Kind: ArchRoomLinkKind.Ghost } ghost => ghost.StepId != null && NodeIds.Contains(ghost.StepId),
        ArchRoomLinkVertex link => LightsRoom(architecture, link.SubsystemId, link.RoomFlowId),
        // Flow ids repeat across projects ("main"): the card's own project, not the first one with such a flow.
        ArchFlowCardVertex card => LightsRoom(architecture, ProjectOf(card.SubsystemId), card.FlowId),
        ArchLaneTitleVertex lane => LightsRoom(architecture, ProjectOf(lane.SubsystemId), lane.FlowId),
        // A step that is a room: lit by itself or by any step of its room.
        ArchStepVertex { RoomFlowId: { } stepRoom } step => NodeIds.Contains(step.NodeId) || LightsRoom(architecture, step.SubsystemId, stepRoom),
        _ => NodeIds.Contains(vertex.NodeId)
    };

    /// <summary>A card's project, or null (the flow is then looked up across the projects) when it names none.</summary>
    private static string? ProjectOf(string subsystemId) => subsystemId.Length > 0 ? subsystemId : null;

    /// <summary>The room expanded from <paramref name="stepId"/>, or null.</summary>
    private static string? HostedRoomOf(WorkspaceArchitectureRecord architecture, string subsystemId, string stepId) =>
        ArchRecordQueries.FindSubsystem(architecture, subsystemId)?.Level1Graph?.SafeFlows
            .FirstOrDefault(f => string.Equals(f.ParentStepId, stepId, StringComparison.OrdinalIgnoreCase))?.Id;

    private bool LightsFile(string file)
    {
        string normalized = ArchSymbolUtilities.NormalizeRelativePath(file);
        return NodeIds.Any(id => id.StartsWith("file:", StringComparison.OrdinalIgnoreCase) &&
                                 string.Equals(ArchSymbolUtilities.NormalizeRelativePath(id.Substring(5)), normalized, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>
    /// Whether any step of the room (flow) <paramref name="flowId"/> or of a room behind it (a door in the lobby stands for
    /// the rooms past it too) is lit; the project is found by the flow when not given.
    /// </summary>
    private bool LightsRoom(WorkspaceArchitectureRecord architecture, string? subsystemId, string flowId)
    {
        var graph = subsystemId != null
            ? ArchRecordQueries.FindSubsystem(architecture, subsystemId)?.Level1Graph
            : architecture.Subsystems.Select(s => s.Level1Graph)
                .FirstOrDefault(g => g?.SafeFlows.Any(f => string.Equals(f.Id, flowId, StringComparison.OrdinalIgnoreCase)) == true);
        if (graph == null) return false;
        if (ArchRoomTree.From(graph) is not { } tree)
        {
            return graph.Steps.Any(s => string.Equals(s.FlowId, flowId, StringComparison.OrdinalIgnoreCase) && NodeIds.Contains(s.Id));
        }
        var rooms = new List<string> { flowId };
        for (int i = 0; i < rooms.Count; i++)
        {
            rooms.AddRange(tree.ChildrenOf(rooms[i]).Select(r => r.FlowId).Where(id => !rooms.Contains(id, StringComparer.OrdinalIgnoreCase)));
        }
        return rooms.SelectMany(tree.StepIdsOf).Any(NodeIds.Contains);
    }

    /// <summary>
    /// The lens bar: what is lit and how much of it is in the shown view, e.g. "66 uncommitted files: 3 steps lit here",
    /// or, in a flow with nothing lit, "none in this flow's steps · 2 are in this project but in no step (A.cs, B.cs)".
    /// </summary>
    public string BannerText(StagingGraph? graph, WorkspaceArchitectureRecord? architecture, ArchViewLevel level, string? activeSubsystemId)
    {
        string head = Number > 0 ? $"Task {Number} · {Title}" : Title;
        if (graph == null || architecture == null) return head;

        var lit = graph.Vertices.OfType<IArchPositionedVertex>()
            .Where(v => v is not ArchPortalVertex && Lights(v, architecture))
            .ToList();
        var parts = new List<string>();
        Count(parts, lit.OfType<ArchGroupVertex>().Count(), "group");
        Count(parts, lit.OfType<ArchSubsystemVertex>().Count(), "project");
        // A step that is a room, lit only for a step inside it, counts as the room (its own code is not in the task).
        bool LitAsRoom(ArchStepVertex s) => s.HasRoom && !NodeIds.Contains(s.NodeId);
        // A ghost of a step of another room counts as that step.
        Count(parts, lit.OfType<ArchStepVertex>().Count(s => !LitAsRoom(s)) + lit.OfType<ArchRoomLinkVertex>().Count(l => l.Kind == ArchRoomLinkKind.Ghost), "step");
        Count(parts, lit.OfType<ArchStructuralFileVertex>().Count(), "file");
        Count(parts, lit.OfType<ArchGhostVertex>().Count(), "planned project");
        // Doors, back links, room cards and flow cards stand for rooms; area cards for code no step covers.
        Count(parts, lit.OfType<ArchRoomLinkVertex>().Count(l => l.Kind is not (ArchRoomLinkKind.More or ArchRoomLinkKind.Area or ArchRoomLinkKind.Jump or ArchRoomLinkKind.Ghost)) +
                     lit.OfType<ArchFlowCardVertex>().Count() + lit.OfType<ArchStepVertex>().Count(LitAsRoom), "room");
        Count(parts, lit.OfType<ArchRoomLinkVertex>().Count(l => l.Kind == ArchRoomLinkKind.Area), "unmapped area");
        if (parts.Count > 0) return $"{head}: {string.Join(", ", parts)} lit here";

        if (level != ArchViewLevel.Level1) return $"{head}: none in this view";
        string none = $"{head}: none in this flow's steps";
        if (activeSubsystemId == null || Files == null) return none;
        var inProjectNoStep = Files
            .Where(f => f.Chips.Any(c => string.Equals(c.SubsystemId, activeSubsystemId, StringComparison.OrdinalIgnoreCase))
                        && !f.Chips.Any(c => c.StepId != null && string.Equals(c.SubsystemId, activeSubsystemId, StringComparison.OrdinalIgnoreCase)))
            .Select(f => Path.GetFileName(f.File))
            .ToList();
        if (inProjectNoStep.Count == 0) return none;
        string names = string.Join(", ", inProjectNoStep.Take(3)) + (inProjectNoStep.Count > 3 ? $" and {inProjectNoStep.Count - 3} more" : string.Empty);
        string verb = inProjectNoStep.Count == 1 ? "is" : "are";
        return $"{none} · {inProjectNoStep.Count} {verb} in this project but in no step ({names})";
    }

    private static void Count(List<string> parts, int count, string noun)
    {
        if (count > 0) parts.Add(count == 1 ? $"1 {noun}" : $"{count} {noun}s");
    }

    /// <summary>
    /// The node ids a set of files lights: the subsystems and steps of each file's chips, and <c>file:&lt;path&gt;</c>
    /// for the file cards of the Files view.
    /// </summary>
    public static IReadOnlySet<string> Footprint(IEnumerable<(string File, IReadOnlyList<ArchContextChip> Chips)> files)
    {
        var footprint = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var (file, chips) in files)
        {
            footprint.Add($"file:{file}");
            foreach (var chip in chips)
            {
                footprint.Add(chip.SubsystemId);
                if (chip.StepId != null) footprint.Add(chip.StepId);
            }
        }
        return footprint;
    }
}
