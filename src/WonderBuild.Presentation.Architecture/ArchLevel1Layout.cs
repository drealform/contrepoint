using System;
using System.Collections.Generic;
using System.Linq;
using WonderBuild.Presentation.Architecture.Graph;
using WonderBuild.Presentation.Staging.Common;
using WonderBuild.Presentation.Staging.ViewModels.Graph;

namespace WonderBuild.Presentation.Architecture;

/// <summary>
/// Calculated positions of a Level 1 flow, left to right, with the calculator the canvas Sort uses. Cards are laid out
/// at their drawn size; a gap between two columns is widened only as far as the labels of the edges crossing it need
/// ("Encounter lost"), so an unlabelled chain stays compact. Unmapped-call (divergence) edges do not shape the layout.
/// </summary>
internal static class ArchLevel1Layout
{
    /// <summary>
    /// The layout rules' version, stamped on a flow (<see cref="WonderBuild.Architecture.ArchLevel1Graph.LayoutVersion"/>)
    /// whenever its steps get calculated positions. Raise it when a change should re-lay out flows saved before it.
    /// 1: cards at their drawn size, gaps widened only for edge labels.
    /// </summary>
    public const int Version = 1;

    // Nominal slim-card sizes (both shells draw cards about this size).
    public const double StepCardWidth = 270, StepCardHeight = 66;
    public const double PortalCardWidth = 250, PortalCardHeight = 46;

    // Extra space between cards stacked in one column (labels sit on the mostly horizontal edges, not between rows).
    private const double RowRoom = 16;

    // A label pill: ~5.6 px per character at the label font, text capped at 205 px (WPF MaxWidth; Godot trims at 34
    // characters), 10 px padding, and clear space on both sides so the pill does not touch the cards.
    private const double LabelCharWidth = 5.6, LabelMaxTextWidth = 205, LabelPillPadding = 10, LabelClearance = 32;

    /// <summary>Vertical space between two flow lanes.</summary>
    public const double LaneGap = 90;

    /// <summary>The most columns one row of a flow holds; a longer flow wraps into balanced rows, read like lines of text.</summary>
    public const int MaxColumnsPerRow = 8;

    /// <summary>
    /// Vertical space between the rows of a wrapped flow: the band the edges from one row to the next run through, with
    /// room for their labels (door and back-link cards go on the outer side of a wrapped flow's rows, not here).
    /// </summary>
    public const double WrapRowGap = 240;

    /// <summary>
    /// Like <see cref="Calculate(StagingGraph)"/>, but a graph whose steps belong to two or more flows
    /// (<paramref name="laneOf"/>, in <paramref name="laneOrder"/>; steps in no flow last) is laid out as lanes: each flow
    /// on its own, left to right, the lanes stacked top to bottom <see cref="LaneGap"/> apart and left-aligned. Edges
    /// between flows do not shape it, so a flow reads as one band instead of being pulled across the others. A portal
    /// goes in the lane of the step it is linked to.
    /// </summary>
    public static IReadOnlyDictionary<IStagingVertex, VertexLayoutSlot> Calculate(
        StagingGraph graph, Func<ArchStepVertex, string?> laneOf, IReadOnlyList<string> laneOrder)
    {
        var lanes = Lanes(graph, laneOf, laneOrder);
        if (lanes.Count < 2) return Calculate(graph);

        var result = new Dictionary<IStagingVertex, VertexLayoutSlot>();
        double top = 0;
        foreach (var lane in lanes)
        {
            var slots = CalculateSubset(graph, lane);
            if (slots.Count == 0) continue;
            double minX = slots.Values.Min(s => s.X), minY = slots.Values.Min(s => s.Y);
            double bottom = top;
            foreach (var (vertex, slot) in slots)
            {
                var moved = slot with { X = Math.Round(slot.X - minX, 1), Y = Math.Round(slot.Y - minY + top, 1) };
                result[vertex] = moved;
                bottom = Math.Max(bottom, moved.Y + HeightOf(vertex));
            }
            top = bottom + LaneGap;
        }
        return result;
    }

