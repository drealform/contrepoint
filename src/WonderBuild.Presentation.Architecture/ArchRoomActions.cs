using WonderBuild.Architecture;
using WonderBuild.Architecture.Level1;
using WonderBuild.Presentation.Common;

namespace WonderBuild.Presentation.Architecture;

/// <summary>
/// The room and flow-map removals every surface offers the same way (the ⋯ menu, a room's or project's inspector, its
/// card, its step).
/// </summary>
internal static class ArchRoomActions
{
    public const string RemoveRoomLabel = "Remove this room";
    public const string RemoveFlowMapLabel = "Remove flow map";

    /// <summary>
    /// Remove flow map (0 tok): deletes the project's whole flow, rooms included; the project is unmapped again. Asks in a
    /// dialog first (<see cref="IArchNodeActions.RemoveFlowMapAsync"/>). Null for a project with no flow.
    /// </summary>
    public static ArchActionItem? RemoveFlowMap(IArchNodeActions actions, ArchSubsystemNode sub)
    {
        if (sub.Level1Graph is not { } graph) return null;
        string id = sub.Id;
        return new ArchActionItem(RemoveFlowMapLabel, new AsyncRelayCommand(() => actions.RemoveFlowMapAsync(id)),
            $"Deletes the flow map of {sub.Title}: its {ArchGraphProjector.Plural(graph.Steps.Count, "step")}, rooms, notes and " +
            "positions; the project is unmapped again. Asks first. Map flow can map it again.",
            IsDestructive: true);
    }

    /// <summary>
    /// Remove this room (0 tok): deletes the room, its steps and the rooms inside it; the step it hangs from stays.
    /// Asks in a dialog first (<see cref="IArchNodeActions.RemoveRoomAsync"/>). Null for the lobby.
    /// </summary>
    public static ArchActionItem? Remove(IArchNodeActions actions, string subsystemId, ArchRoom room)
    {
        if (room.IsMain) return null;
        string flowId = room.FlowId;
        return new ArchActionItem(RemoveRoomLabel, new AsyncRelayCommand(() => actions.RemoveRoomAsync(subsystemId, flowId)),
            $"Deletes the {room.Title} room and its {ArchGraphProjector.Plural(room.StepCount, "step")} (and any room inside it); " +
            "the step it hangs from stays as a plain step. Asks first. Expand into a room or a remap can map it again.",
            IsDestructive: true);
    }
}
