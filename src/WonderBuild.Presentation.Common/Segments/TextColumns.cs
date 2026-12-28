using System.Globalization;
using System.Text;

namespace WonderBuild.Presentation.Segments;

/// <summary>How many columns text takes in a font where every character is equally wide.</summary>
public static class TextColumns
{
    /// <summary>2 for East Asian wide characters and emoji, 0 for combining marks, else 1.</summary>
    public static int WidthOf(Rune rune)
    {
        int v = rune.Value;
        if (v is 0x200D or (>= 0xFE00 and <= 0xFE0F)) return 0;
        if (Rune.GetUnicodeCategory(rune) is UnicodeCategory.NonSpacingMark or UnicodeCategory.EnclosingMark) return 0;
        return v is (>= 0x1100 and <= 0x115F) or (>= 0x2E80 and <= 0xA4CF) or (>= 0xAC00 and <= 0xD7A3) or (>= 0xF900 and <= 0xFAFF)
            or (>= 0xFE30 and <= 0xFE6F) or (>= 0xFF00 and <= 0xFF60) or (>= 0xFFE0 and <= 0xFFE6) or (>= 0x1F300 and <= 0x1F64F)
            or (>= 0x1F900 and <= 0x1F9FF) or (>= 0x20000 and <= 0x3FFFD) ? 2 : 1;
    }

    public static int Width(string text)
    {
        int width = 0;
        foreach (var rune in text.EnumerateRunes()) width += WidthOf(rune);
        return width;
    }
}
