using System;
using System.Collections.Generic;
using System.Linq;
using WonderBuild.Presentation.Architecture.Graph;
using WonderBuild.Presentation.Staging.ViewModels.Graph;

namespace WonderBuild.Presentation.Architecture;

/// <summary>One jump card to build: where it leads, its side and row, the steps it serves and their edges, and its spot.</summary>
internal sealed class ArchJumpCard(IArchPositionedVertex far, bool over, bool isError, double rowY, string glyph, bool anchorIsSource)
{
    public IArchPositionedVertex Far { get; } = far;
    public bool Over { get; } = over;
    public bool IsError { get; } = isError;
    public double RowY { get; } = rowY;

    /// <summary>The arrow: → on, ↩ back, ← in from a room.</summary>
    public string Glyph { get; } = glyph;

    /// <summary>The card's edges go from its steps to the far end (true) or come from it.</summary>
    public bool AnchorIsSource { get; } = anchorIsSource;

    public List<ArchStepVertex> Anchors { get; } = new();
    public List<(StagingEdge Edge, ArchStepVertex Anchor)> Edges { get; } = new();
    public double X { get; set; }
    public double Y { get; set; }
}

/// <summary>
/// Which edges become jumps and where their cards go. An edge whose straight line runs through another card, or that is
/// longer than <see cref="MaxEdgeLength"/> (<see cref="MaxClearRowEdgeLength"/> for a clear one along its row), is a candidate; the main path and the run-on between wrapped rows never are.
/// The few that untangle most get cards (at most <see cref="MaxJumpCards"/>; edges sharing a card count once), each beside
/// its steps on the clearer side, side by side with the other cards of its row.
/// </summary>
internal static class ArchJumpPlanner
{
    /// <summary>The most jump cards a view shows: the edges that untangle most become jumps, the rest stay edges.</summary>
    internal const int MaxJumpCards = 2;

    /// <summary>An edge longer than this (centre to centre, about two and a half columns) becomes a jump.</summary>
    internal const double MaxEdgeLength = 2.5 * (ArchLevel1Layout.StepCardWidth + 80);

    /// <summary>
    /// An edge that runs through no card and stays in its row (both ends at about the same height) becomes a jump only
    /// past this length (about five columns): a clear straight line along a row reads easily even when long.
    /// </summary>
    internal const double MaxClearRowEdgeLength = 2 * MaxEdgeLength;

    /// <summary>Steps of one row this close (centre to centre, about one and a half columns) share a jump card to the same place.</summary>
    internal const double MergeDistance = 1.5 * (ArchLevel1Layout.StepCardWidth + 80);

    // A jump card sits this far from its step (clear of the step's edges), and this far from the next jump card in its row.
    private const double JumpGap = 72, JumpRowGap = 14;

    private const double W = ArchRoomLinkVertex.JumpWidth;
    private static double H => ArchRoomLinkVertex.JumpHeight;

    private sealed record Candidate(StagingEdge Edge, ArchStepVertex Anchor, IArchPositionedVertex Far, bool AnchorIsSource, string Glyph, double Score);

    /// <summary>The jump cards for the placed cards and their edges, in the order they were placed; empty for none.</summary>
    public static IReadOnlyList<ArchJumpCard> Plan(IReadOnlyList<IArchPositionedVertex> placed, IReadOnlyList<StagingEdge> edges)
    {
        var steps = placed.OfType<ArchStepVertex>().ToList();
        var rects = placed.ToDictionary<IArchPositionedVertex, IStagingVertex, ArchCanvasRect>(v => v, ArchCanvasGeometry.RectOf, ReferenceEqualityComparer.Instance);
        var candidates = Candidates(steps, rects, edges);
        if (candidates.Count == 0) return Array.Empty<ArchJumpCard>();

        var stepRects = steps.Select(s => rects[s]).ToList();
        var lines = edges
            .Where(e => rects.ContainsKey(e.Source) && rects.ContainsKey(e.Target))
            .Select(e => (Edge: e, From: rects[e.Source], To: rects[e.Target]))
            .ToList();
        // Which side of its step a jump card goes: the usual one, unless the other side is clearer (fewer cards in the
        // band from the step to the card, fewer edges running through it), so it does not sit on another edge.
        double Clutter(ArchStepVertex anchor, bool over, StagingEdge own)
        {
            var a = rects[anchor];
            double top = over ? a.Y - H - JumpGap : a.Y + a.H;
            var band = new ArchCanvasRect(a.CX - W / 2, top, W, H + JumpGap);
            int cards = rects.Count(kv => !ReferenceEquals(kv.Key, anchor) && kv.Value.Overlaps(band));
            int crossing = lines.Count(l => !ReferenceEquals(l.Edge, own) && ArchCanvasGeometry.SegmentCrosses(l.From.CX, l.From.CY, l.To.CX, l.To.CY, band));
            return 10 * cards + crossing;
        }
        bool GoesOver(Candidate c)
        {
            bool usual = ArchRoomPlacement.LinkGoesOver(rects[c.Anchor], stepRects, isDoor: c.AnchorIsSource);
            return Clutter(c.Anchor, !usual, c.Edge) < Clutter(c.Anchor, usual, c.Edge) ? !usual : usual;
        }

        var cards = Merge(Choose(candidates, rects, GoesOver), rects);
        return Place(cards, rects);
    }

