using System.Collections.Generic;
using Godot;
using WonderBuild.Core.Configuration;
using WonderBuild.Presentation.Common;

namespace WonderBuild.Brain.Godot.Themes;

/// <summary>
/// Theme-aware Godot mirror of WPF Colors.xaml / DarkTheme.xaml brushes,
/// backed by <see cref="CelestialThemePalette.GetShellPalette"/>.
/// </summary>
public static class WpfColors
{
    // One set per theme, incorporating both shell and plan colours.
    private static readonly Dictionary<CelestialGraphTheme, ColorSet> Sets = new();
    private static ColorSet _active = GetSet(CelestialGraphTheme.CopernicanHeliocentric);

    public static CelestialGraphTheme CurrentTheme { get; private set; } = CelestialGraphTheme.CopernicanHeliocentric;
    public static bool IsLightTheme => _active.IsLight;

    public static void ApplyTheme(CelestialGraphTheme theme)
    {
        CurrentTheme = theme;
        _active = GetSet(theme);
    }

    private static ColorSet GetSet(CelestialGraphTheme theme)
    {
        if (!Sets.TryGetValue(theme, out var set)) Sets[theme] = set = BuildColorSet(theme);
        return set;
    }

    public static Color PlanAccent => _active.PlanAccent;
    public static Color PlanAccentSoft => _active.PlanAccentSoft;
    public static Color PlanAccentBackground => _active.PlanAccentBackground;
    public static Color PlanTaskAccent => _active.PlanTaskAccent;
    public static Color PlanTaskBackground => _active.PlanTaskBackground;
    public static Color PlanTaskNumberText => _active.PlanTaskNumberText;

    public static Color CanvasBackground => _active.CanvasBackground;
    public static Color SurfaceBackground => _active.SurfaceBackground;
    public static Color PanelBackground => _active.PanelBackground;
    public static Color ControlDarkBackground => _active.ControlDarkBackground;
    public static Color ControlDarkDisabled => _active.ControlDarkDisabled;

    public static Color BorderMuted => _active.BorderMuted;
    public static Color BorderDark => _active.BorderDark;
    public static Color BorderSubtle => _active.BorderSubtle;
    public static Color BorderControl => _active.BorderControl;

    public static Color TextBright => _active.TextBright;
    public static Color TextPrimary => _active.TextPrimary;
    public static Color TextSecondary => _active.TextSecondary;
    public static Color TextMuted => _active.TextMuted;
    public static Color TextDisabled => _active.TextDisabled;

    public static Color AccentPrimary => _active.AccentPrimary;
    public static Color AccentLight => _active.AccentLight;
    public static Color AccentSuccess => _active.AccentSuccess;
    public static Color AccentWarning => _active.AccentWarning;
    public static Color AccentDanger => _active.AccentDanger;

    public static Color PrimaryButtonBackground => _active.PrimaryButtonBackground;
    public static Color PrimaryButtonForeground => _active.PrimaryButtonForeground;
    public static Color PrimaryButtonBorder => _active.PrimaryButtonBorder;
    public static Color PrimaryButtonHover => _active.PrimaryButtonHover;
    public static Color PrimaryButtonPressed => _active.PrimaryButtonPressed;
    public static Color SecondaryButtonBackground => _active.SecondaryButtonBackground;
    public static Color SecondaryButtonBorder => _active.SecondaryButtonBorder;
    public static Color SecondaryButtonHover => _active.SecondaryButtonHover;
    public static Color SecondaryButtonPressed => _active.SecondaryButtonPressed;
    public static Color DangerButtonBackground => _active.DangerButtonBackground;
    public static Color DangerButtonBorder => _active.DangerButtonBorder;
    public static Color DangerButtonHover => _active.DangerButtonHover;
    public static Color DangerButtonPressed => _active.DangerButtonPressed;

    public static Color ArmedGlow => _active.ArmedGlow;
    public static Color HoldProgressFill => _active.HoldProgressFill;

