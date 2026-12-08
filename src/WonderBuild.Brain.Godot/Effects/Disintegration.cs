using System;
using System.Collections.Generic;
using Godot;
using WonderBuild.Brain.Godot.Themes;

namespace WonderBuild.Brain.Godot.Effects;

/// <summary>
/// A removed card disintegrates (a gommage): a copy of its pixels is eaten away from one side by a ragged, glowing edge,
/// and the edge sheds flakes of the card that drift up and away, turning as they fade. The copy lives on its own layer
/// over the window, so the card itself can leave the graph at once.
/// </summary>
public static class Disintegration
{
    private const float DissolveSeconds = 1.15f;
    private const float FlakeLifetime = 1.5f;
    private const float StaggerSeconds = 0.07f;
    private const float MaxStagger = 0.6f;

    private const string ShaderCode = @"
shader_type canvas_item;
uniform sampler2D noise_tex : filter_linear, repeat_enable;
uniform vec2 noise_scale = vec2(1.0, 1.0);
uniform float progress = 0.0;
uniform float edge_width = 0.08;
uniform vec4 edge_color : source_color = vec4(1.0, 0.8, 0.5, 1.0);

void fragment() {
    vec4 card = texture(TEXTURE, UV);
    float n = texture(noise_tex, UV * noise_scale).r;
    // A ragged front sweeping left to right: noise breaks it into flakes.
    float v = mix(n, UV.x, 0.6);
    if (v < progress) discard;
    float edge = 1.0 - smoothstep(0.0, edge_width, v - progress);
    COLOR = vec4(mix(card.rgb, edge_color.rgb, edge * edge_color.a), card.a);
}";

    /// <summary>
    /// Nodes that, while shown, cover the graph (Inspect's modal): a card's pixels would be theirs, so nothing plays.
    /// </summary>
    public const string GraphCoverGroup = "graph_cover";

    private static Shader? _shader;
    private static ulong _frameRead = ulong.MaxValue;
    private static Image? _frame;
    private static int _playedThisFrame;
    private static Texture2D? _noise;

    /// <summary>
    /// Plays the effect for <paramref name="cards"/> (shown now, about to leave), one shortly after another, and hides
    /// them. A card that is still there a few seconds later is shown again, so a removal that did not happen leaves no gap.
    /// </summary>
    public static void Play(Node host, IReadOnlyList<Control> cards, Color edgeColor)
    {
        ArgumentNullException.ThrowIfNull(host);
        ArgumentNullException.ThrowIfNull(cards);
        if (!GodotVfxHelper.AreEffectsEnabled || cards.Count == 0 || !host.IsInsideTree()) return;

        foreach (var cover in host.GetTree().GetNodesInGroup(GraphCoverGroup))
        {
            if (cover is CanvasItem { } item && item.IsVisibleInTree()) return;
        }

        var viewport = host.GetViewport();
        var screen = viewport.GetVisibleRect();
        // The last drawn frame: every card is still on it. Read once per frame, however many removals ask
        // (Reject open rejects the changes one by one); those cards follow each other as one cascade.
        ulong frameNumber = Engine.GetProcessFrames();
        if (frameNumber != _frameRead || _frame == null)
        {
            _frame = viewport.GetTexture().GetImage();
            _frameRead = frameNumber;
            _playedThisFrame = 0;
            // A whole window's pixels: let them go once this frame is done.
            Callable.From(() => _frame = null).CallDeferred();
        }
        var frame = _frame;
        if (frame == null || frame.IsEmpty()) return;
        var pixelsPerUnit = new Vector2(frame.GetWidth() / screen.Size.X, frame.GetHeight() / screen.Size.Y);
        var frameBounds = new Rect2I(Vector2I.Zero, frame.GetSize());

        var layer = new CanvasLayer { Name = "Disintegration", Layer = 110 };
        viewport.AddChild(layer);

        float longest = 0f;
        int shown = 0;
        int earlier = _playedThisFrame;
        foreach (var card in cards)
        {
            if (!GodotObject.IsInstanceValid(card) || !card.IsVisibleInTree()) continue;

            var transform = card.GetGlobalTransformWithCanvas();
            var area = new Rect2(transform.Origin, card.Size * transform.Scale);
            var pixels = new Rect2I(
                (Vector2I)((area.Position - screen.Position) * pixelsPerUnit).Floor(),
                (Vector2I)(area.Size * pixelsPerUnit).Ceil()).Intersection(frameBounds);
            if (pixels.Size.X < 4 || pixels.Size.Y < 4) continue;

            float delay = Math.Min((earlier + shown) * StaggerSeconds, MaxStagger);
            var shownArea = new Rect2(screen.Position + (Vector2)pixels.Position / pixelsPerUnit, (Vector2)pixels.Size / pixelsPerUnit);
            Dissolve(layer, frame.GetRegion(pixels), shownArea, edgeColor, delay);
            HideUntilGone(card);
            longest = Math.Max(longest, delay + DissolveSeconds + FlakeLifetime);
            shown++;
        }

        _playedThisFrame += shown;
        if (shown == 0)
        {
            layer.QueueFree();
            return;
        }

        layer.GetTree().CreateTimer(longest + 0.2).Timeout += () =>
        {
            if (GodotObject.IsInstanceValid(layer)) layer.QueueFree();
        };
    }

