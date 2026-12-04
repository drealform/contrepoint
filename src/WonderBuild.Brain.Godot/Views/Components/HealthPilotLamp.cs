using Godot;
using WonderBuild.Brain.Godot.Themes;

namespace WonderBuild.Brain.Godot.Views.Components;

/// <summary>
/// Jewel pilot lamp using the same health states as WPF.
/// All colors are resolved on status change so <see cref="_Draw"/> stays allocation-free.
/// </summary>
public partial class HealthPilotLamp : Control
{
    private const float Diameter = 14.0f;
    private const float StrokeWidth = 1.5f;
    private const float RightGap = 8.0f;
    private const int GradientSteps = 7;
    private const int GlowRings = 4;

    private Color _coreColor;
    private Color _midColor;
    private Color _rimColor;
    private Color _glowColor;
    private Color _strokeColor;
    private string _status = string.Empty;

    public HealthPilotLamp()
    {
        CustomMinimumSize = new Vector2(Diameter + RightGap, Diameter);
        SizeFlagsVertical = SizeFlags.ShrinkCenter;
        MouseFilter = MouseFilterEnum.Ignore;
        _strokeColor = GodotStyleFactory.ParseHex("#1A1A1A");
        SetStatus("Neutral");
    }

    public void SetStatus(string status)
    {
        if (status == _status) return;
        _status = status;

        switch (status)
        {
            case "Nominal":
                ApplyGradient("#A4FFC8", "#39FF88", "#106B33");
                break;
            case "Degraded":
                ApplyGradient("#FFE899", "#FFB000", "#704B00");
                break;
            case "Fault":
                ApplyGradient("#FFA39E", "#FF3B30", "#660E0A");
                break;
            default:
                ApplyGradient("#A4ADB9", "#6B7480", "#353D48");
                _glowColor = Colors.Transparent;
                break;
        }

        TooltipText = status;
        QueueRedraw();
    }

    public override void _Draw()
    {
        float radius = Diameter * 0.5f;
        var center = new Vector2(radius, Size.Y * 0.5f);

        for (int ring = GlowRings; ring >= 1; ring--)
        {
            float alpha = 0.8f * 0.16f * (GlowRings - ring + 1) / GlowRings;
            DrawCircle(center, radius + (ring * 1.2f), new Color(_glowColor, alpha), true, -1.0f, true);
        }

        DrawCircle(center, radius, _rimColor, true, -1.0f, true);

        var highlight = center + new Vector2(-radius * 0.3f, -radius * 0.3f);
        for (int step = 1; step <= GradientSteps; step++)
        {
            float t = (float)step / GradientSteps;
            Color color = t < 0.6f
                ? _rimColor.Lerp(_midColor, t / 0.6f)
                : _midColor.Lerp(_coreColor, (t - 0.6f) / 0.4f);
            DrawCircle(center.Lerp(highlight, t), radius * (1.0f - (t * 0.78f)), color, true, -1.0f, true);
        }

        DrawCircle(center, radius, _strokeColor, false, StrokeWidth, true);
    }

    private void ApplyGradient(string coreHex, string midHex, string rimHex)
    {
        _coreColor = GodotStyleFactory.ParseHex(coreHex);
        _midColor = GodotStyleFactory.ParseHex(midHex);
        _rimColor = GodotStyleFactory.ParseHex(rimHex);
        _glowColor = _midColor;
    }
}
