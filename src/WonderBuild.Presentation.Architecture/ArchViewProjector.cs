using System;
using System.Collections.Generic;
using System.Linq;
using WonderBuild.Architecture;
using WonderBuild.Architecture.Anchors;
using WonderBuild.Architecture.Level0;
using WonderBuild.Architecture.Level1;
using WonderBuild.Architecture.Runs;
using WonderBuild.Architecture.Staleness;
using WonderBuild.Presentation.Abstractions;
using WonderBuild.Presentation.Architecture.Graph;
using WonderBuild.Presentation.Common;
using WonderBuild.Presentation.Common.Abstractions;
using WonderBuild.Presentation.Staging.Common;
using WonderBuild.Presentation.Staging.ViewModels.Graph;

namespace WonderBuild.Presentation.Architecture;

/// <summary>
/// Draws the current view of the Architecture tab (UI thread): overlays from the staging area, plan and editor, the
/// scope filter, the projected canvas and the lists below it, plus the context chips on the staging area's cards.
/// While the tab is hidden a redraw only marks the view dirty; the next activation redraws it once.
/// </summary>
internal sealed partial class ArchViewProjector
{
    /// <summary>
    /// Marks the cards a running paid map call is for (see <see cref="ArchMappingScope"/>): the subsystem's project card
    /// for every map call, and in the flow view the cards <paramref name="scope"/> names. Every other card is cleared;
    /// a null <paramref name="subsystemId"/> clears them all.
    /// </summary>
    internal static void ApplyMapping(StagingGraph? graph, string? subsystemId, ArchMappingScope? scope)
    {
        if (graph == null) return;
        var files = scope?.Files is { Count: > 0 } sent ? new HashSet<string>(sent, StringComparer.OrdinalIgnoreCase) : null;
        foreach (var card in graph.Vertices.OfType<IArchMappingVertex>())
        {
            card.IsMapping = subsystemId != null && card switch
            {
                ArchSubsystemVertex sub => Same(sub.NodeId, subsystemId),
                ArchRoomLinkVertex { Kind: ArchRoomLinkKind.Area } area => scope != null && Same(area.SubsystemId, subsystemId) &&
                    ((scope.AreaId != null && Same(area.AreaId, scope.AreaId)) || (files != null && area.AreaFiles.Any(files.Contains))),
                ArchRoomLinkVertex { Kind: ArchRoomLinkKind.Door or ArchRoomLinkKind.Other } door => scope?.RoomFlowId != null &&
                    Same(door.SubsystemId, subsystemId) && Same(door.RoomFlowId, scope.RoomFlowId),
                // Flow ids repeat across projects: only the mapped project's cards light up.
                ArchFlowCardVertex flow => scope?.RoomFlowId != null && Same(flow.SubsystemId, subsystemId) && Same(flow.FlowId, scope.RoomFlowId),
                ArchStepVertex step => scope != null && Same(step.SubsystemId, subsystemId) &&
                    ((scope.StepIds?.Any(id => Same(id, step.NodeId)) ?? false) ||
                     (scope.RoomFlowId != null && (Same(step.FlowId, scope.RoomFlowId) || Same(step.RoomFlowId, scope.RoomFlowId)))),
                _ => false
            };
        }

        static bool Same(string? a, string? b) => a != null && string.Equals(a, b, StringComparison.OrdinalIgnoreCase);
    }

    private readonly IArchTabView _view;
    private readonly ArchRecordStore _store;
    private readonly ArchNavigation _navigation;
    private readonly ArchLlmActions _llm;
    private readonly IArchHostBridge _hostBridge;
    private readonly IStagingAreaCoordinator _staging;
    private readonly DeterministicLevel0Builder _level0Builder;
    private readonly ArchCardActionCallbacks _callbacks;
    private readonly ArchScopeCoverageEvaluator _scopeEvaluator = new();
    private readonly Dictionary<string, double> _baseOpacityByNodeId = new(StringComparer.OrdinalIgnoreCase);

    // Cards the user expanded (this session): every projection builds new vertices, so the state lives here.
    private readonly HashSet<string> _expandedNodeIds = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>True when the card of <paramref name="nodeId"/> is expanded (tests and shells).</summary>
    internal bool IsCardExpanded(string nodeId) => _expandedNodeIds.Contains(nodeId);

    private void RestoreExpandedCards(StagingGraph graph)
    {
        foreach (var card in graph.Vertices.OfType<IArchExpandableVertex>())
        {
            card.IsExpanded = card.HasDetails && _expandedNodeIds.Contains(card.NodeId);
            card.ExpandedChanged = (id, expanded) =>
            {
                if (expanded) _expandedNodeIds.Add(id);
                else _expandedNodeIds.Remove(id);
                MakeRoomForExpandedCard(id, expanded);
            };
        }
    }

    // Cards moved down for an expanded card: how far, and each moved card's new top (moved back when it collapses).
    private readonly Dictionary<string, (double Extra, IReadOnlyDictionary<string, double> MovedTo)> _roomMade = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Saves moved cards' positions and redraws (posted; set by the tab).</summary>
    public Action<IReadOnlyDictionary<string, (double X, double Y)>>? PersistMovedPositions { get; set; }

    /// <summary>
    /// Expanding a card moves the cards below it in its column down by its details' height (<see cref="ArchExpandRoom"/>);
    /// collapsing it moves them back, unless the user has moved them since. Saved cards only (groups, projects, steps);
    /// a flow's link cards follow their steps on the redraw.
    /// </summary>
    private void MakeRoomForExpandedCard(string id, bool expanded)
    {
        if (_view.ArchitectureGraph is not { } graph) return;
        var cards = graph.Vertices.OfType<IArchPositionedVertex>()
            .Where(v => v is ArchStepVertex or ArchSubsystemVertex or ArchGroupVertex)
            .Where(v => v.SavedX.HasValue && v.SavedY.HasValue)
            .ToDictionary(v => v.NodeId, StringComparer.OrdinalIgnoreCase);

        var moved = new Dictionary<string, (double X, double Y)>(StringComparer.OrdinalIgnoreCase);
        if (expanded)
        {
            if (!cards.TryGetValue(id, out var shown) || shown is not IArchExpandableVertex grown) return;
            double extra = ArchCardDetails.EstimateExtraHeight(grown.DetailLines);
            // Each card at its own size: a project or group card is wider than a step card, and a card below that only
            // its outer part covers is in its column too.
            var boxes = cards.Values
                .Select(v =>
                {
                    var (width, height) = ArchCanvasGeometry.SizeOf(v);
                    return new ArchCardBox(v.NodeId, v.SavedX!.Value, v.SavedY!.Value, width, height);
                })
                .ToList();
            var movedTo = ArchExpandRoom.PushDown(boxes, id, extra);
            if (movedTo.Count == 0) return;
            _roomMade[id] = (extra, movedTo);
            foreach (var (nodeId, top) in movedTo) moved[nodeId] = (cards[nodeId].SavedX!.Value, top);
        }
        else
        {
            if (!_roomMade.Remove(id, out var made)) return;
            foreach (var (nodeId, top) in made.MovedTo)
            {
                // Moved by the user since: left where they put it.
                if (cards.TryGetValue(nodeId, out var card) && Math.Abs(card.SavedY!.Value - top) < 0.5)
                {
                    moved[nodeId] = (card.SavedX!.Value, Math.Round(top - made.Extra, 1));
                }
            }
        }

        if (moved.Count > 0) PersistMovedPositions?.Invoke(moved);
    }

