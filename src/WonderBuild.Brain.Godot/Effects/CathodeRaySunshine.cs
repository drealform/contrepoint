using System;
using Godot;
using WonderBuild.Brain.Godot.Themes;

namespace WonderBuild.Brain.Godot.Effects;

/// <summary>
/// "Cathode Ray Sunshine", played when the last change of a task is applied: a geometric blue star flashes in, fires a
/// big white-yellow particle laser across the whole window, and is gone again within about two and a half seconds. The whole plan
/// done plays the grand variant: a star 2.4 times the plain one, three wider beams, and twice as long (about five seconds).
/// Drawn on its own canvas layer over everything, and never takes the mouse.
/// </summary>
public static class CathodeRaySunshine
{
    private const float Duration = 2.6f;
    private const float StarRadius = 46f;
    private const float FireAt = 0.32f;
    private const float BeamLife = 1.55f;

    private static readonly Color StarDeep = new(0.08f, 0.25f, 0.85f);
    private static readonly Color StarBlue = new(0.18f, 0.48f, 1f);
    private static readonly Color StarLight = new(0.56f, 0.83f, 1f);
    private static readonly Color BeamWhite = new(1f, 1f, 0.96f);
    private static readonly Color BeamYellow = new(1f, 0.93f, 0.55f);
    private static readonly Color BeamGold = new(1f, 0.78f, 0.2f);

    /// <summary>
    /// The grand variant (the whole plan done): its star size, its beams' width, how much slower it plays (every
    /// timing stretched), and the turn between its three beams.
    /// </summary>
    private const float GrandScale = 2.4f;
    private const float GrandBeamWidth = 1.6f;
    private const float GrandTime = 2f;
    private const float GrandFan = 0.38f;

    private static ulong _lastPlayedMs;
    private static bool _lastWasGrand;
    private static CanvasLayer? _playing;

    /// <summary>
    /// Plays the effect from <paramref name="origin"/> (a point of <paramref name="host"/>'s viewport, kept inside it).
    /// A second call within a second is ignored, so two graph views noticing the same task cannot play it twice.
    /// <paramref name="grand"/> (the whole plan done): a bigger star firing three beams, which replaces a plain one just
    /// started for the same apply.
    /// </summary>
    public static void Play(Node host, Vector2 origin, bool grand = false)
    {
        ArgumentNullException.ThrowIfNull(host);
        if (!GodotVfxHelper.AreEffectsEnabled || !GodotObject.IsInstanceValid(host) || !host.IsInsideTree()) return;
        // Turned off in the canvas menu (saved).
        if (WonderBuild.Core.Configuration.UserSettingsManager.Instance.Current.DisableCathodeRaySunshine) return;

        ulong now = Time.GetTicksMsec();
        bool recent = _lastPlayedMs != 0 && now - _lastPlayedMs < 1000;
        if (recent && (!grand || _lastWasGrand)) return;
        if (recent && GodotObject.IsInstanceValid(_playing)) _playing!.QueueFree();
        _lastPlayedMs = now;
        _lastWasGrand = grand;

        float size = grand ? GrandScale : 1f;
        float time = grand ? GrandTime : 1f;
        var viewport = host.GetViewport();
        var screen = viewport.GetVisibleRect();
        float margin = 70f * size;
        origin = new Vector2(
            Math.Clamp(origin.X, screen.Position.X + margin, Math.Max(screen.Position.X + margin, screen.End.X - margin)),
            Math.Clamp(origin.Y, screen.Position.Y + margin, Math.Max(screen.Position.Y + margin, screen.End.Y - margin)));

        var layer = new CanvasLayer { Name = "CathodeRaySunshine", Layer = 120 };
        viewport.AddChild(layer);
        _playing = layer;

        bool light = WpfColors.IsLightTheme;
        var material = GodotVfxHelper.CreateParticleMaterial();

        var flash = BuildScreenFlash(screen, light);
        layer.AddChild(flash);

        // The beam heads across the window: toward its far side, a little off the horizontal.
        var center = screen.GetCenter();
        var toCenter = center - origin;
        var direction = toCenter.Length() < 40f ? new Vector2(1f, -0.22f).Normalized() : toCenter.Normalized();
        float length = screen.Size.Length() * 1.15f;
        var beams = grand
            ? new[] { -GrandFan, 0f, GrandFan }
            : new[] { 0f };
        var beamNodes = new Node2D[beams.Length];
        for (int i = 0; i < beams.Length; i++)
        {
            beamNodes[i] = BuildBeam(origin, direction.Rotated(beams[i]), length, material, light, grand ? GrandBeamWidth : 1f, time);
            layer.AddChild(beamNodes[i]);
        }

        var star = BuildStar(origin, material, light);
        layer.AddChild(star);

        Animate(layer, star, beamNodes, flash, light, size, time);
    }

