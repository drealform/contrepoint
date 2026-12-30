using WonderBuild.Presentation.Staging.Common;

namespace WonderBuild.Presentation.Tests;

/// <summary>Dependency edge routing: anchors off the card middle, one S-curve between neighbours, a channel route when far apart.</summary>
public sealed class DependencyEdgeRouterTests
{
    private const double Tolerance = 1e-9;
    private const double LeftToRightGap = 80.0;
    private const double TopDownGap = 60.0;

    private static readonly EdgeRect Source = new(0, 400, 100, 80); // right 100, centre Y 440

    private static EdgeRect Card(double x, double y) => new(x, y, 100, 80);

    private static EdgeRect Transposed(EdgeRect rect) => new(rect.Y, rect.X, rect.Height, rect.Width);

    private static EdgeCubic Swapped(EdgeCubic c) => new(c.StartY, c.StartX, c.Control1Y, c.Control1X, c.Control2Y, c.Control2X, c.EndY, c.EndX);

    private static void AssertContinuous(EdgeCubic[] route)
    {
        for (int i = 1; i < route.Length; i++)
        {
            Assert.Equal(route[i - 1].EndX, route[i].StartX, Tolerance);
            Assert.Equal(route[i - 1].EndY, route[i].StartY, Tolerance);
        }
    }

    [Theory]
    [InlineData(700.0, 1.0)] // target below: source anchor drops, target anchor rises
    [InlineData(100.0, -1.0)] // target above: both off-centre directions flip
    public void LeftToRight_Neighbours_OneSCurveWithOffCentreAnchors(double targetY, double sign)
    {
        var target = Card(200, targetY);

        var route = DependencyEdgeRouter.Route(Source, target, StagingLayoutOrientation.LeftToRight, true);

        var piece = Assert.Single(route);
        Assert.Equal(Source.Right, piece.StartX, Tolerance);
        Assert.Equal(Source.CenterY + (sign * Source.Height / 4.0), piece.StartY, Tolerance);
        Assert.Equal(target.X, piece.EndX, Tolerance);
        Assert.Equal(target.CenterY - (sign * target.Height / 4.0), piece.EndY, Tolerance);
        Assert.Equal(piece.StartY, piece.Control1Y, Tolerance);
        Assert.Equal(piece.EndY, piece.Control2Y, Tolerance);
        Assert.InRange(piece.Control1X, Source.Right, target.X);
        Assert.InRange(piece.Control2X, Source.Right, target.X);
    }

    [Theory]
    [InlineData(700.0, 1.0)] // target below: channel runs above it
    [InlineData(50.0, -1.0)] // target above: channel runs below it
    public void LeftToRight_FarApart_ThreePiecesAlongChannelBesideTarget(double targetY, double sign)
    {
        var target = Card(800, targetY);

        var route = DependencyEdgeRouter.Route(Source, target, StagingLayoutOrientation.LeftToRight, false);

        Assert.Equal(3, route.Length);
        AssertContinuous(route);
        double channelY = target.CenterY - (sign * ((target.Height / 2.0) + DependencyEdgeRouter.ChannelOffset));
        Assert.Equal(Source.Right + LeftToRightGap, route[0].EndX, Tolerance);
        Assert.Equal(channelY, route[0].EndY, Tolerance);
        Assert.Equal(channelY, route[1].StartY, Tolerance);
        Assert.Equal(channelY, route[1].Control1Y, Tolerance);
        Assert.Equal(channelY, route[1].Control2Y, Tolerance);
        Assert.Equal(channelY, route[1].EndY, Tolerance);
        Assert.Equal(target.X - DependencyEdgeRouter.EntryRun, route[2].StartX, Tolerance);
        Assert.Equal(target.X, route[2].EndX, Tolerance);
        Assert.Equal(target.CenterY - (sign * target.Height / 4.0), route[2].EndY, Tolerance);
    }

    [Fact]
    public void Inference_GapJustUnderLayerGapPlusSlack_OnePiece_JustOver_ThreePieces()
    {
        double threshold = LeftToRightGap + DependencyEdgeRouter.NeighbourSlack;
        var under = Card(Source.Right + threshold - 1, 700);
        var over = Card(Source.Right + threshold + 1, 700);

        var near = DependencyEdgeRouter.Route(Source, under, StagingLayoutOrientation.LeftToRight);
        var far = DependencyEdgeRouter.Route(Source, over, StagingLayoutOrientation.LeftToRight);

        Assert.Single(near);
        Assert.Equal(3, far.Length);
    }

