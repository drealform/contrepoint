using System;
using System.Collections.Generic;
using System.Linq;
using WonderBuild.Architecture;
using WonderBuild.Architecture.Level0;
using WonderBuild.Presentation.Architecture.Graph;
using WonderBuild.Presentation.Common;

namespace WonderBuild.Presentation.Architecture;

/// <summary>
/// What the "Read" item of an architecture node's or edge's right-click menu reads aloud: the names and the texts the
/// mapper wrote (a card's title, summary and note; a hop's label; a transition's ends and condition). File cards and
/// unknown ids have nothing to read (null).
/// </summary>
public static class ArchReadAloudText
{
    public const string ReadLabel = "Read";
    public const string StopLabel = "Stop Reading";

    /// <summary>The text of node <paramref name="nodeId"/>; <paramref name="shown"/> is its card when it is drawn (a hop exists only there).</summary>
    public static string? ForNode(WorkspaceArchitectureRecord arch, string nodeId, IArchPositionedVertex? shown = null)
    {
        ArgumentNullException.ThrowIfNull(arch);
        if (shown is ArchPortalVertex portal)
        {
            return Join($"{(portal.IsIncoming ? "From" : "To")} {ArchRecordQueries.TitleOf(arch, portal.TargetSubsystemId)}", portal.Label);
        }
        if (shown is ArchStructuralFileVertex) return null;
        // A ghost is a step of another room: it reads that step (its name, its room, its description and note).
        if (shown is ArchRoomLinkVertex { Kind: ArchRoomLinkKind.Ghost, StepId: { } ghostStepId } ghostLink &&
            ArchRecordQueries.FindSubsystem(arch, ghostLink.SubsystemId)?.Level1Graph?.Steps
                .FirstOrDefault(s => string.Equals(s.Id, ghostStepId, StringComparison.OrdinalIgnoreCase)) is { } ghostStep)
        {
            return Join(ghostStep.Title, $"A step of the {ghostLink.RoomTitle} room", ghostStep.BehaviorSummary, Note(ghostStep.InvariantNote));
        }
        // Room cards read their title and their card line ("Door · 6 steps", "not mapped · 3 files · 1.2k lines").
        if (shown is ArchRoomLinkVertex link) return Join(link.Title, link.CardMetaText);
        if (shown is ArchFlowCardVertex flowCard) return Join(flowCard.Title, flowCard.CardMetaText);
        if (shown is ArchGhostVertex ghost) return Join(ghost.Title, ghost.StatusBadgeText);
        if (ArchSubsystemGrouping.FindGroup(arch, nodeId) is { } group) return Join(group.Title, group.Summary);
        if (ArchRecordQueries.FindSubsystem(arch, nodeId) is { } sub) return Join(sub.Title, sub.Summary, Note(sub.InvariantNote));
        if (ArchRecordQueries.FindStep(arch, nodeId) is { } found)
        {
            return Join(found.Step.Title, found.Step.BehaviorSummary, Note(found.Step.InvariantNote));
        }
        return null;
    }

    /// <summary>
    /// The text of edge <paramref name="edgeId"/>: its two ends, and for a flow transition its condition.
    /// <paramref name="activeSubsystemId"/> is the shown flow (step edge ids are unique only within one flow).
    /// </summary>
    public static string? ForEdge(WorkspaceArchitectureRecord arch, string edgeId, string? activeSubsystemId)
    {
        ArgumentNullException.ThrowIfNull(arch);
        if (ArchEdgeIds.TryParseFlow(edgeId, out string stepEdgeId))
        {
            if (ArchRecordQueries.FindSubsystem(arch, activeSubsystemId) is not { Level1Graph: { } flow }) return null;
            var edge = flow.Edges.FirstOrDefault(e => string.Equals(e.Id, stepEdgeId, StringComparison.OrdinalIgnoreCase));
            if (edge == null) return null;
            string Title(string id) => flow.Steps.FirstOrDefault(s => string.Equals(s.Id, id, StringComparison.OrdinalIgnoreCase))?.Title ?? id;
            return Join($"{Title(edge.SourceStepId)} to {Title(edge.TargetStepId)}",
                string.IsNullOrWhiteSpace(edge.ConditionLabel) ? null : $"When: {edge.ConditionLabel}",
                edge.IsParallel ? "Runs in parallel" : null);
        }
        if (ArchEdgeIds.TryParseDivergence(edgeId, out _, out string edgeKey))
        {
            var pair = edgeKey.Split("->", 2);
            return pair.Length == 2 ? Join($"{ArchRecordQueries.TitleOf(arch, pair[0])} to {ArchRecordQueries.TitleOf(arch, pair[1])}") : null;
        }
        if (ArchEdgeIds.TryParseDependency(edgeId, out string sourceId, out string targetId))
        {
            return Join($"{ArchRecordQueries.TitleOf(arch, sourceId)} depends on {ArchRecordQueries.TitleOf(arch, targetId)}");
        }
        return null;
    }

    /// <summary>
    /// <paramref name="actions"/> with the Read item added before the destructive ones (they stay last): "Stop Reading"
    /// while <paramref name="isReading"/>, otherwise "Read" when there is <paramref name="text"/>.
    /// </summary>
    public static IReadOnlyList<ArchActionItem> WithReadItem(
        IReadOnlyList<ArchActionItem> actions, string? text, bool isReading, Action<string> speak, Action stop)
    {
        ArchActionItem item;
        if (isReading) item = new ArchActionItem(StopLabel, new RelayCommand(stop), "Stops reading aloud.");
        else if (!string.IsNullOrWhiteSpace(text)) item = new ArchActionItem(ReadLabel, new RelayCommand(() => speak(text)), "Reads its name and description aloud.");
        else return actions;

        var list = actions.ToList();
        int at = list.FindIndex(a => a.IsDestructive);
        list.Insert(at < 0 ? list.Count : at, item);
        return list;
    }

    private static string? Note(string? note) => string.IsNullOrWhiteSpace(note) ? null : $"Note: {note}";

    // Each part ends as a sentence so the voice pauses between the name and the description.
    private static string? Join(params string?[] parts)
    {
        var sentences = parts.Where(p => !string.IsNullOrWhiteSpace(p))
            .Select(p => p!.Trim())
            .Select(p => p.EndsWith('.') || p.EndsWith('!') || p.EndsWith('?') || p.EndsWith(':') ? p : p + ".")
            .ToList();
        return sentences.Count == 0 ? null : string.Join(" ", sentences);
    }
}
