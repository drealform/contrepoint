using System;
using System.Collections.Generic;
using System.Globalization;
using System.Windows;
using System.Windows.Data;
using System.Windows.Media;
using GraphShape.Algorithms.Layout;
using GraphShape.Controls.Extensions;
using WonderBuild.Presentation.Staging.Common;
using WonderBuild.Presentation.Staging.ViewModels.Graph;

namespace WonderBuild.Brain.Wpf.Common;

/// <summary>
/// Builds the edge path geometry including an arrowhead at the target vertex, enlarged for visibility
/// at any zoom level. Adapted from GraphShape's EdgeRouteToPathConverter (Apache 2.0), which hardcodes
/// a 5x3 arrowhead that is nearly invisible at 100% zoom. Dependency and plan-need edges are drawn as a curve
/// between card edges (as the Godot view draws them) so they do not cut across the cards they pass.
/// </summary>
public sealed class CelestialEdgeRouteToPathConverter : IMultiValueConverter
{
    private const double ArrowLength = 11.0;
    private const double ArrowHalfWidth = 4.0;

    // The mutation card's plate sits inside its vertex control with Margin="0,6,0,18" (MutationNodeTemplates.xaml).
    // A plan task's plate fills its vertex control (PlanNodeTemplates.xaml), so plan needs use no inset.
    private const double CardTopInset = 6.0;
    private const double CardBottomInset = 18.0;

    /// <summary>How far a card's visible plate sits inside its vertex control, at the top and at the bottom.</summary>
    private readonly record struct PlateInsets(double Top, double Bottom)
    {
        public static PlateInsets For(StagingEdgeKind kind) =>
            kind == StagingEdgeKind.Dependency ? new PlateInsets(CardTopInset, CardBottomInset) : default;
    }

    public object Convert(object[] values, Type targetType, object parameter, CultureInfo culture)
    {
        if (values is null)
        {
            return new PathFigureCollection(0);
        }

        if (values.Length < 9)
        {
            throw new ArgumentException(
                $"{nameof(CelestialEdgeRouteToPathConverter)} needs at least 9 parameters: pos (1,2), size (3,4) of source; pos (5,6), size (7,8) of target; routeInformation (9); then, in any order, the arrowhead Visibility, the edge kind and the layout orientation.",
                nameof(values));
        }

        // "arrow" emits only the filled arrowhead figure; anything else emits only the line figure.
        // They are rendered by separate Path elements: filling an open line figure would implicitly
        // close it and paint triangular slivers at every route bend.
        bool arrowOnly = string.Equals(parameter as string, "arrow", StringComparison.OrdinalIgnoreCase);

        var sourceCentre = new Point(Number(values[0]), Number(values[1]));
        var sourceSize = new Size(Number(values[2]), Number(values[3]));
        var targetCentre = new Point(Number(values[4]), Number(values[5]));
        var targetSize = new Size(Number(values[6]), Number(values[7]));
        var routeInformation = values[8] is Point[] pts && pts.Length > 0 ? pts : null;

        bool hasArrowHead = true;
        var kind = StagingEdgeKind.Structure;
        var orientation = StagingDagLayoutCalculator.ViewOrientation;
        IStagingVertex? sourceVertex = null;
        IReadOnlyDictionary<IStagingVertex, double>? layerFarEdges = null;
        bool twoWay = false;
        for (int i = 9; i < values.Length; i++)
        {
            switch (values[i])
            {
                case IStagingVertex vertex:
                    sourceVertex = vertex;
                    break;
                case StagingEdge edge:
                    sourceVertex ??= edge.Source;
                    // Two cards that use each other: an arrowhead at each end.
                    twoWay = edge.IsTwoWay;
                    break;
                case IReadOnlyDictionary<IStagingVertex, double> farEdges:
                    layerFarEdges = farEdges;
                    break;
                case Visibility visibility:
                    hasArrowHead = visibility == Visibility.Visible;
                    break;
                case StagingEdgeKind edgeKind:
                    kind = edgeKind;
                    break;
                case StagingLayoutOrientation layoutOrientation:
                    orientation = layoutOrientation;
                    break;
            }
        }

        if (routeInformation == null && kind is StagingEdgeKind.Dependency or StagingEdgeKind.PlanNeed or StagingEdgeKind.ArchHop or StagingEdgeKind.Divergence)
        {
            // Architecture cards sit at saved, user-dragged positions, not in layers: route between where they are.
            bool isArchitecture = sourceVertex is WonderBuild.Presentation.Architecture.Graph.IArchPositionedVertex;
            // INVARIANT: the insets are the change card's (its plate sits inside its control); an Architecture card's
            // plate fills its control, so insets would end a top or bottom arrow inside the card.
            var insets = isArchitecture ? default : PlateInsets.For(kind);
            var sourceRect = VisibleRect(sourceCentre, sourceSize, insets);
            var targetRect = VisibleRect(targetCentre, targetSize, insets);
            var route = isArchitecture
                ? DependencyEdgeRouter.RoutePositional(sourceRect, targetRect)
                : DependencyEdgeRouter.Route(
                    sourceRect,
                    targetRect,
                    orientation,
                    neighbouringLayers: null,
                    ResolveFarEdge(sourceVertex, layerFarEdges, orientation, insets));
            return BuildCurve(route, hasArrowHead, arrowOnly, twoWay);
        }

        return BuildStraight(sourceCentre, sourceSize, targetCentre, targetSize, routeInformation, hasArrowHead, arrowOnly, twoWay);
    }