    private static ColorRect BuildScreenFlash(Rect2 screen, bool light) => new()
    {
        Name = "Flash",
        Position = screen.Position,
        Size = screen.Size,
        MouseFilter = Control.MouseFilterEnum.Ignore,
        Color = light ? new Color(1f, 0.9f, 0.45f, 0f) : new Color(1f, 0.97f, 0.82f, 0f),
        Material = light ? null : new CanvasItemMaterial { BlendMode = CanvasItemMaterial.BlendModeEnum.Add }
    };

    private static Node2D BuildStar(Vector2 origin, Material material, bool light)
    {
        var star = new Node2D { Name = "Star", Position = origin, Scale = Vector2.Zero };

        var halo = new Sprite2D
        {
            Name = "Halo",
            Texture = ParticleTextures.Glow,
            Material = material,
            Scale = Vector2.One * (StarRadius * 4.2f / ParticleTextures.Size),
            Modulate = light ? GodotVfxHelper.Faded(StarBlue, 0.55f) : GodotVfxHelper.Faded(StarBlue, 0.9f)
        };
        star.AddChild(halo);

        // Eight long points, and a turned four-point star of light at its heart.
        var outer = StarPoints(8, StarRadius, StarRadius * 0.4f, 0f);
        var fill = new Polygon2D { Name = "Body", Polygon = outer, VertexColors = AlternateColors(outer.Length, StarLight, StarDeep) };
        star.AddChild(fill);
        star.AddChild(new Line2D
        {
            Name = "Edge",
            Points = Closed(outer),
            Width = 2.2f,
            DefaultColor = light ? StarDeep : StarLight,
            JointMode = Line2D.LineJointMode.Sharp,
            Antialiased = true
        });

        var inner = StarPoints(4, StarRadius * 0.48f, StarRadius * 0.14f, Mathf.Pi / 4f);
        star.AddChild(new Polygon2D { Name = "Core", Polygon = inner, VertexColors = AlternateColors(inner.Length, Colors.White, StarLight) });

        // A thin ring that opens out from the star as it appears.
        var ring = new Line2D
        {
            Name = "Ring",
            Points = Closed(Circle(StarRadius * 1.15f, 48)),
            Width = 1.6f,
            DefaultColor = GodotVfxHelper.Faded(StarLight, 0.9f),
            Antialiased = true,
            Material = material
        };
        star.AddChild(ring);
        return star;
    }

    /// <param name="width">How much wider than the plain beam (haze, glow, core, sparks and muzzle).</param>
    /// <param name="time">How much slower than the plain effect: the sparks live that much longer, and that many more stream out.</param>
    private static Node2D BuildBeam(Vector2 origin, Vector2 direction, float length, Material material, bool light, float width, float time)
    {
        var beam = new Node2D { Name = "Beam", Position = origin, Rotation = direction.Angle(), Scale = new Vector2(0f, 1f), Visible = false };
        Color core = light ? BeamGold : BeamWhite;

        // Wide haze, the glow around the beam, and its white-hot core: each soft across its width.
        beam.AddChild(CreateBeamLine("Haze", length, 150f * width, AlongBeam(GodotVfxHelper.Faded(BeamYellow, light ? 0.3f : 0.22f), GodotVfxHelper.Faded(BeamGold, 0f)), material));
        beam.AddChild(CreateBeamLine("Glow", length, 54f * width, AlongBeam(GodotVfxHelper.Faded(BeamYellow, 0.85f), GodotVfxHelper.Faded(BeamGold, 0f)), material));
        beam.AddChild(CreateBeamLine("Core", length, 18f * width, AlongBeam(core, GodotVfxHelper.Faded(BeamYellow, 0.1f)), material));

        // Particles stream along the beam (in its own frame, so they follow its turn).
        var stream = CreateStream(ParticleTextures.SoftDot, material, amount: (int)(267 * time), lifetime: 1.25f * time, length, width);
        stream.ScaleAmountMin = 0.07f * width;
        stream.ScaleAmountMax = 0.2f * width;
        stream.ColorRamp = GodotVfxHelper.CreateRamp((0f, BeamWhite), (0.35f, BeamYellow), (0.75f, BeamGold), (1f, GodotVfxHelper.Faded(BeamGold, 0f)));
        beam.AddChild(stream);

        var glitter = CreateStream(ParticleTextures.Sparkle, material, amount: (int)(56 * time), lifetime: 1.4f * time, length, width);
        glitter.InitialVelocityMin = 120f;
        glitter.InitialVelocityMax = 320f;
        glitter.ScaleAmountMin = 0.18f * width;
        glitter.ScaleAmountMax = 0.36f * width;
        glitter.AngularVelocityMin = -120f;
        glitter.AngularVelocityMax = 120f;
        glitter.ScaleAmountCurve = GodotVfxHelper.CreateCurve((0f, 0f), (0.25f, 1f), (0.5f, 0.5f), (0.75f, 0.9f), (1f, 0f));
        glitter.ColorRamp = GodotVfxHelper.CreateRamp((0f, Colors.White), (0.6f, BeamYellow), (1f, GodotVfxHelper.Faded(BeamYellow, 0f)));
        beam.AddChild(glitter);

        // The muzzle: a hot flash where the beam leaves the star.
        beam.AddChild(new Sprite2D
        {
            Name = "Muzzle",
            Texture = ParticleTextures.Glow,
            Material = material,
            Scale = new Vector2(5.5f, 3.2f) * width,
            Modulate = GodotVfxHelper.Faded(core, 0.95f)
        });
        return beam;
    }