    [Fact]
    public void ExplicitFalse_WithSmallGap_FallsBackToOnePiece()
    {
        var target = Card(Source.Right + LeftToRightGap + DependencyEdgeRouter.EntryRun, 700); // gap = layer gap + entry run

        var route = DependencyEdgeRouter.Route(Source, target, StagingLayoutOrientation.LeftToRight, false);

        Assert.Single(route);
    }

    [Theory]
    [InlineData(-50.0)]
    [InlineData(-400.0)]
    [InlineData(0.0)]
    [InlineData(20.0)]
    public void TargetNotAheadOfSource_GivesOnePieceWithoutThrowing(double gap)
    {
        var target = Card(Source.Right + gap, 700);

        foreach (bool? flag in new bool?[] { null, true, false })
        {
            var route = DependencyEdgeRouter.Route(Source, target, StagingLayoutOrientation.LeftToRight, flag);

            var piece = Assert.Single(route);
            Assert.Equal(Source.Right, piece.StartX, Tolerance);
            Assert.Equal(target.X, piece.EndX, Tolerance);
        }
    }

    [Fact]
    public void TopDown_NeighboursWithExplicitTrue_IsTheTransposeOfLeftToRight()
    {
        var target = Card(200, 700);
        var expected = DependencyEdgeRouter.Route(Source, target, StagingLayoutOrientation.LeftToRight, true);

        var actual = DependencyEdgeRouter.Route(Transposed(Source), Transposed(target), StagingLayoutOrientation.TopDown, true);

        Assert.Equal(expected.Length, actual.Length);
        for (int i = 0; i < expected.Length; i++) Assert.Equal(Swapped(expected[i]), actual[i]);
    }

    [Fact]
    public void TopDown_FarApart_UsesTopDownLayerGapAndChannelLeftOfTarget()
    {
        var source = Transposed(Source);
        var target = Transposed(Card(800, 700)); // to the right of the source column

        var route = DependencyEdgeRouter.Route(source, target, StagingLayoutOrientation.TopDown, false);

        Assert.Equal(3, route.Length);
        AssertContinuous(route);
        Assert.Equal(source.Bottom + TopDownGap, route[0].EndY, Tolerance);
        Assert.Equal(target.X - DependencyEdgeRouter.ChannelOffset, route[0].EndX, Tolerance);
        Assert.Equal(target.Y - DependencyEdgeRouter.EntryRun, route[2].StartY, Tolerance);
        Assert.Equal(target.Y, route[2].EndY, Tolerance);
    }

    [Theory]
    [InlineData(StagingLayoutOrientation.LeftToRight)]
    [InlineData(StagingLayoutOrientation.TopDown)]
    public void NoEndLiesOnTheMiddleOfACardSide(StagingLayoutOrientation orientation)
    {
        bool topDown = orientation == StagingLayoutOrientation.TopDown;
        var source = topDown ? Transposed(Source) : Source;
        foreach (double targetY in new[] { 50.0, 700.0 })
        {
            foreach (double targetX in new[] { 200.0, 800.0 })
            {
                var target = topDown ? Transposed(Card(targetX, targetY)) : Card(targetX, targetY);
                foreach (bool? flag in new bool?[] { null, true, false })
                {
                    var route = DependencyEdgeRouter.Route(source, target, orientation, flag);

                    // the side-by-side axis is Y for left-to-right, X for top-down
                    Assert.NotEqual(topDown ? source.CenterX : source.CenterY, topDown ? route[0].StartX : route[0].StartY);
                    Assert.NotEqual(topDown ? target.CenterX : target.CenterY, topDown ? route[^1].EndX : route[^1].EndY);
                }
            }
        }
    }

