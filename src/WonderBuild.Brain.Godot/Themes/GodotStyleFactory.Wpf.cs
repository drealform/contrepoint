using System;
using Godot;

namespace WonderBuild.Brain.Godot.Themes;

/// <summary>
/// WPF DarkTheme button template variants (normal / hover / pressed / disabled triggers).
/// </summary>
public enum WpfButtonKind
{
    Primary,
    Secondary,
    Danger,
    Ghost,
    Overflow,
    PillSegment
}

/// <summary>
/// Shared chrome builders reproducing the WPF DarkTheme / PromptBarStyles control templates.
/// </summary>
public static partial class GodotStyleFactory
{
    private static StyleBoxEmpty? _emptyStyle;

    public static StyleBoxEmpty EmptyStyle => _emptyStyle ??= new StyleBoxEmpty();

    public static StyleBoxFlat CreateBox(
        Color bg,
        Color border,
        int cornerRadius,
        int padX,
        int padY,
        int borderWidth = 1)
    {
        return new StyleBoxFlat
        {
            BgColor = bg,
            BorderColor = border,
            BorderWidthLeft = borderWidth,
            BorderWidthTop = borderWidth,
            BorderWidthRight = borderWidth,
            BorderWidthBottom = borderWidth,
            CornerRadiusTopLeft = cornerRadius,
            CornerRadiusTopRight = cornerRadius,
            CornerRadiusBottomLeft = cornerRadius,
            CornerRadiusBottomRight = cornerRadius,
            ContentMarginLeft = padX,
            ContentMarginRight = padX,
            ContentMarginTop = padY,
            ContentMarginBottom = padY,
            AntiAliasing = true
        };
    }

    public static void ApplyButtonStates(
        Button button,
        StyleBox normal,
        StyleBox hover,
        StyleBox pressed,
        StyleBox disabled,
        Color fg,
        Color hoverFg,
        Color disabledFg,
        Font? font = null)
    {
        ArgumentNullException.ThrowIfNull(button);

        button.AddThemeStyleboxOverride("normal", normal);
        button.AddThemeStyleboxOverride("hover", hover);
        button.AddThemeStyleboxOverride("pressed", pressed);
        button.AddThemeStyleboxOverride("hover_pressed", pressed);
        button.AddThemeStyleboxOverride("disabled", disabled);
        button.AddThemeStyleboxOverride("focus", EmptyStyle);
        button.AddThemeColorOverride("font_color", fg);
        button.AddThemeColorOverride("font_focus_color", fg);
        button.AddThemeColorOverride("font_hover_color", hoverFg);
        button.AddThemeColorOverride("font_pressed_color", hoverFg);
        button.AddThemeColorOverride("font_hover_pressed_color", hoverFg);
        button.AddThemeColorOverride("font_disabled_color", disabledFg);
        if (font != null)
        {
            button.AddThemeFontOverride("font", font);
        }

        button.MouseDefaultCursorShape = Control.CursorShape.PointingHand;
    }

