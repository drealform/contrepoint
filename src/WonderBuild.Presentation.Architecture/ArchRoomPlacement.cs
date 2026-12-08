using System;
using System.Collections.Generic;
using System.Linq;
using WonderBuild.Presentation.Architecture.Graph;

namespace WonderBuild.Presentation.Architecture;

/// <summary>
/// Where the cards around a flow's steps go (links to other projects, connected rooms, ghost steps, the "+N more" card):
/// free spots beside the steps they connect to, clear of every card placed so far and of the flow's edges as drawn.
/// Plain boxes in, positions out; each spot handed out is taken from then on.
/// </summary>
internal sealed class ArchRoomPlacement
{
    /// <summary>A card stacked past a taken spot moves this far beyond it.</summary>
    internal const double StackGap = 16;

    // A door sits this far under the step that hands over, a back link this far over the step it enters (a flow reads
    // left to right, so the spots beside a step belong to its neighbours).
    private const double VerticalGap = 72;

    // A card beside its step (when the spots under and over it are taken): this far to the side.
    private const double SideGap = 90;

    // A connected room's card stands this far beyond its ghost steps.
    private const double GhostCardGap = 40;

    // A spot an edge runs through costs nearly as much as a link through a card (which would become a jump).
    private const double EdgeUnderCardCost = 1500, CardOnEdgeCost = 2000;

    // Where the near spots are taken, a card may stand this many card sizes further out, scored like the near ones.
    private const int Rings = 3;

    // Ghosts whose centre lies this close to their steps' centre (one above a step, one below) give no side to stand on.
    private const double MinGhostOffset = 40;

    private readonly IReadOnlyList<ArchCanvasRect> _steps;
    private readonly List<ArchCanvasRect> _taken;
    private readonly Func<IReadOnlyList<ArchEdgePath>> _edges;

    /// <param name="steps">The flow's steps (their row bands decide a card's usual side).</param>
    /// <param name="taken">What is already on the canvas besides the steps (portals).</param>
    /// <param name="edges">The edges as drawn now; asked again for each spot, as cards placed so far add theirs.</param>
    public ArchRoomPlacement(IReadOnlyList<ArchCanvasRect> steps, IEnumerable<ArchCanvasRect> taken, Func<IReadOnlyList<ArchEdgePath>> edges)
    {
        _steps = steps ?? throw new ArgumentNullException(nameof(steps));
        _taken = steps.Concat(taken ?? throw new ArgumentNullException(nameof(taken))).ToList();
        _edges = edges ?? throw new ArgumentNullException(nameof(edges));
    }

    /// <summary>The bottom of everything taken so far.</summary>
    public double Bottom => _taken.Max(o => o.Y + o.H);

    /// <summary>Marks a box as taken (a card placed by someone else).</summary>
    public void Take(ArchCanvasRect box) => _taken.Add(box);

    /// <summary>The spot itself when nothing takes it, else moved up (or down) past what is there; taken from then on.</summary>
    public (double X, double Y) Free(double x, double y, bool upward, double w, double h)
    {
        for (int guard = 0; guard < 50 && IsTaken(new ArchCanvasRect(x, y, w, h)); guard++)
        {
            y += upward ? -(h + StackGap) : h + StackGap;
        }
        _taken.Add(new ArchCanvasRect(x, y, w, h));
        return (Math.Round(x, 1), Math.Round(y, 1));
    }

