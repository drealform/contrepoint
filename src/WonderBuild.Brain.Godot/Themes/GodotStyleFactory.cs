using System;
using System.Collections.Generic;
using Godot;
using WonderBuild.Brain.Godot.Views.Components;
using WonderBuild.Presentation.Common;

namespace WonderBuild.Brain.Godot.Themes;

/// <summary>
/// Centralized style and color cache for Godot 4.7 UI controls and custom drawing.
/// Caches parsed <see cref="Color"/> structs to guarantee zero-allocation color lookups in hot paths.
/// </summary>
public static partial class GodotStyleFactory
{
    private static readonly Dictionary<string, Color> ColorCache = new(StringComparer.OrdinalIgnoreCase);

    public static Color ParseHex(string? hex, Color fallback = default)
    {
        if (string.IsNullOrWhiteSpace(hex))
        {
            return fallback == default ? new Color(0.3f, 0.79f, 0.69f, 1.0f) : fallback;
        }

        if (ColorCache.TryGetValue(hex, out var cached))
        {
            return cached;
        }

        Color parsed;
        try
        {
            parsed = Color.FromHtml(hex);
        }
        catch
        {
            parsed = fallback == default ? new Color(0.3f, 0.79f, 0.69f, 1.0f) : fallback;
        }

        ColorCache[hex] = parsed;
        return parsed;
    }

    public static Color WithAlpha(string? hex, float alpha)
    {
        var baseColor = ParseHex(hex);
        return new Color(baseColor.R, baseColor.G, baseColor.B, Math.Clamp(alpha, 0.0f, 1.0f));
    }

    public static StyleBoxFlat CreateCardStyle(
        CelestialThemeDescriptor palette,
        Color? borderOverride = null,
        Color? bgOverride = null,
        int borderWidth = -1,
        int cornerRadius = -1,
        int contentMargin = -1,
        int padX = 22,
        int padY = 20)
    {
        ArgumentNullException.ThrowIfNull(palette);

        int radius = cornerRadius >= 0 ? cornerRadius : palette.CornerRadiusPx;
        int border = borderWidth >= 0 ? borderWidth : palette.BorderWidthPx;

        int marginLeft = contentMargin >= 0 ? contentMargin : padX;
        int marginRight = contentMargin >= 0 ? contentMargin : padX;
        int marginTop = contentMargin >= 0 ? contentMargin : padY;
        int marginBottom = contentMargin >= 0 ? contentMargin : padY;

        var style = new StyleBoxFlat
        {
            BgColor = bgOverride ?? ParseHex(palette.CardBackgroundHex),
            BorderColor = borderOverride ?? ParseHex(palette.CardBorderColorHex),
            CornerRadiusTopLeft = radius,
            CornerRadiusTopRight = radius,
            CornerRadiusBottomLeft = radius,
            CornerRadiusBottomRight = radius,
            BorderWidthLeft = border,
            BorderWidthTop = border,
            BorderWidthRight = border,
            BorderWidthBottom = border,
            ShadowColor = new Color(0f, 0f, 0f, 0.42f),
            ShadowSize = 6,
            ContentMarginLeft = marginLeft,
            ContentMarginRight = marginRight,
            ContentMarginTop = marginTop,
            ContentMarginBottom = marginBottom
        };

        return style;
    }

    public static StyleBoxFlat CreateBadgeStyle(
        Color bgColor,
        Color borderColor,
        int cornerRadius = 4,
        int padX = 8,
        int padY = 3)
    {
        return new StyleBoxFlat
        {
            BgColor = bgColor,
            BorderColor = borderColor,
            CornerRadiusTopLeft = cornerRadius,
            CornerRadiusTopRight = cornerRadius,
            CornerRadiusBottomLeft = cornerRadius,
            CornerRadiusBottomRight = cornerRadius,
            BorderWidthLeft = 1,
            BorderWidthTop = 1,
            BorderWidthRight = 1,
            BorderWidthBottom = 1,
            ContentMarginLeft = padX,
            ContentMarginRight = padX,
            ContentMarginTop = padY,
            ContentMarginBottom = padY
        };
    }

    public static void ApplyButtonTheme(
        Button button,
        Color bgColor,
        Color borderColor,
        Color textColor,
        int cornerRadius = 5,
        int padX = 10,
        int padY = 5)
    {
        ArgumentNullException.ThrowIfNull(button);

        var normal = CreateBadgeStyle(bgColor, borderColor, cornerRadius, padX, padY);
        var hover = CreateBadgeStyle(bgColor.Lightened(0.14f), borderColor.Lightened(0.22f), cornerRadius, padX, padY);
        var pressed = CreateBadgeStyle(bgColor.Darkened(0.15f), borderColor.Lightened(0.30f), cornerRadius, padX, padY);
        var disabled = CreateBadgeStyle(new Color(bgColor.R, bgColor.G, bgColor.B, 0.35f), new Color(borderColor.R, borderColor.G, borderColor.B, 0.25f), cornerRadius, padX, padY);

        button.AddThemeStyleboxOverride("normal", normal);
        button.AddThemeStyleboxOverride("hover", hover);
        button.AddThemeStyleboxOverride("pressed", pressed);
        button.AddThemeStyleboxOverride("hover_pressed", pressed);
        button.AddThemeStyleboxOverride("disabled", disabled);
        button.AddThemeStyleboxOverride("focus", EmptyStyle);
        button.AddThemeColorOverride("font_color", textColor);
        button.AddThemeColorOverride("font_focus_color", textColor);
        button.AddThemeColorOverride("font_hover_pressed_color", Colors.White);
        button.AddThemeColorOverride("font_hover_color", textColor.Lightened(0.15f));
        button.AddThemeColorOverride("font_pressed_color", Colors.White);
        button.AddThemeColorOverride("font_disabled_color", new Color(textColor.R, textColor.G, textColor.B, 0.4f));
    }

    public static void ApplyCodeEditTheme(CodeEdit codeEdit)
    {
        ArgumentNullException.ThrowIfNull(codeEdit);

        var brushes = StagingGraphBrushSet.Get(WpfColors.CurrentTheme);
        Color textPrimary = WpfColors.TextBright;
        Color bg = brushes.CodeEditorBackground;
        Color border = brushes.CodeEditorBorder;
        Color currentLine = WpfColors.IsLightTheme ? WpfColors.PanelBackground : ParseHex("#161D2B");
        Color selection = WpfColors.IsLightTheme ? WithAlpha("#007ACC", 0.22f) : WithAlpha("#264F78", 0.65f);

        var boxStyle = CreateBadgeStyle(bg, border, cornerRadius: 5, padX: 10, padY: 8);
        codeEdit.AddThemeStyleboxOverride("normal", boxStyle);
        codeEdit.AddThemeStyleboxOverride("read_only", boxStyle);
        codeEdit.AddThemeStyleboxOverride("focus", CreateBadgeStyle(bg, WpfColors.AccentPrimary, cornerRadius: 5, padX: 10, padY: 8));

        // Ensure read-only mode keeps full alpha (1.0) so syntax highlighting is never dimmed by Godot's default 0.5 alpha
        codeEdit.AddThemeColorOverride("font_color", textPrimary);
        codeEdit.AddThemeColorOverride("font_readonly_color", textPrimary);
        codeEdit.AddThemeColorOverride("background_color", bg);
        codeEdit.AddThemeColorOverride("line_number_color", WpfColors.TextMuted);
        codeEdit.AddThemeColorOverride("current_line_color", currentLine);
        codeEdit.AddThemeColorOverride("selection_color", selection);
    }
}
