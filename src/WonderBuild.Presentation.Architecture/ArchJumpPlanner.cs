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
/// Which edges become jumps and where their cards go. An edge that, as drawn, runs through another card, or that crosses
/// none but is longer than <see cref="MaxClearEdgeLength"/> (<see cref="MaxClearRowEdgeLength"/> along its row), is a
/// candidate; the main path and the run-on between wrapped rows never are. The few that untangle most get cards (at most
/// <see cref="MaxJumpCards"/>; edges sharing a card count once), each beside its steps on the clearer side, side by side
/// with the other cards of its row, at the nearby spot that sits on the fewest edges.
/// </summary>
internal static class ArchJumpPlanner
{
    /// <summary>The most jump cards a view shows: the edges that untangle most become jumps, the rest stay edges.</summary>
    internal const int MaxJumpCards = 2;

    /// <summary>About two and a half columns (centre to centre): the length a jump's score counts in.</summary>
    internal const double MaxEdgeLength = 2.5 * (ArchLevel1Layout.StepCardWidth + 80);

    /// <summary>
    /// An edge that runs through no card becomes a jump only past this length (centre to centre, about three and a half
    /// columns): a clear curve, even across rows, reads easily.
    /// </summary>
    internal const double MaxClearEdgeLength = 1200;

    /// <summary>
    /// An edge that runs through no card and stays in its row (both ends at about the same height) becomes a jump only
    /// past this length (about five columns): a straight line along a row reads easily even when longer.
    /// </summary>
    internal const double MaxClearRowEdgeLength = 2 * MaxEdgeLength;

    /// <summary>Steps of one row this close (centre to centre, about one and a half columns) share a jump card to the same place.</summary>
    internal const double MergeDistance = 1.5 * (ArchLevel1Layout.StepCardWidth + 80);

    /// <summary>How far <see cref="NudgeTargets"/> moves a step at most, in each direction.</summary>
    internal const double NudgeReach = 120;

    // A nudged step keeps at least this far from every other card.
    private const double NudgeClearance = 24;

    // The tried moves, nearest first: 30 to NudgeReach in steps of 30, along the axes before the diagonals.
    private static readonly (double X, double Y)[] NudgeSteps = Enumerable.Range(1, (int)(NudgeReach / 30))
        .SelectMany(i => new (double X, double Y)[]
        {
            (30 * i, 0), (-30 * i, 0), (0, -30 * i), (0, 30 * i),
            (30 * i, -30 * i), (-30 * i, -30 * i), (30 * i, 30 * i), (-30 * i, 30 * i)
        })
        .ToArray();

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
        // Edges are judged as the canvas draws them: a straight line between centres can clip a card the curve misses.
        var paths = new ArchEdgePathCache();
        var candidates = Candidates(steps, rects, edges, paths);
        if (candidates.Count == 0) return Array.Empty<ArchJumpCard>();

        var stepRects = steps.Select(s => rects[s]).ToList();
        var lines = edges
            .Where(e => rects.ContainsKey(e.Source) && rects.ContainsKey(e.Target))
            .Select(e => (Edge: e, Path: paths.Of(e)))
            .ToList();
        // Which side of its step a jump card goes: the usual one, unless the other side is clearer (fewer cards in the
        // band from the step to the card, fewer edges running through it), so it does not sit on another edge.
        double Clutter(ArchStepVertex anchor, bool over, StagingEdge own)
        {
            var a = rects[anchor];
            double top = over ? a.Y - H - JumpGap : a.Y + a.H;
            var band = new ArchCanvasRect(a.CX - W / 2, top, W, H + JumpGap);
            int cards = rects.Count(kv => !ReferenceEquals(kv.Key, anchor) && kv.Value.Overlaps(band));
            int crossing = lines.Count(l => !ReferenceEquals(l.Edge, own) && ArchCanvasGeometry.PathCrosses(l.Path, band));
            return 10 * cards + crossing;
        }
        bool GoesOver(Candidate c)
        {
            bool usual = ArchRoomPlacement.LinkGoesOver(rects[c.Anchor], stepRects, isDoor: c.AnchorIsSource);
            return Clutter(c.Anchor, !usual, c.Edge) < Clutter(c.Anchor, usual, c.Edge) ? !usual : usual;
        }

