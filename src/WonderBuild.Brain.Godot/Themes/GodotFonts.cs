using System;
using System.Collections.Generic;
using Godot;

namespace WonderBuild.Brain.Godot.Themes;

/// <summary>
/// Process-wide cache of the font faces mirroring the WPF typography (Segoe UI weights, Consolas, Georgia)
/// configured for crisp TrueType hinting and LCD/grayscale antialiasing based on the active display scale,
/// plus zoom-oversampled grayscale variants for the scaled staging graph canvas.
/// </summary>
public static class GodotFonts
{
    private const float LcdScaleThreshold = 1.75f;

    private static readonly string[] UiFontNames = { "Segoe UI", "Inter", "SF Pro Text", "Noto Sans", "sans-serif" };
    private static readonly string[] EmojiFontNames = { "Segoe UI Emoji", "Apple Color Emoji", "Noto Color Emoji" };
    private static readonly string[] MonoFontNames = { "Consolas", "Cascadia Mono", "Cascadia Code", "Courier New", "monospace" };
    private static readonly string[] SerifFontNames = { "Georgia", "Times New Roman", "serif" };
    private static readonly StringName[] FontOverrideNames =
    [
        "font", "normal_font", "bold_font", "italics_font", "bold_italics_font", "mono_font"
    ];

    private static readonly List<SystemFont> TrackedFonts = new();
    private static readonly List<SystemFont> GraphTrackedFonts = new();

    private static float _displayScale = 1f;
    private static float _graphOversampling = 1f;

    private static Font? _ui;
    private static Font? _emoji;
    private static Font? _uiWithEmoji;
    private static Font? _bold;
    private static Font? _semiBold;
    private static Font? _italic;
    private static Font? _boldItalic;
    private static Font? _mono;
    private static Font? _monoSemiBold;
    private static Font? _monoBold;
    private static Font? _monoItalic;
    private static Font? _monoBoldItalic;
    private static Font? _serif;
    private static Font? _serifBold;

    private static Font? _graphUi;
    private static Font? _graphBold;
    private static Font? _graphSemiBold;
    private static Font? _graphItalic;
    private static Font? _graphBoldItalic;
    private static Font? _graphMono;
    private static Font? _graphMonoSemiBold;
    private static Font? _graphMonoBold;
    private static Font? _graphMonoItalic;
    private static Font? _graphSerif;
    private static Font? _graphSerifBold;

    public static float GraphOversampling => _graphOversampling;

    public static Font Ui => _ui ??= CreateSystemFont(UiFontNames, weight: 400);

    public static Font Emoji => _emoji ??= new SystemFont { FontNames = EmojiFontNames };

    public static Font UiWithEmoji => _uiWithEmoji ??= new FontVariation
    {
        BaseFont = Ui,
        Fallbacks = [Emoji]
    };

    public static Font SemiBold => _semiBold ??= CreateSystemFont(UiFontNames, weight: 600);

    public static Font Bold => _bold ??= CreateSystemFont(UiFontNames, weight: 700);

    public static Font Italic => _italic ??= CreateSystemFont(UiFontNames, weight: 400, italic: true);

    public static Font BoldItalic => _boldItalic ??= CreateSystemFont(UiFontNames, weight: 700, italic: true);

    public static Font Mono => _mono ??= CreateSystemFont(MonoFontNames, weight: 400);

    public static Font MonoSemiBold => _monoSemiBold ??= CreateSystemFont(MonoFontNames, weight: 600);

    public static Font MonoBold => _monoBold ??= CreateSystemFont(MonoFontNames, weight: 700);

    public static Font MonoItalic => _monoItalic ??= CreateSystemFont(MonoFontNames, weight: 400, italic: true);

    /// <summary>Bold italic code text: the changed words of Before/After, which a code view cannot colour behind.</summary>
    public static Font MonoBoldItalic => _monoBoldItalic ??= CreateSystemFont(MonoFontNames, weight: 700, italic: true);

    public static Font Serif => _serif ??= CreateSystemFont(SerifFontNames, weight: 400);

    public static Font SerifBold => _serifBold ??= CreateSystemFont(SerifFontNames, weight: 700);

    public static Font GraphUi => _graphUi ??= CreateGraphFont(UiFontNames, weight: 400);

    public static Font GraphSemiBold => _graphSemiBold ??= CreateGraphFont(UiFontNames, weight: 600);

    public static Font GraphBold => _graphBold ??= CreateGraphFont(UiFontNames, weight: 700);

    public static Font GraphItalic => _graphItalic ??= CreateGraphFont(UiFontNames, weight: 400, italic: true);

    public static Font GraphBoldItalic => _graphBoldItalic ??= CreateGraphFont(UiFontNames, weight: 700, italic: true);

    public static Font GraphMono => _graphMono ??= CreateGraphFont(MonoFontNames, weight: 400);

    public static Font GraphMonoSemiBold => _graphMonoSemiBold ??= CreateGraphFont(MonoFontNames, weight: 600);

    public static Font GraphMonoBold => _graphMonoBold ??= CreateGraphFont(MonoFontNames, weight: 700);

    public static Font GraphMonoItalic => _graphMonoItalic ??= CreateGraphFont(MonoFontNames, weight: 400, italic: true);

    public static Font GraphSerif => _graphSerif ??= CreateGraphFont(SerifFontNames, weight: 400);