    /// <summary>
    /// Where a card of a connected room (or a ghost step) goes: the free spot that costs least among the spots beside
    /// each box it will be joined to (<paramref name="linked"/>), beside all of them, and, where those are taken, up to
    /// <see cref="Rings"/> card sizes further out. A spot costs the length of its links, a heavy price for each link that
    /// would be drawn through another card (it would become a jump) and for each flow edge under the card; so a room
    /// both entered and left from steps far apart gets a spot that serves both. None free: the usual spot of
    /// <paramref name="anchor"/>. Not taken: pass the result to <see cref="Free"/>.
    /// </summary>
    /// <param name="linked">The boxes the card's links and edges end at: its steps, or its ghosts and the steps whose edges still end at the card.</param>
    /// <param name="isDoor">
    /// The card's link leaves the flow (a door, a link out to another project): its usual side is under its step. False
    /// for one that enters it (a back link, a link in from another project): over.
    /// </param>
    public (double X, double Y, bool Upward) BestSpot(IReadOnlyList<ArchCanvasRect> linked, ArchCanvasRect anchor, double w, double h, bool isDoor = true)
    {
        if (linked.Count == 0) throw new ArgumentException("A card is placed beside what it is joined to.", nameof(linked));
        var around = linked.Prepend(anchor).Distinct().ToList();
        var tries = new List<(double X, double Y, bool Upward)>();
        // The near spots of each box first (the usual side of each wins a tie: over a wrapped top row, not into the band
        // below it), then beside the whole group, then the rings further out.
        foreach (var box in around) AddAround(tries, box, LinkGoesOver(box, _steps, isDoor), w, h, ring: 0);
        double groupMid = linked.Average(s => s.CY) - h / 2;
        tries.Add((linked.Max(s => s.X + s.W) + SideGap, groupMid, false));
        tries.Add((linked.Min(s => s.X) - w - SideGap, groupMid, false));
        for (int ring = 1; ring <= Rings; ring++)
        {
            foreach (var box in around) AddAround(tries, box, LinkGoesOver(box, _steps, isDoor), w, h, ring);
        }

        var edges = _edges();
        double Cost((double X, double Y, bool Upward) t)
        {
            var card = new ArchCanvasRect(t.X, t.Y, w, h);
            double cost = EdgeUnderCardCost * edges.Count(e => !ArchCanvasGeometry.CardClearOfEdge(e, card));
            foreach (var box in linked)
            {
                cost += Math.Sqrt((box.CX - card.CX) * (box.CX - card.CX) + (box.CY - card.CY) * (box.CY - card.CY));
                cost += CardOnEdgeCost * CardsCrossed(box, card);
            }
            return cost;
        }
        var free = tries.Where(t => !IsTaken(new ArchCanvasRect(t.X, t.Y, w, h))).ToList();
        if (free.Count > 0) return free.OrderBy(Cost).First();
        return FirstFreeAround(anchor, LinkGoesOver(anchor, _steps, isDoor), w, h);
    }

    /// <summary>
    /// Where a connected room's card goes when ghost steps stand for some of its steps: just beyond its ghosts, away from
    /// <paramref name="steps"/>, so it hangs from them, when the ghosts lie on one side and that spot is free, under no
    /// flow edge, with no link drawn through another card. Else (ghosts above and below a step, say) the
    /// <see cref="BestSpot"/> among the boxes it is joined to. Not taken: pass the result to <see cref="Free"/>.
    /// </summary>
    /// <param name="steps">The room's steps here, whose side the ghosts lie on.</param>
    /// <param name="linked">The ghosts and the steps whose edges still end at the card.</param>
    public (double X, double Y, bool Upward) BeyondGhosts(IReadOnlyList<ArchCanvasRect> ghosts, IReadOnlyList<ArchCanvasRect> steps,
        IReadOnlyList<ArchCanvasRect> linked, ArchCanvasRect anchor, double w, double h)
    {
        if (ghosts.Count == 0) throw new ArgumentException("A card beyond its ghosts needs ghosts.", nameof(ghosts));
        double gcx = ghosts.Average(g => g.CX), gcy = ghosts.Average(g => g.CY);
        double dx = gcx - steps.Average(s => s.CX);
        double dy = gcy - steps.Average(s => s.CY);
        if (Math.Max(Math.Abs(dx), Math.Abs(dy)) >= MinGhostOffset)
        {
            double x, y;
            bool up;
            if (Math.Abs(dx) >= Math.Abs(dy))
            {
                x = dx >= 0 ? ghosts.Max(g => g.X + g.W) + GhostCardGap : ghosts.Min(g => g.X) - w - GhostCardGap;
                y = gcy - h / 2;
                up = false;
            }
            else
            {
                x = gcx - w / 2;
                up = dy < 0;
                y = up ? ghosts.Min(g => g.Y) - h - GhostCardGap : ghosts.Max(g => g.Y + g.H) + GhostCardGap;
            }
            var card = new ArchCanvasRect(x, y, w, h);
            if (!IsTaken(card) && _edges().All(e => ArchCanvasGeometry.CardClearOfEdge(e, card)) && linked.All(box => CardsCrossed(box, card) == 0))
            {
                return (x, y, up);
            }
        }
        return BestSpot(linked, anchor, w, h);
    }

