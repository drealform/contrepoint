using System;
using System.Collections.Generic;
using WonderBuild.Presentation.Architecture.Graph;
using WonderBuild.Presentation.Staging.Common;
using WonderBuild.Presentation.Staging.ViewModels.Graph;

namespace WonderBuild.Presentation.Architecture;

/// <summary>A card's box on the canvas (its drawn size).</summary>
internal readonly record struct ArchCanvasRect(double X, double Y, double W, double H)
{
    public double CX => X + W / 2;
    public double CY => Y + H / 2;

    public bool Overlaps(ArchCanvasRect o) => X < o.X + o.W && o.X < X + W && Y < o.Y + o.H && o.Y < Y + H;
}

/// <summary>An edge as the canvas draws it (<see cref="ArchCanvasGeometry.EdgePath"/>) and its label.</summary>
internal sealed class ArchEdgePath(IReadOnlyList<(double X, double Y)> points, string? label)
{
    public IReadOnlyList<(double X, double Y)> Points { get; } = points;
    public string? Label { get; } = label;

    /// <summary>The box around <see cref="Points"/>: a card that misses it cannot be crossed (a cheap test first).</summary>
    public ArchCanvasRect Bounds { get; } = ArchCanvasGeometry.BoundsOf(points);

    public static ArchEdgePath Between(ArchCanvasRect source, ArchCanvasRect target, string? label = null) =>
        new(ArchCanvasGeometry.EdgePath(source, target), label);

    public static ArchEdgePath Of(StagingEdge edge) => Between(
        ArchCanvasGeometry.RectOf((IArchPositionedVertex)edge.Source),
        ArchCanvasGeometry.RectOf((IArchPositionedVertex)edge.Target),
        edge.ConditionLabel);
}

/// <summary>
/// The drawn path of each edge, sampled once. INVARIANT: the edges' cards do not move while the cache is used.
/// </summary>
internal sealed class ArchEdgePathCache
{
    private readonly Dictionary<StagingEdge, ArchEdgePath> _paths = new(ReferenceEqualityComparer.Instance);

    public ArchEdgePath Of(StagingEdge edge)
    {
        if (!_paths.TryGetValue(edge, out var path)) _paths[edge] = path = ArchEdgePath.Of(edge);
        return path;
    }
}

/// <summary>Canvas geometry of the Architecture tab's cards and edges: boxes, drawn edge paths, crossings and clearance.</summary>
internal static class ArchCanvasGeometry
{
    // Cards are shrunk by this much when testing whether an edge runs through them (a line grazing a corner is fine).
    internal const double CrossingMargin = 8;

    // A card kept this far from an edge as drawn, and from its label's pill (which sits at the edge's middle).
    private const double EdgeClearance = 14, LabelPillHeight = 22;

    private const int EdgePathSamples = 10;

    /// <summary>A card's box on the canvas (its drawn size).</summary>
    public static ArchCanvasRect RectOf(IArchPositionedVertex v)
    {
        var (w, h) = SizeOf(v);
        return new ArchCanvasRect(v.SavedX!.Value, v.SavedY!.Value, w, h);
    }

    /// <summary>A card's drawn size, whether or not it is placed yet.</summary>
    public static (double W, double H) SizeOf(IArchPositionedVertex v) =>
        v switch
        {
            ArchStepVertex s => (ArchLevel1Layout.StepCardWidth, ArchLevel1Layout.HeightOf(s)),
            ArchPortalVertex => (ArchLevel1Layout.PortalCardWidth, ArchLevel1Layout.PortalCardHeight),
            ArchStructuralFileVertex f => ArchFileGridLayout.CardSize(f),
            ArchRoomLinkVertex { Kind: ArchRoomLinkKind.Jump } => (ArchRoomLinkVertex.JumpWidth, ArchRoomLinkVertex.JumpHeight),
            ArchRoomLinkVertex link => link.CardSize,
            IStagingLayoutHints hints => hints.DefaultLayoutSize,
            _ => (ArchLevel1Layout.StepCardWidth, ArchLevel1Layout.StepCardHeight)
        };

    /// <summary>Whether the segment from (x1, y1) to (x2, y2) runs through the box (shrunk by <see cref="CrossingMargin"/>).</summary>
    public static bool SegmentCrosses(double x1, double y1, double x2, double y2, ArchCanvasRect box)
    {
        double left = box.X + CrossingMargin, right = box.X + box.W - CrossingMargin;
        double top = box.Y + CrossingMargin, bottom = box.Y + box.H - CrossingMargin;
        if (right <= left || bottom <= top) return false;
        // Liang-Barsky: clip the segment to the box; it crosses when some part of it is left.
        double dx = x2 - x1, dy = y2 - y1, t0 = 0, t1 = 1;
        return Clip(-dx, x1 - left, ref t0, ref t1) && Clip(dx, right - x1, ref t0, ref t1) &&
               Clip(-dy, y1 - top, ref t0, ref t1) && Clip(dy, bottom - y1, ref t0, ref t1) &&
               t0 < t1;
    }

    private static bool Clip(double p, double q, ref double t0, ref double t1)
    {
        if (p == 0) return q >= 0;
        double t = q / p;
        if (p < 0)
        {
            if (t > t1) return false;
            if (t > t0) t0 = t;
        }
        else
        {
            if (t < t0) return false;
            if (t < t1) t1 = t;
        }
        return true;
    }

