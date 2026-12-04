using Godot;

namespace WonderBuild.Brain.Godot.Themes;

/// <summary>
/// The app's unchecked CheckBox and radio icons, which show on dark panels: Godot's default ones are dark shapes that
/// blend in (a disabled radio option looked like plain text).
/// </summary>
internal static class GodotCheckBoxIcons
{
    private const int IconSize = 16;

    /// <summary>A 14 px box with a 1 px <paramref name="border"/>, <paramref name="fill"/> inside and clipped corners.</summary>
    private static ImageTexture CreateUnchecked(Color border, Color fill)
    {
        Image image = Image.CreateEmpty(IconSize, IconSize, false, Image.Format.Rgba8);
        image.Fill(Colors.Transparent);
        const int min = 1, max = IconSize - 2;
        for (int y = min; y <= max; y++)
        {
            for (int x = min; x <= max; x++)
            {
                bool edgeX = x == min || x == max;
                bool edgeY = y == min || y == max;
                if (edgeX && edgeY) continue;
                image.SetPixel(x, y, edgeX || edgeY ? border : fill);
            }
        }

        return ImageTexture.CreateFromImage(image);
    }

    /// <summary>A 14 px ring with a 1 px <paramref name="border"/> and <paramref name="fill"/> inside.</summary>
    private static ImageTexture CreateRadioUnchecked(Color border, Color fill)
    {
        Image image = Image.CreateEmpty(IconSize, IconSize, false, Image.Format.Rgba8);
        image.Fill(Colors.Transparent);
        const float center = (IconSize - 1) / 2f, outer = 6.5f;
        for (int y = 0; y < IconSize; y++)
        {
            for (int x = 0; x < IconSize; x++)
            {
                float d = MathF.Sqrt((x - center) * (x - center) + (y - center) * (y - center));
                if (d > outer + 0.5f) continue;
                // Soft edge: the outermost half pixel fades out.
                float edge = Math.Clamp(outer + 0.5f - d, 0f, 1f);
                Color c = d >= outer - 1f ? border : fill;
                image.SetPixel(x, y, new Color(c.R, c.G, c.B, c.A * edge));
            }
        }

        return ImageTexture.CreateFromImage(image);
    }

    /// <summary>
    /// Sets the CheckBox unchecked icons (normal and disabled) in <paramref name="theme"/>, the checkbox theme of
    /// <see cref="GodotCheckBoxTheme"/>. Called on each color theme change.
    /// </summary>
    public static void ApplyTo(Theme theme)
    {
        theme.SetIcon("unchecked", "CheckBox", CreateUnchecked(WpfColors.TextMuted, WpfColors.ControlDarkBackground));
        theme.SetIcon("unchecked_disabled", "CheckBox", CreateUnchecked(WpfColors.BorderDark, WpfColors.ControlDarkBackground));
        theme.SetIcon("radio_unchecked", "CheckBox", CreateRadioUnchecked(WpfColors.TextMuted, WpfColors.ControlDarkBackground));
        theme.SetIcon("radio_unchecked_disabled", "CheckBox", CreateRadioUnchecked(WpfColors.BorderDark, WpfColors.ControlDarkBackground));
    }
}
