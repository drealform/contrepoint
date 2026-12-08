using System;
using Godot;
using WonderBuild.Brain.Godot.Themes;

namespace WonderBuild.Brain.Godot.Views.Components;

/// <summary>
/// Godot equivalents of the WPF graph styles: StagingNodeRootPlateStyle, NodeCartoucheHeaderStyle,
/// NodeMetaChipBorderStyle, NodeStatusChipBorderStyle and the Primary/Secondary/Danger dark button styles.
/// </summary>
public static class StagingGraphStyleKit
{
    private const int ButtonCornerRadius = 3;
    private const int ChipCornerRadius = 9;

    public static StyleBoxFlat CreatePlate(
        StagingGraphBrushSet brushes,
        Color background,
        Color border,
        float borderThickness,
        int padX,
        int padY,
        bool isRead,
        Color? glow = null)
    {
        ArgumentNullException.ThrowIfNull(brushes);

        var style = GodotStyleFactory.CreateBox(background, border, brushes.NodeCornerRadius, padX, padY, (int)Math.Round(borderThickness));
        // A state glow (an armed change's) wins over the read glow.
        if (glow is { } stateGlow)
        {
            style.ShadowColor = new Color(stateGlow, 0.90f);
            style.ShadowSize = 16;
        }
        else if (isRead)
        {
            style.ShadowColor = new Color(brushes.AccentSuccess, 0.90f);
            style.ShadowSize = 14;
        }
        else
        {
            style.ShadowColor = new Color(0f, 0f, 0f, 0.42f);
            style.ShadowSize = 6;
        }

        return style;
    }

    public static StyleBoxFlat CreateCartouche(StagingGraphBrushSet brushes, int padX = 8, int padY = 5)
    {
        ArgumentNullException.ThrowIfNull(brushes);
        return GodotStyleFactory.CreateBox(brushes.NodeHeaderBackground, brushes.NodePlateDivider, brushes.NodeInnerCornerRadius, padX, padY, 1);
    }

    public static StyleBoxFlat CreateInset(StagingGraphBrushSet brushes, Color background, Color border, int padX, int padY, int borderWidth = 1)
    {
        ArgumentNullException.ThrowIfNull(brushes);
        return GodotStyleFactory.CreateBox(background, border, brushes.NodeInnerCornerRadius, padX, padY, borderWidth);
    }

    public static StyleBoxFlat CreateMetaChip(Color border) =>
        GodotStyleFactory.CreateBox(Colors.Transparent, border, ChipCornerRadius, 7, 2, 1);

    public static StyleBoxFlat CreateStatusChip(Color background, int padX = 9, int padY = 2) =>
        GodotStyleFactory.CreateBox(background, background, ChipCornerRadius, padX, padY, 0);

    public static PanelContainer CreateMetaChipLabel(string text, Color border, Color foreground, int fontSize, Font font)
    {
        var chip = new PanelContainer { MouseFilter = Control.MouseFilterEnum.Pass, SizeFlagsVertical = Control.SizeFlags.ShrinkCenter };
        chip.AddThemeStyleboxOverride("panel", CreateMetaChip(border));
        chip.AddChild(CreateLabel(text, foreground, fontSize, font));
        return chip;
    }

    public static PanelContainer CreateStatusChipLabel(string text, Color background, Color foreground, int fontSize, int padX = 9, int padY = 2)
    {
        var chip = new PanelContainer { MouseFilter = Control.MouseFilterEnum.Pass, SizeFlagsVertical = Control.SizeFlags.ShrinkCenter };
        chip.AddThemeStyleboxOverride("panel", CreateStatusChip(background, padX, padY));
        chip.AddChild(CreateLabel(text, foreground, fontSize, GodotFonts.Bold));
        return chip;
    }

    public static Label CreateLabel(string text, Color color, int fontSize, Font? font = null) =>
        GodotStyleFactory.CreateLabel(text, color, fontSize, font, Control.MouseFilterEnum.Pass);

    public static void ApplyPrimaryButton(Button button, StagingGraphBrushSet brushes, int padX = 14, int padY = 4)
    {
        ArgumentNullException.ThrowIfNull(brushes);
        if (WpfColors.IsLightTheme)
        {
            var soft = SoftPrimary(brushes.PrimaryButtonBackground, brushes.PrimaryButtonPressed);
            ApplyButtonStates(
                button, brushes,
                soft.Normal, soft.Border, soft.Hover, soft.Border, soft.Pressed,
                soft.Text, soft.Text, brushes.BorderMuted, padX, padY);
            return;
        }

        ApplyButtonStates(
            button, brushes,
            brushes.PrimaryButtonBackground, brushes.PrimaryButtonBorder,
            brushes.PrimaryButtonHover, brushes.PrimaryButtonBorder,
            brushes.PrimaryButtonPressed, brushes.PrimaryButtonForeground, brushes.PrimaryButtonForeground, brushes.BorderMuted, padX, padY);
    }