    public object[] ConvertBack(object value, Type[] targetTypes, object parameter, CultureInfo culture)
    {
        throw new NotSupportedException("Path to edge route conversion not supported.");
    }

    private static double Number(object value) => value is double number ? number : 0.0;

    private static PathFigureCollection BuildStraight(
        Point sourceCentre,
        Size sourceSize,
        Point targetCentre,
        Size targetSize,
        Point[]? routeInformation,
        bool hasArrowHead,
        bool arrowOnly,
        bool twoWay = false)
    {
        var sourcePos = sourceCentre.ToGraphShapePoint();
        var targetPos = targetCentre.ToGraphShapePoint();

        // Clip the edge endpoints to the vertex borders
        Point p1 = LayoutUtils.GetClippingPoint(
            new GraphShape.Size(sourceSize.Width, sourceSize.Height),
            sourcePos,
            routeInformation != null ? routeInformation[0].ToGraphShapePoint() : targetPos).ToPoint();

        Point p2 = LayoutUtils.GetClippingPoint(
            new GraphShape.Size(targetSize.Width, targetSize.Height),
            targetPos,
            routeInformation != null ? routeInformation[^1].ToGraphShapePoint() : sourcePos).ToPoint();

        var segments = new PathSegment[1 + (routeInformation?.Length ?? 0)];
        if (routeInformation != null)
        {
            for (int i = 0; i < routeInformation.Length; ++i)
            {
                segments[i] = new LineSegment(routeInformation[i], true);
            }
        }

        // Arrowhead direction: from the target back along the final edge segment
        Vector back = BackVector(routeInformation != null ? routeInformation[^1] : p1, p2);
        Vector startBack = BackVector(routeInformation != null ? routeInformation[0] : p2, p1);
        if (arrowOnly)
        {
            return twoWay ? Both(ArrowHead(p2, back), ArrowHead(p1, startBack)) : ArrowHead(p2, back);
        }

        // Shorten the line so it ends where the arrowhead begins; without a visible arrowhead it runs to the border
        segments[^1] = new LineSegment(hasArrowHead ? p2 + back : p2, true);
        var lineStart = twoWay && hasArrowHead ? p1 + startBack : p1;
        return new PathFigureCollection(1) { new PathFigure(lineStart, segments, false) };
    }

    /// <summary>
    /// The shared dependency route (one S-curve between neighbouring columns, or a run through the free band beside
    /// the dependent's row), drawn between the cards' visible plates.
    /// </summary>
    private static PathFigureCollection BuildCurve(EdgeCubic[] route, bool hasArrowHead, bool arrowOnly, bool twoWay = false)
    {
        var last = route[^1];
        var end = new Point(last.EndX, last.EndY);
        Vector back = BackVector(new Point(last.Control2X, last.Control2Y), end);
        var start = new Point(route[0].StartX, route[0].StartY);
        Vector startBack = BackVector(new Point(route[0].Control1X, route[0].Control1Y), start);
        if (arrowOnly)
        {
            return twoWay ? Both(ArrowHead(end, back), ArrowHead(start, startBack)) : ArrowHead(end, back);
        }

        var segments = new PathSegment[route.Length];
        for (int i = 0; i < route.Length; i++)
        {
            var piece = route[i];
            var pieceEnd = new Point(piece.EndX, piece.EndY);
            if (i == route.Length - 1 && hasArrowHead)
            {
                pieceEnd += back;
            }

            segments[i] = new BezierSegment(
                new Point(piece.Control1X, piece.Control1Y),
                new Point(piece.Control2X, piece.Control2Y),
                pieceEnd,
                true);
        }

        return new PathFigureCollection(1) { new PathFigure(twoWay && hasArrowHead ? start + startBack : start, segments, false) };
    }

    /// <summary>Where the source's layer ends, as the visible plates see it (top-down the row ends above the plate's bottom margin).</summary>
    private static double? ResolveFarEdge(
        IStagingVertex? sourceVertex,
        IReadOnlyDictionary<IStagingVertex, double>? layerFarEdges,
        StagingLayoutOrientation orientation,
        PlateInsets insets)
    {
        if (sourceVertex == null || layerFarEdges == null || !layerFarEdges.TryGetValue(sourceVertex, out double farEdge))
        {
            return null;
        }

        return orientation == StagingLayoutOrientation.LeftToRight ? farEdge : farEdge - insets.Bottom;
    }

    /// <summary>The card's plate inside its vertex control (the control is larger by the plate's margin).</summary>
    private static EdgeRect VisibleRect(Point centre, Size size, PlateInsets insets) => new(
        centre.X - (size.Width / 2.0),
        centre.Y - (size.Height / 2.0) + insets.Top,
        size.Width,
        Math.Max(0.0, size.Height - insets.Top - insets.Bottom));

    /// <summary>The vector from the arrow tip back along the edge, one arrowhead long.</summary>
    private static Vector BackVector(Point from, Point tip)
    {
        Vector v = from - tip;
        if (v.Length < 0.001)
        {
            v = new Vector(0, -1);
        }

        return v / v.Length * ArrowLength;
    }

    private static PathFigureCollection Both(PathFigureCollection a, PathFigureCollection b)
    {
        foreach (var figure in b) a.Add(figure);
        return a;
    }

    private static PathFigureCollection ArrowHead(Point tip, Vector back)
    {
        var normal = new Vector(-back.Y, back.X) / ArrowLength * ArrowHalfWidth;
        return new PathFigureCollection(1)
        {
            new PathFigure(
                tip,
                new PathSegment[]
                {
                    new LineSegment(tip + back - normal, true),
                    new LineSegment(tip + back + normal, true)
                },
                true)
        };
    }
}
