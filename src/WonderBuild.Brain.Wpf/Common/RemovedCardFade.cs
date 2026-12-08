using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Documents;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Effects;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using WonderBuild.Core.Configuration;

namespace WonderBuild.Brain.Wpf.Common;

/// <summary>
/// A card the user removed fades away (WPF's counterpart of Godot's disintegration): a picture of it, taken while it is
/// still shown, rises a little, softens and fades on the adorner layer, so the card itself can leave the graph at once.
/// </summary>
internal static class RemovedCardFade
{
    private static readonly Duration FadeDuration = new(TimeSpan.FromMilliseconds(520));
    private static readonly TimeSpan Stagger = TimeSpan.FromMilliseconds(60);
    private static readonly TimeSpan MaxStagger = TimeSpan.FromMilliseconds(600);

    /// <summary>
    /// Fades <paramref name="cards"/> (shown now, about to leave) one shortly after another, drawn over
    /// <paramref name="host"/> and clipped to it, and hides them. A card still shown a few seconds later is shown again,
    /// so a removal that did not happen leaves no gap.
    /// </summary>
    public static void Play(FrameworkElement host, IReadOnlyList<FrameworkElement> cards)
    {
        ArgumentNullException.ThrowIfNull(host);
        ArgumentNullException.ThrowIfNull(cards);
        if (UserSettingsManager.Instance.Current.DisableVisualEffects || cards.Count == 0) return;
        if (!host.IsVisible || AdornerLayer.GetAdornerLayer(host) is not { } layer) return;

        int shown = 0;
        foreach (var card in cards)
        {
            if (!card.IsVisible || card.ActualWidth < 1 || card.ActualHeight < 1 || !host.IsAncestorOf(card)) continue;

            var bounds = card.TransformToVisual(host).TransformBounds(new Rect(card.RenderSize));
            var picture = Snapshot(card, bounds.Width / card.ActualWidth);
            var ghost = new GhostAdorner(host, picture, bounds);
            layer.Add(ghost);
            Animate(layer, ghost, bounds, TimeSpan.FromTicks(Math.Min(shown * Stagger.Ticks, MaxStagger.Ticks)));
            HideUntilGone(card);
            shown++;
        }
    }

    /// <summary>The card as it looks now, at the zoom it is shown at (and the screen's DPI), so the picture stays sharp.</summary>
    private static BitmapSource Snapshot(FrameworkElement card, double zoom)
    {
        var dpi = VisualTreeHelper.GetDpi(card);
        double scaleX = dpi.DpiScaleX * Math.Max(zoom, 0.1);
        double scaleY = dpi.DpiScaleY * Math.Max(zoom, 0.1);
        int width = Math.Max(1, (int)Math.Ceiling(card.ActualWidth * scaleX));
        int height = Math.Max(1, (int)Math.Ceiling(card.ActualHeight * scaleY));

        // Drawn through a VisualBrush: rendering the card itself would carry its offset in the graph into the picture.
        var drawing = new DrawingVisual();
        using (var context = drawing.RenderOpen())
        {
            context.DrawRectangle(new VisualBrush(card) { Stretch = Stretch.None, AlignmentX = AlignmentX.Left, AlignmentY = AlignmentY.Top },
                null, new Rect(card.RenderSize));
        }

        var bitmap = new RenderTargetBitmap(width, height, 96 * scaleX, 96 * scaleY, PixelFormats.Pbgra32);
        bitmap.Render(drawing);
        bitmap.Freeze();
        return bitmap;
    }

    private static void Animate(AdornerLayer layer, GhostAdorner ghost, Rect bounds, TimeSpan delay)
    {
        var scale = new ScaleTransform(1, 1, bounds.X + bounds.Width / 2, bounds.Y + bounds.Height / 2);
        var rise = new TranslateTransform();
        ghost.RenderTransform = new TransformGroup { Children = { scale, rise } };
        var blur = new BlurEffect { Radius = 0, KernelType = KernelType.Gaussian };
        ghost.Effect = blur;

        var ease = new QuadraticEase { EasingMode = EasingMode.EaseIn };
        DoubleAnimation To(double from, double to) => new(from, to, FadeDuration) { BeginTime = delay, EasingFunction = ease };

        var fade = To(1, 0);
        fade.Completed += (_, _) => layer.Remove(ghost);
        ghost.BeginAnimation(UIElement.OpacityProperty, fade);
        scale.BeginAnimation(ScaleTransform.ScaleXProperty, To(1, 0.96));
        scale.BeginAnimation(ScaleTransform.ScaleYProperty, To(1, 0.96));
        rise.BeginAnimation(TranslateTransform.YProperty, To(0, -12));
        blur.BeginAnimation(BlurEffect.RadiusProperty, To(0, 6));
    }

    private static void HideUntilGone(FrameworkElement card)
    {
        double opacity = card.Opacity;
        card.Opacity = 0;
        var timer = new DispatcherTimer(DispatcherPriority.Background, card.Dispatcher) { Interval = TimeSpan.FromSeconds(4) };
        timer.Tick += (_, _) =>
        {
            timer.Stop();
            if (PresentationSource.FromVisual(card) != null) card.Opacity = opacity;
        };
        timer.Start();
    }

    /// <summary>Draws the picture where the card was; takes no input and stays inside the graph's viewport.</summary>
    private sealed class GhostAdorner : Adorner
    {
        private readonly ImageSource _picture;
        private readonly Rect _bounds;

        public GhostAdorner(UIElement host, ImageSource picture, Rect bounds) : base(host)
        {
            _picture = picture;
            _bounds = bounds;
            IsHitTestVisible = false;
            Clip = new RectangleGeometry(new Rect(host.RenderSize));
        }

        protected override void OnRender(DrawingContext drawingContext) => drawingContext.DrawImage(_picture, _bounds);
    }
}
