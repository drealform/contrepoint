using System;
using Godot;
using WonderBuild.Core.Configuration;

namespace WonderBuild.Brain.Godot.Effects;

/// <summary>
/// Gamification visual effects helper providing Godot 4.7 Tweens and CpuParticles2D emitters
/// with strict lifecycle event symmetry.
/// </summary>
public static class GodotVfxHelper
{
    public static readonly Color FlatBackdropColor = new(0.02f, 0.03f, 0.06f, 0.84f);

    public static bool AreEffectsEnabled => !UserSettingsManager.Instance.Current.DisableVisualEffects;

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

        control.PivotOffset = control.Size / 2.0f;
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

        var particles = new CpuParticles2D
        {
            Position = position,
            Emitting = false,
            OneShot = true,
            Amount = amount,
            Lifetime = lifetime,
            Explosiveness = 0.92f,
            Direction = new Vector2(0f, -1f),
            Spread = 180.0f,
            Gravity = new Vector2(0f, 120.0f),
            InitialVelocityMin = 65.0f,
            InitialVelocityMax = 185.0f,
            ScaleAmountMin = 2.5f,
            ScaleAmountMax = 5.5f,
            Color = primaryColor,
            ZIndex = 100
        };

        var gradient = new Gradient();
        gradient.SetColor(0, primaryColor);
        gradient.AddPoint(0.55f, secondaryColor);
        gradient.SetColor(1, new Color(secondaryColor.R, secondaryColor.G, secondaryColor.B, 0.0f));
        particles.ColorRamp = gradient;

        void OnFinished()
        {
            particles.Finished -= OnFinished;
            if (GodotObject.IsInstanceValid(particles))
            {
                particles.QueueFree();
            }
        }

        particles.Finished += OnFinished;
        parent.AddChild(particles);
        particles.Emitting = true;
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
            ScaleAmountMin = 1.8f,
            ScaleAmountMax = 4.2f,
            ColorRamp = gradient
        };
    }
}
