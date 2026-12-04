using System;
using System.Globalization;
using System.Windows;
using System.Windows.Data;
using System.Windows.Media;

namespace WonderBuild.Brain.Wpf.Common;

public sealed class BoolToAccentBorderConverter : IValueConverter
{
    private static readonly SolidColorBrush FallbackActiveBrush = new(Color.FromRgb(0x4E, 0xC9, 0xB0));
    private static readonly SolidColorBrush FallbackInactiveBrush = new(Color.FromRgb(0x3E, 0x3E, 0x42));

    static BoolToAccentBorderConverter()
    {
        FallbackActiveBrush.Freeze();
        FallbackInactiveBrush.Freeze();
    }

    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
    {
        var key = value is true ? "AccentSuccessBrush" : "BorderMutedBrush";
        if (Application.Current?.TryFindResource(key) is Brush themed)
        {
            return themed;
        }

        return value is true ? FallbackActiveBrush : FallbackInactiveBrush;
    }

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture)
    {
        throw new NotSupportedException();
    }
}