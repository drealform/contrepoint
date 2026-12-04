using System;
using System.Collections.Generic;
using System.Linq;
using WonderBuild.Architecture;
using WonderBuild.Architecture.Anchors;
using WonderBuild.Architecture.Level1;
using WonderBuild.Architecture.Staleness;
using WonderBuild.Presentation.Architecture.Graph;
using WonderBuild.Presentation.Common;
using WonderBuild.Presentation.Staging.ViewModels.Graph;

namespace WonderBuild.Presentation.Architecture;

internal static partial class ArchGraphProjector
{
    /// <summary>
    /// The Flows overview of a multi-flow graph, the floor plan of its rooms (<see cref="ArchRoomTree"/>): one card per
    /// flow in room-tree order (step count, entry step, steps to update, colour, plan and "here" marks) and one arrow
    /// per pair of flows that hand over (either way), labelled with how many transitions do. Laid out left to right on every draw;
    /// nothing is saved. Opening a card shows that room.
    /// </summary>
    public static StagingGraph ProjectFlowsOverview(
        ArchSubsystemNode subsystem,
        ArchEvaluationReport report,
        Action<string> openFlow,
        IReadOnlyDictionary<string, ArchLiveContextOverlay>? overlays = null)
    {
        var graph = new StagingGraph();
        if (subsystem.Level1Graph is not { } level1) return graph;
        report.SubsystemResults.TryGetValue(subsystem.Id, out var st);
        var tree = ArchRoomTree.From(level1);

        var flowOfStep = level1.Steps.GroupBy(s => s.Id, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => tree?.RoomOfStep(g.Key)?.FlowId ?? g.First().FlowId, StringComparer.OrdinalIgnoreCase);
        var cards = new Dictionary<string, ArchFlowCardVertex>(StringComparer.OrdinalIgnoreCase);
        var ordered = tree != null
            ? tree.Rooms.Select(r => (Flow: level1.SafeFlows.First(f => string.Equals(f.Id, r.FlowId, StringComparison.OrdinalIgnoreCase)), r.Depth))
            : level1.SafeFlows.Select(f => (Flow: f, Depth: 0));
        foreach (var (flow, depth) in ordered)
        {
            var steps = level1.Steps.Where(s => string.Equals(flowOfStep[s.Id], flow.Id, StringComparison.OrdinalIgnoreCase)).ToList();
            if (steps.Count == 0) continue;
            var ids = new HashSet<string>(steps.Select(s => s.Id), StringComparer.OrdinalIgnoreCase);
            var led = new HashSet<string>(level1.Edges.Where(e => ids.Contains(e.SourceStepId)).Select(e => e.TargetStepId), StringComparer.OrdinalIgnoreCase);
            var entry = steps.FirstOrDefault(s => !led.Contains(s.Id)) ?? steps[0];
            int dirty = steps.Count(s => st?.StepResults.TryGetValue(s.Id, out var r) == true &&
                                         r.Staleness is ArchNodeStaleness.Broken or ArchNodeStaleness.Drifted or ArchNodeStaleness.Edited);
            var planned = overlays == null
                ? new List<int>()
                : ids.SelectMany(id => overlays.TryGetValue(id, out var o) ? o.PlannedTaskNumbers : Array.Empty<int>()).Distinct().OrderBy(n => n).ToList();
            bool here = overlays != null && ids.Any(id => overlays.TryGetValue(id, out var o) && o.IsActiveFile);
            string flowId = flow.Id;
            var open = new RelayCommand(() => openFlow(flowId));
            var card = new ArchFlowCardVertex
            {
                NodeId = ArchFlowCardVertex.IdPrefix + flow.Id,
                FlowId = flow.Id,
                SubsystemId = subsystem.Id,
                Title = flow.Title,
                StepCount = steps.Count,
                DirtyStepCount = dirty,
                EntryTitle = entry.Title,
                FlowColorHex = ArchFlowDeclutter.ColorOf(level1, flow.Id),
                Depth = depth,
                IsHere = here,
                StatusBadgeKind = planned.Count > 0 ? ArchStatusBadgeKind.Planned : ArchStatusBadgeKind.None,
                StatusBadgeText = planned.Count > 0 ? "Planned: " + string.Join(", ", planned.Select(n => $"#{n}")) : null,
                OpenCommand = open,
                CardAction = new ArchActionItem("Open", open, $"Shows the {flow.Title} flow's steps.")
            };
            cards[flow.Id] = card;
            graph.AddVertex(card);
        }

        // One arrow per pair of flows that hand over, either way (two arrows on one line would hide each other's label).
        var linked = new HashSet<(string, string)>();
        foreach (var arrow in HandOverArrows(level1.Edges, flowOfStep, cards))
        {
            linked.Add((arrow.From.FlowId, arrow.To.FlowId));
            linked.Add((arrow.To.FlowId, arrow.From.FlowId));
            graph.AddEdge(new StagingEdge(arrow.From, arrow.To, NormalEdgeColorHex)
            {
                Kind = StagingEdgeKind.Dependency,
                ConditionLabel = HandOverLabel(arrow.Forward, arrow.Back)
            });
        }
        // A room entered from a step with no hand-over edge (expanded from it): an arrow from its parent room.
        foreach (var room in tree?.Rooms ?? Array.Empty<ArchRoom>())
        {
            if (room.ParentFlowId == null || !cards.TryGetValue(room.ParentFlowId, out var parent) || !cards.TryGetValue(room.FlowId, out var child)) continue;
            if (linked.Contains((parent.FlowId, child.FlowId))) continue;
            graph.AddEdge(new StagingEdge(parent, child, NormalEdgeColorHex) { Kind = StagingEdgeKind.PlanNeed });
        }

        foreach (var (vertex, slot) in ArchLevel1Layout.Calculate(graph))
        {
            if (vertex is not ArchFlowCardVertex card) continue;
            card.SavedX = Math.Round(slot.X, 1);
            card.SavedY = Math.Round(slot.Y, 1);
        }
        return graph;
    }