    private static void Dissolve(CanvasLayer layer, Image snapshot, Rect2 area, Color edgeColor, float delay)
    {
        var material = new ShaderMaterial { Shader = _shader ??= new Shader { Code = ShaderCode } };
        material.SetShaderParameter("noise_tex", Noise);
        // Flakes about 14 units across, whatever the card's size.
        material.SetShaderParameter("noise_scale", area.Size / 110f);
        material.SetShaderParameter("progress", 0f);
        material.SetShaderParameter("edge_color", edgeColor.Lightened(0.35f));

        var texture = ImageTexture.CreateFromImage(snapshot);
        var copy = new Sprite2D
        {
            Name = "Card",
            Texture = texture,
            Centered = false,
            Position = area.Position,
            Scale = area.Size / (Vector2)snapshot.GetSize(),
            Material = material
        };
        layer.AddChild(copy);

        Color body = AverageColor(snapshot);
        var flakes = CreateFlakes(area.Size.Y, edgeColor, body);
        flakes.Position = area.Position + new Vector2(0f, area.Size.Y / 2f);
        layer.AddChild(flakes);
        var embers = CreateEmbers(area.Size.Y, edgeColor);
        embers.Position = flakes.Position;
        layer.AddChild(embers);

        // The front's place across the card: the shader's v = 0.4·noise + 0.6·x reaches x where progress ≈ 0.2 + 0.6·x.
        void Step(float progress)
        {
            if (!GodotObject.IsInstanceValid(copy)) return;
            material.SetShaderParameter("progress", progress);
            float x = Math.Clamp((progress - 0.2f) / 0.6f, 0f, 1f);
            var at = area.Position + new Vector2(area.Size.X * x, area.Size.Y / 2f);
            flakes.Position = at;
            embers.Position = at;
        }

        var tween = copy.CreateTween();
        tween.TweenInterval(delay);
        tween.TweenCallback(Callable.From(() =>
        {
            flakes.Emitting = true;
            embers.Emitting = true;
        }));
        tween.TweenMethod(Callable.From<float>(Step), 0f, 1.02f, DissolveSeconds).SetTrans(Tween.TransitionType.Sine).SetEase(Tween.EaseType.In);
        tween.TweenCallback(Callable.From(() =>
        {
            flakes.Emitting = false;
            embers.Emitting = false;
            copy.QueueFree();
        }));
    }