    public static Font GraphSerifBold => _graphSerifBold ??= CreateGraphFont(SerifFontNames, weight: 700);

    public static SystemFont CreateSystemFont(string[] fontNames, int weight = 400, bool italic = false)
    {
        ArgumentNullException.ThrowIfNull(fontNames);

        var font = BuildBaseSystemFont(fontNames, weight, italic);
        ApplyCrispDefaults(font);
        return font;
    }

    public static SystemFont CreateGraphFont(string[] fontNames, int weight = 400, bool italic = false)
    {
        ArgumentNullException.ThrowIfNull(fontNames);

        var font = BuildBaseSystemFont(fontNames, weight, italic);
        ApplyGraphSettings(font, _graphOversampling);
        if (!GraphTrackedFonts.Contains(font))
        {
            GraphTrackedFonts.Add(font);
        }
        return font;
    }

    public static void ApplyCrispDefaults(SystemFont font)
    {
        ArgumentNullException.ThrowIfNull(font);
        if (!GodotObject.IsInstanceValid(font) || GraphTrackedFonts.Contains(font)) return;

        ApplyRenderingSettings(font, _displayScale);
        if (!TrackedFonts.Contains(font))
        {
            TrackedFonts.Add(font);
        }
    }

    public static void ConfigureForDisplayScale(float displayScale)
    {
        _displayScale = displayScale;
        for (int i = TrackedFonts.Count - 1; i >= 0; i--)
        {
            var font = TrackedFonts[i];
            if (!GodotObject.IsInstanceValid(font))
            {
                TrackedFonts.RemoveAt(i);
                continue;
            }
            ApplyRenderingSettings(font, displayScale);
        }
    }

    public static bool ConfigureGraphOversampling(float effectiveScale)
    {
        float quantized = Math.Clamp((float)Math.Ceiling(effectiveScale * 4f) / 4f, 1.0f, 4.0f);
        if (Math.Abs(quantized - _graphOversampling) < 0.01f) return false;

        _graphOversampling = quantized;
        for (int i = GraphTrackedFonts.Count - 1; i >= 0; i--)
        {
            var font = GraphTrackedFonts[i];
            if (!GodotObject.IsInstanceValid(font))
            {
                GraphTrackedFonts.RemoveAt(i);
                continue;
            }
            font.Oversampling = quantized;
        }
        return true;
    }

    public static Font? ToGraphFont(Font? font)
    {
        if (font == null) return null;
        if (ReferenceEquals(font, _ui)) return GraphUi;
        if (ReferenceEquals(font, _semiBold)) return GraphSemiBold;
        if (ReferenceEquals(font, _bold)) return GraphBold;
        if (ReferenceEquals(font, _italic)) return GraphItalic;
        if (ReferenceEquals(font, _boldItalic)) return GraphBoldItalic;
        if (ReferenceEquals(font, _mono)) return GraphMono;
        if (ReferenceEquals(font, _monoSemiBold)) return GraphMonoSemiBold;
        if (ReferenceEquals(font, _monoBold)) return GraphMonoBold;
        if (ReferenceEquals(font, _monoItalic)) return GraphMonoItalic;
        if (ReferenceEquals(font, _serif)) return GraphSerif;
        if (ReferenceEquals(font, _serifBold)) return GraphSerifBold;
        return font;
    }

    public static void ApplyGraphFonts(Node root)
    {
        ArgumentNullException.ThrowIfNull(root);
        if (root is Window) return;

        if (root is Control control)
        {
            for (int i = 0; i < FontOverrideNames.Length; i++)
            {
                var name = FontOverrideNames[i];
                if (!control.HasThemeFontOverride(name)) continue;

                var current = control.GetThemeFont(name);
                var mapped = ToGraphFont(current);
                if (mapped != null && !ReferenceEquals(mapped, current))
                {
                    control.AddThemeFontOverride(name, mapped);
                }
            }
        }

        int childCount = root.GetChildCount();
        for (int i = 0; i < childCount; i++)
        {
            ApplyGraphFonts(root.GetChild(i));
        }
    }

    private static SystemFont BuildBaseSystemFont(string[] fontNames, int weight, bool italic)
    {
        var font = new SystemFont
        {
            FontNames = fontNames,
            FontWeight = weight,
            FontItalic = italic,
            AllowSystemFallback = true
        };

        if (ThemeDB.FallbackFont is { } fallback)
        {
            font.Fallbacks = new global::Godot.Collections.Array<Font> { fallback };
        }

        return font;
    }

    private static void ApplyRenderingSettings(SystemFont font, float displayScale)
    {
        font.Antialiasing = TextServer.FontAntialiasing.Gray;
        font.Hinting = TextServer.Hinting.Light;
        font.ForceAutohinter = false;
        font.SubpixelPositioning = TextServer.SubpixelPositioning.Auto;
        font.KeepRoundingRemainders = true;
        font.DisableEmbeddedBitmaps = true;
    }

    private static void ApplyGraphSettings(SystemFont font, float oversampling)
    {
        font.Antialiasing = TextServer.FontAntialiasing.Gray;
        font.Hinting = TextServer.Hinting.Light;
        font.ForceAutohinter = false;
        font.SubpixelPositioning = TextServer.SubpixelPositioning.Auto;
        font.KeepRoundingRemainders = true;
        font.DisableEmbeddedBitmaps = true;
        font.Oversampling = oversampling;
    }
}
