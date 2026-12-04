using System;

namespace WonderBuild.Presentation.Common;

/// <summary>
/// Status chips on a light theme. The chips' own colours (a deep fill with pale text, e.g. APPLIED's forest green) are
/// made for dark canvases; on a white one they read as heavy dark blocks. A light theme draws the chip instead as a pale
/// tint of its state's colour with that colour, darkened, as the text: the same hue, readable on white.
/// </summary>
public static class StatusChipColors
{
    // How much of the state colour tints the fill (the rest is white), and how far its text goes toward black.
    private const double FillTint = 0.18;
    private const double TextDarkening = 0.5;

    /// <summary>The chip's fill and text on a light theme, from its state colour ("#RRGGBB").</summary>
    public static (string Fill, string Text) ForLightTheme(string stateHex)
    {
        var (r, g, b) = Parse(stateHex);
        string fill = Hex(Mix(r, 255, FillTint), Mix(g, 255, FillTint), Mix(b, 255, FillTint));
        string text = Hex(Mix(r, 0, 1 - TextDarkening), Mix(g, 0, 1 - TextDarkening), Mix(b, 0, 1 - TextDarkening));
        return (fill, text);
    }

    // `amount` of the colour, the rest `toward` (255 white, 0 black).
    private static byte Mix(byte c, byte toward, double amount) => (byte)Math.Round((c * amount) + (toward * (1 - amount)));

    private static (byte R, byte G, byte B) Parse(string hex)
    {
        ArgumentNullException.ThrowIfNull(hex);
        string d = hex.TrimStart('#');
        if (d.Length == 8) d = d[2..];
        if (d.Length != 6) throw new FormatException($"Not a #RRGGBB colour: {hex}");
        return (Convert.ToByte(d[..2], 16), Convert.ToByte(d.Substring(2, 2), 16), Convert.ToByte(d.Substring(4, 2), 16));
    }

    private static string Hex(byte r, byte g, byte b) => $"#{r:X2}{g:X2}{b:X2}";
}