    /// <summary>
    /// <paramref name="members"/> (steps, with the portals linked to them) laid out on their own, the edges among them
    /// only; positions start at the calculator's origin.
    /// </summary>
    public static IReadOnlyDictionary<IStagingVertex, VertexLayoutSlot> CalculateSubset(StagingGraph graph, IReadOnlyCollection<IStagingVertex> members)
    {
        var set = new HashSet<IStagingVertex>(members, ReferenceEqualityComparer.Instance);
        // Portals follow their step.
        foreach (var e in graph.Edges)
        {
            if (e.Source is ArchPortalVertex sp && set.Contains(e.Target)) set.Add(sp);
            if (e.Target is ArchPortalVertex tp && set.Contains(e.Source)) set.Add(tp);
        }
        var sub = new StagingGraph();
        foreach (var v in graph.Vertices.Where(set.Contains)) sub.AddVertex(v);
        foreach (var e in graph.Edges.OfType<StagingEdge>().Where(e => set.Contains(e.Source) && set.Contains(e.Target))) sub.AddEdge(e);
        return Calculate(sub);
    }

    /// <summary>The lanes' steps, in lane order; one lane when fewer than two flows are drawn.</summary>
    internal static IReadOnlyList<IReadOnlyList<IStagingVertex>> Lanes(
        StagingGraph graph, Func<ArchStepVertex, string?> laneOf, IReadOnlyList<string> laneOrder)
    {
        var byLane = graph.Vertices.OfType<ArchStepVertex>()
            .GroupBy(s => laneOf(s) ?? string.Empty, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => (IReadOnlyList<IStagingVertex>)g.Cast<IStagingVertex>().ToList(), StringComparer.OrdinalIgnoreCase);
        if (byLane.Count(kv => kv.Key.Length > 0) < 2) return new[] { (IReadOnlyList<IStagingVertex>)graph.Vertices.OfType<ArchStepVertex>().Cast<IStagingVertex>().ToList() };

        var ordered = laneOrder.Where(byLane.ContainsKey).Select(id => byLane[id]).ToList();
        ordered.AddRange(byLane.Where(kv => kv.Key.Length > 0 && !laneOrder.Contains(kv.Key, StringComparer.OrdinalIgnoreCase)).Select(kv => kv.Value));
        if (byLane.TryGetValue(string.Empty, out var none)) ordered.Add(none);
        return ordered;
    }

    /// <summary>The height a vertex is laid out at (its card, expanded details included).</summary>
    internal static double HeightOf(IStagingVertex v) =>
        v is ArchPortalVertex ? PortalCardHeight : StepCardHeight + ArchCardDetails.ExtraHeight(v);

    public static IReadOnlyDictionary<IStagingVertex, VertexLayoutSlot> Calculate(StagingGraph graph)
    {
        var flow = new StagingGraph();
        foreach (var v in graph.Vertices) flow.AddVertex(v);
        var edges = graph.Edges.OfType<StagingEdge>().Where(e => e.Kind != StagingEdgeKind.Divergence).ToList();
        // The calculator puts each card one column right of every card leading to it, which a loop never satisfies: its
        // steps would be pushed right until a cap. The edges that close a loop ("next round") are left out of the layout
        // (they are still drawn), so the flow reads left to right from where it starts.
        var loopBack = LoopClosingEdges(graph.Vertices, edges);
        foreach (var e in edges.Where(e => !loopBack.Contains(e))) flow.AddEdge(e);

        // An expanded card is laid out at its expanded height, so its details do not run under the card below.
        var slots = StagingDagLayoutCalculator.CalculateLayout(
            flow,
            v => v is ArchPortalVertex
                ? (PortalCardWidth, PortalCardHeight + RowRoom)
                : (StepCardWidth, StepCardHeight + RowRoom + ArchCardDetails.ExtraHeight(v)),
            StagingLayoutOrientation.LeftToRight).Slots;
        var flowEdges = flow.Edges.OfType<StagingEdge>().ToList();
        return WrapLongFlow(MainRowLayout(slots, flowEdges) ?? WidenLabelledGaps(slots, flowEdges));
    }

    // The main-row layout: side cards' vertical step from the row (a row of back links fits above it and of doors
    // below), and the room each side card gets beside its neighbours on its own row.
    private const double SideRowGap = 130, SideCardGap = 60;

