using Godot;

namespace WonderBuild.Brain.Godot.Views.Components;

/// <summary>
/// Rotating stroked arc matching the WPF SpinnerBehavior mini-spinner (synthesis / loading indicators).
/// </summary>
public partial class StagingGraphSpinnerArc : Control
{
    private const float RevolutionsPerSecond = 1.0f;

    private readonly Color _strokeColor;
    private readonly float _sweepRadians;
    private float _angle;

    public StagingGraphSpinnerArc()
        : this(Colors.White, Mathf.Pi * 0.5f, 12.0f)
    {
    }

    public StagingGraphSpinnerArc(Color strokeColor, float sweepRadians, float diameter)
    {
        _strokeColor = strokeColor;
        _sweepRadians = sweepRadians;
        CustomMinimumSize = new Vector2(diameter, diameter);
        SizeFlagsVertical = SizeFlags.ShrinkCenter;
        MouseFilter = MouseFilterEnum.Ignore;
    }

    public override void _Process(double delta)
    {
        _angle = (_angle + ((float)delta * Mathf.Tau * RevolutionsPerSecond)) % Mathf.Tau;
        QueueRedraw();
    }

    public override void _Draw()
    {
        float radius = (Mathf.Min(Size.X, Size.Y) * 0.5f) - 1.0f;
        if (radius <= 0.5f) return;
        DrawArc(Size * 0.5f, radius, _angle, _angle + _sweepRadians, 16, _strokeColor, 2.0f, true);
    }
}