    [Fact]
    public void LeftToRight_NeighboursWithFarEdge_ControlsLieBeyondFarEdge()
    {
        var target = Card(300, 700);
        double farEdge = Source.Right + 60;

        var route = DependencyEdgeRouter.Route(Source, target, StagingLayoutOrientation.LeftToRight, true, farEdge);

        var piece = Assert.Single(route);
        double expected = (farEdge + target.X) / 2.0;
        Assert.Equal(expected, piece.Control1X, Tolerance);
        Assert.Equal(expected, piece.Control2X, Tolerance);
        Assert.True(piece.Control1X > farEdge);
        Assert.Equal(piece.StartY, piece.Control1Y, Tolerance);
        Assert.Equal(piece.EndY, piece.Control2Y, Tolerance);
    }

    [Fact]
    public void LeftToRight_FarApartWithFarEdge_DropsBeyondFarEdge()
    {
        var target = Card(800, 700);
        double farEdge = Source.Right + 100;

        var route = DependencyEdgeRouter.Route(Source, target, StagingLayoutOrientation.LeftToRight, false, farEdge);

        Assert.Equal(3, route.Length);
        AssertContinuous(route);
        Assert.Equal(farEdge + LeftToRightGap, route[0].EndX, Tolerance);
        Assert.Equal(target.Y - DependencyEdgeRouter.ChannelOffset, route[0].EndY, Tolerance);
        Assert.Equal(farEdge + (LeftToRightGap / 2.0), route[0].Control1X, Tolerance);
        Assert.Equal(farEdge + (LeftToRightGap / 2.0), route[0].Control2X, Tolerance);
        Assert.Equal(target.X, route[^1].EndX, Tolerance);
        Assert.Equal(target.CenterY - (target.Height / 4.0), route[^1].EndY, Tolerance);
    }

    [Theory]
    [InlineData(null)]
    [InlineData(50.0)]
    public void FarEdgeNullOrBeforeSourceRight_MatchesRouteWithoutIt(double? farEdge)
    {
        foreach (var (target, flag) in new[] { (Card(300, 700), true), (Card(800, 700), false) })
        {
            var expected = DependencyEdgeRouter.Route(Source, target, StagingLayoutOrientation.LeftToRight, flag);

            var actual = DependencyEdgeRouter.Route(Source, target, StagingLayoutOrientation.LeftToRight, flag, farEdge);

            Assert.Equal(expected, actual);
        }
    }

    [Fact]
    public void LeftToRight_FarEdgeBeyondTarget_IsClampedToTargetLeft()
    {
        var target = Card(300, 700);

        var route = DependencyEdgeRouter.Route(Source, target, StagingLayoutOrientation.LeftToRight, true, target.X + 500);

        var piece = Assert.Single(route);
        Assert.Equal(target.X, piece.Control1X, Tolerance);
        Assert.Equal(target.X, piece.Control2X, Tolerance);
        Assert.Equal(target.X, piece.EndX, Tolerance);
    }

    [Fact]
    public void LeftToRight_FarEdgeLeavesNoRoomForLongRoute_FallsBackToOnePiece()
    {
        var target = Card(400, 700); // turn at 360, far edge 300 drops at 380

        var route = DependencyEdgeRouter.Route(Source, target, StagingLayoutOrientation.LeftToRight, false, 300);

        Assert.Single(route);
    }

    [Fact]
    public void TopDown_FarApartWithFarEdge_DropsBeyondRowBottom()
    {
        var source = Transposed(Source);
        var target = Transposed(Card(800, 700));
        double farEdge = source.Bottom + 100;

        var route = DependencyEdgeRouter.Route(source, target, StagingLayoutOrientation.TopDown, false, farEdge);

        Assert.Equal(3, route.Length);
        AssertContinuous(route);
        Assert.Equal(farEdge + TopDownGap, route[0].EndY, Tolerance);
        Assert.Equal(farEdge + (TopDownGap / 2.0), route[0].Control1Y, Tolerance);
        Assert.Equal(farEdge + (TopDownGap / 2.0), route[0].Control2Y, Tolerance);
        Assert.Equal(target.Y, route[^1].EndY, Tolerance);
    }