    private static List<Candidate> Candidates(IReadOnlyList<ArchStepVertex> steps, Dictionary<IStagingVertex, ArchCanvasRect> rects, IReadOnlyList<StagingEdge> edges)
    {
        // The edges that close a loop: one of them going down and left is a loop back, not the flow running on.
        var stepEdges = edges.Where(e => e.Kind != StagingEdgeKind.Divergence && e.Source is ArchStepVertex && e.Target is ArchStepVertex).ToList();
        var loopBack = ArchLevel1Layout.LoopClosingEdges(steps, stepEdges);
        var mainPath = MainPathEdges(steps, stepEdges.Where(e => !loopBack.Contains(e)).ToList());

        var candidates = new List<Candidate>();
        foreach (var edge in edges)
        {
            if (edge.Kind == StagingEdgeKind.Divergence) continue;
            if (!rects.TryGetValue(edge.Source, out var from) || !rects.TryGetValue(edge.Target, out var to)) continue;
            // The flow running on from the end of one wrapped row to the start of the next stays an edge, like a line
            // of text running on: it is the reading order, not a side trip (and jump cards should stay few).
            if (edge.Source is ArchStepVertex && edge.Target is ArchStepVertex && !loopBack.Contains(edge) &&
                to.Y - from.Y > ArchLevel1Layout.WrapRowGap && to.X < from.X)
            {
                continue;
            }
            // The step end keeps the edge; the far end gets the jump card's arrow.
            (ArchStepVertex Anchor, IArchPositionedVertex Far, bool AnchorIsSource, string Glyph)? ends = (edge.Source, edge.Target) switch
            {
                (ArchStepVertex s, ArchStepVertex t) => (s, t, true, to.X < from.X ? "↩" : "→"),
                (ArchStepVertex s, ArchRoomLinkVertex { Kind: ArchRoomLinkKind.Door or ArchRoomLinkKind.Ghost } d) => (s, d, true, "→"),
                (ArchRoomLinkVertex { Kind: ArchRoomLinkKind.Door or ArchRoomLinkKind.Ghost } b, ArchStepVertex t) => (t, b, false, "←"),
                _ => null
            };
            if (ends is not { } e) continue;
            // A room card sits beside one step: that edge is the card's own, never a jump (the card would float).
            if (e.Far is ArchRoomLinkVertex { BesideStepId: { } beside } && string.Equals(beside, e.Anchor.NodeId, StringComparison.OrdinalIgnoreCase)) continue;
            // The main path (start to end) is the flow itself: never a jump.
            if (mainPath.Contains(edge)) continue;
            double length = Math.Sqrt(Math.Pow(to.CX - from.CX, 2) + Math.Pow(to.CY - from.CY, 2));
            int crossed = rects.Count(kv => !ReferenceEquals(kv.Key, edge.Source) && !ReferenceEquals(kv.Key, edge.Target) &&
                                            ArchCanvasGeometry.SegmentCrosses(from.CX, from.CY, to.CX, to.CY, kv.Value));
            // An edge that runs through no card along its row is easy to follow: it is a jump only when much longer.
            bool clearInRow = crossed == 0 && Math.Abs(to.CY - from.CY) < ArchLevel1Layout.StepCardHeight;
            if (crossed == 0 && length <= (clearInRow ? MaxClearRowEdgeLength : MaxEdgeLength)) continue;
            // What a jump untangles: every card the line runs through, and its length. Loop-backs and the far hand-overs
            // to a room (or from one) matter least to reading the flow, so they go first; other forward edges count half.
            double untangles = 2.0 * crossed + length / MaxEdgeLength;
            bool minor = loopBack.Contains(edge) || edge.Source is ArchRoomLinkVertex || edge.Target is ArchRoomLinkVertex;
            candidates.Add(new Candidate(edge, e.Anchor, e.Far, e.AnchorIsSource, e.Glyph, untangles * (minor ? 1.0 : 0.5)));
        }
        return candidates;
    }

