using Godot;
using WonderBuild.Brain.Godot.Themes;

namespace WonderBuild.Brain.Godot.Views.Components;

/// <summary>
/// Pipeline phase caption shown beside the working spinner; opacity and colour pulse slowly
/// (sinusoidally) between a light blue and a deeper blue while visible.
/// </summary>
public partial class PromptBarPhaseLabel : Label
{
    private const float PeriodSeconds = 2.4f;
    private const float MinAlpha = 0.35f;
    private const int FontSize = 11;

    private static readonly Color DeepBlue = GodotStyleFactory.ParseHex("#3A7BD5");
    private static readonly Color LightBlue = GodotStyleFactory.ParseHex("#8CCBFF");

    private float _time;

    public override void _Ready()
    {
        MouseFilter = MouseFilterEnum.Ignore;
        VerticalAlignment = VerticalAlignment.Center;
        this.SetAppFontSize(FontSize);
        AddThemeFontOverride("font", GodotFonts.SemiBold);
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
        _time = (_time + (float)delta) % PeriodSeconds;
        float k = 0.5f + (0.5f * Mathf.Sin(_time * Mathf.Tau / PeriodSeconds));
        Modulate = new Color(1f, 1f, 1f, Mathf.Lerp(MinAlpha, 1f, k));
        AddThemeColorOverride("font_color", DeepBlue.Lerp(LightBlue, k));
    }
}
