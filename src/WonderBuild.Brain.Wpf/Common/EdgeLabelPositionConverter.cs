using System;
using System.Globalization;
using System.Windows;
using System.Windows.Data;
using System.Windows.Media;

namespace WonderBuild.Brain.Wpf.Common;

/// <summary>
/// Places an edge's transition label ("on defeat", "planned") at the middle of the drawn route: takes the edge
/// path's figures and returns a margin whose top-left sits just left of and above the route's midpoint.
/// </summary>
public sealed class EdgeLabelPositionConverter : IValueConverter
{
    private const double LeftShift = 24.0;
    private const double UpShift = 9.0;

    private static readonly Thickness Hidden = new(-10000, -10000, 0, 0);

    public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
    {
        if (value is not PathFigureCollection { Count: > 0 } figures || !HasLength(figures)) return Hidden;
        try
        {
            var geometry = new PathGeometry(figures);
            geometry.GetPointAtFractionLength(0.5, out var point, out _);
            return IsFinite(point) ? new Thickness(point.X - LeftShift, point.Y - UpShift, 0, 0) : Hidden;
        }
        // INVARIANT: never throw from a binding converter; WPF rethrows it as a fatal DispatcherUnhandledException.
        // GetPointAtFractionLength throws ArgumentException for an empty or zero-length route.
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException)
        {
            return Hidden;
        }
    }

    /// <summary>True when some segment point is finite and differs from its figure's start: a route with a length.</summary>
    private static bool HasLength(PathFigureCollection figures)
    {
        foreach (var figure in figures)
        {
            if (!IsFinite(figure.StartPoint)) return false;
            foreach (var segment in figure.Segments)
            {
                foreach (var p in SegmentPoints(segment))
                {
                    if (!IsFinite(p)) return false;
                    if (p != figure.StartPoint) return true;
                }
            }
        }
        return false;
    }

    private static Point[] SegmentPoints(PathSegment segment) => segment switch
    {
        LineSegment l => new[] { l.Point },
        BezierSegment b => new[] { b.Point1, b.Point2, b.Point3 },
        QuadraticBezierSegment q => new[] { q.Point1, q.Point2 },
        ArcSegment a => new[] { a.Point },
        PolyLineSegment pl => [.. pl.Points],
        PolyBezierSegment pb => [.. pb.Points],
        PolyQuadraticBezierSegment pq => [.. pq.Points],
        _ => Array.Empty<Point>()
    };

    private static bool IsFinite(Point p) => double.IsFinite(p.X) && double.IsFinite(p.Y);

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) =>
        throw new NotSupportedException();
}
