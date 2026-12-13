using System;
using Godot;

namespace WonderBuild.Brain.Godot.Effects;

/// <summary>
/// Gamification visual effects helper providing Godot Tweens and CpuParticles2D emitters
/// with strict lifecycle event symmetry.
/// </summary>
public static class GodotVfxHelper
{
    public static readonly Color FlatBackdropColor = new(0.02f, 0.03f, 0.06f, 0.84f);

    public static bool AreEffectsEnabled => WonderBuild.Presentation.Common.VisualEffects.IsEnabled(WonderBuild.Core.Configuration.UserSettingsManager.Instance.Current);

    public static void ApplySpotlightBackdrop(ColorRect backdrop)
    {
        ArgumentNullException.ThrowIfNull(backdrop);
        if (AreEffectsEnabled)
        {
            backdrop.Material ??= GodotShaderLibrary.CreateSpotlightBackdropMaterial();
        }
        else
        {
            backdrop.Material = null;
            backdrop.Color = FlatBackdropColor;
        }
    }
    /// <summary>
    /// Attaches interactive hover brightness and press scale-spring tweens to a button.
    /// Hover keeps native 1:1 scale so button text stays crisp; returns a teardown <see cref="Action"/>.
    /// </summary>
    public static Action AttachButtonJuice(
        BaseButton button,
        float pressScale = 0.96f)
    {
        ArgumentNullException.ThrowIfNull(button);
        Tween? activeTween = null;

        void KillActiveTween()
        {
            if (activeTween != null && GodotObject.IsInstanceValid(activeTween))
            {
                activeTween.Kill();
                activeTween = null;
            }
        }

        void OnMouseEntered()
        {
            if (!AreEffectsEnabled || !GodotObject.IsInstanceValid(button) || button.Disabled) return;
            KillActiveTween();
            activeTween = button.CreateTween();
            activeTween.TweenProperty(button, "modulate", new Color(1.12f, 1.12f, 1.12f, 1.0f), 0.10);
        }

        void OnMouseExited()
        {
            if (!GodotObject.IsInstanceValid(button)) return;
            KillActiveTween();
            if (!AreEffectsEnabled)
            {
                button.Scale = Vector2.One;
                button.Modulate = Colors.White;
                return;
            }
            button.PivotOffset = button.Size / 2.0f;
            activeTween = button.CreateTween().SetParallel(true);
            activeTween.TweenProperty(button, "scale", Vector2.One, 0.12)
                .SetTrans(Tween.TransitionType.Sine)
                .SetEase(Tween.EaseType.Out);
            activeTween.TweenProperty(button, "modulate", Colors.White, 0.12);
        }

        void OnButtonDown()
        {
            if (!AreEffectsEnabled || !GodotObject.IsInstanceValid(button) || button.Disabled) return;
            KillActiveTween();
            button.PivotOffset = button.Size / 2.0f;
            activeTween = button.CreateTween();
            activeTween.TweenProperty(button, "scale", new Vector2(pressScale, pressScale), 0.06)
                .SetTrans(Tween.TransitionType.Quad)
                .SetEase(Tween.EaseType.Out);
        }

        void OnButtonUp()
        {
            if (!GodotObject.IsInstanceValid(button)) return;
            if (!AreEffectsEnabled)
            {
                KillActiveTween();
                button.Scale = Vector2.One;
                return;
            }
            if (button.Disabled) return;
            KillActiveTween();
            button.PivotOffset = button.Size / 2.0f;
            activeTween = button.CreateTween();
            activeTween.TweenProperty(button, "scale", Vector2.One, 0.10)
                .SetTrans(Tween.TransitionType.Quad)
                .SetEase(Tween.EaseType.Out);
        }

        button.MouseEntered += OnMouseEntered;
        button.MouseExited += OnMouseExited;
        button.ButtonDown += OnButtonDown;
        button.ButtonUp += OnButtonUp;

        return () =>
        {
            KillActiveTween();
            if (!GodotObject.IsInstanceValid(button)) return;
            button.MouseEntered -= OnMouseEntered;
            button.MouseExited -= OnMouseExited;
            button.ButtonDown -= OnButtonDown;
            button.ButtonUp -= OnButtonUp;
            button.Scale = Vector2.One;
            button.Modulate = Colors.White;
        };
    }

