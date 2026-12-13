using System;
using Godot;
using WonderBuild.Brain.Godot.Themes;

namespace WonderBuild.Brain.Godot.Effects;

/// <summary>
/// "Cathode Ray Sunshine", played when the last change of a task is applied. A geometric blue star gathers at the window
/// edge nearest the applied card and plays in three phases (two and a half seconds in all):
/// it channels, drawing rings of darkness in around itself (half a second); it fires a big white-yellow particle laser
/// straight across to the opposite edge and holds it (one and a half seconds); it keeps channeling while the beam fades,
/// then fades itself (half a second). The whole plan done plays the grand variant: a star 2.4 times the plain one, three
/// fanned beams, and every phase twice as long (five seconds). Drawn on its own canvas layer over everything, and never
/// takes the mouse.
/// </summary>
public static class CathodeRaySunshine
{
    /// <summary>The plain timeline, in seconds: channel until <see cref="FireAt"/>, hold the beam until <see cref="BeamEnd"/>, then channel again until <see cref="Duration"/>.</summary>
    private const float FireAt = 0.5f;
    private const float BeamEnd = 2f;
    private const float Duration = 2.5f;
    /// <summary>The star's own fade at the very end.</summary>
    private const float StarFade = 0.22f;

    private const float StarRadius = 60f;
    /// <summary>How far in from its edge (and from the corners) the star sits, at the least.</summary>
    private const float EdgeInset = 50f;
    /// <summary>How much the beam leans toward the middle of the window, off straight across (as a share of a right angle's tangent).</summary>
    private const float BeamTilt = 0.07f;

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
    /// Plays the effect for <paramref name="origin"/> (a point of <paramref name="host"/>'s viewport): the star sits on
    /// the window edge nearest it, and fires across to the opposite edge.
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
        var (start, direction) = StartOnNearestEdge(screen, origin, Math.Max(EdgeInset, StarRadius * size * 1.1f));

        var layer = new CanvasLayer { Name = "CathodeRaySunshine", Layer = 120 };
        viewport.AddChild(layer);
        _playing = layer;

        bool light = WpfColors.IsLightTheme;
        var material = GodotVfxHelper.CreateParticleMaterial();

        var flash = BuildScreenFlash(screen, light);
        layer.AddChild(flash);

        var beams = grand
            ? new[] { -GrandFan, 0f, GrandFan }
            : new[] { 0f };
        var beamNodes = new Node2D[beams.Length];
        for (int i = 0; i < beams.Length; i++)
        {
            var aim = direction.Rotated(beams[i]);
            // To the edge it meets, and a little past it, so its far end is never seen.
            float length = DistanceToEdge(screen, start, aim) + 40f * size;
            beamNodes[i] = BuildBeam(start, aim, length, material, light, grand ? GrandBeamWidth : 1f, time);
            layer.AddChild(beamNodes[i]);
        }

        var star = BuildStar(start, material, light, time);
        layer.AddChild(star);