    /// <summary>Flakes of the card itself: they leave hot from the edge, take the card's colour, drift up and fade.</summary>
    private static CpuParticles2D CreateFlakes(float height, Color edgeColor, Color body) => new()
    {
        Name = "Flakes",
        Emitting = false,
        Amount = Math.Clamp((int)(height / 2.2f), 28, 140),
        Lifetime = FlakeLifetime,
        LocalCoords = false,
        Texture = ParticleTextures.Flake,
        // Mixed, not added: a card's own dark colours would vanish as added light.
        Material = new CanvasItemMaterial { BlendMode = CanvasItemMaterial.BlendModeEnum.Mix },
        EmissionShape = CpuParticles2D.EmissionShapeEnum.Rectangle,
        EmissionRectExtents = new Vector2(4f, height / 2f),
        Direction = new Vector2(0.45f, -1f).Normalized(),
        Spread = 38f,
        Gravity = new Vector2(22f, -30f),
        InitialVelocityMin = 20f,
        InitialVelocityMax = 85f,
        DampingMin = 4f,
        DampingMax = 14f,
        AngleMin = 0f,
        AngleMax = 360f,
        AngularVelocityMin = -170f,
        AngularVelocityMax = 170f,
        ScaleAmountMin = 0.07f,
        ScaleAmountMax = 0.17f,
        ScaleAmountCurve = GodotVfxHelper.CreateCurve((0f, 0.7f), (0.15f, 1f), (1f, 0.35f)),
        ColorRamp = GodotVfxHelper.CreateRamp(
            (0f, edgeColor.Lightened(0.4f)),
            (0.18f, body.Lerp(edgeColor, 0.35f)),
            (0.6f, GodotVfxHelper.Faded(body, 0.85f)),
            (1f, GodotVfxHelper.Faded(body, 0f)))
    };

    /// <summary>A few glowing motes along the edge, for its light.</summary>
    private static CpuParticles2D CreateEmbers(float height, Color edgeColor) => new()
    {
        Name = "Embers",
        Emitting = false,
        Amount = Math.Clamp((int)(height / 6f), 10, 48),
        Lifetime = 0.9f,
        LocalCoords = false,
        Texture = ParticleTextures.SoftDot,
        Material = GodotVfxHelper.CreateParticleMaterial(),
        EmissionShape = CpuParticles2D.EmissionShapeEnum.Rectangle,
        EmissionRectExtents = new Vector2(2f, height / 2f),
        Direction = new Vector2(0.3f, -1f).Normalized(),
        Spread = 30f,
        Gravity = new Vector2(10f, -45f),
        InitialVelocityMin = 10f,
        InitialVelocityMax = 45f,
        ScaleAmountMin = 0.05f,
        ScaleAmountMax = 0.12f,
        ScaleAmountCurve = GodotVfxHelper.CreateCurve((0f, 1f), (1f, 0f)),
        ColorRamp = GodotVfxHelper.CreateRamp(
            (0f, Colors.White),
            (0.3f, edgeColor.Lightened(0.3f)),
            (1f, GodotVfxHelper.Faded(edgeColor, 0f)))
    };

    private static void HideUntilGone(Control card)
    {
        var before = card.Modulate;
        card.Modulate = new Color(before.R, before.G, before.B, 0f);
        card.GetTree().CreateTimer(4.0).Timeout += () =>
        {
            if (GodotObject.IsInstanceValid(card) && card.IsInsideTree()) card.Modulate = before;
        };
    }

    private static Color AverageColor(Image snapshot)
    {
        var small = (Image)snapshot.Duplicate();
        small.Resize(1, 1, Image.Interpolation.Bilinear);
        var color = small.GetPixel(0, 0);
        return new Color(color.R, color.G, color.B, 1f);
    }

    /// <summary>Flat cells (cellular noise): the card breaks away in flakes, not in a smooth smear.</summary>
    private static Texture2D Noise => _noise ??= CreateNoise();

    private static Texture2D CreateNoise()
    {
        var noise = new FastNoiseLite
        {
            NoiseType = FastNoiseLite.NoiseTypeEnum.Cellular,
            CellularReturnType = FastNoiseLite.CellularReturnTypeEnum.CellValue,
            Frequency = 0.06f,
            Seed = 7
        };
        return ImageTexture.CreateFromImage(noise.GetSeamlessImage(128, 128));
    }

    /// <summary>The theme's colour for an edge eating a card away.</summary>
    public static Color EdgeColorFor(bool rejected) => rejected ? WpfColors.AccentDanger : WpfColors.AccentPrimary;
}