    private static ColorSet BuildColorSet(CelestialGraphTheme theme)
    {
        var p = CelestialThemePalette.GetShellPalette(theme);
        var plan = CelestialThemePalette.GetPlanPalette(theme);
        return new ColorSet(
            p.IsLight,
            GodotStyleFactory.ParseHex(plan.AccentHex),
            GodotStyleFactory.ParseHex(plan.AccentSoftHex),
            GodotStyleFactory.ParseHex(plan.AccentBackgroundHex),
            GodotStyleFactory.ParseHex(plan.TaskAccentHex),
            GodotStyleFactory.ParseHex(plan.TaskBackgroundHex),
            GodotStyleFactory.ParseHex(plan.TaskNumberTextHex),
            GodotStyleFactory.ParseHex(p.CanvasBackgroundHex),
            GodotStyleFactory.ParseHex(p.SurfaceBackgroundHex),
            GodotStyleFactory.ParseHex(p.PanelBackgroundHex),
            GodotStyleFactory.ParseHex(p.ControlDarkBackgroundHex),
            GodotStyleFactory.ParseHex(p.ControlDarkDisabledHex),
            GodotStyleFactory.ParseHex(p.BorderMutedHex),
            GodotStyleFactory.ParseHex(p.BorderDarkHex),
            GodotStyleFactory.ParseHex(p.BorderSubtleHex),
            GodotStyleFactory.ParseHex(p.BorderControlHex),
            GodotStyleFactory.ParseHex(p.TextBrightHex),
            GodotStyleFactory.ParseHex(p.TextPrimaryHex),
            GodotStyleFactory.ParseHex(p.TextSecondaryHex),
            GodotStyleFactory.ParseHex(p.TextMutedHex),
            GodotStyleFactory.ParseHex(p.TextDisabledHex),
            GodotStyleFactory.ParseHex(p.AccentPrimaryHex),
            GodotStyleFactory.ParseHex(p.AccentLightHex),
            GodotStyleFactory.ParseHex(p.AccentSuccessHex),
            GodotStyleFactory.ParseHex(p.AccentWarningHex),
            GodotStyleFactory.ParseHex(p.AccentDangerHex),
            GodotStyleFactory.ParseHex(p.PrimaryButtonBackgroundHex),
            GodotStyleFactory.ParseHex(p.PrimaryButtonForegroundHex),
            GodotStyleFactory.ParseHex(p.PrimaryButtonBorderHex),
            GodotStyleFactory.ParseHex(p.PrimaryButtonHoverHex),
            GodotStyleFactory.ParseHex(p.PrimaryButtonPressedHex),
            GodotStyleFactory.ParseHex(p.SecondaryButtonBackgroundHex),
            GodotStyleFactory.ParseHex(p.SecondaryButtonBorderHex),
            GodotStyleFactory.ParseHex(p.SecondaryButtonHoverHex),
            GodotStyleFactory.ParseHex(p.SecondaryButtonPressedHex),
            GodotStyleFactory.ParseHex(p.DangerButtonBackgroundHex),
            GodotStyleFactory.ParseHex(p.DangerButtonBorderHex),
            GodotStyleFactory.ParseHex(p.DangerButtonHoverHex),
            GodotStyleFactory.ParseHex(p.DangerButtonPressedHex),
            GodotStyleFactory.ParseHex(p.ArmedGlowHex),
            GodotStyleFactory.ParseHex(p.HoldProgressFillHex));
    }

    private sealed record ColorSet(
        bool IsLight,
        Color PlanAccent,
        Color PlanAccentSoft,
        Color PlanAccentBackground,
        Color PlanTaskAccent,
        Color PlanTaskBackground,
        Color PlanTaskNumberText,
        Color CanvasBackground,
        Color SurfaceBackground,
        Color PanelBackground,
        Color ControlDarkBackground,
        Color ControlDarkDisabled,
        Color BorderMuted,
        Color BorderDark,
        Color BorderSubtle,
        Color BorderControl,
        Color TextBright,
        Color TextPrimary,
        Color TextSecondary,
        Color TextMuted,
        Color TextDisabled,
        Color AccentPrimary,
        Color AccentLight,
        Color AccentSuccess,
        Color AccentWarning,
        Color AccentDanger,
        Color PrimaryButtonBackground,
        Color PrimaryButtonForeground,
        Color PrimaryButtonBorder,
        Color PrimaryButtonHover,
        Color PrimaryButtonPressed,
        Color SecondaryButtonBackground,
        Color SecondaryButtonBorder,
        Color SecondaryButtonHover,
        Color SecondaryButtonPressed,
        Color DangerButtonBackground,
        Color DangerButtonBorder,
        Color DangerButtonHover,
        Color DangerButtonPressed,
        Color ArmedGlow,
        Color HoldProgressFill);
}
