using System;
using System.Globalization;
using System.Windows.Data;
using System.Windows.Media;
using WonderBuild.Core.Configuration;
using WonderBuild.Presentation.Common;

namespace WonderBuild.Brain.Wpf.Common;

public sealed class TaskCircleDecoratorDashConverter : IValueConverter
{
    private static readonly DoubleCollection AstrolabeDashes = new() { 5, 2 };

    public object? Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
    {
        var style = UserSettingsManager.Instance.Current.TaskCircleDecorator;
        return TaskCircleDecoratorEngine.IsDashedStyle(style) ? AstrolabeDashes : null;
    }

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture)
    {
        throw new NotSupportedException();
    }
}