    /// <summary>
    /// Where a drawn flow starts, out of <paramref name="ordered"/> (top-left first), among the steps nothing leads to:
    /// the one marked as its start (<see cref="ArchStepVertex.IsStart"/>) when it leads somewhere, else the one that
    /// reaches the most steps. A step with no edges to the others is never picked over one that leads somewhere. Null for none.
    /// </summary>
    internal static T? FlowEntry<T>(IReadOnlyList<T> ordered, Func<T, IEnumerable<T>> successors, Func<T, bool> hasNoCaller) where T : class
    {
        var sources = ordered.Where(hasNoCaller).ToList();
        if (sources.Count == 0) return null;
        // Most reached first; among equals the marked start, then the first in order.
        return sources
            .Select((v, i) => (Step: v, Order: i, Reach: Reachable(v, successors).Count, Marked: v is ArchStepVertex { IsStart: true }))
            .OrderByDescending(x => x.Marked && x.Reach > 1)
            .ThenByDescending(x => x.Reach)
            .ThenByDescending(x => x.Marked)
            .ThenBy(x => x.Order)
            .First().Step;
    }

    /// <summary>The steps <paramref name="from"/> reaches along <paramref name="successors"/>, itself included.</summary>
    internal static HashSet<T> Reachable<T>(T from, Func<T, IEnumerable<T>> successors) where T : class
    {
        var seen = new HashSet<T>(ReferenceEqualityComparer.Instance) { from };
        var queue = new Queue<T>();
        queue.Enqueue(from);
        while (queue.Count > 0)
        {
            foreach (var next in successors(queue.Dequeue()))
            {
                if (seen.Add(next)) queue.Enqueue(next);
            }
        }
        return seen;
    }

