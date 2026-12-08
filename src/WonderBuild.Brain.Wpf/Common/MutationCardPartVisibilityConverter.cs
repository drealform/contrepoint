using System;
using System.Globalization;
using System.Windows;
using System.Windows.Data;

namespace WonderBuild.Brain.Wpf.Common;

/// <summary>
/// Visibility of a mutation card part when the host may opt into compact cards.
/// Values: [0] compact enabled for this host, [1] ShowsDetail, then:
/// detail parts (default) — [2..] extra conditions, all must be true; visible when not compact.
/// ConverterParameter "toggle" — [2] IsDetailExpanded; visible when compact is enabled and the detail is not forced by state.
/// ConverterParameter "collapsed" — [2..] extra conditions, all must be true; visible only on a collapsed compact card.
/// </summary>
public sealed class MutationCardPartVisibilityConverter : IMultiValueConverter
{
    public object Convert(object[] values, Type targetType, object parameter, CultureInfo culture)
    {
        if (values is null || values.Length < 2)
        {
            throw new ArgumentException($"{nameof(MutationCardPartVisibilityConverter)} needs at least 2 values: compact enabled, ShowsDetail.", nameof(values));
        }

        bool compactEnabled = values[0] is true;
        bool showsDetail = values[1] is true;

        if (string.Equals(parameter as string, "toggle", StringComparison.OrdinalIgnoreCase))
        {
            bool isDetailExpanded = values.Length > 2 && values[2] is true;
            return compactEnabled && (isDetailExpanded || !showsDetail) ? Visibility.Visible : Visibility.Collapsed;
        }

        bool collapsedOnly = string.Equals(parameter as string, "collapsed", StringComparison.OrdinalIgnoreCase);
        if (collapsedOnly ? !compactEnabled || showsDetail : compactEnabled && !showsDetail)
        {
            return Visibility.Collapsed;
        }

        for (int i = 2; i < values.Length; i++)
        {
            if (values[i] is not true)
            {
                return Visibility.Collapsed;
            }
        }

        return Visibility.Visible;
    }

    public object[] ConvertBack(object value, Type[] targetTypes, object parameter, CultureInfo culture)
    {
        throw new NotSupportedException();
    }
}