    // The few that untangle most: at most MaxJumpCards cards (edges sharing a card count once); the rest stay edges. A card
    // is shared only by edges going the same way to the same far end, on the same side of the row, within MergeDistance.
    private static List<(Candidate Candidate, bool Over)> Choose(List<Candidate> candidates, Dictionary<IStagingVertex, ArchCanvasRect> rects,
        Func<Candidate, bool> goesOver)
    {
        var jumps = new List<(Candidate Candidate, bool Over)>();
        var chosenCards = new List<(IStagingVertex Far, double RowY, double Centre, bool Error, bool Over, bool AnchorIsSource)>();
        foreach (var c in candidates.OrderByDescending(c => c.Score))
        {
            double rowY = c.Anchor.SavedY!.Value, centre = rects[c.Anchor].CX;
            bool over = goesOver(c);
            bool shares = chosenCards.Any(k => ReferenceEquals(k.Far, c.Far) && k.Error == c.Edge.IsErrorBranch && k.Over == over &&
                                               k.AnchorIsSource == c.AnchorIsSource &&
                                               Math.Abs(k.RowY - rowY) < 1 && Math.Abs(k.Centre - centre) <= MergeDistance);
            if (!shares && chosenCards.Count >= MaxJumpCards) continue;
            if (!shares) chosenCards.Add((c.Far, rowY, centre, c.Edge.IsErrorBranch, over, c.AnchorIsSource));
            jumps.Add((c, over));
        }
        return jumps;
    }

    // One card per far end, branch and side of a row, shared by the steps of that row within MergeDistance of each other
    // (two neighbours handing over to the same door get one card between them, each with its short edge).
    private static List<ArchJumpCard> Merge(List<(Candidate Candidate, bool Over)> jumps, Dictionary<IStagingVertex, ArchCanvasRect> rects)
    {
        var cards = new List<ArchJumpCard>();
        foreach (var (j, over) in jumps)
        {
            double rowY = j.Anchor.SavedY!.Value, centre = rects[j.Anchor].CX;
            var card = cards.FirstOrDefault(c => ReferenceEquals(c.Far, j.Far) && c.Over == over && c.IsError == j.Edge.IsErrorBranch &&
                                                 c.AnchorIsSource == j.AnchorIsSource &&
                                                 Math.Abs(c.RowY - rowY) < 1 && c.Anchors.Any(a => Math.Abs(rects[a].CX - centre) <= MergeDistance));
            if (card == null)
            {
                card = new ArchJumpCard(j.Far, over, j.Edge.IsErrorBranch, rowY, j.Glyph, j.AnchorIsSource);
                cards.Add(card);
            }
            if (!card.Anchors.Contains(j.Anchor)) card.Anchors.Add(j.Anchor);
            card.Edges.Add((j.Edge, j.Anchor));
        }
        return cards;
    }

    // Each card is centred on its steps; cards on one side of a row are put side by side (left to right in the order of
    // where they lead), so no short edge runs through a neighbouring card; a group of them stays centred on its steps.
    private static List<ArchJumpCard> Place(List<ArchJumpCard> cards, Dictionary<IStagingVertex, ArchCanvasRect> rects)
    {
        var occupied = rects.Values.ToList();
        var placed = new List<ArchJumpCard>(cards.Count);
        foreach (var row in cards.GroupBy(c => (c.RowY, c.Over)))
        {
            var ordered = row
                .Select(c => (Card: c, Want: c.Anchors.Average(a => rects[a].CX)))
                .OrderBy(x => x.Want).ThenBy(x => rects[x.Card.Far].CX)
                .ToList();
            var lefts = new double[ordered.Count];
            for (int i = 0; i < ordered.Count; i++)
            {
                lefts[i] = ordered[i].Want - W / 2;
                if (i > 0) lefts[i] = Math.Max(lefts[i], lefts[i - 1] + W + JumpRowGap);
            }
            // Cards pushed into a run: centre the run on what it wanted.
            for (int i = 0; i < ordered.Count;)
            {
                int j = i;
                while (j + 1 < ordered.Count && lefts[j + 1] - lefts[j] <= W + JumpRowGap + 0.5) j++;
                double shift = Enumerable.Range(i, j - i + 1).Average(k => ordered[k].Want - W / 2 - lefts[k]);
                for (int k = i; k <= j; k++) lefts[k] += shift;
                i = j + 1;
            }

            for (int i = 0; i < ordered.Count; i++)
            {
                var card = ordered[i].Card;
                double y = row.Key.Over
                    ? card.Anchors.Min(a => a.SavedY!.Value) - H - JumpGap
                    : card.Anchors.Max(a => a.SavedY!.Value + ArchLevel1Layout.HeightOf(a)) + JumpGap;
                (card.X, card.Y) = Free(occupied, lefts[i], y, row.Key.Over);
                placed.Add(card);
            }
        }
        return placed;
    }

