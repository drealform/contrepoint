using System;
using System.Linq;
using QuikGraph;
using WonderBuild.Core.Configuration;

namespace WonderBuild.Presentation.Staging.ViewModels.Graph;

public static class LoadingGraphFactory
{
    private static readonly string[] ColorPalette =
    [
        "#00F0FF", "#7928CA", "#FF007F", "#00FF66",
        "#FFB800", "#FF3366", "#A855F7", "#38BDF8",
        "#F43F5E", "#10B981", "#E11D48", "#06B6D4"
    ];

    private static readonly string[] MonochromePalette =
    [
        "#FAFAFA", "#F0F0F0", "#E6E6E6", "#DCDCDC",
        "#D2D2D2", "#C8C8C8", "#BEBEBE", "#B4B4B4",
        "#AAAAAA", "#A0A0A0", "#969696", "#8C8C8C"
    ];

    private static readonly string[] GlyphGeometries =
    [
        "M 0,4 L 4,0 L 8,4 L 4,8 Z",              // Diamond
        "M 0,0 L 8,0 L 8,8 L 0,8 Z",              // Square
        "M 4,0 L 8,8 L 0,8 Z",                    // Triangle Up
        "M 0,0 L 8,0 L 4,8 Z",                    // Triangle Down
        "M 3,0 L 5,0 L 5,3 L 8,3 L 8,5 L 5,5 L 5,8 L 3,8 L 3,5 L 0,5 L 0,3 L 3,3 Z", // Cross
        "M 0,4 L 3,1 L 5,7 L 8,4",                // Wave/Spark
        "M 4,0 A 4,4 0 1 0 4,8 A 4,4 0 1 0 4,0 Z" // Ring/Circle
    ];

    // Strictly 2 signs: Ancient astronomical symbol + Hebrew letter
    private static readonly (string Id, string Label)[] SatelliteSpecs =
    [
        ("spin_aleph", "☿"),  // Mercury · Aleph
        ("spin_beth",  "♀"),  // Venus · Beth
        ("spin_gimel", "♁"),  // Earth · Gimel
        ("spin_dalet", "♂\uFE0E"),  // Mars · Dalet
        ("spin_he",    "♃"),  // Jupiter · He
        ("spin_vav",   "♄"),  // Saturn · Vav
        ("spin_zayin", "♅"),  // Uranus · Zayin
        ("spin_het",   "♆"),  // Neptune · Het
        ("spin_tet",   "♇"),  // Pluto · Tet
        ("spin_yod",   "⚳"),  // Ceres · Yod
        ("spin_kaf",   "⚴"),  // Pallas · Kaf
        ("spin_lamed", "⚵")   // Juno · Lamed
    ];

    private static readonly double[] SizeTiers = [22.0, 24.0, 26.0, 28.0, 30.0, 32.0, 34.0, 36.0, 38.0, 40.0, 42.0, 44.0];

