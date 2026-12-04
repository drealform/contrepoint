using System;
using System.Linq;
using WonderBuild.Presentation.Architecture.Graph;
using WonderBuild.Presentation.Staging.ViewModels.Graph;

namespace WonderBuild.Presentation.Architecture;

/// <summary>
/// Which view the Architecture canvas shows: the workspace, the level, the project or group, the flow (room) and the
/// step whose code the Files view is focused on. Two equal identities are the same view: a redraw of it keeps the
/// camera; a different one fits it again.
/// </summary>
public sealed record ArchViewIdentity(
    string? WorkspaceKey,
    ArchViewLevel Level,
    string? SubsystemId,
    string? GroupId,
    string? FlowId,
    string? FocusStepId);

/// <summary>How the shown view changed with a redraw.</summary>
public enum ArchViewMove
{
    /// <summary>The first view shown.</summary>
    First,

    /// <summary>The same view, redrawn: the camera stays.</summary>
    Stay,

    /// <summary>Deeper: a group, a project, a room or a step's code opened (the breadcrumb grew).</summary>
    In,

    /// <summary>Back out (the breadcrumb shrank).</summary>
    Out,

    /// <summary>Another view at the same depth (another project or room).</summary>
    Sideways,

    /// <summary>Another workspace's map.</summary>
    OtherWorkspace
}

/// <summary>
/// One change of the shown view, announced by the tab with each redraw (<see cref="ArchTabViewModel.ViewTransition"/>),
/// so a canvas animates it without guessing: <see cref="EnteredNodeId"/> is the card on the view left that was opened
/// (going in), <see cref="LeftNodeId"/> the card on the new view that stands for the view left (going out).
/// </summary>
public sealed record ArchViewTransition(
    ArchViewMove Move,
    ArchViewIdentity? From,
    ArchViewIdentity To,
    string? EnteredNodeId = null,
    string? LeftNodeId = null);

/// <summary>Works out a <see cref="ArchViewTransition"/> from the view shown before and the view about to be shown.</summary>
public static class ArchViewTransitions
{
    /// <param name="fromDepth">The breadcrumb's length on the view left; <paramref name="toDepth"/> on the new one.</param>
    /// <param name="selectedNodeId">The selection, the card opened when nothing else names it (a step whose code opens).</param>
    public static ArchViewTransition Between(
        ArchViewIdentity? from, int fromDepth, StagingGraph? fromGraph,
        ArchViewIdentity to, int toDepth, StagingGraph? toGraph,
        string? selectedNodeId = null)
    {
        if (from == null) return new ArchViewTransition(ArchViewMove.First, null, to);
        if (from == to) return new ArchViewTransition(ArchViewMove.Stay, from, to);
        // Two views with no workspace (none open) are of the same one.
        if (!string.Equals(from.WorkspaceKey, to.WorkspaceKey, StringComparison.OrdinalIgnoreCase)) return new ArchViewTransition(ArchViewMove.OtherWorkspace, from, to);
        if (toDepth == fromDepth) return new ArchViewTransition(ArchViewMove.Sideways, from, to);
        return toDepth > fromDepth
            ? new ArchViewTransition(ArchViewMove.In, from, to, EnteredNodeId: CardFor(fromGraph, from, to) ?? Card(fromGraph, v => Same(v.NodeId, selectedNodeId)))
            : new ArchViewTransition(ArchViewMove.Out, from, to, LeftNodeId: CardFor(toGraph, to, from));
    }

    /// <summary>
    /// The card on <paramref name="graph"/> (the view <paramref name="shown"/>) that stands for <paramref name="other"/>:
    /// its project, its group, its room (a connected room's card, or the step the room was expanded from), its step.
    /// </summary>
    private static string? CardFor(StagingGraph? graph, ArchViewIdentity shown, ArchViewIdentity other) =>
        (other.SubsystemId != null && !Same(other.SubsystemId, shown.SubsystemId) ? Card(graph, v => Same(v.NodeId, other.SubsystemId)) : null)
        ?? (other.GroupId != null && !Same(other.GroupId, shown.GroupId) ? Card(graph, v => Same(v.NodeId, other.GroupId)) : null)
        ?? (other.FlowId != null && !Same(other.FlowId, shown.FlowId)
            ? Card(graph, v => v is ArchRoomLinkVertex { Kind: ArchRoomLinkKind.Door or ArchRoomLinkKind.Other } link && Same(link.RoomFlowId, other.FlowId))
              ?? Card(graph, v => v is ArchFlowCardVertex flow && Same(flow.FlowId, other.FlowId))
              ?? Card(graph, v => v is ArchStepVertex step && Same(step.RoomFlowId, other.FlowId))
            : null)
        ?? (other.FocusStepId != null ? Card(graph, v => Same(v.NodeId, other.FocusStepId)) : null);

    private static string? Card(StagingGraph? graph, Func<IArchPositionedVertex, bool> match) =>
        graph?.Vertices.OfType<IArchPositionedVertex>().FirstOrDefault(match)?.NodeId;

    private static bool Same(string? a, string? b) => a != null && b != null && string.Equals(a, b, StringComparison.OrdinalIgnoreCase);
}