    // A taken spot: first beside it (right, then left, up to three cards away), so the short edge stays short and does not
    // run through the card that took the spot; only then one row further out.
    private static readonly int[] SideSteps = { 0, 1, -1, 2, -2, 3, -3 };

    private static (double X, double Y) Free(List<ArchCanvasRect> occupied, double x, double y, bool upward)
    {
        double step = W + JumpRowGap, rowStep = H + ArchRoomPlacement.StackGap;
        for (int level = 0; level < 20; level++)
        {
            double ly = y + (upward ? -level : level) * rowStep;
            foreach (int k in SideSteps)
            {
                if (IsFree(occupied, x + k * step, ly)) return Take(occupied, x + k * step, ly);
            }
        }
        return Take(occupied, x, y);
    }

    private static bool IsFree(List<ArchCanvasRect> occupied, double x, double y) =>
        !occupied.Any(o => x < o.X + o.W && o.X < x + W && y < o.Y + o.H && o.Y < y + H);

    private static (double X, double Y) Take(List<ArchCanvasRect> occupied, double x, double y)
    {
        occupied.Add(new ArchCanvasRect(x, y, W, H));
        return (Math.Round(x, 1), Math.Round(y, 1));
    }

    /// <summary>
    /// The main path of the drawn flow: the longest chain of calls from where it starts (<see cref="ArchLevel1Layout.FlowEntry{T}"/>:
    /// the marked start, or the step nothing leads to that reaches the most) to where it ends (the step farthest along the calls), over edges that do not close a loop.
    /// </summary>
    private static HashSet<StagingEdge> MainPathEdges(IReadOnlyList<ArchStepVertex> steps, IReadOnlyList<StagingEdge> edges)
    {
        var path = new HashSet<StagingEdge>(ReferenceEqualityComparer.Instance);
        var outgoing = steps.ToDictionary<ArchStepVertex, IStagingVertex, List<StagingEdge>>(s => s, _ => new List<StagingEdge>(), ReferenceEqualityComparer.Instance);
        var incoming = new HashSet<IStagingVertex>(ReferenceEqualityComparer.Instance);
        foreach (var e in edges)
        {
            if (!outgoing.TryGetValue(e.Source, out var list) || !outgoing.ContainsKey(e.Target) || ReferenceEquals(e.Source, e.Target)) continue;
            list.Add(e);
            incoming.Add(e.Target);
        }
        var ordered = steps.OrderBy(s => s.SavedY).ThenBy(s => s.SavedX).Cast<IStagingVertex>().ToList();
        var entry = ArchLevel1Layout.FlowEntry(ordered, v => outgoing[v].Select(e => e.Target), v => !incoming.Contains(v));
        if (entry == null) return path;

        // Farthest along: the longest chain from the entry (the edges left form no loop).
        var depth = new Dictionary<IStagingVertex, int>(ReferenceEqualityComparer.Instance) { [entry] = 0 };
        // Depths settle within one pass per step on a loop-free graph; the bound only guards a loop left in by mistake.
        for (int pass = 0; pass <= steps.Count; pass++)
        {
            bool changed = false;
            foreach (var (v, d) in depth.ToList())
            {
                foreach (var e in outgoing[v])
                {
                    if (depth.TryGetValue(e.Target, out int t) && t >= d + 1) continue;
                    depth[e.Target] = d + 1;
                    changed = true;
                }
            }
            if (!changed) break;
        }
        var end = depth.OrderByDescending(kv => kv.Value).First().Key;

        // The longest chain from the entry to that end: the flow through the most steps (a shortcut is a side connection).
        for (var v = end; depth[v] > 0;)
        {
            var by = edges.FirstOrDefault(e => ReferenceEquals(e.Target, v) && depth.TryGetValue(e.Source, out int d) && d == depth[v] - 1);
            if (by == null) break;
            path.Add(by);
            v = by.Source;
        }
        return path;
    }
}