    private static Line2D CreateBeamLine(string name, float length, float width, Gradient gradient, Material material) => new()
    {
        Name = name,
        Points = new[] { Vector2.Zero, new Vector2(length, 0f) },
        Width = width,
        Texture = ParticleTextures.BeamProfile,
        TextureMode = Line2D.LineTextureMode.Stretch,
        Gradient = gradient,
        Material = material,
        BeginCapMode = Line2D.LineCapMode.Round,
        Antialiased = true
    };

    /// <summary>Full strength from the star, fading out toward the far end of the screen.</summary>
    private static Gradient AlongBeam(Color start, Color end) =>
        GodotVfxHelper.CreateRamp((0f, start), (0.55f, start.Lerp(end, 0.25f)), (1f, end));

    private static CpuParticles2D CreateStream(Texture2D texture, Material material, int amount, float lifetime, float length, float width) => new()
    {
        Emitting = false,
        OneShot = true,
        Amount = amount,
        Lifetime = lifetime,
        Explosiveness = 0.2f,
        Texture = texture,
        Material = material,
        LocalCoords = true,
        Position = new Vector2(length * 0.4f, 0f),
        EmissionShape = CpuParticles2D.EmissionShapeEnum.Rectangle,
        EmissionRectExtents = new Vector2(length * 0.4f, 7f * width),
        Direction = new Vector2(1f, 0f),
        Spread = 9f,
        Gravity = Vector2.Zero,
        InitialVelocityMin = 260f,
        InitialVelocityMax = 720f,
        DampingMin = 60f,
        DampingMax = 140f,
        ScaleAmountCurve = GodotVfxHelper.CreateCurve((0f, 0.6f), (0.2f, 1f), (1f, 0f))
    };