    /// <summary>Saves layout positions the projection assigned (posted, so it runs after the projection).</summary>
    public Action<IReadOnlyDictionary<string, (double X, double Y)>>? PersistInitialPositions { get; set; }

    /// <summary>
    /// Saves positions the projection moved cards to, replacing saved ones, without drawing again: the cards already
    /// show there (posted, so it runs after the projection).
    /// </summary>
    public Action<IReadOnlyDictionary<string, (double X, double Y)>>? PersistPlacedPositions { get; set; }

    /// <summary>
    /// Saves a whole Level 1 flow's calculated positions (replacing any saved ones) and stamps
    /// <see cref="ArchLevel1Layout.Version"/> on it (posted, so it runs after the projection).
    /// </summary>
    public Action<string, IReadOnlyDictionary<string, (double X, double Y)>>? PersistLevel1Layout { get; set; }

    // Where steps added to an already placed flow go: a new column right of the placed ones.
    private const double NewColumnGap = 110, NewRowGap = 40;

    /// <summary>
    /// Places a Level 1 flow before either shell draws it, with <see cref="ArchLevel1Layout"/> (what Sort gives):
    /// with no step placed yet (a new flow, or after Reset layout / Sort), or positions saved under older layout rules
    /// (<see cref="ArchLevel1Graph.LayoutVersion"/>, laid out again once), the steps get the calculated positions, which
    /// are saved with the version. A graph of several flows is laid out as lanes, one flow per band. Steps added later
    /// to a placed flow go to a column right of that flow's steps; the steps of a flow with none placed yet (Map the
    /// rest) get a lane of their own below everything the flow already shows. Portals are not saved: each is placed
    /// beside its steps as they now stand (<see cref="PlacePortals"/>), so it follows them.
    /// Whether the whole graph is laid out is the record's call, not the drawn steps': a view narrowed to one flow
    /// draws part of the graph, so there the whole graph (<paramref name="wholeGraph"/>, every flow as a lane) is laid
    /// out and saved, and the version stamped with it holds for the flows not shown too.
    /// </summary>
    private void ArrangeLevel1(StagingGraph graph, Func<StagingGraph>? wholeGraph = null)
    {
        var steps = graph.Vertices.OfType<ArchStepVertex>().ToList();
        if (steps.Count == 0) return;

        string subsystemId = steps[0].SubsystemId;
        var level1 = _store.Current is { } record ? ArchRecordQueries.FindSubsystem(record, subsystemId)?.Level1Graph : null;
        var flowOfStep = (level1?.Steps ?? Array.Empty<WonderBuild.Architecture.ArchStepNode>())
            .GroupBy(s => s.Id, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.First().FlowId, StringComparer.OrdinalIgnoreCase);
        string? LaneOf(ArchStepVertex s) => flowOfStep.TryGetValue(s.NodeId, out var f) ? f : null;
        var laneOrder = (level1?.SafeFlows ?? Array.Empty<WonderBuild.Architecture.ArchLevel1Flow>()).Select(f => f.Id).ToList();

        var calc = ArchLevel1Layout.Calculate(graph, LaneOf, laneOrder);
        bool outdated = level1 != null && level1.LayoutVersion < ArchLevel1Layout.Version;

        var placed = new Dictionary<string, (double X, double Y)>(StringComparer.OrdinalIgnoreCase);
        var unsaved = outdated ? steps : steps.Where(s => !s.SavedX.HasValue || !s.SavedY.HasValue).ToList();
        bool wholeFlow = level1 != null
            ? outdated || !level1.Steps.Any(s => s.SavedX.HasValue && s.SavedY.HasValue)
            : unsaved.Count == steps.Count;
        var drawnIds = new HashSet<string>(steps.Select(s => s.NodeId), StringComparer.OrdinalIgnoreCase);
        if (wholeFlow && wholeGraph != null && level1 != null && level1.Steps.Any(s => !drawnIds.Contains(s.Id)))
        {
            // Only part of the graph is drawn: every step (drawn or not) gets its place in the whole graph's lanes.
            var full = wholeGraph();
            foreach (var (vertex, slot) in ArchLevel1Layout.Calculate(full, LaneOf, laneOrder))
            {
                if (vertex is ArchStepVertex fullStep) placed[fullStep.NodeId] = (Math.Round(slot.X, 1), Math.Round(slot.Y, 1));
            }
            foreach (var step in steps)
            {
                if (!placed.TryGetValue(step.NodeId, out var p)) continue;
                step.SavedX = p.X;
                step.SavedY = p.Y;
            }
        }
        else if (wholeFlow)
        {
            foreach (var step in steps)
            {
                if (!calc.TryGetValue(step, out var slot)) continue;
                step.SavedX = Math.Round(slot.X, 1);
                step.SavedY = Math.Round(slot.Y, 1);
                placed[step.NodeId] = (step.SavedX.Value, step.SavedY.Value);
            }
        }
        else if (unsaved.Count > 0)
        {
            PlaceAddedSteps(graph, steps, unsaved, level1, LaneOf, laneOrder, calc, placed);
        }

        PlacePortals(graph, calc);

        if (wholeFlow) PersistLevel1Layout?.Invoke(subsystemId, placed);
        else if (placed.Count > 0) PersistInitialPositions?.Invoke(placed);
    }

    /// <summary>
    /// A title over each flow's steps when All flows of a graph with two or more drawn flows is shown
    /// (<see cref="ArchLaneTitleVertex"/>), just above the flow's top-left step as placed now, left-aligned with its
    /// leftmost step. A narrowed view has none: the breadcrumb names its flow. Recomputed on every redraw; never saved.
    /// </summary>
    private void AddLaneTitles(StagingGraph graph, ArchEvaluationReport report)
    {
        var steps = graph.Vertices.OfType<ArchStepVertex>().Where(s => s.SavedX.HasValue && s.SavedY.HasValue).ToList();
        if (steps.Count == 0 || _store.Current is not { } record) return;
        var sub = ArchRecordQueries.FindSubsystem(record, steps[0].SubsystemId);
        if (sub?.Level1Graph is not { } level1 || _navigation.ActiveFlowOf(sub) != null) return;

        var flowOfStep = level1.Steps.GroupBy(s => s.Id, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.First().FlowId, StringComparer.OrdinalIgnoreCase);
        var byFlow = steps
            .Where(s => flowOfStep.TryGetValue(s.NodeId, out var f) && f != null)
            .GroupBy(s => flowOfStep[s.NodeId]!, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.ToList(), StringComparer.OrdinalIgnoreCase);
        if (byFlow.Count < 2) return;

        report.SubsystemResults.TryGetValue(sub.Id, out var st);
        foreach (var flow in level1.SafeFlows)
        {
            if (!byFlow.TryGetValue(flow.Id, out var laneSteps)) continue;
            // The row of the flow's top step, from its leftmost step: where Sort puts a lane's first card.
            double top = laneSteps.Min(s => s.SavedY!.Value);
            double left = laneSteps.Min(s => s.SavedX!.Value);
            int dirty = laneSteps.Count(s => st?.StepResults.TryGetValue(s.NodeId, out var r) == true &&
                                             r.Staleness is ArchNodeStaleness.Broken or ArchNodeStaleness.Drifted or ArchNodeStaleness.Edited);
            string flowId = flow.Id;
            graph.AddVertex(new ArchLaneTitleVertex
            {
                NodeId = ArchLaneTitleVertex.IdPrefix + flow.Id,
                FlowId = flow.Id,
                SubsystemId = sub.Id,
                FlowTitle = flow.Title,
                StepCount = laneSteps.Count,
                DirtyStepCount = dirty,
                FlowColorHex = ArchFlowDeclutter.ColorOf(level1, flow.Id),
                OpenCommand = new RelayCommand(() => _navigation.ShowFlow(flowId)),
                SavedX = Math.Round(left, 1),
                SavedY = Math.Round(top - ArchLaneTitleVertex.OffsetAbove, 1)
            });
        }
    }