    /// <summary>
    /// The hand-over arrows of the overview, one per pair of flows: it points the way most transitions go
    /// (<paramref name="cards"/> order, the room-tree order, breaks a tie), with the count each way.
    /// </summary>
    private static IEnumerable<(ArchFlowCardVertex From, ArchFlowCardVertex To, int Forward, int Back)> HandOverArrows(
        IReadOnlyList<ArchStepEdge> edges, IReadOnlyDictionary<string, string?> flowOfStep, Dictionary<string, ArchFlowCardVertex> cards)
    {
        var order = cards.Keys.Select((id, i) => (id, i)).ToDictionary(p => p.id, p => p.i, StringComparer.OrdinalIgnoreCase);
        var counts = new Dictionary<(string, string), int>();
        foreach (var e in edges)
        {
            if (!flowOfStep.TryGetValue(e.SourceStepId, out var from) || !flowOfStep.TryGetValue(e.TargetStepId, out var to) || from == null || to == null) continue;
            if (!cards.ContainsKey(from) || !cards.ContainsKey(to) || string.Equals(from, to, StringComparison.OrdinalIgnoreCase)) continue;
            var key = (cards[from].FlowId, cards[to].FlowId);
            counts[key] = counts.GetValueOrDefault(key) + 1;
        }
        foreach (var ((from, to), n) in counts)
        {
            int back = counts.GetValueOrDefault((to, from));
            bool earlier = order[from] < order[to];
            if (back > n || (back == n && !earlier)) continue;   // the other direction's entry draws this pair
            yield return (cards[from], cards[to], n, back);
        }
    }

    /// <summary>"3 hand-overs", or with transitions the other way "3 hand-overs · 2 back".</summary>
    internal static string HandOverLabel(int forward, int back)
    {
        string label = forward == 1 ? "1 hand-over" : $"{forward} hand-overs";
        return back > 0 ? $"{label} · {back} back" : label;
    }
}
