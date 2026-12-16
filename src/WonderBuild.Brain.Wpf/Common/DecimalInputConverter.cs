using System;
using System.Globalization;
using System.Windows;
using System.Windows.Data;

namespace WonderBuild.Brain.Wpf.Common;

/// <summary>
/// Text of a decimal setting. ConverterParameter is the display format (e.g. "0.##"), none for the plain number. Used
/// with <see cref="DecimalTextBox"/> and UpdateSourceTrigger=Explicit, which decide when the typed text becomes the
/// value: the converter only formats and parses. Not a finite number (text, "-", "NaN", "Infinity"): a validation
/// error, and the value is left as it is.
/// </summary>
public sealed class DecimalInputConverter : IValueConverter
{
    public static DecimalInputConverter Instance { get; } = new();

    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture) => value switch
    {
        double number => Format(number, parameter as string, culture),
        IFormattable formattable => formattable.ToString(parameter as string, culture),
        null => string.Empty,
        _ => value.ToString() ?? string.Empty
    };

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture)
    {
        if (!TryParse(value as string, culture, out double number)) return DependencyProperty.UnsetValue;

        var type = Nullable.GetUnderlyingType(targetType) ?? targetType;
        return type == typeof(double) || type == typeof(object) ? number : System.Convert.ChangeType(number, type, culture);
    }

    /// <summary>
    /// A finite number in the culture. No thousands separators: with them "0,5" read as 5 in English, where a comma
    /// is more likely a decimal comma typed by mistake.
    /// </summary>
    public static bool TryParse(string? text, CultureInfo culture, out double number) =>
        double.TryParse((text ?? string.Empty).Trim(), NumberStyles.Float, culture, out number) && double.IsFinite(number);

    public static string Format(double number, string? format, CultureInfo culture) => number.ToString(format, culture);
}