    /// <summary>
    /// Places steps added to a placed flow. A step whose flow has placed steps goes beside a placed step it is linked
    /// to (<see cref="PlaceBesideLinkedSteps"/>), else to a column right of them (at the
    /// top of that flow); the steps of a flow with none placed get a lane of their own, laid out like Sort, below every
    /// placed step of the graph (the record's, so a view narrowed to one flow does not stack it over hidden flows).
    /// </summary>
    private static void PlaceAddedSteps(
        StagingGraph graph,
        List<ArchStepVertex> steps,
        List<ArchStepVertex> unsaved,
        WonderBuild.Architecture.ArchLevel1Graph? level1,
        Func<ArchStepVertex, string?> laneOf,
        IReadOnlyList<string> laneOrder,
        IReadOnlyDictionary<IStagingVertex, VertexLayoutSlot> calc,
        Dictionary<string, (double X, double Y)> placed)
    {
        var known = steps.Except(unsaved).ToList();
        // Every saved step of the flow, drawn or not, bounds where a new lane may go.
        var savedAll = (level1?.Steps ?? Array.Empty<WonderBuild.Architecture.ArchStepNode>())
            .Where(s => s.SavedX.HasValue && s.SavedY.HasValue)
            .Select(s => (X: s.SavedX!.Value, Y: s.SavedY!.Value))
            .Concat(known.Select(s => (X: s.SavedX!.Value, Y: s.SavedY!.Value)))
            .ToList();
        double left = savedAll.Count > 0 ? savedAll.Min(p => p.X) : 0;
        double bottom = savedAll.Count > 0 ? savedAll.Max(p => p.Y) + ArchLevel1Layout.StepCardHeight : -ArchLevel1Layout.LaneGap;

        var groups = unsaved.GroupBy(s => laneOf(s) ?? string.Empty, StringComparer.OrdinalIgnoreCase)
            .OrderBy(g => { int i = laneOrder.ToList().FindIndex(id => string.Equals(id, g.Key, StringComparison.OrdinalIgnoreCase)); return i < 0 ? int.MaxValue : i; })
            .ToList();
        foreach (var group in groups)
        {
            var laneKnown = known.Where(s => string.Equals(laneOf(s) ?? string.Empty, group.Key, StringComparison.OrdinalIgnoreCase)).ToList();
            if (laneKnown.Count > 0)
            {
                // A step added to a flow that is placed: beside a placed step it is linked to, else a column right of that flow.
                var rest = PlaceBesideLinkedSteps(graph, steps, group.ToList(), calc, placed);
                double x = laneKnown.Max(s => s.SavedX!.Value) + ArchLevel1Layout.StepCardWidth + NewColumnGap;
                double y = laneKnown.Min(s => s.SavedY!.Value);
                foreach (var step in rest)
                {
                    step.SavedX = Math.Round(x, 1);
                    step.SavedY = Math.Round(y, 1);
                    placed[step.NodeId] = (step.SavedX.Value, step.SavedY.Value);
                    y += ArchLevel1Layout.StepCardHeight + NewRowGap;
                }
                continue;
            }

            // A new flow: its own lane below everything placed.
            var slots = ArchLevel1Layout.CalculateSubset(graph, group.Cast<IStagingVertex>().ToList());
            var stepSlots = slots.Where(kv => kv.Key is ArchStepVertex).ToList();
            if (stepSlots.Count == 0) continue;
            double minX = stepSlots.Min(kv => kv.Value.X), minY = stepSlots.Min(kv => kv.Value.Y);
            double top = bottom + ArchLevel1Layout.LaneGap;
            foreach (var (vertex, slot) in stepSlots)
            {
                var step = (ArchStepVertex)vertex;
                step.SavedX = Math.Round(left + slot.X - minX, 1);
                step.SavedY = Math.Round(top + slot.Y - minY, 1);
                placed[step.NodeId] = (step.SavedX.Value, step.SavedY.Value);
                bottom = Math.Max(bottom, step.SavedY.Value + ArchLevel1Layout.HeightOf(step));
            }
        }
    }

    /// <summary>
    /// Places the added steps linked to a placed step (a step mapped from an unmapped area, called by a step already on
    /// the map): where Sort would put it relative to that step, moved to the nearest free spot so it covers no card.
    /// A step linked only to another added step follows it once that one is placed. Returns the steps linked to none.
    /// </summary>
    private static List<ArchStepVertex> PlaceBesideLinkedSteps(
        StagingGraph graph,
        List<ArchStepVertex> steps,
        List<ArchStepVertex> added,
        IReadOnlyDictionary<IStagingVertex, VertexLayoutSlot> calc,
        Dictionary<string, (double X, double Y)> placed)
    {
        const double w = ArchLevel1Layout.StepCardWidth;
        var isPlaced = new HashSet<ArchStepVertex>(steps.Except(added), ReferenceEqualityComparer.Instance);
        var occupied = isPlaced.Select(s => new ArchCanvasRect(s.SavedX!.Value, s.SavedY!.Value, w, ArchLevel1Layout.HeightOf(s))).ToList();
        var links = graph.Edges.OfType<StagingEdge>()
            .Where(e => e.Kind != StagingEdgeKind.Divergence && e.Source is ArchStepVertex && e.Target is ArchStepVertex && !ReferenceEquals(e.Source, e.Target))
            .ToList();
        var rest = new List<ArchStepVertex>(added);
        for (bool progress = true; progress && rest.Count > 0;)
        {
            progress = false;
            foreach (var step in rest.ToList())
            {
                // The placed neighbour Sort puts nearest it: the offset from that one is the most local.
                var neighbour = links
                    .Select(e => ReferenceEquals(e.Source, step) ? e.Target : ReferenceEquals(e.Target, step) ? e.Source : null)
                    .OfType<ArchStepVertex>()
                    .Where(isPlaced.Contains)
                    .OrderBy(n => calc.TryGetValue(n, out var ns) && calc.TryGetValue(step, out var ss) ? Math.Abs(ns.X - ss.X) + Math.Abs(ns.Y - ss.Y) : double.MaxValue)
                    .FirstOrDefault();
                if (neighbour == null) continue;

                bool calced = calc.TryGetValue(step, out var slot) & calc.TryGetValue(neighbour, out var nSlot);
                double wantX = neighbour.SavedX!.Value + (calced ? slot.X - nSlot.X : w + NewColumnGap);
                double wantY = neighbour.SavedY!.Value + (calced ? slot.Y - nSlot.Y : 0);
                var (x, y) = NearestFree(occupied, wantX, wantY, ArchLevel1Layout.HeightOf(step));
                step.SavedX = Math.Round(x, 1);
                step.SavedY = Math.Round(y, 1);
                placed[step.NodeId] = (step.SavedX.Value, step.SavedY.Value);
                occupied.Add(new ArchCanvasRect(x, y, w, ArchLevel1Layout.HeightOf(step)));
                isPlaced.Add(step);
                rest.Remove(step);
                progress = true;
            }
        }
        return rest;
    }