        Animate(layer, star, beamNodes, flash, light, size, time);
    }

    /// <summary>
    /// Where the star sits and where it fires: on the window edge nearest <paramref name="origin"/>, at the origin's place
    /// along that edge, <paramref name="inset"/> in from the edge and from the corners; aimed straight across at the
    /// opposite edge, leaning a little toward the middle.
    /// </summary>
    private static (Vector2 Start, Vector2 Direction) StartOnNearestEdge(Rect2 screen, Vector2 origin, float inset)
    {
        float insetX = Math.Min(inset, screen.Size.X / 2f);
        float insetY = Math.Min(inset, screen.Size.Y / 2f);
        float minX = screen.Position.X + insetX, maxX = screen.End.X - insetX;
        float minY = screen.Position.Y + insetY, maxY = screen.End.Y - insetY;
        float alongX = Math.Clamp(origin.X, minX, Math.Max(minX, maxX));
        float alongY = Math.Clamp(origin.Y, minY, Math.Max(minY, maxY));
        var center = screen.GetCenter();

        // How far off the middle the start is along its edge, -1 to 1: the beam leans back toward the middle that much.
        float leanY = Math.Clamp((center.Y - alongY) / Math.Max(1f, screen.Size.Y / 2f), -1f, 1f) * BeamTilt;
        float leanX = Math.Clamp((center.X - alongX) / Math.Max(1f, screen.Size.X / 2f), -1f, 1f) * BeamTilt;

        float left = origin.X - screen.Position.X;
        float right = screen.End.X - origin.X;
        float top = origin.Y - screen.Position.Y;
        float bottom = screen.End.Y - origin.Y;
        float nearest = Math.Min(Math.Min(left, right), Math.Min(top, bottom));

        if (nearest == left) return (new Vector2(minX, alongY), new Vector2(1f, leanY).Normalized());
        if (nearest == right) return (new Vector2(maxX, alongY), new Vector2(-1f, leanY).Normalized());
        if (nearest == top) return (new Vector2(alongX, minY), new Vector2(leanX, 1f).Normalized());
        return (new Vector2(alongX, maxY), new Vector2(leanX, -1f).Normalized());
    }

    /// <summary>How far from <paramref name="from"/> (inside <paramref name="screen"/>) along <paramref name="direction"/> the window ends.</summary>
    private static float DistanceToEdge(Rect2 screen, Vector2 from, Vector2 direction)
    {
        float distance = float.MaxValue;
        if (direction.X > 1e-4f) distance = Math.Min(distance, (screen.End.X - from.X) / direction.X);
        else if (direction.X < -1e-4f) distance = Math.Min(distance, (screen.Position.X - from.X) / direction.X);
        if (direction.Y > 1e-4f) distance = Math.Min(distance, (screen.End.Y - from.Y) / direction.Y);
        else if (direction.Y < -1e-4f) distance = Math.Min(distance, (screen.Position.Y - from.Y) / direction.Y);
        return distance == float.MaxValue ? screen.Size.Length() : Math.Max(distance, 80f);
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

    /// <param name="time">How much slower than the plain effect: its shimmer lasts that much longer.</param>
    private static Node2D BuildStar(Vector2 origin, Material material, bool light, float time)
    {
        // Above the beams and the channel rings.
        var star = new Node2D { Name = "Star", Position = origin, Scale = Vector2.Zero, ZIndex = 1 };

        // A wide, soft halo, and a fainter pale aura over it: the two breathe out of step, a slow shimmer.
        var halo = new Sprite2D
        {
            Name = "Halo",
            Texture = ParticleTextures.Glow,
            Material = material,
            Scale = Vector2.One * (StarRadius * 5.4f / ParticleTextures.Size),
            Modulate = GodotVfxHelper.Faded(StarBlue, light ? 0.4f : 0.6f)
        };
        star.AddChild(halo);
        var aura = new Sprite2D
        {
            Name = "Aura",
            Texture = ParticleTextures.Glow,
            Material = material,
            Scale = Vector2.One * (StarRadius * 3.2f / ParticleTextures.Size),
            Modulate = GodotVfxHelper.Faded(StarLight, light ? 0.25f : 0.35f)
        };
        star.AddChild(aura);
        Shimmer(halo, 0.6f, 1.08f, 0.55, time);
        Shimmer(aura, 0.45f, 1.14f, 0.37, time);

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

        // A few motes of light twinkling around the star for as long as it is there.
        var motes = new CpuParticles2D
        {
            Name = "Motes",
            Emitting = true,
            Amount = 14,
            Lifetime = 1.1f,
            Texture = ParticleTextures.Sparkle,
            Material = material,
            LocalCoords = true,
            EmissionShape = CpuParticles2D.EmissionShapeEnum.Sphere,
            EmissionSphereRadius = StarRadius * 1.5f,
            Direction = new Vector2(0f, -1f),
            Spread = 180f,
            Gravity = Vector2.Zero,
            InitialVelocityMin = 4f,
            InitialVelocityMax = 18f,
            ScaleAmountMin = 0.1f,
            ScaleAmountMax = 0.22f,
            AngularVelocityMin = -40f,
            AngularVelocityMax = 40f,
            ScaleAmountCurve = GodotVfxHelper.CreateCurve((0f, 0f), (0.4f, 1f), (1f, 0f)),
            ColorRamp = GodotVfxHelper.CreateRamp(
                (0f, GodotVfxHelper.Faded(StarLight, 0f)),
                (0.4f, GodotVfxHelper.Faded(Colors.White, 0.7f)),
                (1f, GodotVfxHelper.Faded(StarLight, 0f)))
        };
        star.AddChild(motes);
        return star;
    }

    /// <summary>A glow that breathes for the whole effect: its strength dips and its size swells, once every two <paramref name="half"/> seconds.</summary>
    private static void Shimmer(Sprite2D glow, float dip, float swell, double half, float time)
    {
        float alpha = glow.Modulate.A;
        var baseScale = glow.Scale;
        int loops = (int)Math.Ceiling(Duration * Math.Max(1f, time) / (half * 2)) + 1;
        var breathe = glow.CreateTween().SetLoops(loops);
        breathe.TweenProperty(glow, "modulate:a", alpha * dip, half).SetTrans(Tween.TransitionType.Sine).SetEase(Tween.EaseType.InOut);
        breathe.Parallel().TweenProperty(glow, "scale", baseScale * swell, half).SetTrans(Tween.TransitionType.Sine).SetEase(Tween.EaseType.InOut);
        breathe.TweenProperty(glow, "modulate:a", alpha, half).SetTrans(Tween.TransitionType.Sine).SetEase(Tween.EaseType.InOut);
        breathe.Parallel().TweenProperty(glow, "scale", baseScale, half).SetTrans(Tween.TransitionType.Sine).SetEase(Tween.EaseType.InOut);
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
        var stream = CreateStream(ParticleTextures.SoftDot, material, amount: (int)(300 * time), lifetime: 1.45f * time, length, width);
        stream.ScaleAmountMin = 0.07f * width;
        stream.ScaleAmountMax = 0.2f * width;
        stream.ColorRamp = GodotVfxHelper.CreateRamp((0f, BeamWhite), (0.35f, BeamYellow), (0.75f, BeamGold), (1f, GodotVfxHelper.Faded(BeamGold, 0f)));
        beam.AddChild(stream);

        var glitter = CreateStream(ParticleTextures.Sparkle, material, amount: (int)(60 * time), lifetime: 1.5f * time, length, width);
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

    /// <summary>Full strength from the star, thinning out toward the opposite edge (but still reaching it).</summary>
    private static Gradient AlongBeam(Color start, Color end) =>
        GodotVfxHelper.CreateRamp((0f, start), (0.6f, start.Lerp(end, 0.2f)), (1f, start.Lerp(end, 0.6f)));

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

        // Phase 1: the star gathers out of nothing while the first rings of darkness draw in; it swells as it fires, then
        // holds until the last moment, when it sinks into itself and fades.
        star.Modulate = new Color(1f, 1f, 1f, 0f);
        var life = star.CreateTween();
        life.TweenProperty(star, "scale", Vector2.One * size, T(FireAt)).SetTrans(Tween.TransitionType.Sine).SetEase(Tween.EaseType.Out);
        life.Parallel().TweenProperty(star, "modulate:a", 1f, T(FireAt * 0.6));
        life.TweenProperty(star, "scale", Vector2.One * 1.12f * size, T(0.1)).SetTrans(Tween.TransitionType.Back).SetEase(Tween.EaseType.Out);
        life.TweenProperty(star, "scale", Vector2.One * size, T(0.3)).SetTrans(Tween.TransitionType.Sine).SetEase(Tween.EaseType.InOut);
        life.TweenInterval(T(Duration - StarFade - FireAt - 0.4));
        life.TweenProperty(star, "scale", Vector2.One * 0.55f * size, T(StarFade)).SetTrans(Tween.TransitionType.Sine).SetEase(Tween.EaseType.In);
        life.Parallel().TweenProperty(star, "modulate:a", 0f, T(StarFade));

        // A slow, solemn turn over the whole effect.
        star.CreateTween().TweenProperty(star, "rotation", Mathf.Pi * 0.22f, T(Duration)).SetTrans(Tween.TransitionType.Sine).SetEase(Tween.EaseType.InOut);

        // Phase 1 and phase 3: rings of darkness drawn in to the star, a strong one and a fainter echo inside it.
        float r = StarRadius * size;
        Channel(layer, star.Position, light, size, T(0), T(FireAt), r * 4.2f, r * 0.9f, 1f);
        Channel(layer, star.Position, light, size, T(0.16), T(FireAt - 0.16), r * 2.8f, r * 0.9f, 0.6f);
        Channel(layer, star.Position, light, size, T(BeamEnd), T(0.4), r * 3.6f, r * 0.9f, 0.9f);
        Channel(layer, star.Position, light, size, T(BeamEnd + 0.12), T(0.3), r * 2.4f, r * 0.9f, 0.55f);

        // Phase 2: the beams fire and hold, then fade while the star channels again.
        foreach (var beam in beams) AnimateBeam(beam, time);

        // The whole window lights up once as the beam fires, and sparks burst from the star.
        var glow = flash.CreateTween();
        glow.TweenInterval(T(FireAt));
        glow.TweenCallback(Callable.From(() =>
        {
            // On the layer, not the star: the star's own scale would distort the sparks.
            if (GodotObject.IsInstanceValid(layer) && GodotObject.IsInstanceValid(star))
            {
                GodotVfxHelper.SpawnParticleBurst(layer, star.Position, StarLight, StarBlue, (int)(40 * size), 0.9f * size);
            }
        }));
        glow.TweenProperty(flash, "color:a", (light ? 0.14f : 0.2f) * (size > 1f ? 1.5f : 1f), T(0.06));
        glow.TweenProperty(flash, "color:a", 0f, T(0.55)).SetTrans(Tween.TransitionType.Cubic).SetEase(Tween.EaseType.Out);

        layer.GetTree().CreateTimer(T(Duration + 0.4)).Timeout += () =>
        {
            if (GodotObject.IsInstanceValid(layer)) layer.QueueFree();
        };
    }

    /// <summary>
    /// One ring of negative space drawn in to the star: a soft band darker than whatever is under it, with a white outline
    /// (on a light theme the other way round: a pale band with a dark outline), closing from <paramref name="fromRadius"/>
    /// to <paramref name="toRadius"/> over <paramref name="duration"/>, after <paramref name="delay"/>. It fades in as it
    /// starts and out as it reaches the star, then frees itself.
    /// </summary>
    private static void Channel(CanvasLayer layer, Vector2 at, bool light, float size, double delay, double duration, float fromRadius, float toRadius, float strength)
    {
        var ring = new Node2D { Name = "ChannelRing", Position = at, Visible = false, Modulate = new Color(1f, 1f, 1f, 0f) };
        var band = new Line2D
        {
            Name = "Band",
            Closed = true,
            Texture = ParticleTextures.BeamProfile,
            TextureMode = Line2D.LineTextureMode.Stretch,
            DefaultColor = light ? new Color(1f, 1f, 1f, 0.8f) : new Color(0f, 0.01f, 0.04f, 0.72f),
            Antialiased = true
        };
        var outline = new Line2D
        {
            Name = "Outline",
            Closed = true,
            Width = 1.6f * Mathf.Sqrt(size),
            DefaultColor = light ? new Color(0.05f, 0.07f, 0.16f, 0.85f) : new Color(1f, 1f, 1f, 0.9f),
            Antialiased = true
        };
        var innerLine = new Line2D
        {
            Name = "InnerOutline",
            Closed = true,
            Width = 1f * Mathf.Sqrt(size),
            DefaultColor = light ? new Color(0.05f, 0.07f, 0.16f, 0.3f) : new Color(1f, 1f, 1f, 0.3f),
            Antialiased = true
        };
        ring.AddChild(band);
        ring.AddChild(outline);
        ring.AddChild(innerLine);
        layer.AddChild(ring);

        void Shape(float progress)
        {
            if (!GodotObject.IsInstanceValid(ring)) return;
            float radius = Mathf.Lerp(fromRadius, toRadius, progress);
            float thickness = radius * Mathf.Lerp(0.42f, 0.3f, progress);
            band.Width = thickness;
            band.Points = Circle(radius, 64);
            outline.Points = Circle(radius + thickness * 0.4f, 64);
            innerLine.Points = Circle(Math.Max(1f, radius - thickness * 0.4f), 64);
            float fadeIn = Math.Clamp(progress / 0.25f, 0f, 1f);
            float fadeOut = Math.Clamp((1f - progress) / 0.22f, 0f, 1f);
            ring.Modulate = new Color(1f, 1f, 1f, strength * fadeIn * fadeOut);
        }

        Shape(0f);
        var draw = ring.CreateTween();
        if (delay > 0) draw.TweenInterval(delay);
        draw.TweenCallback(Callable.From(() => ring.Visible = true));
        draw.TweenMethod(Callable.From<float>(Shape), 0f, 1f, duration).SetTrans(Tween.TransitionType.Sine).SetEase(Tween.EaseType.In);
        draw.TweenCallback(Callable.From(ring.QueueFree));
    }

    /// <summary>The beam: fires out across the screen, flickers like a cathode ray, holds, then thins away (all <paramref name="time"/> times slower).</summary>
    private static void AnimateBeam(Node2D beam, float time)
    {
        double T(double seconds) => seconds * time;
        const double reach = 0.14, flicker = 4 * 0.06 + 0.08, fade = 0.45;

        var fire = beam.CreateTween();
        fire.TweenInterval(T(FireAt));
        fire.TweenCallback(Callable.From(() => Fire(beam)));
        fire.TweenProperty(beam, "scale:x", 1f, T(reach)).SetTrans(Tween.TransitionType.Expo).SetEase(Tween.EaseType.Out);
        for (int i = 0; i < 4; i++)
        {
            fire.TweenProperty(beam, "scale:y", i % 2 == 0 ? 1.35f : 0.8f, T(0.06));
        }
        fire.TweenProperty(beam, "scale:y", 1f, T(0.08));
        fire.TweenInterval(T(BeamEnd - FireAt - reach - flicker));
        fire.TweenProperty(beam, "scale:y", 0f, T(fade)).SetTrans(Tween.TransitionType.Cubic).SetEase(Tween.EaseType.In);
        fire.Parallel().TweenProperty(beam, "modulate:a", 0f, T(fade));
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