    public static void PlayPopIn(Control control, double durationSeconds = 0.22)
    {
        ArgumentNullException.ThrowIfNull(control);
        if (!GodotObject.IsInstanceValid(control)) return;
        if (!AreEffectsEnabled)
        {
            control.Scale = Vector2.One;
            control.Modulate = Colors.White;
            return;
        }

        CentrePivot(control);
        control.Scale = new Vector2(0.88f, 0.88f);
        control.Modulate = new Color(1f, 1f, 1f, 0f);

        var tween = control.CreateTween().SetParallel(true);
        tween.TweenProperty(control, "scale", Vector2.One, durationSeconds)
            .SetTrans(Tween.TransitionType.Back)
            .SetEase(Tween.EaseType.Out);
        tween.TweenProperty(control, "modulate:a", 1.0f, durationSeconds * 0.85)
            .SetTrans(Tween.TransitionType.Cubic)
            .SetEase(Tween.EaseType.Out);
    }

    /// <summary>
    /// Scales and turns <paramref name="control"/> about its centre from now on, also once it is laid out or resized: a
    /// card just created has no size yet, so a pivot taken then is its top-left corner, and it would grow from there.
    /// </summary>
    private static void CentrePivot(Control control)
    {
        control.PivotOffset = control.Size / 2.0f;
        if (control.HasMeta(PivotCentredMeta)) return;
        control.SetMeta(PivotCentredMeta, true);
        control.Resized += () => control.PivotOffset = control.Size / 2.0f;
    }

    private const string PivotCentredMeta = "wb_pivot_centred";

    /// <summary>
    /// A card materializing (a change new in the running Design), over <paramref name="durationSeconds"/> after
    /// <paramref name="delaySeconds"/>: it opens out of the void. A thin seam of light appears where it will be, opens
    /// into its full height, and its content emerges from a darkness that fades; the seam's edge fades last. No flash
    /// and no sparks: that is the code-loaded flash. Hidden until then. With effects off it is simply shown, and null is returned.
    /// </summary>
    public static Tween? PlayMaterialize(Control control, double delaySeconds = 0, double durationSeconds = 0.7)
    {
        ArgumentNullException.ThrowIfNull(control);
        if (!GodotObject.IsInstanceValid(control)) return null;
        if (!AreEffectsEnabled)
        {
            control.Scale = Vector2.One;
            control.Rotation = 0f;
            control.Modulate = Colors.White;
            return null;
        }

        CentrePivot(control);
        control.Rotation = 0f;
        control.Scale = new Vector2(0.96f, 0.02f);
        control.Modulate = new Color(1f, 1f, 1f, 0f);
        // The void the content emerges from, and the seam's edge over it.
        var dark = CardLightOverlay.AddTo(control, CardLightKind.Void);
        dark.Modulate = Colors.White;
        var edge = CardLightOverlay.AddTo(control, CardLightKind.Edge);
        edge.Modulate = Colors.White;

        double d = durationSeconds;
        var tween = control.CreateTween();
        if (delaySeconds > 0) tween.TweenInterval(delaySeconds);
        // The seam appears...
        tween.TweenProperty(control, "modulate:a", 1f, d * 0.14)
            .SetTrans(Tween.TransitionType.Sine)
            .SetEase(Tween.EaseType.Out);
        // ...and opens into the card's full height.
        tween.TweenProperty(control, "scale", Vector2.One, d * 0.5)
            .SetTrans(Tween.TransitionType.Expo)
            .SetEase(Tween.EaseType.Out);
        // The content emerges from the dark as it opens.
        tween.Parallel().TweenProperty(dark, "modulate:a", 0f, d * 0.6).SetDelay(d * 0.12)
            .SetTrans(Tween.TransitionType.Sine)
            .SetEase(Tween.EaseType.InOut);
        // The edge lingers, then fades.
        tween.Parallel().TweenProperty(edge, "modulate:a", 0f, d * 0.4).SetDelay(d * 0.32)
            .SetTrans(Tween.TransitionType.Sine)
            .SetEase(Tween.EaseType.In);
        tween.TweenCallback(Callable.From(() =>
        {
            if (GodotObject.IsInstanceValid(dark)) dark.QueueFree();
            if (GodotObject.IsInstanceValid(edge)) edge.QueueFree();
        }));
        return tween;
    }