    // The free spot nearest (x, y) for a step card, keeping a gap from every card: rings of half-column and row steps out.
    private static (double X, double Y) NearestFree(List<ArchCanvasRect> occupied, double x, double y, double height) =>
        NearestFree(occupied, x, y, ArchLevel1Layout.StepCardWidth, height);

    // The same for a card of any size.
    private static (double X, double Y) NearestFree(List<ArchCanvasRect> occupied, double x, double y, double width, double height)
    {
        double dx = (width + NewColumnGap) / 2, dy = height + NewRowGap;
        bool Free(double cx, double cy)
        {
            var box = new ArchCanvasRect(cx - NewRowGap / 2, cy - NewRowGap / 2, width + NewRowGap, height + NewRowGap);
            return !occupied.Any(o => o.Overlaps(box));
        }
        for (int ring = 0; ring <= 8; ring++)
        {
            var spot = Enumerable.Range(-ring, 2 * ring + 1)
                .SelectMany(i => Enumerable.Range(-ring, 2 * ring + 1).Select(j => (I: i, J: j)))
                .Where(p => Math.Max(Math.Abs(p.I), Math.Abs(p.J)) == ring)
                .Select(p => (X: x + p.I * dx, Y: y + p.J * dy))
                .Where(p => Free(p.X, p.Y))
                .OrderBy(p => Math.Pow(p.X - x, 2) + Math.Pow(p.Y - y, 2))
                .Cast<(double X, double Y)?>()
                .FirstOrDefault();
            if (spot is { } found) return found;
        }
        return (x, y);
    }

    /// <summary>
    /// An opened group's outside cards go where the user put them (saved on the group); the others are placed by
    /// <see cref="ArrangeOverview"/>, relative to the card they link to most.
    /// </summary>
    internal static void PlaceSavedOutsideCards(StagingGraph graph, ArchSubsystemGroup group)
    {
        if (group.OutsidePositions is not { Count: > 0 } saved) return;
        var byId = new Dictionary<string, ArchOutsideCardPosition>(StringComparer.OrdinalIgnoreCase);
        foreach (var p in saved) byId[p.NodeId] = p;
        foreach (var portal in graph.Vertices.OfType<ArchPortalVertex>())
        {
            if (!byId.TryGetValue(portal.NodeId, out var p)) continue;
            portal.SavedX = p.X;
            portal.SavedY = p.Y;
        }
    }

    /// <summary>
    /// Level 0 or an opened group: cards with no saved position get one from <see cref="ArchOverviewLayout"/> before
    /// either shell draws them (both then show the same map). With nothing saved (a new map, or after Sort) every card
    /// takes its calculated place. Otherwise each new card (a new project, a group's outside cards, which are never
    /// saved) goes where the layout puts it relative to the card it links to most, moved to the nearest free spot; a
    /// card with no placed link goes to the right of the map. Projects and groups are saved; outside cards are saved
    /// only where the user moved them (<see cref="PlaceSavedOutsideCards"/>), so the others and ghost cards are placed
    /// again on every draw.
    /// </summary>
    private void ArrangeOverview(StagingGraph graph)
    {
        var cards = graph.Vertices.OfType<IArchPositionedVertex>().ToList();
        if (cards.Count == 0 || cards.All(c => c.SavedX.HasValue && c.SavedY.HasValue)) return;

        var slots = ArchOverviewLayout.Calculate(graph);
        var placed = new HashSet<IArchPositionedVertex>(cards.Where(c => c.SavedX.HasValue && c.SavedY.HasValue), ReferenceEqualityComparer.Instance);
        var persist = new Dictionary<string, (double X, double Y)>(StringComparer.OrdinalIgnoreCase);
        void Place(IArchPositionedVertex card, double x, double y)
        {
            card.SavedX = Math.Round(x, 1);
            card.SavedY = Math.Round(y, 1);
            placed.Add(card);
            if (card is not ArchPortalVertex and not ArchGhostVertex) persist[card.NodeId] = (card.SavedX.Value, card.SavedY.Value);
        }

        if (placed.Count == 0)
        {
            foreach (var card in cards)
            {
                if (slots.TryGetValue(card, out var slot)) Place(card, slot.X, slot.Y);
            }
        }
        else
        {
            // How strongly each pair of cards is linked, either way.
            var strength = new Dictionary<(IArchPositionedVertex, IArchPositionedVertex), int>();
            foreach (var edge in graph.Edges.OfType<StagingEdge>())
            {
                if (edge.Kind == StagingEdgeKind.Divergence || edge.Source is not IArchPositionedVertex a || edge.Target is not IArchPositionedVertex b) continue;
                int w = Math.Max(1, edge.Weight);
                strength[(a, b)] = strength.GetValueOrDefault((a, b)) + w;
                strength[(b, a)] = strength.GetValueOrDefault((b, a)) + w;
            }

            // Sizes as the layout sees them: an outside card is taller than a flow's portal chip.
            var occupied = placed.Select(ArchOverviewLayout.CardRect).ToList();
            var pending = cards.Where(c => !placed.Contains(c)).ToList();
            // Cards linked to a placed one first (strongest link first), so a chain of new cards follows its anchor.
            while (pending.Count > 0)
            {
                var next = pending
                    .Select(c => (Card: c, Anchor: placed
                        .Where(p => strength.ContainsKey((c, p)))
                        .OrderByDescending(p => strength[(c, p)])
                        .FirstOrDefault()))
                    .OrderBy(p => p.Anchor == null ? 1 : 0)
                    .ThenByDescending(p => p.Anchor == null ? 0 : strength[(p.Card, p.Anchor)])
                    .First();
                var card = next.Card;
                var (w, h) = ArchOverviewLayout.CardSize(card);
                double wantX, wantY;
                if (next.Anchor is { } anchor && slots.TryGetValue(card, out var slot) && slots.TryGetValue(anchor, out var anchorSlot))
                {
                    wantX = anchor.SavedX!.Value + (slot.X - anchorSlot.X);
                    wantY = anchor.SavedY!.Value + (slot.Y - anchorSlot.Y);
                }
                else
                {
                    wantX = occupied.Max(o => o.X + o.W) + NewColumnGap;
                    wantY = occupied.Min(o => o.Y);
                }
                var (x, y) = NearestFree(occupied, wantX, wantY, w, h);
                Place(card, x, y);
                occupied.Add(ArchOverviewLayout.CardRect(card));
                pending.Remove(card);
            }
        }

        if (persist.Count > 0) PersistPlacedPositions?.Invoke(persist);
    }

    /// <summary>The staged files that land on a node (set by the tab; a group's are its members').</summary>
    public Func<string, IReadOnlyList<string>>? StagedFilesProvider { get; set; }

    /// <summary>The most file names a Staged badge's tooltip lists.</summary>
    private const int MaxBadgeFilesListed = 5;

