using System;
using Godot;
using WonderBuild.Brain.Godot.Themes;

namespace WonderBuild.Brain.Godot.Views.Components;

/// <summary>
/// Pill-shaped snapping effort slider mirroring the WPF ReasoningEffortSliderStyle
/// (green fill up to a white circular thumb, move-to-point on click, drag to scrub).
/// </summary>
public partial class PromptBarEffortSlider : Control
{
    private const float TrackHeight = 18.0f;
    private const float ThumbRadius = 10.0f;
    private const float EdgeInset = 10.0f;
    private const float TickRadius = 1.75f;

    private static readonly Color TrackBg = GodotStyleFactory.ParseHex("#232B3A");
    private static readonly Color TrackBorder = GodotStyleFactory.ParseHex("#353E50");
    private static readonly Color FillColor = GodotStyleFactory.ParseHex("#4ADE80");
    private static readonly Color ThumbStroke = GodotStyleFactory.ParseHex("#16A34A");
    private static readonly Color TickColor = GodotStyleFactory.ParseHex("#64748B");

    private StyleBoxFlat? _trackStyle;
    private StyleBoxFlat? _fillStyle;
    private int _index;
    private bool _isDragging;

    public event Action<int>? IndexCommitted;

    [Export] public int StepCount { get; set; } = 4;

    public int Index => _index;

    public override void _Ready()
    {
        if (StepCount < 2)
        {
            throw new InvalidOperationException($"{nameof(PromptBarEffortSlider)} requires at least 2 steps (was {StepCount}).");
        }

        _trackStyle = GodotStyleFactory.CreateBox(TrackBg, TrackBorder, (int)(TrackHeight * 0.5f), 0, 0);
        _fillStyle = GodotStyleFactory.CreateBox(FillColor, FillColor, 0, 0, 0, 0);
        int fillRadius = (int)(TrackHeight * 0.5f);
        _fillStyle.CornerRadiusTopLeft = fillRadius;
        _fillStyle.CornerRadiusBottomLeft = fillRadius;

        MouseFilter = MouseFilterEnum.Stop;
        MouseDefaultCursorShape = CursorShape.PointingHand;
        if (CustomMinimumSize.Y < 24.0f)
        {
            CustomMinimumSize = new Vector2(CustomMinimumSize.X, 24.0f);
        }
    }

    public void SetIndex(int index)
    {
        int clamped = Math.Clamp(index, 0, StepCount - 1);
        if (clamped == _index)
        {
            return;
        }

        _index = clamped;
        QueueRedraw();
    }

    public override void _GuiInput(InputEvent @event)
    {
        if (@event is InputEventMouseButton { ButtonIndex: MouseButton.Left } mouseButton)
        {
            _isDragging = mouseButton.Pressed;
            if (mouseButton.Pressed)
            {
                ScrubTo(mouseButton.Position.X);
            }

            AcceptEvent();
        }
        else if (@event is InputEventMouseMotion motion && _isDragging)
        {
            ScrubTo(motion.Position.X);
            AcceptEvent();
        }
    }

    public override void _Draw()
    {
        if (_trackStyle == null || _fillStyle == null)
        {
            return;
        }

        float top = (Size.Y - TrackHeight) * 0.5f;
        float centerY = Size.Y * 0.5f;
        DrawStyleBox(_trackStyle, new Rect2(0.0f, top, Size.X, TrackHeight));
        DrawCircle(new Vector2(EdgeInset, centerY), TickRadius, TickColor);
        DrawCircle(new Vector2(Size.X - EdgeInset, centerY), TickRadius, TickColor);

        float thumbX = ThumbCenterFor(_index);
        DrawStyleBox(_fillStyle, new Rect2(0.0f, top, thumbX, TrackHeight));

        var thumbCenter = new Vector2(thumbX, centerY);
        DrawCircle(thumbCenter, ThumbRadius, Colors.White);
        DrawArc(thumbCenter, ThumbRadius - 0.75f, 0.0f, Mathf.Tau, 32, ThumbStroke, 1.5f, true);
    }

    private float ThumbCenterFor(int index)
    {
        float usable = Math.Max(0.0f, Size.X - (EdgeInset * 2.0f));
        return EdgeInset + (usable * index / (StepCount - 1));
    }

    private void ScrubTo(float x)
    {
        float usable = Math.Max(1.0f, Size.X - (EdgeInset * 2.0f));
        float ratio = Math.Clamp((x - EdgeInset) / usable, 0.0f, 1.0f);
        int target = (int)Math.Round(ratio * (StepCount - 1));
        if (target == _index)
        {
            return;
        }

        _index = target;
        QueueRedraw();
        IndexCommitted?.Invoke(target);
    }
}
