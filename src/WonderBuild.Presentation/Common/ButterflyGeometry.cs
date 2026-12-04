using System;
using System.Collections.Generic;

namespace WonderBuild.Presentation.Common;

/// <summary>
/// A bug's figure in the timeline, built from its parts so each shell can fill, stroke and colour them as it needs.
/// Lower wings come first in <see cref="LowerWings"/> and are drawn before <see cref="UpperWings"/>, which overlap them.
/// </summary>
public sealed record ButterflyFigure(
    IReadOnlyList<CirclePrimitive> UpperWings,
    IReadOnlyList<CirclePrimitive> LowerWings,
    IReadOnlyList<CirclePrimitive> InnerWings,
    PolygonPrimitive Body,
    LinePrimitive Spine,
    IReadOnlyList<LinePrimitive> Antennae,
    IReadOnlyList<CirclePrimitive> Eyespots,
    LinePrimitive Tear);

/// <summary>
/// The butterfly a bug is drawn as (both shells draw from this, so their figures cannot drift apart). The design box is
/// 56x42 centred on (0,0), y down: the same slot an Ask's rectangle takes. <see cref="Create"/> places it at a centre and
/// scale.
/// </summary>
public static class ButterflyGeometry
{
    public const double DesignWidth = 56.0;
    public const double DesignHeight = 42.0;

    /// <summary>The figure's actual extent in the design box (wing tips, antenna tips, lower wing bottoms).</summary>
    public const double Left = -23.0;
    public const double Right = 23.0;
    public const double Top = -18.0;
    public const double Bottom = 17.5;

    /// <summary>The scale of the small butterfly in a collapsed timeline's pill (about 15x13 px).</summary>
    public const double MiniScale = 0.32;

    private const double InnerWingInset = 4.0;
    private const int EllipseSegments = 20;

    public static ButterflyFigure Create(double centerX, double centerY, double scale)
    {
        CirclePrimitive Circle(double x, double y, double r) => new(centerX + x * scale, centerY + y * scale, r * scale);
        LinePrimitive Line(double x1, double y1, double x2, double y2) =>
            new(centerX + x1 * scale, centerY + y1 * scale, centerX + x2 * scale, centerY + y2 * scale);

        var upper = new[] { Circle(-12, -5, 11), Circle(12, -5, 11) };
        var lower = new[] { Circle(-9, 10, 7.5), Circle(9, 10, 7.5) };
        var inner = new[]
        {
            Circle(-9, 10, 7.5 - InnerWingInset), Circle(9, 10, 7.5 - InnerWingInset),
            Circle(-12, -5, 11 - InnerWingInset), Circle(12, -5, 11 - InnerWingInset)
        };

        return new ButterflyFigure(
            UpperWings: upper,
            LowerWings: lower,
            InnerWings: inner,
            // Abstract on purpose: one slim body and two straight antennae, so the circle wings carry the figure.
            Body: Ellipse(centerX, centerY + 2 * scale, 2.4 * scale, 13 * scale),
            Spine: Line(0, -11, 0, 15),
            Antennae: new[] { Line(-1, -10, -5, -17), Line(1, -10, 5, -17) },
            Eyespots: new[] { Circle(-13, -6, 4), Circle(13, -6, 4) },
            Tear: Line(5, -14, 19, 4));
    }

    private static PolygonPrimitive Ellipse(double centerX, double centerY, double radiusX, double radiusY)
    {
        var points = new (double X, double Y)[EllipseSegments];
        for (int i = 0; i < EllipseSegments; i++)
        {
            double angle = i * 2.0 * Math.PI / EllipseSegments;
            points[i] = (centerX + radiusX * Math.Cos(angle), centerY + radiusY * Math.Sin(angle));
        }

        return new PolygonPrimitive(points, IsClosed: true);
    }
}