    /// <summary>
    /// A Staged badge is a button: it opens the Staging Area on the node's staged files; its tooltip names them.
    /// </summary>
    private void WireStagedBadges(StagingGraph graph)
    {
        foreach (var vertex in graph.Vertices.OfType<IArchPositionedVertex>())
        {
            if (vertex.StatusBadgeKind != ArchStatusBadgeKind.Staged) continue;
            string id = vertex.NodeId;
            vertex.StatusBadgeCommand = new RelayCommand(() => _callbacks.JumpToStaging(id));
            var files = StagedFilesProvider?.Invoke(id) ?? Array.Empty<string>();
            var names = files.Take(MaxBadgeFilesListed).Select(f => "• " + System.IO.Path.GetFileName(f)).ToList();
            if (files.Count > MaxBadgeFilesListed) names.Add($"+{files.Count - MaxBadgeFilesListed} more");
            string list = names.Count > 0 ? "\n" + string.Join("\n", names) : string.Empty;
            vertex.StatusBadgeToolTip = $"Staged: generated changes not applied yet.{list}\nClick to show {(files.Count == 1 ? "it" : "them")} in the Staging Area.";
        }
    }

    /// <summary>The one action each drawn card shows (set once the inspector builder exists).</summary>
    public Func<IArchPositionedVertex, ArchActionItem?>? CardActionProvider { get; set; }

    public ArchViewProjector(
        IArchTabView view,
        ArchRecordStore store,
        ArchNavigation navigation,
        ArchLlmActions llm,
        IArchHostBridge hostBridge,
        IStagingAreaCoordinator staging,
        DeterministicLevel0Builder level0Builder,
        ArchCardActionCallbacks callbacks)
    {
        _view = view;
        _store = store;
        _navigation = navigation;
        _llm = llm;
        _hostBridge = hostBridge;
        _staging = staging;
        _level0Builder = level0Builder;
        _callbacks = callbacks;
    }

    /// <summary>True while the Architecture tab is the one shown (set by the shell through the facade).</summary>
    public bool IsTabActive { get; set; }

    /// <summary>True when a redraw was skipped while the tab was hidden.</summary>
    public bool IsViewDirty { get; private set; }

    /// <summary>
    /// The active plan's ghost cards on Level 0 (<see cref="ArchPlannedProjects"/>): one dashed card per project it
    /// creates where no subsystem owns the code, in the column new projects spawn in (a map with no saved positions lets
    /// the layout place them). Recomputed on every redraw; never saved.
    /// </summary>
    private void AddGhostCards(StagingGraph graph, WorkspaceArchitectureRecord architecture, ReverseAnchorIndex reverseIndex)
    {
        var projects = ArchPlannedProjects.From(_hostBridge.GetActivePlanRecord(), reverseIndex);
        if (projects.Count == 0) return;

        bool placed = architecture.Subsystems.Any(s => s.SavedX.HasValue && s.SavedY.HasValue);
        var (x, y) = DeterministicLevel0Builder.NewRootSpawnPoint(architecture.Subsystems);
        for (int i = 0; i < projects.Count; i++)
        {
            var ghost = ArchGhostVertex.From(projects[i], x, y + i * DeterministicLevel0Builder.DefaultNewRootRowSpacingPx);
            if (!placed)
            {
                ghost.SavedX = null;
                ghost.SavedY = null;
            }
            graph.AddVertex(ghost);
        }
    }

    /// <summary>The Update estimate of the shown Level 1 flow, from the last projection.</summary>
    public (int Count, int Tokens)? ShownUpdateEstimate { get; private set; }

