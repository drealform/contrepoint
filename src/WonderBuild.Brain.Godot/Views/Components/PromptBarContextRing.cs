using System;
using Godot;
using WonderBuild.Brain.Godot.Themes;

namespace WonderBuild.Brain.Godot.Views.Components;

/// <summary>
/// 26px context-window usage ring (track + clockwise progress arc from 12 o'clock) with a host-supplied popover tooltip;
/// a left click raises <see cref="Pressed"/>.
/// </summary>
public partial class PromptBarContextRing : Control
{
    private const float RingDiameter = 15.0f;
    private const float RingThickness = 2.2f;
    private const int RingSegments = 40;

    private StyleBoxFlat? _chrome;
    private float _fraction;
    private Color _progressColor = WpfColors.AccentSuccess;

    public Func<Control?>? TooltipFactory { get; set; }

    public event Action? Pressed;

    public override void _Ready()
    {
        ApplyTheme();
        MouseFilter = MouseFilterEnum.Stop;
        MouseDefaultCursorShape = CursorShape.PointingHand;
    }

    public void ApplyTheme()
    {
        _chrome = GodotStyleFactory.CreateBox(WpfColors.SecondaryButtonBackground, WpfColors.BorderMuted, 4, 0, 0);
        QueueRedraw();
    }

    public void SetUsage(float fraction, Color progressColor)
    {
        float clamped = Math.Clamp(fraction, 0.0f, 1.0f);
        if (Mathf.IsEqualApprox(clamped, _fraction) && progressColor.IsEqualApprox(_progressColor))
        {
            return;
        }

        _fraction = clamped;
        _progressColor = progressColor;
        QueueRedraw();
    }

    public override void _GuiInput(InputEvent @event)
    {
        if (@event is InputEventMouseButton { ButtonIndex: MouseButton.Left, Pressed: true })
        {
            AcceptEvent();
            Pressed?.Invoke();
        }
    }

    public override GodotObject _MakeCustomTooltip(string forText)
    {
        return TooltipFactory?.Invoke()!;
    }

    public override void _Draw()
    {
        if (_chrome != null)
        {
            DrawStyleBox(_chrome, new Rect2(Vector2.Zero, Size));
        }

        Color trackColor = WpfColors.IsLightTheme ? WpfColors.BorderMuted : WpfColors.BorderSubtle;
        Vector2 center = Size * 0.5f;
        float radius = (RingDiameter - RingThickness) * 0.5f;
        DrawArc(center, radius, 0.0f, Mathf.Tau, RingSegments, trackColor, RingThickness, true);

        if (_fraction <= 0.0f)
        {
            return;
        }

        float start = -Mathf.Pi * 0.5f;
        float end = start + (_fraction * Mathf.Tau);
        DrawArc(center, radius, start, end, RingSegments, _progressColor, RingThickness, true);

        float capRadius = RingThickness * 0.5f;
        DrawCircle(center + new Vector2(Mathf.Cos(start), Mathf.Sin(start)) * radius, capRadius, _progressColor);
        DrawCircle(center + new Vector2(Mathf.Cos(end), Mathf.Sin(end)) * radius, capRadius, _progressColor);
    }
}