    public static StagingGraph Create(double intensity, CelestialGraphTheme theme = CelestialGraphTheme.CopernicanHeliocentric)
    {
        var graph = new StagingGraph();
        double normalizedIntensity = Math.Clamp(intensity > 1.0 ? intensity / 100.0 : intensity, 0.0, 1.0);
        double effectiveIntensity = Math.Max(normalizedIntensity, 0.25);
        double baseSpeed = 1.0 * effectiveIntensity;
        var rng = Random.Shared;

        var palette = theme == CelestialGraphTheme.AquinasNaturalLaw ? MonochromePalette : ColorPalette;
        var shuffledColors = palette.OrderBy(_ => rng.Next()).ToArray();
        string GetRandomGlyph() => GlyphGeometries[rng.Next(GlyphGeometries.Length)];

        // Central Star: Sun (☉) + Aleph (א)
        var core = new LoadingNodeVertex
        {
            Id = "spin_core",
            Label = "☉ א",
            AccentColor = shuffledColors[0],
            NodeSize = rng.Next(76, 88),
            OrbitRadius = 0,
            OrbitSpeedRadPerSec = 0,
            CurrentAngleRad = 0,
            SymbolGeometry = GetRandomGlyph()
        };

        int count = Math.Clamp(3 + (int)(normalizedIntensity * 5), 3, SatelliteSpecs.Length);
        var satellites = new LoadingNodeVertex[count];
        var shuffledSizes = SizeTiers.OrderBy(_ => rng.Next()).ToArray();

        // Concentric planetary orbits with distinct radial spacing
        const double minOrbitRadius = 140.0;
        const double orbitStep = 55.0;

        for (int i = 0; i < count; i++)
        {
            double orbitRadius = minOrbitRadius + (i * orbitStep);
            // Outer planets have higher overall speed range while retaining randomness
            double outerFactor = 1.0 + (0.2 * i);
            double orbitSpeed = baseSpeed * outerFactor * (0.6 + (0.8 * rng.NextDouble()));

            satellites[i] = new LoadingNodeVertex
            {
                Id = SatelliteSpecs[i].Id,
                Label = SatelliteSpecs[i].Label,
                AccentColor = shuffledColors[(i + 1) % shuffledColors.Length],
                NodeSize = shuffledSizes[i % shuffledSizes.Length],
                OrbitRadius = orbitRadius,
                OrbitSpeedRadPerSec = orbitSpeed,
                CurrentAngleRad = (2.0 * Math.PI * i) / count,
                SymbolGeometry = GetRandomGlyph()
            };
        }

        graph.AddVertex(core);
        foreach (var sat in satellites)
        {
            graph.AddVertex(sat);
        }

        // Planetary Satellites (Moons orbiting parent planets)
        int moonHostCount = Math.Clamp(count / 3, 2, 4);
        var moonParents = satellites.OrderBy(_ => rng.Next()).Take(moonHostCount);

        int moonGroupIndex = 0;
        foreach (var parent in moonParents)
        {
            int subCount = rng.Next(2, 5);
            double subRadius = (parent.NodeSize / 2.0) + rng.Next(22, 34);

            double subDirection = rng.Next(2) == 0 ? 1.0 : -1.0;
            double subSpeed = (baseSpeed * 2.2 + rng.NextDouble() * 0.8) * subDirection;

            for (int s = 0; s < subCount; s++)
            {
                var subOrbiter = new LoadingNodeVertex
                {
                    Id = $"{parent.Id}_sub_{s}",
                    Label = string.Empty,
                    AccentColor = shuffledColors[(moonGroupIndex + s + 2) % shuffledColors.Length],
                    NodeSize = rng.Next(12, 16),
                    OrbitRadius = subRadius,
                    OrbitSpeedRadPerSec = subSpeed,
                    CurrentAngleRad = (2.0 * Math.PI * s) / subCount,
                    SymbolGeometry = GetRandomGlyph(),
                    ParentSatelliteId = parent.Id
                };
                graph.AddVertex(subOrbiter);
            }

            moonGroupIndex++;
        }

        graph.SpinnerIntensity = intensity;

        int initialRayCount = 1 + (int)Math.Round(normalizedIntensity * 3.0);
        initialRayCount = Math.Clamp(initialRayCount, 1, Math.Min(4, satellites.Length));

        var initialTargets = satellites.OrderBy(_ => rng.Next()).Take(initialRayCount);
        foreach (var target in initialTargets)
        {
            string rayColor = ComputeMediumColor(core.AccentColor, target.AccentColor);
            graph.ActiveRays.Add(new SolarRayTarget(target.Id, rayColor));
        }

        return graph;
    }

    public static string ComputeMediumColor(string hexA, string hexB)
    {
        if (string.IsNullOrWhiteSpace(hexA) || !hexA.StartsWith('#')) return hexB ?? "#4EC9B0";
        if (string.IsNullOrWhiteSpace(hexB) || !hexB.StartsWith('#')) return hexA ?? "#4EC9B0";

        try
        {
            static (byte R, byte G, byte B) ParseRgb(string hex)
            {
                var span = hex.AsSpan(1);
                if (span.Length == 8) span = span[2..];
                byte r = Convert.ToByte(span[..2].ToString(), 16);
                byte g = Convert.ToByte(span[2..4].ToString(), 16);
                byte b = Convert.ToByte(span[4..6].ToString(), 16);
                return (r, g, b);
            }

            var (r1, g1, b1) = ParseRgb(hexA);
            var (r2, g2, b2) = ParseRgb(hexB);

            byte mr = (byte)((r1 + r2) / 2);
            byte mg = (byte)((g1 + g2) / 2);
            byte mb = (byte)((b1 + b2) / 2);

            return $"#{mr:X2}{mg:X2}{mb:X2}";
        }
        catch
        {
            return "#4EC9B0";
        }
    }    
}
