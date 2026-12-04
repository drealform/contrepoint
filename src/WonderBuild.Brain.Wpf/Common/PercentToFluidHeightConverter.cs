using System;
using System.Globalization;
using System.Windows.Data;
using WonderBuild.Core.Llm.PromptCache;
using WonderBuild.Presentation.Common;

namespace WonderBuild.Brain.Wpf.Common;

public sealed class PercentToFluidHeightConverter : IValueConverter
{
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
    {
        double percent = 0.0;
        if (value is double d) percent = d;
        else if (value is float f) percent = f;
        else if (value is int i) percent = i;
        else if (value is PromptSegmentItem item) percent = item.PercentOfTotal;

        double totalTargetHeight = VialFluidLayoutCalculator.DefaultTotalTargetHeight;
        if (parameter is string paramStr && double.TryParse(paramStr, NumberStyles.Any, CultureInfo.InvariantCulture, out double parsed))
        {
            totalTargetHeight = parsed;
        }

        return VialFluidLayoutCalculator.CalculateTierHeight(percent, totalTargetHeight);
    }

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        throw new NotSupportedException();
}
