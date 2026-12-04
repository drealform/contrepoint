using System;
using System.Globalization;
using System.Windows;
using System.Windows.Data;
using System.Windows.Media;
using WonderBuild.Presentation.Architecture;

namespace WonderBuild.Brain.Wpf.Common;

/// <summary>
/// A room's colour ("#7AA2F7") as the brush of its dashed outline: the room palette is pastel, made for dark themes, so on a
/// light theme (a light panel background) the colour is darkened enough to read against it. The soft band drawn behind
/// the dashes keeps the room's own colour. Also the project-link colour (ArchPortalVertex.HopColorHex) and a jump's or
/// ghost's step kind colour (JumpKindColorHex), for the same reason. The parameter, when given, is the brush's alpha as two hex digits ("CC").
/// As a multi-value converter it takes the colour and the brush it is drawn against (a panel's background, bound with
/// a DynamicResource), so a theme switch, which swaps that brush, recomputes it; as a single-value one it reads the
/// theme's panel colour once.
/// </summary>
public sealed class RoomOutlineBrushConverter : IValueConverter, IMultiValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture) =>
        Brush(value, parameter, IsLightBackground());

    public object Convert(object[] values, Type targetType, object parameter, CultureInfo culture)
    {
        if (values.Length == 0) return Binding.DoNothing;
        // A see-through brush (a ghost's plate) is no panel: the theme's panel decides.
        bool light = values.Length > 1 && values[1] is SolidColorBrush { Color.A: > 0 } background ? IsLight(background.Color) : IsLightBackground();
        return Brush(values[0], parameter, light);
    }

    public object[] ConvertBack(object value, Type[] targetTypes, object parameter, CultureInfo culture) =>
        throw new NotSupportedException();

    private static object Brush(object value, object parameter, bool lightBackground)
    {
        if (value is not string hex || string.IsNullOrWhiteSpace(hex)) return Binding.DoNothing;
        Color color;
        try
        {
            color = (Color)ColorConverter.ConvertFromString(hex);
        }
        catch (FormatException)
        {
            return Binding.DoNothing;
        }
        if (lightBackground)
        {
            color = Color.FromArgb(color.A, Darken(color.R), Darken(color.G), Darken(color.B));
        }
        if (parameter is string alpha && byte.TryParse(alpha, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out byte a))
        {
            color.A = a;
        }
        var brush = new SolidColorBrush(color);
        brush.Freeze();
        return brush;
    }

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) =>
        throw new NotSupportedException();

    private static byte Darken(byte channel) => ArchThemeColors.DarkenForLightTheme(channel);

    private static bool IsLightBackground() =>
        Application.Current?.TryFindResource("PanelBackgroundColor") is Color background && IsLight(background);

    private static bool IsLight(Color background) => ArchThemeColors.IsLightPanel(background.R, background.G, background.B);
}