    /// <summary>
    /// A light theme's primary button: a pale tint of the primary blue (stronger on hover and press) with a blue border
    /// and dark blue text. Solid blue blocks read too heavy on its white cards and panels.
    /// </summary>
    public static (Color Normal, Color Hover, Color Pressed, Color Border, Color Text) SoftPrimary(Color primary, Color pressed) =>
        (primary.Lerp(Colors.White, 0.86f), primary.Lerp(Colors.White, 0.74f), primary.Lerp(Colors.White, 0.62f), primary, pressed);

    /// <summary>
    /// Recolours a button already styled as primary to <see cref="SoftPrimary"/> on a light theme, keeping its shapes
    /// (corners, padding) and its disabled look; on a dark theme it is left as it is.
    /// </summary>
    public static void SoftenPrimaryOnLight(Button button)
    {
        ArgumentNullException.ThrowIfNull(button);
        if (!WpfColors.IsLightTheme) return;
        var soft = SoftPrimary(WpfColors.PrimaryButtonBackground, WpfColors.PrimaryButtonPressed);
        foreach (var (state, fill) in new[] { ("normal", soft.Normal), ("hover", soft.Hover), ("pressed", soft.Pressed), ("hover_pressed", soft.Pressed), ("focus", soft.Normal) })
        {
            if (button.GetThemeStylebox(state) is not StyleBoxFlat box) continue;
            var recoloured = (StyleBoxFlat)box.Duplicate();
            if (recoloured.BgColor.A > 0) recoloured.BgColor = fill;
            recoloured.BorderColor = soft.Border;
            button.AddThemeStyleboxOverride(state, recoloured);
        }
        foreach (var color in new[] { "font_color", "font_hover_color", "font_pressed_color", "font_hover_pressed_color", "font_focus_color" })
        {
            button.AddThemeColorOverride(color, soft.Text);
        }
    }

    public static void ApplySecondaryButton(Button button, StagingGraphBrushSet brushes, int padX = 8, int padY = 4, Color? foreground = null)
    {
        ArgumentNullException.ThrowIfNull(brushes);
        ApplyButtonStates(
            button, brushes,
            brushes.SecondaryButtonBackground, brushes.BorderMuted,
            brushes.SecondaryButtonHover, brushes.AccentPrimary,
            brushes.SecondaryButtonPressed, foreground ?? brushes.TextPrimary, foreground ?? brushes.TextBright, brushes.BorderDark, padX, padY);
    }

    public static void ApplyDangerButton(Button button, StagingGraphBrushSet brushes, int padX = 14, int padY = 4)
    {
        ArgumentNullException.ThrowIfNull(brushes);
        ApplyButtonStates(
            button, brushes,
            brushes.DangerButtonBackground, brushes.DangerButtonBorder,
            brushes.DangerButtonHover, brushes.DangerButtonBorder,
            brushes.DangerButtonPressed, brushes.PrimaryButtonForeground, brushes.PrimaryButtonForeground, brushes.BorderMuted, padX, padY);
    }

    public static void ApplyRetryButton(Button button, StagingGraphBrushSet brushes)
    {
        ArgumentNullException.ThrowIfNull(brushes);
        var bg = brushes.RetryButtonBackground;
        ApplyButtonStates(
            button, brushes,
            bg, bg, bg.Lightened(0.12f), bg.Lightened(0.12f), bg.Darkened(0.15f),
            brushes.SurfaceBackground, brushes.SurfaceBackground, brushes.BorderMuted, 14, 4);
        button.AddThemeFontOverride("font", GodotFonts.Bold);
    }

    public static void ApplyButtonStates(
        Button button,
        StagingGraphBrushSet brushes,
        Color normalBg,
        Color normalBorder,
        Color hoverBg,
        Color hoverBorder,
        Color pressedBg,
        Color foreground,
        Color hoverForeground,
        Color disabledBorder,
        int padX,
        int padY)
    {
        ArgumentNullException.ThrowIfNull(brushes);

        GodotStyleFactory.ApplyButtonStates(
            button,
            GodotStyleFactory.CreateBox(normalBg, normalBorder, ButtonCornerRadius, padX, padY, 1),
            GodotStyleFactory.CreateBox(hoverBg, hoverBorder, ButtonCornerRadius, padX, padY, 1),
            GodotStyleFactory.CreateBox(pressedBg, hoverBorder, ButtonCornerRadius, padX, padY, 1),
            GodotStyleFactory.CreateBox(brushes.ControlDarkDisabled, disabledBorder, ButtonCornerRadius, padX, padY, 1),
            foreground,
            hoverForeground,
            brushes.TextDisabled,
            GodotFonts.SemiBold);
    }
}
