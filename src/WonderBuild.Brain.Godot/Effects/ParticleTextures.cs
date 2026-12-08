using System;
using Godot;

namespace WonderBuild.Brain.Godot.Effects;

/// <summary>
/// The textures particles are drawn with, made once in code (no image files): without one, a CpuParticles2D draws each
/// particle as a scaled square pixel. All are white with soft alpha edges, so the emitter's colour ramp tints them.
/// </summary>
internal static class ParticleTextures
{
    public const int Size = 64;

    private static Texture2D? _softDot;
    private static Texture2D? _glow;
    private static Texture2D? _sparkle;

    /// <summary>A round dot with a bright core and a soft edge: sparks and embers.</summary>
    public static Texture2D SoftDot => _softDot ??= CreateRadial(new[] { (0f, 1f), (0.3f, 0.9f), (0.65f, 0.35f), (1f, 0f) });

    /// <summary>A wide, faint halo: the flash at a burst's heart.</summary>
    public static Texture2D Glow => _glow ??= CreateRadial(new[] { (0f, 0.85f), (0.25f, 0.45f), (0.6f, 0.12f), (1f, 0f) });

    /// <summary>A four-pointed star with a glowing core: glitter that twinkles as it drifts.</summary>
    public static Texture2D Sparkle => _sparkle ??= CreateSparkle();

    /// <summary>
    /// A band, bright in its middle and fading to nothing at both edges: a Line2D drawn with it (stretched) gets a soft
    /// beam across its width instead of a hard-edged strip.
    /// </summary>
    public static Texture2D BeamProfile => _beamProfile ??= CreateBeamProfile();

    private static Texture2D? _beamProfile;

    /// <summary>A small, slightly lopsided diamond with crisp edges: a flake of a card coming apart.</summary>
    public static Texture2D Flake => _flake ??= CreateFlake();

    private static Texture2D? _flake;

    private static Texture2D CreateFlake()
    {
        var image = Image.CreateEmpty(Size, Size, false, Image.Format.Rgba8);
        float half = (Size - 1) / 2f;
        for (int y = 0; y < Size; y++)
        {
            for (int x = 0; x < Size; x++)
            {
                float u = (x - half) / half;
                float v = (y - half) / half;
                // Narrower than tall, and fuller toward one tip, as a chip or a petal.
                float width = v < 0 ? 0.62f : 0.48f;
                float d = Math.Abs(u) / width + Math.Abs(v) * 0.95f;
                float alpha = Math.Clamp((1f - d) * 7f, 0f, 1f);
                float shade = 0.82f + 0.18f * Math.Clamp(-u - v * 0.5f + 0.5f, 0f, 1f);
                image.SetPixel(x, y, new Color(shade, shade, shade, alpha));
            }
        }
        return ImageTexture.CreateFromImage(image);
    }

    private static Texture2D CreateBeamProfile()
    {
        var gradient = new Gradient();
        gradient.SetOffset(0, 0f);
        gradient.SetColor(0, new Color(1f, 1f, 1f, 0f));
        gradient.SetOffset(1, 1f);
        gradient.SetColor(1, new Color(1f, 1f, 1f, 0f));
        gradient.AddPoint(0.3f, new Color(1f, 1f, 1f, 0.35f));
        gradient.AddPoint(0.5f, new Color(1f, 1f, 1f, 1f));
        gradient.AddPoint(0.7f, new Color(1f, 1f, 1f, 0.35f));

        // Across the line's width is V: the gradient runs top to bottom.
        return new GradientTexture2D
        {
            Gradient = gradient,
            Width = 4,
            Height = Size,
            Fill = GradientTexture2D.FillEnum.Linear,
            FillFrom = new Vector2(0.5f, 0f),
            FillTo = new Vector2(0.5f, 1f)
        };
    }

    private static Texture2D CreateRadial((float Offset, float Alpha)[] stops)
    {
        var gradient = new Gradient();
        gradient.SetOffset(0, stops[0].Offset);
        gradient.SetColor(0, new Color(1f, 1f, 1f, stops[0].Alpha));
        gradient.SetOffset(1, stops[^1].Offset);
        gradient.SetColor(1, new Color(1f, 1f, 1f, stops[^1].Alpha));
        for (int i = 1; i < stops.Length - 1; i++) gradient.AddPoint(stops[i].Offset, new Color(1f, 1f, 1f, stops[i].Alpha));

        return new GradientTexture2D
        {
            Gradient = gradient,
            Width = Size,
            Height = Size,
            Fill = GradientTexture2D.FillEnum.Radial,
            FillFrom = new Vector2(0.5f, 0.5f),
            FillTo = new Vector2(0.5f, 0f)
        };
    }

    private static Texture2D CreateSparkle()
    {
        var image = Image.CreateEmpty(Size, Size, false, Image.Format.Rgba8);
        float half = (Size - 1) / 2f;
        for (int y = 0; y < Size; y++)
        {
            for (int x = 0; x < Size; x++)
            {
                float u = Math.Abs(x - half) / half;
                float v = Math.Abs(y - half) / half;
                // Two thin rays (thinning toward their tips) and a round core.
                float rays = MathF.Exp(-u * u * 90f) * (1f - v) + MathF.Exp(-v * v * 90f) * (1f - u);
                float core = MathF.Exp(-(u * u + v * v) * 22f);
                float alpha = Math.Clamp(rays * 0.95f + core, 0f, 1f);
                image.SetPixel(x, y, new Color(1f, 1f, 1f, alpha));
            }
        }
        return ImageTexture.CreateFromImage(image);
    }
}