    /// <summary>
    /// A flow read along its main path: the shortest chain of calls from where the flow starts (<see cref="FlowEntry{T}"/>)
    /// to the farthest step it reaches is one row, left to right; every other step sits above or below that row, centred
    /// between the main-row steps it comes from and leads to (a check the row skips with a direct call, a detour; a step
    /// with no edge to the row sits beside it). Groups of side steps alternate above and below, and move one row further
    /// out when the near row is taken. Gaps on the row widen for edge labels and for the side steps between them. Null
    /// when every step is on the main path (the calculator's layout is kept) or the start leads nowhere.
    /// </summary>
    internal static Dictionary<IStagingVertex, VertexLayoutSlot>? MainRowLayout(
        IReadOnlyDictionary<IStagingVertex, VertexLayoutSlot> slots, IReadOnlyList<StagingEdge> edges)
    {
        var steps = slots.Keys.Where(v => v is not ArchPortalVertex).ToList();
        if (steps.Count < 4) return null;
        var isStep = new HashSet<IStagingVertex>(steps, ReferenceEqualityComparer.Instance);
        var succ = new Dictionary<IStagingVertex, List<IStagingVertex>>(ReferenceEqualityComparer.Instance);
        var pred = new Dictionary<IStagingVertex, List<IStagingVertex>>(ReferenceEqualityComparer.Instance);
        foreach (var v in steps) { succ[v] = new(); pred[v] = new(); }
        foreach (var e in edges)
        {
            if (!isStep.Contains(e.Source) || !isStep.Contains(e.Target) || ReferenceEquals(e.Source, e.Target)) continue;
            succ[e.Source].Add(e.Target);
            pred[e.Target].Add(e.Source);
        }

        // Topological order: the calculator's columns (every edge left here goes to a later column).
        var topo = steps.OrderBy(v => slots[v].Layer).ThenBy(v => slots[v].Y).ToList();
        var entry = FlowEntry(topo, v => succ[v], v => pred[v].Count == 0);
        if (entry == null) return null;
        // The end: the step farthest along that the start reaches (a step it cannot reach is never on its row).
        var reached = Reachable(entry, v => succ[v]);
        int lastLayer = reached.Max(v => slots[v].Layer);
        var end = reached.Where(v => slots[v].Layer == lastLayer).OrderBy(v => Math.Abs(slots[v].Y - slots[entry].Y)).First();
        if (ReferenceEquals(end, entry)) return null;

        // The main row: the shortest chain of calls from the start to the end.
        var cameFrom = new Dictionary<IStagingVertex, IStagingVertex?>(ReferenceEqualityComparer.Instance) { [entry] = null };
        var queue = new Queue<IStagingVertex>();
        queue.Enqueue(entry);
        while (queue.Count > 0 && !cameFrom.ContainsKey(end))
        {
            var v = queue.Dequeue();
            foreach (var q in succ[v])
            {
                if (cameFrom.ContainsKey(q)) continue;
                cameFrom[q] = v;
                queue.Enqueue(q);
            }
        }
        if (!cameFrom.ContainsKey(end)) return null;
        var row = new List<IStagingVertex>();
        for (IStagingVertex? v = end; v != null; v = cameFrom[v]) row.Add(v);
        row.Reverse();
        if (row.Count == steps.Count) return null;
        var rowIndex = new Dictionary<IStagingVertex, int>(ReferenceEqualityComparer.Instance);
        for (int i = 0; i < row.Count; i++) rowIndex[row[i]] = i;

        // Each side step's place along the row: after the last row step it comes from, before the first it leads to.
        var after = new Dictionary<IStagingVertex, int>(ReferenceEqualityComparer.Instance);
        var before = new Dictionary<IStagingVertex, int>(ReferenceEqualityComparer.Instance);
        foreach (var v in topo)
        {
            after[v] = rowIndex.TryGetValue(v, out int i) ? i : pred[v].Select(p => after[p]).DefaultIfEmpty(-1).Max();
        }
        foreach (var v in Enumerable.Reverse(topo))
        {
            before[v] = rowIndex.TryGetValue(v, out int i) ? i : succ[v].Select(q => before[q]).DefaultIfEmpty(row.Count).Min();
        }
        // A side step that leads nowhere further along the row (a dead end, or a step that only comes back to where it
        // was called from) sits on its own right after the row step it comes from, not spread out towards the row's end:
        // its edges there stay short. Two of them after one step go one above the row and one below.
        bool DeadEnd(IStagingVertex v) => before[v] >= row.Count && after[v] >= 0 && after[v] < row.Count - 1;
        var groups = topo.Where(v => !rowIndex.ContainsKey(v))
            .Select((v, i) => (Step: v, Own: DeadEnd(v) ? i : -1))
            .GroupBy(x => (After: after[x.Step], Before: x.Own >= 0 ? after[x.Step] + 1 : Math.Max(before[x.Step], after[x.Step] + 1), x.Own))
            .Select(g => (g.Key.After, g.Key.Before, Steps: Detached(g.Key.After, g.Key.Before) ? ByChain(g.Select(x => x.Step).ToList()) : g.Select(x => x.Step).ToList()))
            .OrderBy(g => g.After).ThenBy(g => g.Before)
            .ToList();

        // A group no row step leads to or from (steps on their own, or a chain beside the flow): its linked steps side by
        // side, a chain after another, so an edge among them never runs past an unrelated card.
        bool Detached(int lo, int hi) => lo < 0 && hi >= row.Count;
        List<IStagingVertex> ByChain(List<IStagingVertex> group)
        {
            var inGroup = new HashSet<IStagingVertex>(group, ReferenceEqualityComparer.Instance);
            var ordered = new List<IStagingVertex>();
            var seen = new HashSet<IStagingVertex>(ReferenceEqualityComparer.Instance);
            foreach (var first in group)
            {
                if (seen.Contains(first)) continue;
                var chain = Reachable<IStagingVertex>(first, v => succ[v].Concat(pred[v]).Where(inGroup.Contains));
                // In the group's own order (columns, then height): a chain reads left to right.
                foreach (var v in group.Where(chain.Contains)) { seen.Add(v); ordered.Add(v); }
            }
            return ordered;
        }

        // Gaps on the row: the calculator's gap, widened for the labels of edges between neighbours on the row.
        const double w = StepCardWidth;
        var gaps = Enumerable.Repeat(StagingDagLayoutCalculator.LeftToRightLayerGap, Math.Max(0, row.Count - 1)).ToArray();
        foreach (var e in edges)
        {
            if (string.IsNullOrWhiteSpace(e.ConditionLabel) || !rowIndex.TryGetValue(e.Source, out int a) || !rowIndex.TryGetValue(e.Target, out int b)) continue;
            int lo = Math.Min(a, b), hi = Math.Max(a, b);
            if (lo == hi) continue;
            double room = (LabelWidth(e.ConditionLabel) + LabelClearance) / (hi - lo);
            for (int g = lo; g < hi; g++) gaps[g] = Math.Max(gaps[g], room);
        }
        double Centre(int i) => w / 2 + Enumerable.Range(0, i).Sum(g => w + gaps[g]);
        // From a side group's row step to its first card, card to card, and its last card to the next row step: centre
        // to centre. Two cards of the group side by side with a labelled edge between them leave room for the label.
        double[] Intervals(List<IStagingVertex> group)
        {
            var intervals = new double[group.Count + 1];
            for (int k = 0; k <= group.Count; k++)
            {
                double gap = SideCardGap;
                if (k > 0 && k < group.Count)
                {
                    foreach (var e in edges)
                    {
                        bool between = (ReferenceEquals(e.Source, group[k - 1]) && ReferenceEquals(e.Target, group[k])) ||
                                       (ReferenceEquals(e.Source, group[k]) && ReferenceEquals(e.Target, group[k - 1]));
                        if (between && !string.IsNullOrWhiteSpace(e.ConditionLabel)) gap = Math.Max(gap, LabelWidth(e.ConditionLabel) + LabelClearance);
                    }
                }
                intervals[k] = w + gap;
            }
            return intervals;
        }
        // Side steps between two row steps get room beside each other: the row spreads where they need it.
        foreach (var (lo, hi, group) in groups.Where(g => g.After >= 0 && g.Before < row.Count))
        {
            double need = Intervals(group).Sum(), span = Centre(hi) - Centre(lo);
            if (span >= need) continue;
            double extra = (need - span) / (hi - lo);
            for (int g = lo; g < hi; g++) gaps[g] += extra;
        }

        var result = new Dictionary<IStagingVertex, VertexLayoutSlot>(ReferenceEqualityComparer.Instance);
        for (int i = 0; i < row.Count; i++)
        {
            result[row[i]] = slots[row[i]] with { Layer = i, OrderInLayer = 0, X = Math.Round(Centre(i) - w / 2, 1), Y = 0 };
        }

        // Side rows, out from the main row: above (negative levels) and below, alternating; one further out when taken.
        double rowHeight = steps.Max(HeightOf);
        var taken = new Dictionary<int, List<(double L, double R)>>();
        bool startAbove = true;
        foreach (var (lo, hi, group) in groups)
        {
            var intervals = Intervals(group);
            double need = intervals.Sum();
            double from = lo < 0 ? Centre(0) - need : Centre(lo);
            double to = hi >= row.Count ? Centre(row.Count - 1) + need : Centre(hi);
            // A detached group is packed from the row's start, not spread over the whole row: its cards stay neighbours.
            if (Detached(lo, hi)) (from, to) = (Centre(0) - intervals[0], Centre(0) - intervals[0] + need);
            // Spread over the span in proportion to what each interval needs (a labelled one keeps its label's room).
            var centres = Enumerable.Range(1, group.Count).Select(j => from + intervals.Take(j).Sum() * (to - from) / need).ToList();
            double left = centres[0] - w / 2 - SideCardGap / 2, right = centres[^1] + w / 2 + SideCardGap / 2;
            int level = 0;
            for (int distance = 1; level == 0; distance++)
            {
                foreach (int candidate in startAbove ? new[] { -distance, distance } : new[] { distance, -distance })
                {
                    var used = taken.TryGetValue(candidate, out var list) ? list : null;
                    if (used != null && used.Any(u => left < u.R && u.L < right)) continue;
                    level = candidate;
                    break;
                }
            }
            if (!taken.ContainsKey(level)) taken[level] = new();
            taken[level].Add((left, right));
            startAbove = level > 0;
            int layer = Math.Clamp(lo, 0, row.Count - 1);
            for (int j = 0; j < group.Count; j++)
            {
                result[group[j]] = slots[group[j]] with
                {
                    Layer = layer,
                    OrderInLayer = j + 1,
                    X = Math.Round(centres[j] - w / 2, 1),
                    Y = Math.Round(level * (rowHeight + SideRowGap), 1)
                };
            }
        }

        // A portal keeps its place beside its step: over it for a link in, under it for a link out. Several at one step
        // stand side by side in a row centred on it, not on top of each other.
        var portalsAt = new List<(IStagingVertex Portal, VertexLayoutSlot Slot, VertexLayoutSlot Step, bool Incoming)>();
        foreach (var (vertex, slot) in slots.Where(kv => kv.Key is ArchPortalVertex))
        {
            var link = edges.FirstOrDefault(e => (ReferenceEquals(e.Source, vertex) && result.ContainsKey(e.Target)) ||
                                                 (ReferenceEquals(e.Target, vertex) && result.ContainsKey(e.Source)));
            if (link == null)
            {
                result[vertex] = slot;
                continue;
            }
            bool incoming = ReferenceEquals(link.Source, vertex);
            portalsAt.Add((vertex, slot, result[incoming ? link.Target : link.Source], incoming));
        }
        // Which side: a step on a side row above the main row takes its portals above it, one below the row under it (the
        // outer side, never the band between two rows); a main-row step, a link in above and a link out below. A side
        // that a card (or another step's portals) already takes is left for the other; both taken: further out past them.
        var cardsAt = result.Where(kv => kv.Key is not ArchPortalVertex)
            .Select(kv => (X: kv.Value.X, Y: kv.Value.Y, W: w, H: HeightOf(kv.Key)))
            .ToList();
        bool Clear(double x, double y, double width) => !cardsAt.Any(t =>
            x - PortalClearance < t.X + t.W && t.X < x + width + PortalClearance &&
            y - PortalClearance < t.Y + t.H && t.Y < y + PortalCardHeight + PortalClearance);
        foreach (var group in portalsAt.GroupBy(p => (p.Step.X, p.Step.Y, p.Incoming)))
        {
            var list = group.ToList();
            var step = list[0].Step;
            double span = list.Count * PortalCardWidth + (list.Count - 1) * PortalGap;
            double left = step.X + w / 2 - span / 2;
            double over = step.Y - PortalCardHeight - RoomLinkClearance, under = step.Y + HeightOf(step.Vertex) + RoomLinkClearance;
            bool up = step.Y < -0.5 || (Math.Abs(step.Y) <= 0.5 && group.Key.Incoming);
            double y = up ? over : under;
            if (!Clear(left, y, span))
            {
                if (Clear(left, up ? under : over, span))
                {
                    y = up ? under : over;
                }
                else
                {
                    for (int guard = 0; guard < 40 && !Clear(left, y, span); guard++) y += up ? -(PortalCardHeight + PortalClearance) : PortalCardHeight + PortalClearance;
                }
            }
            cardsAt.Add((left, y, span, PortalCardHeight));
            for (int i = 0; i < list.Count; i++)
            {
                result[list[i].Portal] = list[i].Slot with
                {
                    Layer = step.Layer,
                    X = Math.Round(left + i * (PortalCardWidth + PortalGap), 1),
                    Y = Math.Round(y, 1)
                };
            }
        }
        return result;
    }

