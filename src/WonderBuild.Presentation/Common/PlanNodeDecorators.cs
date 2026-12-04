using System;
using System.Collections.Generic;
using System.Linq;
using WonderBuild.Core.Configuration;
using WonderBuild.Core.History;

namespace WonderBuild.Presentation.Common;

/// <summary>
/// One corner of a plan's hexagon in the timeline: its ring, and either a small star (no task there) or a progress
/// bead for a planned task. Coordinates are in the node's 64x64 space (<see cref="PlanNodeDecorators"/>).
/// </summary>
public sealed record PlanCornerMark(double X, double Y, double RingRadius, PlanTaskStatus? Bead, bool IsMerged)
{
    internal CelestialGraphTheme Theme { get; init; }

    public bool HasBead => Bead != null;
    public bool HasStar => Bead == null;

    /// <summary>A task that has not started is drawn as an open bead.</summary>
    public bool IsHollow => Bead == PlanTaskStatus.Pending;
    public bool HasCore => HasBead && !IsHollow;

    public double RingDiameter => RingRadius * 2;
    public double RingLeft => X - RingRadius;
    public double RingTop => Y - RingRadius;
    public double BeadSize => IsMerged ? 10.5 : 7.0;
    public double CoreSize => IsMerged ? 4.0 : 3.0;

    public string BeadColorHex
    {
        get
        {
            var palette = CelestialThemePalette.GetTimelinePalette(Theme);
            return Bead switch
            {
                PlanTaskStatus.Applied => palette.AppliedHex,
                PlanTaskStatus.Generating => palette.ModerateHex,
                PlanTaskStatus.Staged or PlanTaskStatus.Completed => palette.HighHex,
                PlanTaskStatus.Failed => palette.FailedHex,
                PlanTaskStatus.Paused or PlanTaskStatus.Cancelled or PlanTaskStatus.Dropped or PlanTaskStatus.Rejected => palette.MutedHex,
                _ => CelestialThemePalette.GetPlanPalette(Theme).AccentSoftHex
            };
        }
    }
}

/// <summary>
/// The plan's node in the timeline (docs/plan-feature.md): a pointed hexagon frame, the user's decorator style and
/// telemetry corona fitted to it (as the task circle's, from the same setting), and the corner marks that show the
/// plan's progress. Both shells draw from these, so their figures cannot drift apart.
/// </summary>
public static class PlanNodeDecorators
{
    public const double Size = 64.0;
    public const double Center = 32.0;
    public const double Radius = 23.0;
    public const double CornerRingRadius = 6.0;
    public const double MergedRingRadius = 7.5;

    /// <summary>Corners the beads can use; more tasks than this share the last one.</summary>
    public const int Corners = 6;

    // Least advanced first: a problem shows before progress, then the earliest step of progress.
    private static readonly PlanTaskStatus[] LeastAdvancedFirst =
    {
        PlanTaskStatus.Failed, PlanTaskStatus.Cancelled, PlanTaskStatus.Dropped, PlanTaskStatus.Paused, PlanTaskStatus.Pending,
        PlanTaskStatus.Generating, PlanTaskStatus.Staged, PlanTaskStatus.Completed, PlanTaskStatus.Rejected, PlanTaskStatus.Applied
    };

    /// <summary>A corner of a pointed hexagon (corner 0 at the top, clockwise), at <paramref name="radius"/>, turned by <paramref name="turnDegrees"/>.</summary>
    public static (double X, double Y) Corner(int index, double radius = Radius, double turnDegrees = 0)
    {
        double angle = (-90.0 + 60.0 * index + turnDegrees) * Math.PI / 180.0;
        return (Center + radius * Math.Cos(angle), Center + radius * Math.Sin(angle));
    }

    /// <summary>The hexagon's outline (the node's body).</summary>
    public static IReadOnlyList<(double X, double Y)> Outline() => Hexagon(Radius);

    /// <summary>
    /// The corner marks for a plan whose tasks are <paramref name="statuses"/> in run order. Up to six tasks each get a
    /// corner, from the top, clockwise; with seven or eight the sixth corner holds a bigger bead for tasks six to eight
    /// that shows the least advanced of them. Corners without a task keep a star.
    /// </summary>
    public static IReadOnlyList<PlanCornerMark> CornerMarks(
        IReadOnlyList<PlanTaskStatus>? statuses,
        CelestialGraphTheme theme = CelestialGraphTheme.CopernicanHeliocentric)
    {
        statuses ??= Array.Empty<PlanTaskStatus>();
        bool merged = statuses.Count > Corners;
        var marks = new List<PlanCornerMark>(Corners);
        for (int i = 0; i < Corners; i++)
        {
            var (x, y) = Corner(i);
            bool isMergedCorner = merged && i == Corners - 1;
            PlanTaskStatus? bead = isMergedCorner ? LeastAdvanced(statuses.Skip(Corners - 1))
                : i < statuses.Count ? statuses[i]
                : null;
            marks.Add(new PlanCornerMark(x, y, isMergedCorner ? MergedRingRadius : CornerRingRadius, bead, isMergedCorner)
            {
                Theme = theme
            });
        }

        return marks;
    }

