using Godot;
using WonderBuild.Brain.Godot.Themes;

namespace WonderBuild.Brain.Godot.Views.Components;

/// <summary>
/// Quarter-arc working indicator mirroring the WPF AgentWorkingSpinnerStyle (one revolution per second while visible).
/// </summary>
public partial class PromptBarWorkingSpinner : Control
{
    private const float ArcRadius = 5.5f;
    private const float ArcThickness = 2.0f;
    private const int ArcSegments = 12;

    private float _angle;

    [Export] public Color ArcColor { get; set; } = WpfColors.AccentSuccess;

    public override void _Ready()
    {
        MouseFilter = MouseFilterEnum.Ignore;
        SetProcess(IsVisibleInTree());
    }

    public override void _Notification(int what)
    {
        if (what == NotificationVisibilityChanged)
        {
            SetProcess(IsVisibleInTree());
        }
    }

    public override void _Process(double delta)
    {
        _angle = (_angle + ((float)delta * Mathf.Tau)) % Mathf.Tau;
        QueueRedraw();
    }

    public override void _Draw()
    {
        float start = _angle - (Mathf.Pi * 0.5f);
        DrawArc(Size * 0.5f, ArcRadius, start, start + (Mathf.Pi * 0.5f), ArcSegments, ArcColor, ArcThickness, true);
    }
}