    /// <summary>
    /// Applies a WPF DarkTheme button template. <paramref name="fontSize"/> of 0 keeps the inherited size.
    /// </summary>
    public static void ApplyWpfButton(
        Button button,
        WpfButtonKind kind,
        int padX,
        int padY = 2,
        int cornerRadius = 3,
        int fontSize = 0,
        Font? font = null,
        int borderWidth = 1)
    {
        ArgumentNullException.ThrowIfNull(button);

        Color normalBg = WpfColors.SecondaryButtonBackground;
        Color normalBorder = WpfColors.BorderMuted;
        Color hoverBg = WpfColors.SecondaryButtonHover;
        Color hoverBorder = WpfColors.AccentPrimary;
        Color pressedBg = WpfColors.SecondaryButtonPressed;
        Color disabledBg = WpfColors.ControlDarkDisabled;
        Color disabledBorder = WpfColors.BorderMuted;
        Color fg = WpfColors.TextBright;
        Color hoverFg = WpfColors.TextBright;

        switch (kind)
        {
            case WpfButtonKind.Primary:
                normalBg = WpfColors.PrimaryButtonBackground;
                normalBorder = WpfColors.PrimaryButtonBorder;
                hoverBg = WpfColors.PrimaryButtonHover;
                hoverBorder = WpfColors.PrimaryButtonBorder;
                pressedBg = WpfColors.PrimaryButtonPressed;
                fg = WpfColors.PrimaryButtonForeground;
                hoverFg = WpfColors.PrimaryButtonForeground;
                break;
            case WpfButtonKind.Danger:
                normalBg = WpfColors.DangerButtonBackground;
                normalBorder = WpfColors.DangerButtonBorder;
                hoverBg = WpfColors.DangerButtonHover;
                hoverBorder = WpfColors.DangerButtonBorder;
                pressedBg = WpfColors.DangerButtonPressed;
                fg = Colors.White;
                hoverFg = Colors.White;
                break;
            case WpfButtonKind.Ghost:
                normalBg = Colors.Transparent;
                normalBorder = Colors.Transparent;
                hoverBg = WpfColors.AccentDanger;
                hoverBorder = WpfColors.AccentDanger;
                pressedBg = WpfColors.AccentDanger.Darkened(0.2f);
                disabledBg = Colors.Transparent;
                disabledBorder = Colors.Transparent;
                fg = WpfColors.TextMuted;
                hoverFg = Colors.White;
                break;
            case WpfButtonKind.Overflow:
                normalBg = WpfColors.ControlDarkBackground;
                break;
            case WpfButtonKind.PillSegment:
                normalBg = Colors.Transparent;
                normalBorder = Colors.Transparent;
                hoverBorder = Colors.Transparent;
                disabledBg = Colors.Transparent;
                disabledBorder = Colors.Transparent;
                fg = WpfColors.TextPrimary;
                borderWidth = 0;
                break;
            default:
                disabledBorder = WpfColors.BorderDark;
                fg = WpfColors.TextPrimary;
                break;
        }

        ApplyButtonStates(
            button,
            CreateBox(normalBg, normalBorder, cornerRadius, padX, padY, borderWidth),
            CreateBox(hoverBg, hoverBorder, cornerRadius, padX, padY, borderWidth),
            CreateBox(pressedBg, hoverBorder, cornerRadius, padX, padY, borderWidth),
            CreateBox(disabledBg, disabledBorder, cornerRadius, padX, padY, borderWidth),
            fg,
            hoverFg,
            WpfColors.TextDisabled,
            font);

        if (fontSize > 0)
        {
            button.SetAppFontSize(fontSize);
        }
    }

    public static void ApplyPopupMenuStyle(PopupMenu popup)
    {
        ArgumentNullException.ThrowIfNull(popup);

        popup.GuiSnapControlsToPixels = true;
        popup.Oversampling = true;
        popup.AddThemeStyleboxOverride("panel", CreateBox(WpfColors.SurfaceBackground, WpfColors.BorderMuted, 6, 6, 6));
        popup.AddThemeStyleboxOverride("hover", CreateBox(WpfColors.SecondaryButtonHover, WpfColors.AccentPrimary, 3, 10, 0));
        popup.AddThemeColorOverride("font_color", WpfColors.TextPrimary);
        popup.AddThemeColorOverride("font_hover_color", WpfColors.TextBright);
        popup.AddThemeColorOverride("font_disabled_color", WpfColors.TextDisabled);
        popup.AddThemeColorOverride("font_accelerator_color", WpfColors.TextMuted);
        popup.SetAppFontSize(12);
        popup.AddThemeConstantOverride("v_separation", 10);
        popup.AddThemeConstantOverride("item_start_padding", 8);
        popup.AddThemeConstantOverride("item_end_padding", 10);
    }

    public static Label CreateLabel(
        string text,
        Color color,
        int fontSize,
        Font? font = null,
        Control.MouseFilterEnum mouseFilter = Control.MouseFilterEnum.Ignore)
    {
        var label = new Label
        {
            Text = NormalizeLabelText(text),
            VerticalAlignment = VerticalAlignment.Center,
            MouseFilter = mouseFilter
        };
        label.AddThemeColorOverride("font_color", color);
        label.SetAppFontSize(fontSize);
        if (font != null)
        {
            label.AddThemeFontOverride("font", font);
        }

        return label;
    }

    private static string NormalizeLabelText(string? text) =>
        string.IsNullOrEmpty(text) ? string.Empty : text.Replace("\r\n", "\n").Replace('\r', '\n');

    /// <summary>
    /// Emulates WPF MaxWidth + TextTrimming=CharacterEllipsis on a label.
    /// </summary>
    public static void FitLabelWidth(Label label, float maxWidth, float padding = 2.0f)
    {
        ArgumentNullException.ThrowIfNull(label);

        label.ClipText = true;
        label.TextOverrunBehavior = TextServer.OverrunBehavior.TrimEllipsis;
        GodotFontSizes.FitLabelWidth(label, maxWidth, padding);
    }

    public static HSeparator CreateDivider(Color color, int marginTop, int marginBottom)
    {
        var separator = new HSeparator { MouseFilter = Control.MouseFilterEnum.Ignore };
        separator.AddThemeConstantOverride("separation", 1 + marginTop + marginBottom);
        separator.AddThemeStyleboxOverride("separator", new StyleBoxLine { Color = color, Thickness = 1 });
        return separator;
    }
}