    // How far a portal sits from its step (room for its edge's arrow, as a room card), and from the next portal of that step.
    private const double RoomLinkClearance = 72, PortalGap = 24;

    // The room a portal row keeps from any other card (its edge and label need it).
    private const double PortalClearance = 30;

    /// <summary>
    /// A flow of more than <see cref="MaxColumnsPerRow"/> columns wrapped into rows of about equal length: each row
    /// starts at the flow's left edge, the next row <see cref="WrapRowGap"/> below the tallest column. Columns keep
    /// their order, so the flow reads left to right, then top to bottom. Shorter flows are returned as they are.
    /// </summary>
    internal static IReadOnlyDictionary<IStagingVertex, VertexLayoutSlot> WrapLongFlow(IReadOnlyDictionary<IStagingVertex, VertexLayoutSlot> slots)
    {
        if (slots.Count == 0) return slots;
        int columns = slots.Values.Max(s => s.Layer) + 1;
        if (columns <= MaxColumnsPerRow) return slots;
        int rows = (columns + MaxColumnsPerRow - 1) / MaxColumnsPerRow;
        int perRow = (columns + rows - 1) / rows;

        double left = slots.Values.Min(s => s.X);
        double top = slots.Values.Min(s => s.Y);
        double height = slots.Max(kv => kv.Value.Y + HeightOf(kv.Key)) - top;
        var rowLeft = new double[rows];
        Array.Fill(rowLeft, double.MaxValue);
        foreach (var s in slots.Values) rowLeft[s.Layer / perRow] = Math.Min(rowLeft[s.Layer / perRow], s.X);

        return slots.ToDictionary(kv => kv.Key, kv =>
        {
            int row = kv.Value.Layer / perRow;
            return kv.Value with
            {
                X = Math.Round(kv.Value.X - rowLeft[row] + left, 1),
                Y = Math.Round(kv.Value.Y + row * (height + WrapRowGap), 1)
            };
        });
    }

