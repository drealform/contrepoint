using System;

namespace WonderBuild.Presentation.Staging.Common;

/// <summary>A card's visible rectangle (top-left corner and size) in layout units.</summary>
public readonly record struct EdgeRect(double X, double Y, double Width, double Height)
{
    public double Right => X + Width;
    public double Bottom => Y + Height;
    public double CenterX => X + (Width / 2.0);
    public double CenterY => Y + (Height / 2.0);
}

/// <summary>One cubic Bezier piece of an edge: start, two control points, end.</summary>
public readonly record struct EdgeCubic(
    double StartX, double StartY,
    double Control1X, double Control1Y,
    double Control2X, double Control2Y,
    double EndX, double EndY);

/// <summary>
/// Routes a Dependency edge (prerequisite → dependent, in different files) through the free space between cards,
/// the same way for every front end. Described left to right (top-down is the same with the axes swapped):
/// the edge leaves the prerequisite's right side and enters the dependent's left side, each a quarter of the card's
/// height off-centre towards the other card, so it never shares an anchor with the file thread (which uses the
/// middle). Cards in neighbouring columns are joined by one S-curve inside the column gap. Cards further apart
/// drop to the free band just outside the dependent's row, run along it, and turn into the dependent at the end.
/// </summary>
public static class DependencyEdgeRouter
{
    /// <summary>How far outside the dependent's row the long route runs.</summary>
    public const double ChannelOffset = 16.0;

    /// <summary>The length of the final turn from the channel into the dependent.</summary>
    public const double EntryRun = 40.0;

    /// <summary>
    /// Widest difference between a card and its column that still counts as "neighbouring columns" when the caller
    /// cannot tell (the gap between the two cards is then at most the layer gap plus this).
    /// </summary>
    public const double NeighbourSlack = 300.0;

    /// <summary>How far off each other's middle two freely placed cards may be and still be joined by a straight line.</summary>
    public const double StraightWithin = 10.0;

    /// <summary>
    /// One curve between the facing sides of two freely placed cards (the Architecture tab, where cards sit at saved,
    /// user-dragged positions rather than in layout layers): left/right when they are apart horizontally, otherwise
    /// top/bottom. Control points pull along the exit and entry direction, so the curve leaves and enters straight
    /// without looping around either card. Like <see cref="Route"/>, each anchor sits a quarter of the side off-centre
    /// towards the other card, so an edge leaving a side never starts among the arrowheads of edges entering it.
    /// Cards aligned within <see cref="StraightWithin"/> are joined by a straight line halfway between their middles.
    /// </summary>
    public static EdgeCubic[] RoutePositional(EdgeRect source, EdgeRect target)
    {
        double gapX = Math.Max(target.X - source.Right, source.X - target.Right);
        double gapY = Math.Max(target.Y - source.Bottom, source.Y - target.Bottom);

        if (gapX >= gapY)
        {
            bool rightward = target.CenterX >= source.CenterX;
            double startX = rightward ? source.Right : source.X;
            double endX = rightward ? target.X : target.Right;
            var (startY, endY) = Anchors(source.CenterY, source.Height, target.CenterY, target.Height);
            double pull = Math.Max(24.0, Math.Abs(endX - startX) * 0.4) * (rightward ? 1 : -1);
            return new[] { new EdgeCubic(startX, startY, startX + pull, startY, endX - pull, endY, endX, endY) };
        }

        bool downward = target.CenterY >= source.CenterY;
        double fromY = downward ? source.Bottom : source.Y;
        double toY = downward ? target.Y : target.Bottom;
        var (fromX, toX) = Anchors(source.CenterX, source.Width, target.CenterX, target.Width);
        double pullY = Math.Max(24.0, Math.Abs(toY - fromY) * 0.4) * (downward ? 1 : -1);
        return new[] { new EdgeCubic(fromX, fromY, fromX, fromY + pullY, toX, toY - pullY, toX, toY) };
    }