    /// <param name="size">The star's scale.</param>
    /// <param name="time">How much slower than the plain effect: every duration and delay is multiplied by it.</param>
    private static void Animate(CanvasLayer layer, Node2D star, Node2D[] beams, ColorRect flash, bool light, float size, float time)
    {
        double T(double seconds) => seconds * time;

        // The star: snaps in past its size, settles, turns slowly, then collapses to nothing.
        var appear = star.CreateTween().SetParallel();
        appear.TweenProperty(star, "scale", Vector2.One * 1.2f * size, T(0.22)).SetTrans(Tween.TransitionType.Back).SetEase(Tween.EaseType.Out);
        appear.TweenProperty(star, "scale", Vector2.One * size, T(0.14)).SetDelay(T(0.22));
        appear.TweenProperty(star, "rotation", Mathf.Pi * 0.6f, T(Duration)).SetTrans(Tween.TransitionType.Sine).SetEase(Tween.EaseType.InOut);
        appear.TweenProperty(star, "scale", Vector2.Zero, T(0.32)).SetDelay(T(FireAt + BeamLife + 0.15)).SetTrans(Tween.TransitionType.Back).SetEase(Tween.EaseType.In);
        appear.TweenProperty(star, "modulate:a", 0f, T(0.32)).SetDelay(T(FireAt + BeamLife + 0.15));

        if (star.GetNodeOrNull<Line2D>("Ring") is { } ring)
        {
            var opens = ring.CreateTween().SetParallel();
            opens.TweenProperty(ring, "scale", Vector2.One * 3.2f, T(0.7)).SetTrans(Tween.TransitionType.Expo).SetEase(Tween.EaseType.Out);
            opens.TweenProperty(ring, "modulate:a", 0f, T(0.7));
        }

        // On the layer, not the star: the star starts at scale zero, which would hold the sparks still.
        GodotVfxHelper.SpawnParticleBurst(layer, star.Position, StarLight, StarBlue, (int)(40 * size), 0.9f * size);

        foreach (var beam in beams) AnimateBeam(beam, time);

        // The whole window lights up once as the beam fires.
        var glow = flash.CreateTween();
        glow.TweenInterval(T(FireAt));
        glow.TweenProperty(flash, "color:a", (light ? 0.14f : 0.2f) * (size > 1f ? 1.5f : 1f), T(0.06));
        glow.TweenProperty(flash, "color:a", 0f, T(0.55)).SetTrans(Tween.TransitionType.Cubic).SetEase(Tween.EaseType.Out);

        layer.GetTree().CreateTimer(T(Duration + 0.4)).Timeout += () =>
        {
            if (GodotObject.IsInstanceValid(layer)) layer.QueueFree();
        };
    }

    /// <summary>The beam: fires out across the screen, flickers like a cathode ray, then thins away (all <paramref name="time"/> times slower).</summary>
    private static void AnimateBeam(Node2D beam, float time)
    {
        double T(double seconds) => seconds * time;

        var fire = beam.CreateTween();
        fire.TweenInterval(T(FireAt));
        fire.TweenCallback(Callable.From(() => Fire(beam)));
        fire.TweenProperty(beam, "scale:x", 1f, T(0.14)).SetTrans(Tween.TransitionType.Expo).SetEase(Tween.EaseType.Out);
        for (int i = 0; i < 4; i++)
        {
            fire.TweenProperty(beam, "scale:y", i % 2 == 0 ? 1.35f : 0.8f, T(0.06));
        }
        fire.TweenProperty(beam, "scale:y", 1f, T(0.08));
        fire.TweenInterval(T(BeamLife - 0.14 - 0.32 - 0.45));
        fire.Parallel().TweenProperty(beam, "rotation", beam.Rotation + 0.05f, T(0.5)).SetTrans(Tween.TransitionType.Sine);
        fire.TweenProperty(beam, "scale:y", 0f, T(0.45)).SetTrans(Tween.TransitionType.Cubic).SetEase(Tween.EaseType.In);
        fire.Parallel().TweenProperty(beam, "modulate:a", 0f, T(0.45));
    }

    private static void Fire(Node2D beam)
    {
        if (!GodotObject.IsInstanceValid(beam)) return;
        beam.Visible = true;
        foreach (var child in beam.GetChildren())
        {
            if (child is CpuParticles2D particles) particles.Emitting = true;
        }
    }

    private static Vector2[] StarPoints(int points, float outerRadius, float innerRadius, float turn)
    {
        var result = new Vector2[points * 2];
        for (int i = 0; i < result.Length; i++)
        {
            float angle = turn - Mathf.Pi / 2f + i * Mathf.Pi / points;
            float radius = i % 2 == 0 ? outerRadius : innerRadius;
            result[i] = new Vector2(Mathf.Cos(angle), Mathf.Sin(angle)) * radius;
        }
        return result;
    }

    private static Vector2[] Circle(float radius, int segments)
    {
        var result = new Vector2[segments];
        for (int i = 0; i < segments; i++)
        {
            float angle = i * Mathf.Tau / segments;
            result[i] = new Vector2(Mathf.Cos(angle), Mathf.Sin(angle)) * radius;
        }
        return result;
    }

    private static Vector2[] Closed(Vector2[] points)
    {
        var result = new Vector2[points.Length + 1];
        points.CopyTo(result, 0);
        result[^1] = points[0];
        return result;
    }

    private static Color[] AlternateColors(int count, Color tip, Color notch)
    {
        var result = new Color[count];
        for (int i = 0; i < count; i++) result[i] = i % 2 == 0 ? tip : notch;
        return result;
    }
}