    /// <summary>
    /// The edges that close a loop: walking depth first from the cards nothing leads to (in the graph's order, then any
    /// card not reached yet), an edge back to a card still on the walk. Leaving them out makes the rest acyclic.
    /// </summary>
    internal static HashSet<StagingEdge> LoopClosingEdges(IEnumerable<IStagingVertex> vertices, IReadOnlyList<StagingEdge> edges)
    {
        var order = vertices.ToList();
        var outgoing = new Dictionary<IStagingVertex, List<StagingEdge>>(ReferenceEqualityComparer.Instance);
        foreach (var v in order) outgoing.TryAdd(v, new List<StagingEdge>());
        var hasIncoming = new HashSet<IStagingVertex>(ReferenceEqualityComparer.Instance);
        foreach (var e in edges)
        {
            if (!outgoing.TryGetValue(e.Source, out var list) || !outgoing.ContainsKey(e.Target)) continue;
            list.Add(e);
            if (!ReferenceEquals(e.Source, e.Target)) hasIncoming.Add(e.Target);
        }

        var loopBack = new HashSet<StagingEdge>(ReferenceEqualityComparer.Instance);
        var state = new Dictionary<IStagingVertex, int>(ReferenceEqualityComparer.Instance); // 1 on the walk, 2 done
        foreach (var root in order.Where(v => !hasIncoming.Contains(v)).Concat(order))
        {
            if (state.ContainsKey(root)) continue;
            // Iterative walk: a long flow must not overflow the stack.
            var stack = new Stack<(IStagingVertex Vertex, int Next)>();
            stack.Push((root, 0));
            state[root] = 1;
            while (stack.Count > 0)
            {
                var (vertex, next) = stack.Pop();
                var list = outgoing[vertex];
                if (next < list.Count)
                {
                    stack.Push((vertex, next + 1));
                    var edge = list[next];
                    if (!state.TryGetValue(edge.Target, out int s)) { state[edge.Target] = 1; stack.Push((edge.Target, 0)); }
                    else if (s == 1) loopBack.Add(edge);
                    continue;
                }
                state[vertex] = 2;
            }
        }
        return loopBack;
    }