    [Fact]
    public void Positional_edges_leave_and_enter_a_quarter_off_centre_towards_the_other_card()
    {
        // A tall (expanded) card: the card down and to the right is reached through its bottom side.
        var tall = new EdgeRect(0, 0, 400, 260);
        var belowRight = new EdgeRect(540, 460, 300, 80);
        var outgoing = DependencyEdgeRouter.RoutePositional(tall, belowRight)[0];
        Assert.Equal(tall.Bottom, outgoing.StartY, Tolerance);
        Assert.Equal(tall.CenterX + (tall.Width / 4.0), outgoing.StartX, Tolerance);
        Assert.Equal(belowRight.Y, outgoing.EndY, Tolerance);
        Assert.Equal(belowRight.CenterX - (belowRight.Width / 4.0), outgoing.EndX, Tolerance);

        // A link card down and to the left enters the same bottom side at the other quarter: the two never share an anchor.
        var belowLeft = new EdgeRect(-300, 460, 200, 40);
        var incoming = DependencyEdgeRouter.RoutePositional(belowLeft, tall)[0];
        Assert.Equal(tall.Bottom, incoming.EndY, Tolerance);
        Assert.Equal(tall.CenterX - (tall.Width / 4.0), incoming.EndX, Tolerance);

        // Side by side: right side of the source, a quarter of the height towards the target.
        var right = new EdgeRect(600, 130, 200, 80);
        var across = DependencyEdgeRouter.RoutePositional(tall, right)[0];
        Assert.Equal(tall.Right, across.StartX, Tolerance);
        Assert.Equal(tall.CenterY + (tall.Height / 4.0), across.StartY, Tolerance); // target sits lower: anchor moves down
        Assert.Equal(right.CenterY - (right.Height / 4.0), across.EndY, Tolerance); // and enters above its middle
    }

    [Fact]
    public void Positional_edges_between_cards_not_yet_measured_do_not_throw()
    {
        // WPF binds before layout: positions and sizes can still be NaN. Routing must not throw from a binding.
        var unmeasured = new EdgeRect(double.NaN, double.NaN, double.NaN, double.NaN);
        var placed = new EdgeRect(400, 0, 200, 80);
        Assert.Single(DependencyEdgeRouter.RoutePositional(unmeasured, placed));
        Assert.Single(DependencyEdgeRouter.RoutePositional(placed, unmeasured));
    }

    [Fact]
    public void Positional_edges_between_aligned_cards_stay_on_the_middle()
    {
        var a = new EdgeRect(0, 0, 200, 80);
        var b = new EdgeRect(400, 0, 200, 80);
        var route = DependencyEdgeRouter.RoutePositional(a, b)[0];
        Assert.Equal(a.CenterY, route.StartY, Tolerance);
        Assert.Equal(b.CenterY, route.EndY, Tolerance);
    }

    [Theory]
    [InlineData(2.0)]
    [InlineData(-6.0)]
    [InlineData(10.0)]
    [InlineData(-10.0)]
    public void Positional_edges_between_nearly_aligned_cards_are_one_straight_line(double offset)
    {
        // One above the other, of different widths, as a link card above a step is.
        var above = new EdgeRect(100, 0, 220, 46);
        var below = new EdgeRect(90 + offset, 100, 240, 50);
        var down = DependencyEdgeRouter.RoutePositional(above, below)[0];
        double x = above.CenterX + (offset / 2.0);
        Assert.Equal(new[] { x, x, x, x }, new[] { down.StartX, down.Control1X, down.Control2X, down.EndX });

        var left = new EdgeRect(0, 100, 200, 80);
        var right = new EdgeRect(400, 100 + offset, 200, 80);
        var across = DependencyEdgeRouter.RoutePositional(left, right)[0];
        double y = left.CenterY + (offset / 2.0);
        Assert.Equal(new[] { y, y, y, y }, new[] { across.StartY, across.Control1Y, across.Control2Y, across.EndY });
    }

    [Fact]
    public void Positional_edges_past_the_straight_range_are_curves()
    {
        var above = new EdgeRect(0, 0, 200, 50);
        var below = new EdgeRect(DependencyEdgeRouter.StraightWithin + 1, 100, 200, 50);
        var route = DependencyEdgeRouter.RoutePositional(above, below)[0];
        Assert.Equal(above.CenterX + (above.Width / 4.0), route.StartX, Tolerance);
        Assert.Equal(below.CenterX - (below.Width / 4.0), route.EndX, Tolerance);
    }
}
