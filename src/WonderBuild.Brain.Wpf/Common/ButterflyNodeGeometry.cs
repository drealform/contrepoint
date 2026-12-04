using System.Collections.Generic;
using System.Windows;
using System.Windows.Media;
using WonderBuild.Presentation.Common;

namespace WonderBuild.Brain.Wpf.Common;

/// <summary>
/// The bug butterfly's shapes, from <see cref="ButterflyGeometry"/> so WPF and Godot draw the same figure. The node's
/// shapes sit in its 56x42 slot; the mini butterfly's in a <see cref="MiniWidth"/> x <see cref="MiniHeight"/> box.
/// </summary>
public static class ButterflyNodeGeometry
{
    private static readonly ButterflyFigure Node =
        ButterflyGeometry.Create(ButterflyGeometry.DesignWidth / 2, ButterflyGeometry.DesignHeight / 2, 1);

    private static readonly ButterflyFigure Mini = ButterflyGeometry.Create(
        -ButterflyGeometry.Left * ButterflyGeometry.MiniScale, -ButterflyGeometry.Top * ButterflyGeometry.MiniScale, ButterflyGeometry.MiniScale);

    public static double MiniWidth { get; } = (ButterflyGeometry.Right - ButterflyGeometry.Left) * ButterflyGeometry.MiniScale;
    public static double MiniHeight { get; } = (ButterflyGeometry.Bottom - ButterflyGeometry.Top) * ButterflyGeometry.MiniScale;

    public static Geometry UpperWings { get; } = Circles(Node.UpperWings);
    public static Geometry LowerWings { get; } = Circles(Node.LowerWings);
    public static Geometry InnerWings { get; } = Circles(Node.InnerWings);
    public static Geometry Eyespots { get; } = Circles(Node.Eyespots);

    /// <summary>The body: drawn filled.</summary>
    public static Geometry Body { get; } = Build(ctx => AddPolygon(ctx, Node.Body));

    public static Geometry Antennae { get; } = Lines(Node.Antennae);

    public static Geometry Tear { get; } = Lines(new[] { Node.Tear });

    /// <summary>The mini butterfly's wings, stroked only.</summary>
    public static Geometry MiniWings { get; } = Build(ctx =>
    {
        foreach (var wing in Mini.LowerWings) AddCircle(ctx, wing);
        foreach (var wing in Mini.UpperWings) AddCircle(ctx, wing);
    });

    /// <summary>The mini butterfly's body (one line) and antennae.</summary>
    public static Geometry MiniBody { get; } = Lines(new[] { Mini.Spine, Mini.Antennae[0], Mini.Antennae[1] });

    private static Geometry Circles(IEnumerable<CirclePrimitive> circles) => Build(ctx =>
    {
        foreach (var circle in circles) AddCircle(ctx, circle);
    });

    private static Geometry Lines(IEnumerable<LinePrimitive> lines) => Build(ctx =>
    {
        foreach (var line in lines)
        {
            ctx.BeginFigure(new Point(line.X1, line.Y1), isFilled: false, isClosed: false);
            ctx.LineTo(new Point(line.X2, line.Y2), isStroked: true, isSmoothJoin: false);
        }
    });

    private static Geometry Build(System.Action<StreamGeometryContext> draw)
    {
        var geometry = new StreamGeometry { FillRule = FillRule.Nonzero };
        using (var ctx = geometry.Open())
        {
            draw(ctx);
        }

        geometry.Freeze();
        return geometry;
    }

    private static void AddCircle(StreamGeometryContext ctx, CirclePrimitive circle)
    {
        var start = new Point(circle.CenterX + circle.Radius, circle.CenterY);
        var opposite = new Point(circle.CenterX - circle.Radius, circle.CenterY);
        var size = new Size(circle.Radius, circle.Radius);
        ctx.BeginFigure(start, isFilled: true, isClosed: true);
        ctx.ArcTo(opposite, size, 0, false, SweepDirection.Clockwise, isStroked: true, isSmoothJoin: false);
        ctx.ArcTo(start, size, 0, false, SweepDirection.Clockwise, isStroked: true, isSmoothJoin: false);
    }

    private static void AddPolygon(StreamGeometryContext ctx, PolygonPrimitive polygon)
    {
        if (polygon.Points.Count == 0) return;
        ctx.BeginFigure(new Point(polygon.Points[0].X, polygon.Points[0].Y), isFilled: true, isClosed: polygon.IsClosed);
        for (int i = 1; i < polygon.Points.Count; i++)
        {
            ctx.LineTo(new Point(polygon.Points[i].X, polygon.Points[i].Y), isStroked: true, isSmoothJoin: true);
        }
    }
}