    /// <summary>
    /// Whether a row of <paramref name="count"/> cards, side by side and centred on <paramref name="step"/>, fits at its
    /// near spot over (or under) it: no card already there.
    /// </summary>
    public bool IsRowFree(ArchCanvasRect step, int count, bool over, double w, double h, double gap) =>
        RowCards(step, count, RowY(step, over, ring: 0, h), w, h, gap).All(c => !IsTaken(c));

    /// <summary>
    /// Places a row of <paramref name="count"/> cards beside one step (its links to other projects), side by side and
    /// centred on it: over or under it, as near as a free row allows, up to <see cref="Rings"/> rows further out. Rows are
    /// scored like <see cref="BestSpot"/> (each link's length, a link drawn through a card, a flow edge under a card), the
    /// <paramref name="over"/> side first on a tie. No row free: the near row on that side, each card moved out by
    /// <see cref="Free"/>. Taken from then on.
    /// </summary>
    public IReadOnlyList<(double X, double Y)> PlaceRow(ArchCanvasRect step, int count, bool over, double w, double h, double gap)
    {
        var rows = new List<(double Y, bool Up)>();
        foreach (bool up in new[] { over, !over })
        {
            for (int ring = 0; ring <= Rings; ring++) rows.Add((RowY(step, up, ring, h), up));
        }

        var edges = _edges();
        double Cost(double y)
        {
            double cost = 0;
            foreach (var card in RowCards(step, count, y, w, h, gap))
            {
                cost += EdgeUnderCardCost * edges.Count(e => !ArchCanvasGeometry.CardClearOfEdge(e, card));
                cost += Math.Sqrt((step.CX - card.CX) * (step.CX - card.CX) + (step.CY - card.CY) * (step.CY - card.CY));
                cost += CardOnEdgeCost * CardsCrossed(step, card);
            }
            return cost;
        }

        var free = rows.Where(r => RowCards(step, count, r.Y, w, h, gap).All(c => !IsTaken(c))).ToList();
        var placed = new List<(double X, double Y)>(count);
        if (free.Count > 0)
        {
            var (y, _) = free.OrderBy(r => Cost(r.Y)).First();
            foreach (var card in RowCards(step, count, y, w, h, gap))
            {
                _taken.Add(card);
                placed.Add((Math.Round(card.X, 1), Math.Round(card.Y, 1)));
            }
            return placed;
        }

        var (nearY, nearUp) = rows[0];
        foreach (var card in RowCards(step, count, nearY, w, h, gap)) placed.Add(Free(card.X, card.Y, nearUp, w, h));
        return placed;
    }

    private static double RowY(ArchCanvasRect step, bool over, int ring, double h) =>
        over ? step.Y - h - VerticalGap - ring * (h + StackGap) : step.Y + step.H + VerticalGap + ring * (h + StackGap);

    private static IEnumerable<ArchCanvasRect> RowCards(ArchCanvasRect step, int count, double y, double w, double h, double gap)
    {
        double left = step.CX - (count * w + (count - 1) * gap) / 2;
        for (int i = 0; i < count; i++) yield return new ArchCanvasRect(left + i * (w + gap), y, w, h);
    }

    // How many taken cards (other than the box itself) the link from the box to the card is drawn through.
    private int CardsCrossed(ArchCanvasRect box, ArchCanvasRect card) =>
        _taken.Count(o => !(Math.Abs(o.X - box.X) < 0.5 && Math.Abs(o.Y - box.Y) < 0.5) && ArchCanvasGeometry.LinkCrosses(box, card, o));