    /// <summary>The box around <paramref name="points"/> (zero-sized at the origin for none).</summary>
    public static ArchCanvasRect BoundsOf(IReadOnlyList<(double X, double Y)> points)
    {
        if (points.Count == 0) return new ArchCanvasRect(0, 0, 0, 0);
        double minX = points[0].X, minY = points[0].Y, maxX = minX, maxY = minY;
        for (int i = 1; i < points.Count; i++)
        {
            minX = Math.Min(minX, points[i].X);
            maxX = Math.Max(maxX, points[i].X);
            minY = Math.Min(minY, points[i].Y);
            maxY = Math.Max(maxY, points[i].Y);
        }
        return new ArchCanvasRect(minX, minY, maxX - minX, maxY - minY);
    }

    /// <summary>Whether the drawn path runs through the box; a box outside the path's bounds is never walked.</summary>
    public static bool PathCrosses(ArchEdgePath path, ArchCanvasRect box) =>
        Touches(path.Bounds, box) && PathCrosses(path.Points, box);

    /// <summary>Whether a link drawn between <paramref name="from"/> and <paramref name="to"/> (as the router draws it) runs through <paramref name="box"/>.</summary>
    public static bool LinkCrosses(ArchCanvasRect from, ArchCanvasRect to, ArchCanvasRect box) =>
        PathCrosses(ArchEdgePath.Between(from, to), box);

    // Like Overlaps, but a zero-wide or zero-high bounds (a straight line) still touches the box it passes through.
    private static bool Touches(ArchCanvasRect bounds, ArchCanvasRect box) =>
        bounds.X <= box.X + box.W && box.X <= bounds.X + bounds.W && bounds.Y <= box.Y + box.H && box.Y <= bounds.Y + bounds.H;

    /// <summary>Whether a drawn edge runs through the box (shrunk by <see cref="CrossingMargin"/>).</summary>
    public static bool PathCrosses(IReadOnlyList<(double X, double Y)> path, ArchCanvasRect box)
    {
        for (int i = 1; i < path.Count; i++)
        {
            if (SegmentCrosses(path[i - 1].X, path[i - 1].Y, path[i].X, path[i].Y, box)) return true;
        }
        return false;
    }

    /// <summary>
    /// An edge between two cards as the canvas draws it (<see cref="DependencyEdgeRouter.RoutePositional(EdgeRect, EdgeRect)"/>),
    /// sampled into a polyline.
    /// </summary>
    public static IReadOnlyList<(double X, double Y)> EdgePath(ArchCanvasRect s, ArchCanvasRect t)
    {
        var points = new List<(double X, double Y)>();
        foreach (var c in DependencyEdgeRouter.RoutePositional(new EdgeRect(s.X, s.Y, s.W, s.H), new EdgeRect(t.X, t.Y, t.W, t.H)))
        {
            for (int i = points.Count == 0 ? 0 : 1; i <= EdgePathSamples; i++)
            {
                double u = i / (double)EdgePathSamples, v = 1 - u;
                points.Add((
                    v * v * v * c.StartX + 3 * v * v * u * c.Control1X + 3 * v * u * u * c.Control2X + u * u * u * c.EndX,
                    v * v * v * c.StartY + 3 * v * v * u * c.Control1Y + 3 * v * u * u * c.Control2Y + u * u * u * c.EndY));
            }
        }
        return points;
    }

    /// <summary>
    /// Whether a card at <paramref name="card"/> leaves the edge readable: its drawn curve passes at least
    /// <see cref="EdgeClearance"/> away, and the card does not cover its label's pill.
    /// </summary>
    public static bool CardClearOfEdge(ArchEdgePath edge, ArchCanvasRect card)
    {
        var path = edge.Points;
        double grow = EdgeClearance + CrossingMargin;
        if (PathCrosses(edge, new ArchCanvasRect(card.X - grow, card.Y - grow, card.W + 2 * grow, card.H + 2 * grow))) return false;
        if (string.IsNullOrWhiteSpace(edge.Label) || path.Count == 0) return true;
        var (mx, my) = path[path.Count / 2];
        double lw = ArchLevel1Layout.LabelWidth(edge.Label);
        return !(card.X < mx + lw / 2 && mx - lw / 2 < card.X + card.W && card.Y < my + LabelPillHeight / 2 && my - LabelPillHeight / 2 < card.Y + card.H);
    }

    /// <inheritdoc cref="CardClearOfEdge(ArchEdgePath, ArchCanvasRect)"/>
    public static bool CardClearOfEdge(StagingEdge edge, ArchCanvasRect card) => CardClearOfEdge(ArchEdgePath.Of(edge), card);

    /// <summary>The index of the box whose centre is nearest the card's centre (the first on a tie).</summary>
    public static int NearestTo(IReadOnlyList<ArchCanvasRect> candidates, ArchCanvasRect card)
    {
        if (candidates.Count == 0) throw new ArgumentException("No candidates to choose from.", nameof(candidates));
        int best = 0;
        double bestDistance = double.MaxValue;
        for (int i = 0; i < candidates.Count; i++)
        {
            double d = Math.Pow(candidates[i].CX - card.CX, 2) + Math.Pow(candidates[i].CY - card.CY, 2);
            if (d < bestDistance)
            {
                best = i;
                bestDistance = d;
            }
        }
        return best;
    }
}
