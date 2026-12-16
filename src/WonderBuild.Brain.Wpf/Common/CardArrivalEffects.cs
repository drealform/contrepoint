using System;
using System.Windows;
using System.Windows.Documents;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Effects;
using WonderBuild.Core.Configuration;

namespace WonderBuild.Brain.Wpf.Common;

/// <summary>
/// The plan graph's small card effects in WPF, the counterparts of Godot's materialize and code-loaded flash: a change
/// that arrives during a run fades in, and a card whose code has just arrived flashes once. Both are skipped when visual
/// effects are off.
/// </summary>
internal static class CardArrivalEffects
{
    public static readonly TimeSpan FadeInDuration = TimeSpan.FromMilliseconds(600);
    private static readonly TimeSpan FlashRise = TimeSpan.FromMilliseconds(120);
    private static readonly TimeSpan FlashFall = TimeSpan.FromMilliseconds(280);

    public static bool AreEnabled => !UserSettingsManager.Instance.Current.DisableVisualEffects;

    /// <summary>
    /// Fades <paramref name="card"/> in from transparent over 0.6 s, after <paramref name="delay"/> (cards arriving
    /// together come in one after another). The card stays transparent through the delay; the animation is released at
    /// the end, so later opacity changes are the card's own again.
    /// </summary>
    public static void FadeIn(UIElement card, TimeSpan delay)
    {
        ArgumentNullException.ThrowIfNull(card);
        if (!AreEnabled) return;

        var fade = new DoubleAnimationUsingKeyFrames { FillBehavior = FillBehavior.HoldEnd };
        fade.KeyFrames.Add(new DiscreteDoubleKeyFrame(0, KeyTime.FromTimeSpan(TimeSpan.Zero)));
        if (delay > TimeSpan.Zero) fade.KeyFrames.Add(new DiscreteDoubleKeyFrame(0, KeyTime.FromTimeSpan(delay)));
        fade.KeyFrames.Add(new EasingDoubleKeyFrame(1, KeyTime.FromTimeSpan(delay + FadeInDuration),
            new QuadraticEase { EasingMode = EasingMode.EaseOut }));
        fade.Completed += (_, _) => card.BeginAnimation(UIElement.OpacityProperty, null);
        card.BeginAnimation(UIElement.OpacityProperty, fade, HandoffBehavior.SnapshotAndReplace);
    }

    /// <summary>
    /// A short flash over <paramref name="card"/>: a wash, a bright edge and a glow that rise in 0.12 s and fade in
    /// 0.28 s. It rides on the card's own adorner layer, so it moves, scrolls and zooms with the card.
    /// </summary>
    public static void Flash(FrameworkElement card)
    {
        ArgumentNullException.ThrowIfNull(card);
        if (!AreEnabled || !card.IsVisible || card.ActualWidth < 1 || card.ActualHeight < 1) return;
        if (AdornerLayer.GetAdornerLayer(card) is not { } layer) return;

        var flash = new FlashAdorner(card, IsLightTheme(), CornerRadius(card)) { Opacity = 0 };
        layer.Add(flash);

        var pulse = new DoubleAnimationUsingKeyFrames();
        pulse.KeyFrames.Add(new EasingDoubleKeyFrame(1, KeyTime.FromTimeSpan(FlashRise),
            new QuadraticEase { EasingMode = EasingMode.EaseOut }));
        pulse.KeyFrames.Add(new EasingDoubleKeyFrame(0, KeyTime.FromTimeSpan(FlashRise + FlashFall),
            new QuadraticEase { EasingMode = EasingMode.EaseIn }));
        pulse.Completed += (_, _) => layer.Remove(flash);
        flash.BeginAnimation(UIElement.OpacityProperty, pulse);
    }

    /// <summary>A light theme's canvas is light: added light would vanish into it, so the flash is a blue tint there.</summary>
    private static bool IsLightTheme()
    {
        if (Application.Current?.TryFindResource("CanvasBackgroundColor") is not Color canvas) return false;
        double luminance = (0.2126 * canvas.R + 0.7152 * canvas.G + 0.0722 * canvas.B) / 255.0;
        return luminance > 0.5;
    }

    private static double CornerRadius(FrameworkElement card) =>
        card.TryFindResource("NodeCornerRadius") is CornerRadius radius ? radius.TopLeft : 4;

    private sealed class FlashAdorner : Adorner
    {
        private readonly Brush _wash;
        private readonly Pen _edge;
        private readonly double _radius;

        public FlashAdorner(UIElement card, bool lightTheme, double radius) : base(card)
        {
            IsHitTestVisible = false;
            _radius = radius;
            // Dark themes: a white-cyan wash and a near-white edge with a cyan glow. Light themes: a blue tint, a deep
            // blue edge and a blue halo.
            var wash = lightTheme ? Color.FromArgb(72, 37, 99, 235) : Color.FromArgb(140, 191, 235, 255);
            var edge = lightTheme ? Color.FromRgb(29, 78, 216) : Color.FromRgb(230, 250, 255);
            var glow = lightTheme ? Color.FromRgb(59, 130, 246) : Color.FromRgb(0, 229, 255);
            _wash = Freeze(new SolidColorBrush(wash));
            _edge = Freeze(new Pen(Freeze(new SolidColorBrush(edge)), 1.6));
            Effect = new DropShadowEffect { Color = glow, ShadowDepth = 0, BlurRadius = 18, Opacity = 0.9 };
        }

        protected override void OnRender(DrawingContext drawingContext)
        {
            var bounds = new Rect(AdornedElement.RenderSize);
            drawingContext.DrawRoundedRectangle(_wash, _edge, bounds, _radius, _radius);
        }

        private static T Freeze<T>(T freezable) where T : Freezable
        {
            freezable.Freeze();
            return freezable;
        }
    }
}