    /// <summary>
    /// Whether a link of <paramref name="step"/> goes over it. One row: doors under, back links over. A flow wrapped into
    /// rows: the band between two rows carries the edges from one row to the next, so a link of a step in the top row
    /// goes over it and one in the bottom row under it; a middle row keeps the one-row rule.
    /// </summary>
    public static bool LinkGoesOver(ArchCanvasRect step, IReadOnlyList<ArchCanvasRect> steps, bool isDoor)
    {
        // The flow's row bands (a wrapped flow has several, WrapRowGap apart; side steps belong to their row's band). A
        // link goes on the outer side of the flow, never into the gap a wrapped flow's edges run through between bands:
        // over the first band, under the last; the top and bottom steps of a band with side steps take its outer sides.
        var bands = RowBands(steps);
        double y = step.Y;
        int at = bands.FindIndex(b => y >= b.Top - 0.5 && y <= b.Bottom + 0.5);
        if (at < 0) return !isDoor;
        var band = bands[at];
        bool first = at == 0, last = at == bands.Count - 1, sideSteps = band.Bottom - band.Top > 1;
        if (first && sideSteps && y <= band.Top + 1) return true;
        if (last && sideSteps && y >= band.Bottom - 1) return false;
        if (bands.Count > 1 && first) return true;
        if (bands.Count > 1 && last) return false;
        return !isDoor;
    }

    /// <summary>The flow's row bands, top to bottom: Top and Bottom are the first and last card tops in the band.</summary>
    private static List<(double Top, double Bottom)> RowBands(IReadOnlyList<ArchCanvasRect> steps)
    {
        var bands = new List<(double Top, double Bottom)>();
        double bandEnd = double.MinValue;
        foreach (var s in steps.OrderBy(s => s.Y))
        {
            if (bands.Count == 0 || s.Y - bandEnd >= ArchLevel1Layout.WrapRowGap - 1)
            {
                bands.Add((s.Y, s.Y));
                bandEnd = s.Y + s.H;
                continue;
            }
            bands[^1] = (bands[^1].Top, s.Y);
            bandEnd = Math.Max(bandEnd, s.Y + s.H);
        }
        return bands;
    }

    // The usual side first (a door under, a back link over), then right of the step, left of it, and the other side;
    // then the four corners, whose links can pass between a step's neighbours and the cards over and under it. Ring 0
    // beside the step, each further ring one card size (and the stack gap) further out on the same side.
    private static void AddAround(List<(double X, double Y, bool Upward)> tries, ArchCanvasRect step, bool over, double w, double h,
        int ring = 0, bool corners = true)
    {
        double midY = step.Y + (step.H - h) / 2;
        double outY = ring * (h + StackGap), outX = ring * (w + StackGap);
        double centreX = step.X + (step.W - w) / 2, rightX = step.X + step.W + SideGap + outX, leftX = step.X - w - SideGap - outX;
        double overY = step.Y - h - VerticalGap - outY, underY = step.Y + step.H + VerticalGap + outY;
        var overSpot = (centreX, overY, true);
        var underSpot = (centreX, underY, false);
        tries.Add(over ? overSpot : underSpot);
        tries.Add((rightX, midY, false));
        tries.Add((leftX, midY, false));
        tries.Add(over ? underSpot : overSpot);
        if (!corners) return;
        tries.Add((rightX, over ? overY : underY, over));
        tries.Add((leftX, over ? overY : underY, over));
        tries.Add((rightX, over ? underY : overY, !over));
        tries.Add((leftX, over ? underY : overY, !over));
    }

    // A room whose steps stand in a column (no calls among them) has its usual spot taken by the next step: the card goes
    // beside its step instead of far below every step. When all four are taken, the usual side (moved out by Free).
    private (double X, double Y, bool Upward) FirstFreeAround(ArchCanvasRect step, bool over, double w, double h)
    {
        var tries = new List<(double X, double Y, bool Upward)>(4);
        AddAround(tries, step, over, w, h, ring: 0, corners: false);
        foreach (var t in tries)
        {
            if (!IsTaken(new ArchCanvasRect(t.X, t.Y, w, h))) return t;
        }
        return tries[0];
    }

    // INVARIANT: a spot closer than StackGap to a card is taken: cards never touch (a door 3 units over a ghost read as
    // one card), and cards stacked by Free (exactly StackGap apart) still fit.
    private bool IsTaken(ArchCanvasRect box)
    {
        const double clearance = StackGap - 0.5;
        var near = new ArchCanvasRect(box.X - clearance, box.Y - clearance, box.W + 2 * clearance, box.H + 2 * clearance);
        return _taken.Any(o => near.Overlaps(o));
    }
}