        var cards = Merge(Choose(candidates, rects, GoesOver), rects);
        // The edges that stay drawn: a jump card should not sit on one (the long edges it replaces are gone).
        var replaced = new HashSet<StagingEdge>(cards.SelectMany(c => c.Edges.Select(x => x.Edge)), ReferenceEqualityComparer.Instance);
        return Place(cards, rects, lines.Where(l => !replaced.Contains(l.Edge)).Select(l => l.Path).ToList());
    }

    /// <summary>
    /// Moves each crossing-only jump's far step a little (at most <see cref="NudgeReach"/>) when that turns the jump
    /// back into an edge, returning the moved step coordinates to persist. Long jumps keep their steps where the layout
    /// put them. A move is taken only when the step lands on no card, its own edges cross no more cards, it covers no
    /// more edges, and total jump candidates strictly decrease with none targeting the moved step.
    /// </summary>
    public static Dictionary<string, (double X, double Y)> NudgeTargets(
        IReadOnlyList<IArchPositionedVertex> placed,
        IReadOnlyList<StagingEdge> edges,
        IReadOnlyList<ArchJumpCard> plan)
    {
        var moved = new Dictionary<string, (double X, double Y)>(StringComparer.OrdinalIgnoreCase);
        if (plan.Count == 0) return moved;

        var initialCandidates = FindCandidates(placed, edges);
        var targets = CrossingOnlyTargets(plan, initialCandidates);
        if (targets.Count == 0) return moved;

        var positionedEdges = edges
            .Where(e => e.Source is IArchPositionedVertex { SavedX: not null, SavedY: not null } &&
                        e.Target is IArchPositionedVertex { SavedX: not null, SavedY: not null })
            .ToList();
        int candidateCount = initialCandidates.Count;

        foreach (var far in targets)
        {
            if (TryNudgeTarget(far, placed, edges, positionedEdges, ref candidateCount))
            {
                moved[far.NodeId] = (far.SavedX!.Value, far.SavedY!.Value);
            }
        }

        return moved;
    }

    private static List<Candidate> FindCandidates(IReadOnlyList<IArchPositionedVertex> placed, IReadOnlyList<StagingEdge> edges)
    {
        var steps = placed.OfType<ArchStepVertex>().ToList();
        var rects = placed.ToDictionary<IArchPositionedVertex, IStagingVertex, ArchCanvasRect>(v => v, ArchCanvasGeometry.RectOf, ReferenceEqualityComparer.Instance);
        return Candidates(steps, rects, edges, new ArchEdgePathCache());
    }

    private static List<ArchStepVertex> CrossingOnlyTargets(IReadOnlyList<ArchJumpCard> plan, List<Candidate> candidates)
    {
        var hasLongJump = new HashSet<IStagingVertex>(ReferenceEqualityComparer.Instance);
        foreach (var c in candidates)
        {
            if (c.Far is ArchStepVertex && IsLong(
                    ArchCanvasGeometry.RectOf((IArchPositionedVertex)c.Edge.Source),
                    ArchCanvasGeometry.RectOf((IArchPositionedVertex)c.Edge.Target)))
            {
                hasLongJump.Add(c.Far);
            }
        }

        var targets = new List<ArchStepVertex>();
        var seen = new HashSet<IStagingVertex>(ReferenceEqualityComparer.Instance);
        foreach (var card in plan)
        {
            if (card.Far is ArchStepVertex far && !hasLongJump.Contains(far) && seen.Add(far))
            {
                targets.Add(far);
            }
        }
        return targets;
    }

    private static bool TryNudgeTarget(
        ArchStepVertex far,
        IReadOnlyList<IArchPositionedVertex> placed,
        IReadOnlyList<StagingEdge> allEdges,
        List<StagingEdge> positionedEdges,
        ref int candidateCount)
    {
        var own = new List<StagingEdge>();
        var otherPaths = new List<ArchEdgePath>();
        for (int i = 0; i < positionedEdges.Count; i++)
        {
            var e = positionedEdges[i];
            if (ReferenceEquals(e.Source, far) || ReferenceEquals(e.Target, far)) own.Add(e);
            else otherPaths.Add(ArchEdgePath.Of(e));
        }

        var otherRects = new List<(IArchPositionedVertex Vertex, ArchCanvasRect Rect)>(placed.Count);
        for (int i = 0; i < placed.Count; i++)
        {
            var v = placed[i];
            if (!ReferenceEquals(v, far)) otherRects.Add((v, ArchCanvasGeometry.RectOf(v)));
        }

        double x0 = far.SavedX!.Value, y0 = far.SavedY!.Value;
        var initialRect = ArchCanvasGeometry.RectOf(far);
        int crossedBefore = CountCrossedCards(own, otherRects);
        int coveredBefore = CountCoveredEdges(otherPaths, initialRect);

        foreach (var (dx, dy) in NudgeSteps)
        {
            far.SavedX = Math.Round(x0 + dx, 1);
            far.SavedY = Math.Round(y0 + dy, 1);
            var candidateRect = ArchCanvasGeometry.RectOf(far);
            if (OverlapsAnyCard(candidateRect, otherRects) ||
                CountCrossedCards(own, otherRects) > crossedBefore ||
                CountCoveredEdges(otherPaths, candidateRect) > coveredBefore)
            {
                continue;
            }

            var candidatesAfter = FindCandidates(placed, allEdges);
            if (candidatesAfter.Count >= candidateCount || candidatesAfter.Any(c => ReferenceEquals(c.Far, far)))
            {
                continue;
            }

            candidateCount = candidatesAfter.Count;
            return true;
        }

        (far.SavedX, far.SavedY) = (x0, y0);
        return false;
    }

    private static bool OverlapsAnyCard(ArchCanvasRect rect, List<(IArchPositionedVertex Vertex, ArchCanvasRect Rect)> otherRects)
    {
        var grown = new ArchCanvasRect(rect.X - NudgeClearance, rect.Y - NudgeClearance, rect.W + 2 * NudgeClearance, rect.H + 2 * NudgeClearance);
        for (int i = 0; i < otherRects.Count; i++)
        {
            if (otherRects[i].Rect.Overlaps(grown)) return true;
        }
        return false;
    }

    private static int CountCrossedCards(List<StagingEdge> own, List<(IArchPositionedVertex Vertex, ArchCanvasRect Rect)> otherRects)
    {
        int total = 0;
        for (int i = 0; i < own.Count; i++)
        {
            var edge = own[i];
            var path = ArchEdgePath.Of(edge);
            for (int j = 0; j < otherRects.Count; j++)
            {
                var entry = otherRects[j];
                if (!ReferenceEquals(entry.Vertex, edge.Source) && !ReferenceEquals(entry.Vertex, edge.Target) &&
                    ArchCanvasGeometry.PathCrosses(path, entry.Rect))
                {
                    total++;
                }
            }
        }
        return total;
    }

    private static int CountCoveredEdges(List<ArchEdgePath> otherPaths, ArchCanvasRect rect)
    {
        int count = 0;
        for (int i = 0; i < otherPaths.Count; i++)
        {
            if (!ArchCanvasGeometry.CardClearOfEdge(otherPaths[i], rect)) count++;
        }
        return count;
    }

    private static List<Candidate> Candidates(IReadOnlyList<ArchStepVertex> steps, Dictionary<IStagingVertex, ArchCanvasRect> rects,
        IReadOnlyList<StagingEdge> edges, ArchEdgePathCache paths)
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
            double length = Length(from, to);
            var path = paths.Of(edge);
            int crossed = rects.Count(kv => !ReferenceEquals(kv.Key, edge.Source) && !ReferenceEquals(kv.Key, edge.Target) &&
                                            ArchCanvasGeometry.PathCrosses(path, kv.Value));
            // An edge that runs through no card is easy to follow: it is a jump only when long (along its row, longer still).
            if (crossed == 0 && !IsLong(from, to)) continue;
            // What a jump untangles: every card the line runs through, and its length. Loop-backs and the far hand-overs
            // to a room (or from one) matter least to reading the flow, so they go first; other forward edges count half.
            double untangles = 2.0 * crossed + length / MaxEdgeLength;
            bool minor = loopBack.Contains(edge) || edge.Source is ArchRoomLinkVertex || edge.Target is ArchRoomLinkVertex;
            candidates.Add(new Candidate(edge, e.Anchor, e.Far, e.AnchorIsSource, e.Glyph, untangles * (minor ? 1.0 : 0.5)));
        }
        return candidates;
    }

    private static double Length(ArchCanvasRect from, ArchCanvasRect to) =>
        Math.Sqrt(Math.Pow(to.CX - from.CX, 2) + Math.Pow(to.CY - from.CY, 2));

    /// <summary>
    /// Whether an edge between these cards is a jump by its length alone: past <see cref="MaxClearEdgeLength"/>, or
    /// <see cref="MaxClearRowEdgeLength"/> when both ends are in one row.
    /// </summary>
    internal static bool IsLong(ArchCanvasRect from, ArchCanvasRect to) =>
        Length(from, to) > (Math.Abs(to.CY - from.CY) < ArchLevel1Layout.StepCardHeight ? MaxClearRowEdgeLength : MaxClearEdgeLength);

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
    private static List<ArchJumpCard> Place(List<ArchJumpCard> cards, Dictionary<IStagingVertex, ArchCanvasRect> rects, List<ArchEdgePath> lines)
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
                (card.X, card.Y) = Free(occupied, lines, lefts[i], y, row.Key.Over);
                placed.Add(card);
                // Its short edges are drawn too: a later jump card keeps off them.
                var box = new ArchCanvasRect(card.X, card.Y, W, H);
                foreach (var anchor in card.Anchors) lines.Add(ArchEdgePath.Between(rects[anchor], box));
            }
        }
        return placed;
    }

    // A taken spot: first beside it (right, then left, up to three cards away), so the short edge stays short and does not
    // run through the card that took the spot; only then one row further out.
    private static readonly int[] SideSteps = { 0, 1, -1, 2, -2, 3, -3 };

    // How many rows out a spot clear of every edge is looked for; past that the free spot on the fewest edges is taken.
    private const int ClearSearchLevels = 2;

    private static (double X, double Y) Free(List<ArchCanvasRect> occupied, IReadOnlyList<ArchEdgePath> lines, double x, double y, bool upward)
    {
        double step = W + JumpRowGap, rowStep = H + ArchRoomPlacement.StackGap;
        (double X, double Y, int Covered)? best = null;
        for (int level = 0; level < 20; level++)
        {
            double ly = y + (upward ? -level : level) * rowStep;
            foreach (int k in SideSteps)
            {
                double sx = x + k * step;
                if (!IsFree(occupied, sx, ly)) continue;
                // A spot clear of every drawn edge and its label wins; else the one on the fewest.
                var box = new ArchCanvasRect(sx, ly, W, H);
                int covered = lines.Count(l => !ArchCanvasGeometry.CardClearOfEdge(l, box));
                if (covered == 0) return Take(occupied, sx, ly);
                if (best == null || covered < best.Value.Covered) best = (sx, ly, covered);
            }
            if (best is { } b && level + 1 >= ClearSearchLevels) return Take(occupied, b.X, b.Y);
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
