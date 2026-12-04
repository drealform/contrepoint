using System;
using System.Collections.Generic;
using WonderBuild.Core.Configuration;
using WonderBuild.Core.Llm;
using WonderBuild.Presentation.ViewModels.Components;

namespace WonderBuild.Presentation.Common;

/// <summary>
/// The decorations of a timeline node, as primitives both shells draw: the task circle's, and for a plan's tab its
/// hexagon's (<see cref="PlanNodeDecorators"/>), from the same decorator setting.
/// </summary>
public static class TaskCircleDecoratorEngine
{
    // Shifted from 24.0 to 27.0 to match the 54x54 viewport (+3px radius)
    private const double Center = 27.0;

    public static DecoratorCanvasModel CalculateDecorator(TaskTabViewModel task, TaskCircleDecoratorStyle style)
    {
        ArgumentNullException.ThrowIfNull(task);

        int seed = Seed(task);
        if (task.PromptType == PromptType.Plan)
        {
            return PlanNodeDecorators.Decorator(style, task.ChallengeLevel, seed);
        }

        if (style == TaskCircleDecoratorStyle.Plain)
        {
            return new DecoratorCanvasModel(Array.Empty<DecoratorPrimitive>());
        }

        var primitives = style switch
        {
            TaskCircleDecoratorStyle.AstrolabeRings => GenerateAstrolabe(seed, task.MutationSummary.TotalMutations),
            TaskCircleDecoratorStyle.SacredGeometry => GenerateSacredGeometry(seed),
            TaskCircleDecoratorStyle.LissajousCurve => GenerateLissajous(seed),
            _ => new List<DecoratorPrimitive>()
        };

        return new DecoratorCanvasModel(primitives);
    }

    public static DecoratorCanvasModel CalculateCorona(TaskTabViewModel task, bool enabled)
    {
        ArgumentNullException.ThrowIfNull(task);

        if (task.PromptType == PromptType.Plan)
        {
            return PlanNodeDecorators.Corona(enabled, Seed(task));
        }

        if (!enabled)
        {
            return new DecoratorCanvasModel(Array.Empty<DecoratorPrimitive>());
        }

        var primitives = GenerateCorona(Seed(task));
        return new DecoratorCanvasModel(primitives);
    }

    // Stable across app starts, so a node keeps its figure after a restart.
    private static int Seed(TaskTabViewModel task) => DecoratorSeed.For(task.Id, task.Title?.Length ?? 0, task.Sequence);

    public static bool IsDashedStyle(TaskCircleDecoratorStyle style) =>
        style == TaskCircleDecoratorStyle.AstrolabeRings;

    /// <summary>
    /// Style 1: Concentric Astrolabe Rings & Dials (+3px scaled)
    /// </summary>
    private static List<DecoratorPrimitive> GenerateAstrolabe(int seed, int mutationCount)
    {
        var primitives = new List<DecoratorPrimitive>(7)
        {
            new CirclePrimitive(Center, Center, 20.0),
            new CirclePrimitive(Center, Center, 14.0),
            new CirclePrimitive(Center, Center, 8.0),
            new LinePrimitive(Center - 21, Center, Center - 17, Center),
            new LinePrimitive(Center + 17, Center, Center + 21, Center),
            new LinePrimitive(Center, Center - 21, Center, Center - 17),
            new LinePrimitive(Center, Center + 17, Center, Center + 21)
        };

        return primitives;
    }

    /// <summary>
    /// Style 2: Inscribed Sacred Geometry (+3px scaled)
    /// </summary>
    private static List<DecoratorPrimitive> GenerateSacredGeometry(int seed)
    {
        int sides = ((seed & int.MaxValue) % 3) switch
        {
            0 => 3, // Trinity / Refactoring
            1 => 4, // Tetragram / UI
            _ => 6  // Hexagon / Core Logic
        };

        var primitives = new List<DecoratorPrimitive>(2);
        var vertices = new List<(double X, double Y)>(sides);
        double radius = 22.5; // Scaled up +2.5px to sit flush / almost touching the 27px circle border
        double startAngle = -Math.PI / 2.0;

        for (int i = 0; i < sides; i++)
        {
            double theta = startAngle + (i * 2.0 * Math.PI / sides);
            vertices.Add((Center + (radius * Math.Cos(theta)), Center + (radius * Math.Sin(theta))));
        }

        primitives.Add(new PolygonPrimitive(vertices, IsClosed: true));
        primitives.Add(new CirclePrimitive(Center, Center, radius * 0.55));

        return primitives;
    }

    /// <summary>
    /// Style 3: The Radial Telemetry Corona (+3px scaled)
    /// </summary>
    public static List<DecoratorPrimitive> GenerateCorona(int seed)
    {
        var primitives = new List<DecoratorPrimitive>(36);
        var rng = new Random(seed);
        double innerRadius = 27.0;

        for (int angleDeg = 0; angleDeg < 360; angleDeg += 10)
        {
            double rad = angleDeg * Math.PI / 180.0;
            double rayLen = rng.Next(3, 9); // Extended reach: 3px to 8px (up to +2px wider)

            double x1 = Center + (innerRadius * Math.Cos(rad));
            double y1 = Center + (innerRadius * Math.Sin(rad));
            double x2 = Center + ((innerRadius + rayLen) * Math.Cos(rad));
            double y2 = Center + ((innerRadius + rayLen) * Math.Sin(rad));

            primitives.Add(new LinePrimitive(x1, y1, x2, y2));
        }

        return primitives;
    }

    private static readonly (double A, double B, double Delta)[] HarmonicPresets =
    [
        (3.0, 4.0, Math.PI / 2.0),
        (5.0, 4.0, Math.PI / 4.0),
        (3.0, 5.0, Math.PI / 2.0),
        (5.0, 6.0, Math.PI / 4.0),
        (4.0, 5.0, Math.PI / 3.0),
        (5.0, 3.0, Math.PI / 4.0),
        (7.0, 4.0, Math.PI / 4.0),
        (4.0, 3.0, Math.PI / 2.0)
    ];

    /// <summary>
    /// Style 4: The Lissajous Harmonic Curve (+3px scaled)
    /// </summary>
    private static List<DecoratorPrimitive> GenerateLissajous(int seed)
    {
        var (a, b, delta) = HarmonicPresets[(seed & int.MaxValue) % HarmonicPresets.Length];
        double amplitude = 18.0;

        int steps = 144;
        var points = new List<(double X, double Y)>(steps + 1);

        for (int i = 0; i <= steps; i++)
        {
            double t = (i / (double)steps) * 2.0 * Math.PI;
            double x = Center + (amplitude * Math.Sin((a * t) + delta));
            double y = Center + (amplitude * Math.Sin(b * t));
            points.Add((x, y));
        }

        return new List<DecoratorPrimitive>(1)
        {
            new PolygonPrimitive(points, IsClosed: true)
        };
    }
}
