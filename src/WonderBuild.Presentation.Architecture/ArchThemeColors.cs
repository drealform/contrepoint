using System;
using System.Collections.Generic;
using WonderBuild.Core.Configuration;
using WonderBuild.Presentation.Common;
using WonderBuild.Presentation.Architecture.Graph;

namespace WonderBuild.Presentation.Architecture;

/// <summary>
/// The Architecture canvas's colour rules both shells apply. Room, project-link, step-kind and status colours are
/// pastel, made for dark themes: on a light theme they are darkened by <see cref="LightThemeDarkening"/> to read against
/// its panels (from under 3:1 to over 4:1 on the light panel).
/// </summary>
public static class ArchThemeColors
{
    /// <summary>How much of the way to black a room or project-link colour goes on a light theme.</summary>
    public const double LightThemeDarkening = 0.38;

    /// <summary>A panel colour this bright (perceived luminance, 0–255) is a light theme's.</summary>
    public const double LightPanelLuminance = 140;

    /// <summary>One colour channel as drawn on a light theme.</summary>
    public static byte DarkenForLightTheme(byte channel) => (byte)Math.Round(channel * (1 - LightThemeDarkening));

    /// <summary>
    /// A colour ("#RRGGBB" or "#AARRGGBB") as drawn on the theme: unchanged on a dark one, its channels (not its alpha)
    /// darkened on a light one.
    /// </summary>
    public static string ForTheme(string hex, bool lightTheme)
    {
        ArgumentNullException.ThrowIfNull(hex);
        if (!lightTheme) return hex;
        string digits = hex.TrimStart('#');
        if (digits.Length is not (6 or 8)) throw new FormatException($"Not a #RRGGBB or #AARRGGBB colour: {hex}");
        int rgb = digits.Length - 6;
        var result = new System.Text.StringBuilder("#").Append(digits, 0, rgb);
        for (int i = rgb; i < digits.Length; i += 2)
        {
            result.Append(DarkenForLightTheme(Convert.ToByte(digits.Substring(i, 2), 16)).ToString("X2"));
        }
        return result.ToString();
    }

    /// <summary>How much of its colour a muted hue keeps on a monochrome theme (0 = grey, 1 = unchanged).</summary>
    public const double MonochromeChromaKept = 0.28;

    /// <summary>
    /// How much of its colour work in progress (<see cref="ArchStatusColors.InProgress"/>, "N uncommitted") keeps on a
    /// monochrome theme: toned down, not greyed, as nothing else marks it.
    /// </summary>
    public const double MonochromeInProgressKept = 0.55;

    /// <summary>
    /// The colours a monochrome theme (<see cref="IsMonochrome"/>) draws greyed, because something else already tells
    /// them apart: drifted / unmapped calls (amber; the badge says "drifted", the line is dashed), the Decision and
    /// Boundary steps (their kind chip and shape) and plain dependency edges. Work in progress is only toned down
    /// (<see cref="MonochromeInProgressKept"/>). Kept in colour because nothing else carries their meaning: error steps
    /// and error paths, dependencies to avoid, rooms and project links.
    /// </summary>
    private static readonly Dictionary<string, double> MutedOnMonochrome = new(StringComparer.OrdinalIgnoreCase)
    {
        [ArchStatusColors.Stale] = MonochromeChromaKept,
        [ArchStepKindColors.Decision] = MonochromeChromaKept,
        [ArchStepKindColors.Boundary] = MonochromeChromaKept,
        [ArchEdgeColors.Normal] = MonochromeChromaKept,
        [ArchStatusColors.InProgress] = MonochromeInProgressKept,
    };

    /// <summary>A theme drawn mostly in greys (Aquinas Natural Law): its canvas mutes the colours other cues already separate.</summary>
    public static bool IsMonochrome(CelestialGraphTheme theme) => theme == CelestialGraphTheme.AquinasNaturalLaw;

    /// <summary>
    /// Like <see cref="ForTheme(string, bool)"/>, and on a monochrome theme a colour in the muted set is pulled most of
    /// the way to the grey of its own brightness (<see cref="MonochromeChromaKept"/>), so a hint of the hue remains.
    /// </summary>
    public static string ForTheme(string hex, bool lightTheme, bool monochrome)
    {
        string themed = ForTheme(hex, lightTheme);
        return monochrome && MutedOnMonochrome.TryGetValue(hex, out double kept) ? Desaturate(themed, kept) : themed;
    }

    /// <summary>
    /// The hidden-links badge (<see cref="IArchLinkBadgeVertex"/>) for the theme: solid blue with white text on a dark
    /// theme, greyed on a monochrome one, and a pale blue tag with dark blue text on a light one (darkening the dark
    /// theme's blue would give a heavy navy block on a white canvas).
    /// </summary>
    public static (string Fill, string Text) LinkBadgeColors(bool lightTheme, bool monochrome) =>
        lightTheme
            ? (IArchLinkBadgeVertex.LightBadgeFillHex, IArchLinkBadgeVertex.LightBadgeTextHex)
            : (monochrome ? Desaturate(IArchLinkBadgeVertex.BadgeFillHex, MonochromeChromaKept) : IArchLinkBadgeVertex.BadgeFillHex,
               IArchLinkBadgeVertex.BadgeTextHex);

    /// <summary>The Unsaved badge's text on a dark theme: dark on the bright work-in-progress fill.</summary>
    public const string InProgressChipDarkText = "#1A1B26";

    /// <summary>
    /// The filled Unsaved badge (<see cref="ArchStatusColors.InProgress"/>) for the theme: the bright fill with dark text on a
    /// dark theme (toned down on a monochrome one), and on a light one a pale tint with the colour, darkened, as its text
    /// (<see cref="StatusChipColors.ForLightTheme"/>), like the Staging Area's status chips. Darkening the fill instead, as
    /// the outlined badges are, gives a heavy purple block whose dark text is hard to read.
    /// </summary>
    public static (string Fill, string Text) InProgressChipColors(bool lightTheme, bool monochrome) =>
        lightTheme
            ? StatusChipColors.ForLightTheme(ForTheme(ArchStatusColors.InProgress, lightTheme: false, monochrome))
            : (ForTheme(ArchStatusColors.InProgress, lightTheme: false, monochrome), InProgressChipDarkText);

    /// <summary>The colour moved toward the grey of its own perceived brightness, keeping <paramref name="chromaKept"/> of its colour.</summary>
    public static string Desaturate(string hex, double chromaKept)
    {
        ArgumentNullException.ThrowIfNull(hex);
        string digits = hex.TrimStart('#');
        if (digits.Length is not (6 or 8)) throw new FormatException($"Not a #RRGGBB or #AARRGGBB colour: {hex}");
        int rgb = digits.Length - 6;
        byte r = Convert.ToByte(digits.Substring(rgb, 2), 16), g = Convert.ToByte(digits.Substring(rgb + 2, 2), 16), b = Convert.ToByte(digits.Substring(rgb + 4, 2), 16);
        double grey = (0.299 * r) + (0.587 * g) + (0.114 * b);
        string Channel(byte c) => ((byte)Math.Round(Math.Clamp(grey + ((c - grey) * chromaKept), 0, 255))).ToString("X2");
        return "#" + digits[..rgb] + Channel(r) + Channel(g) + Channel(b);
    }

    /// <summary>Whether a panel of this colour is a light theme's.</summary>
    public static bool IsLightPanel(byte r, byte g, byte b) => (0.299 * r) + (0.587 * g) + (0.114 * b) > LightPanelLuminance;
}