    // Where the edge meets the two facing sides, measured along them.
    // INVARIANT: never throws. WPF routes from a binding before cards are measured (NaN positions), and Math.Sign
    // throws on NaN; a binding converter that throws takes the app down.
    private static (double From, double To) Anchors(double fromMiddle, double fromLength, double toMiddle, double toLength)
    {
        double delta = toMiddle - fromMiddle;
        if (!double.IsFinite(delta)) return (fromMiddle, toMiddle);
        if (Math.Abs(delta) <= StraightWithin)
        {
            double shared = fromMiddle + (delta / 2.0);
            return (shared, shared);
        }

        int towards = Math.Sign(delta);
        return (fromMiddle + (towards * fromLength / 4.0), toMiddle - (towards * toLength / 4.0));
    }

    /// <param name="neighbouringLayers">
    /// Whether the two cards are in consecutive layers; null when the caller does not know, and the distance decides.
    /// </param>
    /// <param name="sourceLayerFarEdge">
    /// Where the prerequisite's layer ends (the right edge of the widest card in its column left to right, the bottom
    /// of the tallest card in its row top-down), so the route turns only once it is clear of every card in that layer;
    /// null when the caller does not know, and the prerequisite's own edge is used.
    /// </param>
    public static EdgeCubic[] Route(
        EdgeRect source,
        EdgeRect target,
        StagingLayoutOrientation orientation,
        bool? neighbouringLayers = null,
        double? sourceLayerFarEdge = null)
    {
        bool leftToRight = orientation == StagingLayoutOrientation.LeftToRight;
        double layerGap = leftToRight ? StagingDagLayoutCalculator.LeftToRightLayerGap : StagingDagLayoutCalculator.DefaultVerticalLayerGap;

        var route = RouteAlongX(
            leftToRight ? source : Transpose(source),
            leftToRight ? target : Transpose(target),
            layerGap,
            neighbouringLayers,
            sourceLayerFarEdge);

        if (!leftToRight)
        {
            for (int i = 0; i < route.Length; i++) route[i] = Transpose(route[i]);
        }

        return route;
    }

    private static EdgeCubic[] RouteAlongX(EdgeRect source, EdgeRect target, double layerGap, bool? neighbouringLayers, double? sourceLayerFarEdge)
    {
        double side = target.CenterY >= source.CenterY ? 1.0 : -1.0;
        double startX = source.Right;
        double startY = source.CenterY + (side * source.Height * 0.25);
        double endX = target.X;
        double endY = target.CenterY - (side * target.Height * 0.25);
        double gap = endX - startX;

        // Not ahead of its prerequisite (a hand-moved card): one plain curve between the facing sides.
        if (gap < EntryRun)
        {
            double reach = Math.Max(EntryRun, Math.Abs(gap) / 2.0);
            return new[] { new EdgeCubic(startX, startY, startX + reach, startY, endX - reach, endY, endX, endY) };
        }

        // The turn happens in the free gap after the layer: past the widest card of the prerequisite's layer.
        double clearX = Math.Min(Math.Max(startX, sourceLayerFarEdge ?? startX), endX);
        double dropX = clearX + layerGap;
        double turnX = endX - EntryRun;

        bool neighbours = neighbouringLayers ?? gap < layerGap + NeighbourSlack;
        if (neighbours || gap <= layerGap + EntryRun || turnX <= dropX)
        {
            double middleX = (clearX + endX) / 2.0;
            return new[] { new EdgeCubic(startX, startY, middleX, startY, middleX, endY, endX, endY) };
        }

        double channelY = side > 0.0 ? target.Y - ChannelOffset : target.Bottom + ChannelOffset;
        double dropMiddleX = clearX + (layerGap / 2.0);
        double turnHalf = EntryRun / 2.0;

        return new[]
        {
            new EdgeCubic(startX, startY, dropMiddleX, startY, dropMiddleX, channelY, dropX, channelY),
            new EdgeCubic(dropX, channelY, dropX + ((turnX - dropX) / 3.0), channelY, turnX - ((turnX - dropX) / 3.0), channelY, turnX, channelY),
            new EdgeCubic(turnX, channelY, turnX + turnHalf, channelY, endX - turnHalf, endY, endX, endY)
        };
    }

    private static EdgeRect Transpose(EdgeRect rect) => new(rect.Y, rect.X, rect.Height, rect.Width);

    private static EdgeCubic Transpose(EdgeCubic cubic) => new(
        cubic.StartY, cubic.StartX,
        cubic.Control1Y, cubic.Control1X,
        cubic.Control2Y, cubic.Control2X,
        cubic.EndY, cubic.EndX);
}