    /// <summary>
    /// A change's code just arrived on its card: a flash of light over it (<see cref="CardLightOverlay"/>: a wash, a
    /// bright edge and a glow, made for the theme) that swells and fades over <paramref name="durationSeconds"/>. Nothing
    /// with effects off.
    /// </summary>
    public static Tween? PlayCodeLoadedFlash(Control control, double durationSeconds = 0.4)
    {
        ArgumentNullException.ThrowIfNull(control);
        if (!AreEffectsEnabled || !GodotObject.IsInstanceValid(control)) return null;

        var flash = CardLightOverlay.AddTo(control);

        var tween = flash.CreateTween();
        tween.TweenProperty(flash, "modulate:a", 1f, durationSeconds * 0.3)
            .SetTrans(Tween.TransitionType.Sine)
            .SetEase(Tween.EaseType.Out);
        tween.TweenProperty(flash, "modulate:a", 0f, durationSeconds * 0.7)
            .SetTrans(Tween.TransitionType.Sine)
            .SetEase(Tween.EaseType.In);
        tween.TweenCallback(Callable.From(flash.QueueFree));
        return tween;
    }

    public static void PlayCardShake(Control control, float amplitude = 6.0f)
    {
        ArgumentNullException.ThrowIfNull(control);
        if (!AreEffectsEnabled || !GodotObject.IsInstanceValid(control)) return;

        float baseX = control.Position.X;
        var tween = control.CreateTween();
        tween.TweenProperty(control, "position:x", baseX - amplitude, 0.045);
        tween.TweenProperty(control, "position:x", baseX + amplitude, 0.045);
        tween.TweenProperty(control, "position:x", baseX - (amplitude * 0.6f), 0.045);
        tween.TweenProperty(control, "position:x", baseX + (amplitude * 0.6f), 0.045);
        tween.TweenProperty(control, "position:x", baseX, 0.05);
    }

    public static void SpawnParticleBurst(
        Node parent,
        Vector2 position,
        Color primaryColor,
        Color secondaryColor,
        int amount = 28,
        float lifetime = 0.75f)
    {
        ArgumentNullException.ThrowIfNull(parent);
        if (!AreEffectsEnabled || !GodotObject.IsInstanceValid(parent)) return;

        // Three layers on one spot: a soft flash, sparks that burst out and slow down as they shrink, and a little glitter
        // that twinkles as it drifts. The burst frees itself once its longest layer is done.
        var burst = new Node2D { Name = "ParticleBurst", Position = position, ZIndex = 100 };
        var material = CreateParticleMaterial();
        Color hot = primaryColor.Lightened(0.55f);

        var flash = CreateBurstLayer(ParticleTextures.Glow, material, amount: 1, lifetime * 0.45f);
        flash.ScaleAmountMin = 1.1f;
        flash.ScaleAmountMax = 1.1f;
        flash.ScaleAmountCurve = CreateCurve((0f, 0.45f), (0.35f, 1f), (1f, 1.35f));
        flash.ColorRamp = CreateRamp((0f, Faded(hot, 0.75f)), (0.4f, Faded(primaryColor, 0.35f)), (1f, Faded(primaryColor, 0f)));
        burst.AddChild(flash);

        var sparks = CreateBurstLayer(ParticleTextures.SoftDot, material, amount, lifetime);
        sparks.Direction = new Vector2(0f, -1f);
        sparks.Spread = 180f;
        sparks.Gravity = new Vector2(0f, 60f);
        sparks.InitialVelocityMin = 110f;
        sparks.InitialVelocityMax = 280f;
        sparks.DampingMin = 160f;
        sparks.DampingMax = 260f;
        sparks.ScaleAmountMin = 0.12f;
        sparks.ScaleAmountMax = 0.3f;
        sparks.ScaleAmountCurve = CreateCurve((0f, 1f), (0.55f, 0.75f), (1f, 0f));
        sparks.HueVariationMin = -0.03f;
        sparks.HueVariationMax = 0.03f;
        sparks.ColorRamp = CreateRamp((0f, hot), (0.2f, primaryColor), (0.65f, secondaryColor), (1f, Faded(secondaryColor, 0f)));
        burst.AddChild(sparks);

        var glitter = CreateBurstLayer(ParticleTextures.Sparkle, material, Math.Max(4, amount / 4), lifetime * 1.35f);
        glitter.Explosiveness = 0.8f;
        glitter.Spread = 180f;
        glitter.Gravity = new Vector2(0f, -18f);
        glitter.InitialVelocityMin = 25f;
        glitter.InitialVelocityMax = 95f;
        glitter.DampingMin = 40f;
        glitter.DampingMax = 80f;
        glitter.AngleMin = 0f;
        glitter.AngleMax = 45f;
        glitter.AngularVelocityMin = -90f;
        glitter.AngularVelocityMax = 90f;
        glitter.ScaleAmountMin = 0.2f;
        glitter.ScaleAmountMax = 0.38f;
        glitter.ScaleAmountCurve = CreateCurve((0f, 0f), (0.2f, 1f), (0.45f, 0.45f), (0.7f, 0.9f), (1f, 0f));
        glitter.ColorRamp = CreateRamp((0f, secondaryColor.Lightened(0.5f)), (0.6f, secondaryColor), (1f, Faded(secondaryColor, 0f)));
        burst.AddChild(glitter);

        void OnFinished()
        {
            glitter.Finished -= OnFinished;
            if (GodotObject.IsInstanceValid(burst)) burst.QueueFree();
        }

        glitter.Finished += OnFinished;
        parent.AddChild(burst);
        flash.Emitting = true;
        sparks.Emitting = true;
        glitter.Emitting = true;
    }

