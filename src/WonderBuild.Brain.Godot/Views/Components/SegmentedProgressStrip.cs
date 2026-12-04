using System;
using Godot;
using WonderBuild.Brain.Godot.Effects;

namespace WonderBuild.Brain.Godot.Views.Components;

/// <summary>
/// One segment per step of a run: finished segments fill solid (the fill eases in), the segment in progress pulses
/// with a light sweeping across it, and the rest stay as an empty track. With visual effects off the segment in
/// progress is a steady half fill. Animates only while easing, or while running with effects on.
/// </summary>
public partial class SegmentedProgressStrip : Control
{
    private const float Gap = 3f;
    private const float Corner = 2f;

    private int _total;
    private int _completed;
    private bool _running;
    private float _shown;
    private float _phase;

    public Color FillColor { get; set; } = new(0.36f, 0.6f, 1f);
    public Color TrackColor { get; set; } = new(1f, 1f, 1f, 0.08f);

    public override void _Ready()
    {
        MouseFilter = MouseFilterEnum.Ignore;
        SetProcess(false);
    }

    public void SetProgress(int completed, int total, bool running)
    {
        _total = Math.Max(0, total);
        _completed = Math.Clamp(completed, 0, _total);
        _running = running;
        if (!_running) _shown = _completed;
        SetProcess(NeedsProcess());
        QueueRedraw();
    }

    public override void _Notification(int what)
    {
        if (what == NotificationVisibilityChanged)
        {
            SetProcess(NeedsProcess());
        }
    }

    public override void _Process(double delta)
    {
        _phase = (_phase + (float)delta) % 1000f;
        _shown = Mathf.Lerp(_shown, _completed, 1f - Mathf.Exp(-10f * (float)delta));
        if (Mathf.Abs(_shown - _completed) < 0.005f) _shown = _completed;
        if (!NeedsProcess()) SetProcess(false);
        QueueRedraw();
    }

    // With effects off the segment in progress is a steady fill, so only the ease needs frames, not the whole run.
    private bool NeedsProcess() =>
        IsVisibleInTree()
        && ((_running && GodotVfxHelper.AreEffectsEnabled) || !Mathf.IsEqualApprox(_shown, _completed));

    public override void _Draw()
    {
        if (_total <= 0) return;
        float segWidth = (Size.X - (Gap * (_total - 1))) / _total;
        if (segWidth <= 0) return;
        bool effects = GodotVfxHelper.AreEffectsEnabled;

        for (int i = 0; i < _total; i++)
        {
            var rect = new Rect2(i * (segWidth + Gap), 0, segWidth, Size.Y);
            DrawRounded(rect, TrackColor);

            float fill = Mathf.Clamp(_shown - i, 0f, 1f);
            if (fill > 0f)
            {
                DrawRounded(new Rect2(rect.Position, new Vector2(rect.Size.X * fill, rect.Size.Y)), FillColor);
            }

            if (_running && i == _completed)
            {
                if (!effects)
                {
                    DrawRounded(rect, new Color(FillColor, 0.45f));
                    continue;
                }

                // Breathing fill plus a light sweeping left to right: this segment is being worked on.
                float breath = 0.3f + (0.25f * (0.5f + (0.5f * Mathf.Sin(_phase * 4f))));
                DrawRounded(rect, new Color(FillColor, breath));
                float sweep = (_phase * 0.8f) % 1f;
                float sheenWidth = Math.Max(6f, rect.Size.X * 0.35f);
                float x = rect.Position.X - sheenWidth + ((rect.Size.X + sheenWidth) * sweep);
                float left = Math.Max(rect.Position.X, x);
                float right = Math.Min(rect.End.X, x + sheenWidth);
                if (right > left)
                {
                    DrawRect(new Rect2(left, rect.Position.Y, right - left, rect.Size.Y), new Color(1f, 1f, 1f, 0.28f));
                }
            }
        }
    }

    // One box reused for every segment: a StyleBoxFlat issues its draw commands with its values at the call.
    private readonly StyleBoxFlat _box = new()
    {
        CornerRadiusTopLeft = (int)Corner,
        CornerRadiusTopRight = (int)Corner,
        CornerRadiusBottomLeft = (int)Corner,
        CornerRadiusBottomRight = (int)Corner,
        AntiAliasing = true
    };

    private void DrawRounded(Rect2 rect, Color color)
    {
        _box.BgColor = color;
        DrawStyleBox(_box, rect);
    }
}
