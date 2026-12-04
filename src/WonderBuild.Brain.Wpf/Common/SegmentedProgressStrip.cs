using System;
using System.Windows;
using System.Windows.Media;
using WonderBuild.Core.Configuration;

namespace WonderBuild.Brain.Wpf.Common;

/// <summary>
/// One segment per step of a run (the Godot shell's SegmentedProgressStrip): finished segments fill solid (the fill
/// eases in), the segment in progress breathes with a light sweeping across it, the rest stay an empty track. With
/// visual effects off the segment in progress is a steady half fill. Animates only while running or easing.
/// </summary>
public sealed class SegmentedProgressStrip : FrameworkElement
{
    private const double Gap = 3.0;
    private const double Corner = 2.0;

    public static readonly DependencyProperty CompletedProperty = DependencyProperty.Register(
        nameof(Completed), typeof(int), typeof(SegmentedProgressStrip), new FrameworkPropertyMetadata(0, OnStateChanged));

    public static readonly DependencyProperty TotalProperty = DependencyProperty.Register(
        nameof(Total), typeof(int), typeof(SegmentedProgressStrip), new FrameworkPropertyMetadata(0, OnStateChanged));

    public static readonly DependencyProperty IsRunningProperty = DependencyProperty.Register(
        nameof(IsRunning), typeof(bool), typeof(SegmentedProgressStrip), new FrameworkPropertyMetadata(false, OnStateChanged));

    public static readonly DependencyProperty FillProperty = DependencyProperty.Register(
        nameof(Fill), typeof(Brush), typeof(SegmentedProgressStrip),
        new FrameworkPropertyMetadata(Brushes.CornflowerBlue, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty TrackProperty = DependencyProperty.Register(
        nameof(Track), typeof(Brush), typeof(SegmentedProgressStrip),
        new FrameworkPropertyMetadata(new SolidColorBrush(Color.FromArgb(0x24, 0xFF, 0xFF, 0xFF)), FrameworkPropertyMetadataOptions.AffectsRender));

    private static readonly Brush Sheen = CreateFrozen(Color.FromArgb(0x48, 0xFF, 0xFF, 0xFF));

    private double _shown;
    private TimeSpan? _lastTick;
    private double _phase;
    private bool _ticking;

    public SegmentedProgressStrip()
    {
        IsHitTestVisible = false;
        SnapsToDevicePixels = true;
        Loaded += (_, _) => UpdateTicking();
        Unloaded += (_, _) => StopTicking();
        IsVisibleChanged += (_, _) => UpdateTicking();
    }

    public int Completed { get => (int)GetValue(CompletedProperty); set => SetValue(CompletedProperty, value); }
    public int Total { get => (int)GetValue(TotalProperty); set => SetValue(TotalProperty, value); }
    public bool IsRunning { get => (bool)GetValue(IsRunningProperty); set => SetValue(IsRunningProperty, value); }
    public Brush Fill { get => (Brush)GetValue(FillProperty); set => SetValue(FillProperty, value); }
    public Brush Track { get => (Brush)GetValue(TrackProperty); set => SetValue(TrackProperty, value); }

    private int ClampedCompleted => Math.Clamp(Completed, 0, Math.Max(0, Total));

    private static void OnStateChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        var strip = (SegmentedProgressStrip)d;
        if (!strip.IsRunning) strip._shown = strip.ClampedCompleted;
        strip.UpdateTicking();
        strip.InvalidateVisual();
    }

    private static bool EffectsEnabled => !UserSettingsManager.Instance.Current.DisableVisualEffects;

    private void UpdateTicking()
    {
        bool easing = Math.Abs(_shown - ClampedCompleted) > 0.005;
        if (IsLoaded && IsVisible && EffectsEnabled && (IsRunning || easing)) StartTicking();
        else
        {
            _shown = ClampedCompleted;
            StopTicking();
        }
    }

    private void StartTicking()
    {
        if (_ticking) return;
        _ticking = true;
        _lastTick = null;
        CompositionTarget.Rendering += OnRendering;
    }

    private void StopTicking()
    {
        if (!_ticking) return;
        _ticking = false;
        CompositionTarget.Rendering -= OnRendering;
    }

    private void OnRendering(object? sender, EventArgs e)
    {
        var now = ((RenderingEventArgs)e).RenderingTime;
        double delta = _lastTick is { } last ? Math.Clamp((now - last).TotalSeconds, 0, 0.1) : 0;
        _lastTick = now;
        _phase = (_phase + delta) % 1000.0;
        int target = ClampedCompleted;
        _shown += (target - _shown) * (1 - Math.Exp(-10 * delta));
        if (Math.Abs(_shown - target) < 0.005) _shown = target;
        if (!IsRunning && _shown == target) StopTicking();
        InvalidateVisual();
    }

    protected override void OnRender(DrawingContext dc)
    {
        int total = Math.Max(0, Total);
        if (total == 0) return;
        double width = ActualWidth;
        double height = ActualHeight;
        double segWidth = (width - (Gap * (total - 1))) / total;
        if (segWidth <= 0 || height <= 0) return;

        int completed = ClampedCompleted;
        bool effects = EffectsEnabled;
        Brush fill = Fill;
        for (int i = 0; i < total; i++)
        {
            var rect = new Rect(i * (segWidth + Gap), 0, segWidth, height);
            dc.DrawRoundedRectangle(Track, null, rect, Corner, Corner);

            double shownFill = Math.Clamp(_shown - i, 0, 1);
            if (shownFill > 0)
            {
                dc.DrawRoundedRectangle(fill, null, new Rect(rect.X, rect.Y, rect.Width * shownFill, rect.Height), Corner, Corner);
            }

            if (!IsRunning || i != completed) continue;
            if (!effects)
            {
                dc.PushOpacity(0.45);
                dc.DrawRoundedRectangle(fill, null, rect, Corner, Corner);
                dc.Pop();
                continue;
            }

            // Breathing fill plus a light sweeping left to right: this segment is being worked on.
            double breath = 0.3 + (0.25 * (0.5 + (0.5 * Math.Sin(_phase * 4))));
            dc.PushOpacity(breath);
            dc.DrawRoundedRectangle(fill, null, rect, Corner, Corner);
            dc.Pop();
            double sweep = (_phase * 0.8) % 1.0;
            double sheenWidth = Math.Max(6, rect.Width * 0.35);
            double x = rect.X - sheenWidth + ((rect.Width + sheenWidth) * sweep);
            double left = Math.Max(rect.X, x);
            double right = Math.Min(rect.Right, x + sheenWidth);
            if (right > left) dc.DrawRectangle(Sheen, null, new Rect(left, rect.Y, right - left, rect.Height));
        }
    }

    private static Brush CreateFrozen(Color color)
    {
        var brush = new SolidColorBrush(color);
        brush.Freeze();
        return brush;
    }
}