    /// <summary>The live overlays (staged, planned, active file) of the last projection, by node id.</summary>
    public IReadOnlyDictionary<string, ArchLiveContextOverlay> Overlays { get; private set; } =
        new Dictionary<string, ArchLiveContextOverlay>(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// Redraws the canvas now when the tab is shown; while it is hidden only marks it dirty, and the next activation
    /// redraws it once (UI thread only).
    /// </summary>
    public void RequestReproject()
    {
        if (!IsTabActive)
        {
            IsViewDirty = true;
            return;
        }

        ReprojectCurrentView();
    }

    // The view the last redraw showed, and its depth (ArchNavigation.ViewDepth): the next redraw's transition starts there.
    private ArchViewIdentity? _shownView;
    private int _shownDepth;

    /// <summary>Announces how the view changes with <paramref name="next"/> (<see cref="ArchViewTransitions"/>), before it is shown.</summary>
    private void AnnounceView(StagingGraph next)
    {
        var to = _view.ViewIdentity;
        int depth = _navigation.ViewDepth();
        _view.ViewTransition = ArchViewTransitions.Between(_shownView, _shownDepth, _view.ArchitectureGraph, to, depth, next, _navigation.SelectedNodeId);
        _shownView = to;
        _shownDepth = depth;
    }

    public void ReprojectCurrentView()
    {
        IsViewDirty = false;
        var architecture = _store.Current;
        if (architecture == null)
        {
            var empty = new StagingGraph();
            AnnounceView(empty);
            _view.ArchitectureGraph = empty;
            _view.FoundationSubsystems.Clear();
            _view.TestSuiteSubsystems.Clear();
            _view.LinearSpecItems.Clear();
            _view.ActiveDivergences.Clear();
            _view.ForbiddenRules.Clear();
            _llm.UpdateGroupingToolbar();
            _navigation.ApplySelectionToProjection();
            _view.RefreshShellState();
            return;
        }

        var activeFolderScopes = _hostBridge.GetSelectedFolderScopes();
        var reverseIndex = _store.ReverseIndexFor(architecture);
        string? activeRelFile = ResolveActiveEditorRelativePath();
        var overlays = reverseIndex.ComputeOverlays(
            _staging.CurrentChangeSet,
            _hostBridge.GetActivePlanRecord(),
            activeRelFile,
            activeFolderScopes);
        Overlays = overlays;

        var alertsByNode = overlays.ToDictionary(
            kvp => kvp.Key,
            kvp => kvp.Value.ToAlertState(),
            StringComparer.OrdinalIgnoreCase);
        var activeTaskNodeIds = new HashSet<string>(
            overlays.Where(kvp => kvp.Value.HasStaged || kvp.Value.HasPlanned).Select(kvp => kvp.Key),
            StringComparer.OrdinalIgnoreCase);

        // A group that no longer exists (ungrouped, pruned by a refresh) falls back to Level 0.
        if (_view.ViewLevel == ArchViewLevel.Group && ArchSubsystemGrouping.FindGroup(architecture, _view.ActiveGroupId) == null)
        {
            _navigation.ShowWorkspace();
        }

        // So does a subsystem view whose subsystem is gone.
        if (_view.ViewLevel is (ArchViewLevel.Level1 or ArchViewLevel.StructuralFiles) && _navigation.ResolveActiveSubsystem() == null)
        {
            _navigation.ShowWorkspace();
        }

        var report = _store.Report;
        var symbolMap = _store.SymbolMap;
        ShownUpdateEstimate = null;
        ArchProjectedView projected;
        Func<StagingGraph>? wholeLevel1 = null;
        _level1FilterVisible = null;
        if (_view.ViewLevel == ArchViewLevel.Level1 && _navigation.ResolveActiveSubsystem() is { Level1Graph: { } l1 } activeL1Sub)
        {
            report.SubsystemResults.TryGetValue(activeL1Sub.Id, out var subSt);
            var filter = _scopeEvaluator.EvaluateLevel1(
                l1,
                ArchRoomPins.Expand(architecture, architecture.SelectedNodeIds).ToList(),
                activeFolderScopes,
                _view.FilterMode,
                alertsByNode,
                activeTaskNodeIds,
                subSt?.Level1Divergences);
            if (_view.FilterMode != ArchCanvasFilterMode.All) _level1FilterVisible = filter.VisibleNodeIds;

            projected = ArchGraphProjector.ProjectLevel1(
                activeL1Sub, report, filter, overlays, _navigation.FocusedNodeId, _callbacks, _navigation.ActiveFlowOf(activeL1Sub)?.Id,
                ArchRoomTree.From(l1));
            // The whole graph (every flow, every step), for a layout of it while one flow or a scope is shown.
            wholeLevel1 = () =>
            {
                var all = filter with { VisibleNodeIds = new HashSet<string>(l1.Steps.Select(s => s.Id), StringComparer.OrdinalIgnoreCase) };
                var whole = ArchGraphProjector.ProjectLevel1(activeL1Sub, report, all, overlays, _navigation.FocusedNodeId, _callbacks).Graph;
                RestoreExpandedCards(whole);
                return whole;
            };
            // The Flows overview of a multi-flow graph: one card per room, in room-tree order (the list view keeps every step).
            if (_navigation.IsFlowsOverview(activeL1Sub))
            {
                projected = projected with
                {
                    Graph = ArchGraphProjector.ProjectFlowsOverview(activeL1Sub, report, _navigation.ShowFlow, overlays),
                    ActiveDivergences = Array.Empty<ArchDivergenceEdge>()
                };
            }
            if (!_navigation.IsFlowsOverview(activeL1Sub)) AddRoomSuggestions(projected.Graph, activeL1Sub);
            ShownUpdateEstimate = _llm.EstimateUpdate(activeL1Sub, subSt);
        }
        else if (_view.ViewLevel == ArchViewLevel.Level1 && _navigation.ResolveActiveSubsystem() != null)
        {
            // An unmapped flow: nothing to draw; the empty state offers Map flow and the Files view.
            projected = new ArchProjectedView(
                new StagingGraph(), Array.Empty<ArchSubsystemVertex>(), Array.Empty<ArchSubsystemVertex>(),
                Array.Empty<ArchLinearSpecItem>(), Array.Empty<ArchDivergenceEdge>());
        }
        else if (_view.ViewLevel == ArchViewLevel.StructuralFiles && _navigation.ResolveActiveSubsystem() is { } structSub)
        {
            if (symbolMap == null)
            {
                projected = new ArchProjectedView(
                    new StagingGraph(), Array.Empty<ArchSubsystemVertex>(), Array.Empty<ArchSubsystemVertex>(),
                    Array.Empty<ArchLinearSpecItem>(), Array.Empty<ArchDivergenceEdge>());
            }
            else
            {
                var focusFiles = _navigation.FocusStepId is { } focusId && ArchRecordQueries.FindStep(architecture, focusId) is { } focus
                    ? new HashSet<string>(focus.Step.SafeAnchors.Select(a => ArchSymbolUtilities.NormalizeRelativePath(a.RelativeFilePath)), StringComparer.OrdinalIgnoreCase)
                    : null;
                projected = ArchGraphProjector.ProjectStructuralFiles(
                    structSub, symbolMap, ArchSubsystemMembership.For(architecture, symbolMap), _level0Builder, _callbacks, focusFiles);
            }
        }
        else
        {
            var filter = _scopeEvaluator.EvaluateLevel0(
                architecture,
                symbolMap,
                activeFolderScopes,
                _view.FilterMode,
                alertsByNode,
                activeTaskNodeIds,
                report.Level0Divergences);

            if (_view.ViewLevel == ArchViewLevel.Group && ArchSubsystemGrouping.FindGroup(architecture, _view.ActiveGroupId) is { } openGroup)
            {
                projected = ArchGraphProjector.ProjectGroup(
                    architecture, openGroup, report, filter, overlays, _navigation.FocusedNodeId, _callbacks);
                PlaceSavedOutsideCards(projected.Graph, openGroup);
            }
            else
            {
                projected = ArchGraphProjector.ProjectLevel0(
                    architecture, symbolMap, report, filter, overlays, _navigation.FocusedNodeId, _callbacks);
            }
        }

        _llm.UpdateGroupingToolbar();
        if (_view.ViewLevel == ArchViewLevel.Level0) AddGhostCards(projected.Graph, architecture, reverseIndex);

        // Expanded first: Sort lays an expanded card out at its expanded height.
        RestoreExpandedCards(projected.Graph);
        if (_view.ViewLevel == ArchViewLevel.Level1)
        {
            ArrangeLevel1(projected.Graph, wholeLevel1);
            AddLaneTitles(projected.Graph, report);
            AddRoomLinks(projected.Graph, report, overlays);
            AddJumps(projected.Graph);
        }

        // Busy cards' minor links (Level 0 and an opened group); none in a task lens or while mapping, where every link counts.
        if (_view.ViewLevel is ArchViewLevel.Level0 or ArchViewLevel.Group)
        {
            // Two cards that use each other: one line with both arrowheads, not two lines on top of each other.
            ArchTwoWayLinks.Merge(projected.Graph);
            ArchBusyLinks.Apply(projected.Graph, _view.HideBusyLinks && _view.TaskLens == null && _view.MappingSubsystemId == null);
            // After the merges: one line per pair, and the hidden links known, is what the layout weighs.
            ArrangeOverview(projected.Graph);
        }
        else if (_view.ViewLevel == ArchViewLevel.StructuralFiles && _navigation.ResolveActiveSubsystem() is { } fileSub)
        {
            // A step's code view (FocusStepId != null) shows a small neighbourhood: keep every link visible and label
            // unlinked anchors relative to this view, not the whole project.
            bool isFocusedStep = _navigation.FocusStepId != null;
            ArchTwoWayLinks.Merge(projected.Graph);
            bool hideAll = !isFocusedStep && ArchFileGridLayout.ShouldUseFolderGrid(projected.Graph);
            ArchBusyLinks.Apply(projected.Graph,
                !isFocusedStep && _view.HideBusyLinks && _view.TaskLens == null && _view.MappingSubsystemId == null,
                hideAll);
            ArchFileGridLayout.Arrange(projected.Graph, fileSub.RootPath,
                isFocusedStep ? ArchFileGridLayout.StepUnlinkedHeading : ArchFileGridLayout.UnlinkedHeading);
        }

        _baseOpacityByNodeId.Clear();
        foreach (var vertex in projected.Graph.Vertices.OfType<IArchPositionedVertex>())
        {
            _baseOpacityByNodeId[vertex.NodeId] = vertex.CardOpacity;
        }
        if (_view.TaskLens is { } lens) ApplyTaskLens(projected.Graph, architecture, lens);

        if (_view.MappingSubsystemId != null) ApplyMapping(projected.Graph, _view.MappingSubsystemId, _view.MappingScope);

        if (CardActionProvider is { } cardAction)
        {
            foreach (var vertex in projected.Graph.Vertices.OfType<IArchPositionedVertex>()) vertex.CardAction = cardAction(vertex);
        }
        WireStagedBadges(projected.Graph);
        AnnounceView(projected.Graph);
        _view.ArchitectureGraph = projected.Graph;

        _view.FoundationSubsystems.Clear();
        foreach (var f in projected.FoundationCards) _view.FoundationSubsystems.Add(f);
        _view.Notify(nameof(ArchTabViewModel.HasFoundations));

        _view.TestSuiteSubsystems.Clear();
        foreach (var t in projected.TestSuiteCards) _view.TestSuiteSubsystems.Add(t);
        _view.Notify(nameof(ArchTabViewModel.HasTestSuites));
        _view.Notify(nameof(ArchTabViewModel.TestsPillText));

        _view.LinearSpecItems.Clear();
        foreach (var item in projected.LinearSpecItems) _view.LinearSpecItems.Add(item);

        _view.ActiveDivergences.Clear();
        foreach (var d in projected.ActiveDivergences) _view.ActiveDivergences.Add(d);

        // Rules show in the strip on Level 0 when nothing violates them; a violated rule is a divergence hint instead.
        _view.ForbiddenRules.Clear();
        if (_view.ViewLevel == ArchViewLevel.Level0)
        {
            var violated = new HashSet<string>(
                projected.ActiveDivergences.Where(d => d.IsForbidden).Select(d => d.EdgeKey), StringComparer.OrdinalIgnoreCase);
            foreach (var rule in ArchForbiddenEdges.Describe(architecture))
            {
                if (!violated.Contains(rule.Key)) _view.ForbiddenRules.Add(new ArchForbiddenRuleItem(rule.Key, $"◇ Avoid: {rule.Text}"));
            }
        }
        _view.Notify(nameof(ArchTabViewModel.HasDivergences));

        _navigation.ApplySelectionToProjection();
        _view.RefreshShellState();
    }

    public void PopulateStagingArchChips(StagingGraph? stagingGraph)
    {
        if (stagingGraph == null) return;
        var architecture = _store.Current;
        if (!_view.IsArchitectureDagEnabled || architecture == null)
        {
            ClearStagingArchChips(stagingGraph);
            return;
        }

        var reverseIndex = _store.ReverseIndexFor(architecture);
        var roots = _store.WorkspaceRoots();
        var activePlan = _hostBridge.GetActivePlanRecord();
        // Each task's card, chips and whether it carries a hint, for the plan root's impact line and its chips.
        var planImpact = new List<(IReadOnlyList<ArchContextChip> Chips, bool HasHint)>();
        var planTaskCards = new List<PlanTaskVertex>();
        // Each file card with everything it maps to, for its task root's impact line.
        var fileChips = new Dictionary<FileGroupVertex, IReadOnlyList<ArchContextChip>>();

        foreach (var vertex in stagingGraph.Vertices)
        {
            if (vertex is FileGroupVertex fileVertex)
            {
                if (fileVertex.Lane.IsManual) continue; // no file, so nothing on the map
                string rel = ArchSymbolUtilities.NormalizeRelativePath(fileVertex.FilePath, roots);
                // Every changed symbol of the file, so a step anchoring any of them is found, not only the first one's.
                var resolved = reverseIndex.ResolveChipsForFile(rel, fileVertex.Mutations.Select(m => m.TargetSymbol));
                fileChips[fileVertex] = resolved;
                var chips = resolved
                    .Take(2)
                    .Select(c => new ArchContextChipViewModel(
                        c.StepId ?? c.SubsystemId,
                        c.SubsystemId,
                        c.DisplayText,
                        new RelayCommand(() => _navigation.NavigateToNode(c.StepId ?? c.SubsystemId, c.SubsystemId, activateTab: true)),
                        ArchSubsystemPalette.ColorFor(c.SubsystemId),
                        isApproximate: c.IsFileLevel))
                    .ToList();
                fileVertex.SetArchContextChips(chips);
            }
            else if (vertex is PlanTaskVertex planTaskVertex && activePlan != null)
            {
                var taskRecord = activePlan.Tasks.FirstOrDefault(t => t.Id == planTaskVertex.Task.Id);
                if (taskRecord == null) continue;

                // The task's whole footprint (for its lens and its plan-time check), then up to three chips from it.
                var perFile = (taskRecord.ExpectedFiles ?? Array.Empty<string>())
                    .Concat(taskRecord.NewFiles ?? Array.Empty<string>())
                    .Select(f => ArchSymbolUtilities.NormalizeRelativePath(f, roots))
                    .Where(f => f.Length > 0)
                    .Distinct(StringComparer.OrdinalIgnoreCase)
                    .Select(f => (File: f, Chips: reverseIndex.ResolveChipsForFile(f)))
                    .ToList();
                var resolved = perFile.SelectMany(f => f.Chips).ToList();
                var warning = ArchPlanTaskCheck.Check(architecture, perFile, ArchRoomPins.Expand(architecture, _hostBridge.PinnedArchNodeIds));
                planTaskVertex.SetArchCheck(warning?.Text);
                planTaskVertex.SetArchInvariants(ArchPlanTaskCheck.Invariants(architecture, resolved));
                planImpact.Add((resolved, warning != null));
                planTaskCards.Add(planTaskVertex);
                var lens = new ArchTaskLens(planTaskVertex.Task.Number, planTaskVertex.Task.Title, ArchTaskLens.Footprint(perFile));

                var taskChips = new List<ArchContextChipViewModel>();
                var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                foreach (var chip in resolved)
                {
                    string id = chip.StepId ?? chip.SubsystemId;
                    if (!seen.Add(id)) continue;
                    string subId = chip.SubsystemId;
                    // Opens the map on this node with the task's lens: its footprint lit, the rest dimmed.
                    taskChips.Add(new ArchContextChipViewModel(
                        id,
                        subId,
                        chip.DisplayText,
                        new RelayCommand(() =>
                        {
                            _view.ShowTaskLens(lens);
                            _navigation.NavigateToNode(id, subId, activateTab: true);
                        }),
                        ArchSubsystemPalette.ColorFor(subId),
                        isApproximate: chip.IsFileLevel));
                    if (taskChips.Count >= 3) break;
                }
                planTaskVertex.SetArchContextChips(taskChips);
            }
        }

        var planRanking = ArchPlanTaskCheck.ImpactRanking(planImpact.Select(p => p.Chips).ToList());
        string? impact = ArchPlanTaskCheck.ImpactSummary(planImpact, ImpactChipCount);
        var impactChips = BuildImpactChips(planRanking, planTaskCards);
        string? tail = ArchPlanTaskCheck.ImpactTail(planRanking.Count, planImpact.Count(p => p.HasHint), ImpactChipCount);
        foreach (var goal in stagingGraph.Vertices.OfType<PlanGoalVertex>()) goal.SetArchImpact(impact, impactChips, tail);

        var taskRoots = stagingGraph.Vertices.OfType<ChangeSetRootVertex>().ToList();
        foreach (var root in taskRoots)
        {
            // The files under this root; a graph with one root owns every file even where no edge links them.
            var files = FilesUnder(stagingGraph, root);
            if (files.Count == 0 && taskRoots.Count == 1) files = fileChips.Keys.ToList();
            SetTaskImpact(root, files.Where(fileChips.ContainsKey).Select(f => (f, fileChips[f])).ToList());
        }
    }

    private const int ImpactChipCount = 4;

    /// <summary>The file cards reachable from <paramref name="root"/> (through hubs and alternatives), in graph order.</summary>
    private static List<FileGroupVertex> FilesUnder(StagingGraph graph, ChangeSetRootVertex root)
    {
        var seen = new HashSet<IStagingVertex> { root };
        var queue = new Queue<IStagingVertex>();
        queue.Enqueue(root);
        var files = new List<FileGroupVertex>();
        while (queue.Count > 0)
        {
            var v = queue.Dequeue();
            if (!graph.TryGetOutEdges(v, out var edges)) continue;
            foreach (var e in edges)
            {
                if (!seen.Add(e.Target)) continue;
                if (e.Target is FileGroupVertex file) files.Add(file);
                else queue.Enqueue(e.Target);   // a file's own children (its changes) never hold more files
            }
        }
        return files;
    }

    /// <summary>
    /// A task root's impact line: the subsystems its files touch, most files first ("Touches ▣ Core (2 files) · ▣ Ui
    /// (1 file)"), as chips that fade the other file cards while hovered and open the map when clicked.
    /// </summary>
    private void SetTaskImpact(ChangeSetRootVertex root, IReadOnlyList<(FileGroupVertex File, IReadOnlyList<ArchContextChip> Chips)> files)
    {
        var ranking = ArchPlanTaskCheck.ImpactRanking(files.Select(f => f.Chips).ToList());
        if (ranking.Count == 0)
        {
            root.SetArchImpact(null);
            return;
        }

        var cards = files.Select(f => (IArchDimmable)f.File).ToList();
        var named = ranking.Take(ImpactChipCount).ToList();
        var chips = named.Select(r =>
        {
            var touching = r.TaskIndexes.Select(i => files[i].File).ToList();
            string id = r.SubsystemId;
            return new ArchImpactChipViewModel(
                id,
                $"▣ {r.Title} ({touching.Count})",
                $"{r.Title}: {ArchGraphProjector.Plural(touching.Count, "file")} of this change set. Hover to fade the other files; click to open it on the map.",
                ArchSubsystemPalette.ColorFor(id),
                new RelayCommand(() => _navigation.NavigateToNode(id, id, activateTab: true)),
                cards,
                touching);
        }).ToList();

        string? tail = ArchPlanTaskCheck.ImpactTail(ranking.Count, 0, ImpactChipCount);
        string text = "Touches " + string.Join(" · ", named.Select(r => $"▣ {r.Title} ({ArchGraphProjector.Plural(r.TaskIndexes.Count, "file")})")) +
                      (tail != null ? " · " + tail : string.Empty);
        root.SetArchImpact(text, chips, tail);
    }

    /// <summary>
    /// The impact line's chips: the most touched subsystems ("▣ Core (3)"); hovering one fades the tasks that do not
    /// touch it, clicking opens the map on it.
    /// </summary>
    private List<ArchImpactChipViewModel> BuildImpactChips(
        IReadOnlyList<(string SubsystemId, string Title, IReadOnlyList<int> TaskIndexes)> planRanking,
        IReadOnlyList<PlanTaskVertex> taskCards)
    {
        var chips = new List<ArchImpactChipViewModel>();
        foreach (var (subsystemId, title, taskIndexes) in planRanking.Take(ImpactChipCount))
        {
            var touching = taskIndexes.Select(i => taskCards[i]).ToList();
            string numbers = string.Join(", ", touching.Select(t => $"#{t.Task.Number}"));
            string id = subsystemId;
            chips.Add(new ArchImpactChipViewModel(
                id,
                $"▣ {title} ({touching.Count})",
                $"{title}: tasks {numbers}. Hover to fade the other tasks; click to open it on the map.",
                ArchSubsystemPalette.ColorFor(id),
                new RelayCommand(() => _navigation.NavigateToNode(id, id, activateTab: true)),
                taskCards,
                touching));
        }
        return chips;
    }

    /// <summary>Updates card opacity in-place when the task lens changes, avoiding a full StagingGraph rebuild.</summary>
    public void ApplyTaskLensInPlace()
    {
        var graph = _view.ArchitectureGraph;
        var architecture = _store.Current;
        if (graph == null || architecture == null)
        {
            RequestReproject();
            return;
        }

        foreach (var vertex in graph.Vertices.OfType<IArchPositionedVertex>())
        {
            vertex.CardOpacity = _baseOpacityByNodeId.TryGetValue(vertex.NodeId, out double baseOpacity) ? baseOpacity : 1.0;
        }
        if (_view.TaskLens is { } lens)
        {
            ApplyTaskLens(graph, architecture, lens);
        }
    }

    /// <summary>
    /// Lights the cards of <paramref name="loopNodeIds"/> (the graph-kind chip's loops) and dims the rest, in place; null
    /// goes back to the task lens. A group card is lit when one of its projects is in a loop.
    /// </summary>
    public void ApplyLoopHighlightInPlace(IReadOnlyList<string>? loopNodeIds)
    {
        ApplyTaskLensInPlace();
        if (loopNodeIds is not { Count: > 0 } || _view.ArchitectureGraph is not { } graph || _store.Current is not { } architecture) return;

        var inLoop = new HashSet<string>(loopNodeIds, StringComparer.OrdinalIgnoreCase);
        bool Lit(IArchPositionedVertex v) => inLoop.Contains(v.NodeId) ||
            (v is ArchGroupVertex && ArchSubsystemGrouping.FindGroup(architecture, v.NodeId) is { } group && group.MemberIds.Any(inLoop.Contains));
        foreach (var vertex in graph.Vertices.OfType<IArchPositionedVertex>())
        {
            if (vertex is ArchPortalVertex or ArchLaneTitleVertex) continue;
            if (!Lit(vertex)) vertex.CardOpacity = Math.Min(vertex.CardOpacity, 0.25);
        }
    }

    /// <summary>Dims every card the lensed task does not touch (portals stay as they are).</summary>
    private static void ApplyTaskLens(StagingGraph graph, WorkspaceArchitectureRecord architecture, ArchTaskLens lens)
    {
        foreach (var vertex in graph.Vertices.OfType<IArchPositionedVertex>())
        {
            if (!lens.Lights(vertex, architecture)) vertex.CardOpacity = Math.Min(vertex.CardOpacity, 0.25);
        }
    }

    public static void ClearStagingArchChips(StagingGraph? stagingGraph)
    {
        if (stagingGraph == null) return;
        foreach (var vertex in stagingGraph.Vertices)
        {
            if (vertex is FileGroupVertex fileVertex)
            {
                if (fileVertex.HasArchContextChips) fileVertex.SetArchContextChips(Array.Empty<ArchContextChipViewModel>());
                fileVertex.IsArchDimmed = false;
            }
            else if (vertex is ChangeSetRootVertex root)
            {
                root.SetArchImpact(null);
            }
            else if (vertex is PlanTaskVertex planTask)
            {
                if (planTask.HasArchContextChips) planTask.SetArchContextChips(Array.Empty<ArchContextChipViewModel>());
                planTask.SetArchCheck(null);
                planTask.SetArchInvariants(null);
                planTask.IsArchDimmed = false;
            }
            else if (vertex is PlanGoalVertex goal)
            {
                goal.SetArchImpact(null);
            }
        }
    }

    private string? ResolveActiveEditorRelativePath()
    {
        string raw = _hostBridge.ActiveFilePath;
        if (string.IsNullOrWhiteSpace(raw)) return null;
        return ArchSymbolUtilities.NormalizeRelativePath(raw, _store.WorkspaceRoots());
    }
}