    public static PlanTaskStatus LeastAdvanced(IEnumerable<PlanTaskStatus> statuses) =>
        statuses.OrderBy(s => Array.IndexOf(LeastAdvancedFirst, s)).First();

    /// <summary>The user's decorator style inside the hexagon. The sacred figure follows the plan's difficulty.</summary>
    public static DecoratorCanvasModel Decorator(TaskCircleDecoratorStyle style, string? challengeLevel, int seed)
    {
        var primitives = style switch
        {
            TaskCircleDecoratorStyle.AstrolabeRings => Astrolabe(),
            TaskCircleDecoratorStyle.SacredGeometry => Sacred(challengeLevel),
            TaskCircleDecoratorStyle.LissajousCurve => Lissajous(seed),
            _ => new List<DecoratorPrimitive>()
        };
        return new DecoratorCanvasModel(primitives);
    }

    /// <summary>The telemetry corona: short rays standing out of each edge.</summary>
    public static DecoratorCanvasModel Corona(bool enabled, int seed)
    {
        if (!enabled) return new DecoratorCanvasModel(Array.Empty<DecoratorPrimitive>());

        var rng = new Random(seed);
        var primitives = new List<DecoratorPrimitive>(24);
        for (int edge = 0; edge < Corners; edge++)
        {
            var a = Corner(edge);
            var b = Corner(edge + 1);
            double nx = (a.X + b.X) / 2 - Center, ny = (a.Y + b.Y) / 2 - Center;
            double length = Math.Sqrt(nx * nx + ny * ny);
            nx /= length;
            ny /= length;
            for (int k = 1; k <= 4; k++)
            {
                double f = k / 5.0;
                double sx = a.X + (b.X - a.X) * f + nx * 2, sy = a.Y + (b.Y - a.Y) * f + ny * 2;
                double ray = rng.Next(3, 9);
                primitives.Add(new LinePrimitive(sx, sy, sx + nx * ray, sy + ny * ray));
            }
        }

        return new DecoratorCanvasModel(primitives);
    }

    // --- Styles ---

    private static List<DecoratorPrimitive> Astrolabe()
    {
        var primitives = new List<DecoratorPrimitive>
        {
            new PolygonPrimitive(Hexagon(Radius * 0.78), IsClosed: true),
            new PolygonPrimitive(Hexagon(Radius * 0.55), IsClosed: true),
            new PolygonPrimitive(Hexagon(Radius * 0.32), IsClosed: true)
        };
        for (int i = 0; i < Corners; i++)
        {
            var (x1, y1) = Corner(i, Radius * 0.84);
            var (x2, y2) = Corner(i, Radius * 0.98);
            primitives.Add(new LinePrimitive(x1, y1, x2, y2));
        }

        return primitives;
    }

    private static List<DecoratorPrimitive> Sacred(string? challengeLevel) => challengeLevel?.ToLowerInvariant() switch
    {
        // A light plan: a triangle and a circle.
        "trivial" or "low" => new List<DecoratorPrimitive>
        {
            new PolygonPrimitive(new[] { Corner(0, Radius * 0.95), Corner(2, Radius * 0.95), Corner(4, Radius * 0.95) }, IsClosed: true),
            new CirclePrimitive(Center, Center, Radius * 0.45)
        },
        // A heavy plan: nested hexagons, the outer one turned.
        "high" or "complex" => new List<DecoratorPrimitive>
        {
            new PolygonPrimitive(Hexagon(Radius * 0.72, turnDegrees: 30), IsClosed: true),
            new PolygonPrimitive(Hexagon(Radius * 0.42), IsClosed: true)
        },
        // Moderate, or not known: the hexagram through the corners.
        _ => new List<DecoratorPrimitive>
        {
            new PolygonPrimitive(new[] { Corner(0), Corner(2), Corner(4) }, IsClosed: true),
            new PolygonPrimitive(new[] { Corner(1), Corner(3), Corner(5) }, IsClosed: true)
        }
    };

    private static readonly (double A, double B, double Delta)[] HarmonicPresets =
    [
        (3.0, 4.0, Math.PI / 2.0),
        (5.0, 4.0, Math.PI / 4.0),
        (3.0, 5.0, Math.PI / 2.0),
        (4.0, 5.0, Math.PI / 3.0)
    ];

    private static List<DecoratorPrimitive> Lissajous(int seed)
    {
        var (a, b, delta) = HarmonicPresets[(seed & int.MaxValue) % HarmonicPresets.Length];
        const double amplitude = 15.0;
        const int steps = 144;
        var points = new List<(double X, double Y)>(steps + 1);
        for (int i = 0; i <= steps; i++)
        {
            double t = i / (double)steps * 2.0 * Math.PI;
            points.Add((Center + amplitude * Math.Sin(a * t + delta), Center + amplitude * Math.Sin(b * t)));
        }

        return new List<DecoratorPrimitive> { new PolygonPrimitive(points, IsClosed: true) };
    }

    private static IReadOnlyList<(double X, double Y)> Hexagon(double radius, double turnDegrees = 0) =>
        Enumerable.Range(0, Corners).Select(i => Corner(i, radius, turnDegrees)).ToList();
}