    /// <summary>
    /// Shifts columns right so each gap fits the widest label of the edges crossing it. An edge spanning several
    /// columns shares its label's room across the gaps it crosses. Gaps without labels keep the calculator's gap.
    /// </summary>
    internal static IReadOnlyDictionary<IStagingVertex, VertexLayoutSlot> WidenLabelledGaps(
        IReadOnlyDictionary<IStagingVertex, VertexLayoutSlot> slots,
        IEnumerable<StagingEdge> edges)
    {
        if (slots.Count == 0) return slots;
        int columns = slots.Values.Max(s => s.Layer) + 1;
        if (columns < 2) return slots;

        var left = new double[columns];
        var right = new double[columns];
        Array.Fill(left, double.MaxValue);
        Array.Fill(right, double.MinValue);
        foreach (var s in slots.Values)
        {
            left[s.Layer] = Math.Min(left[s.Layer], s.X);
            right[s.Layer] = Math.Max(right[s.Layer], s.X + s.EstimatedWidth);
        }
        if (left.Any(l => l == double.MaxValue)) return slots; // an empty column: leave the layout as calculated

        var need = new double[columns - 1];
        foreach (var e in edges)
        {
            if (string.IsNullOrWhiteSpace(e.ConditionLabel)) continue;
            if (!slots.TryGetValue(e.Source, out var a) || !slots.TryGetValue(e.Target, out var b)) continue;
            int lo = Math.Min(a.Layer, b.Layer), hi = Math.Max(a.Layer, b.Layer);
            if (lo == hi) continue;
            double room = (LabelWidth(e.ConditionLabel) + LabelClearance) / (hi - lo);
            for (int g = lo; g < hi; g++) need[g] = Math.Max(need[g], room);
        }

        var shift = new double[columns];
        for (int c = 1; c < columns; c++)
        {
            double gap = left[c] - right[c - 1];
            shift[c] = shift[c - 1] + Math.Max(0, need[c - 1] - gap);
        }
        if (shift[columns - 1] <= 0) return slots;

        return slots.ToDictionary(kv => kv.Key, kv => kv.Value with { X = Math.Round(kv.Value.X + shift[kv.Value.Layer], 1) });
    }

    /// <summary>About how wide an edge's label pill is drawn.</summary>
    internal static double LabelWidth(string label) =>
        Math.Min(label.Trim().Length * LabelCharWidth, LabelMaxTextWidth) + LabelPillPadding;
}