    private static CpuParticles2D CreateBurstLayer(Texture2D texture, Material material, int amount, float lifetime) => new()
    {
        Emitting = false,
        OneShot = true,
        Amount = Math.Max(1, amount),
        Lifetime = lifetime,
        Explosiveness = 1f,
        Texture = texture,
        Material = material,
        LocalCoords = false
    };

    /// <summary>Light adds up on a dark theme (sparks glow); a light theme mixes, as added light would vanish into white.</summary>
    internal static CanvasItemMaterial CreateParticleMaterial() => new()
    {
        BlendMode = Themes.WpfColors.IsLightTheme ? CanvasItemMaterial.BlendModeEnum.Mix : CanvasItemMaterial.BlendModeEnum.Add
    };

    internal static Color Faded(Color color, float alpha) => new(color.R, color.G, color.B, alpha);

    internal static Gradient CreateRamp(params (float Offset, Color Color)[] stops)
    {
        var gradient = new Gradient();
        gradient.SetOffset(0, stops[0].Offset);
        gradient.SetColor(0, stops[0].Color);
        gradient.SetOffset(1, stops[^1].Offset);
        gradient.SetColor(1, stops[^1].Color);
        for (int i = 1; i < stops.Length - 1; i++) gradient.AddPoint(stops[i].Offset, stops[i].Color);
        return gradient;
    }

    internal static Curve CreateCurve(params (float X, float Y)[] points)
    {
        var curve = new Curve { MinValue = 0f, MaxValue = 2f };
        foreach (var (x, y) in points) curve.AddPoint(new Vector2(x, y));
        return curve;
    }

    public static CpuParticles2D CreateSolarCoronaEmitter(Color primaryColor, Color secondaryColor)
    {
        var gradient = new Gradient();
        gradient.SetColor(0, primaryColor);
        gradient.AddPoint(0.6f, secondaryColor);
        gradient.SetColor(1, new Color(secondaryColor.R, secondaryColor.G, secondaryColor.B, 0.0f));

        return new CpuParticles2D
        {
            Emitting = true,
            OneShot = false,
            Amount = 36,
            Lifetime = 1.8f,
            Explosiveness = 0.1f,
            EmissionShape = CpuParticles2D.EmissionShapeEnum.Sphere,
            EmissionSphereRadius = 26.0f,
            Direction = Vector2.Zero,
            Spread = 180.0f,
            Gravity = Vector2.Zero,
            InitialVelocityMin = 12.0f,
            InitialVelocityMax = 34.0f,
            RadialAccelMin = 6.0f,
            RadialAccelMax = 18.0f,
            // Soft glowing embers (a 64px dot scaled to 6-16px) that swell, then shrink as they fade.
            Texture = ParticleTextures.SoftDot,
            Material = CreateParticleMaterial(),
            ScaleAmountMin = 0.1f,
            ScaleAmountMax = 0.25f,
            ScaleAmountCurve = CreateCurve((0f, 0.4f), (0.3f, 1f), (1f, 0.2f)),
            ColorRamp = gradient
        };
    }
}
