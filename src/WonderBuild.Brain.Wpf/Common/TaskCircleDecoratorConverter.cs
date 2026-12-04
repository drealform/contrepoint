using System;
using System.Globalization;
using System.Windows.Data;
using System.Windows.Media;
using WonderBuild.Core.Configuration;
using WonderBuild.Presentation.Common;
using WonderBuild.Presentation.ViewModels.Components;

namespace WonderBuild.Brain.Wpf.Common;

public sealed class TaskCircleDecoratorConverter : IValueConverter
{
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
    {
        if (value is not TaskTabViewModel task)
        {
            return Geometry.Empty;
        }

        var style = UserSettingsManager.Instance.Current.TaskCircleDecorator;
        
        // 1. Compute platform-agnostic intermediate representation
        var canvasModel = TaskCircleDecoratorEngine.CalculateDecorator(task, style);

        // 2. Interpret into GPU-accelerated WPF vector geometry
        return WpfGeometryDecoratorInterpreter.Interpret(canvasModel);
    }

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture)
    {
        throw new NotSupportedException();
    }
}