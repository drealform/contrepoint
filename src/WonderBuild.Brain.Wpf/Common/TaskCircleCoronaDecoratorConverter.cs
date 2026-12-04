using System;
using System.Globalization;
using System.Windows.Data;
using System.Windows.Media;
using WonderBuild.Core.Configuration;
using WonderBuild.Presentation.Common;
using WonderBuild.Presentation.ViewModels.Components;

namespace WonderBuild.Brain.Wpf.Common;

public sealed class TaskCircleCoronaDecoratorConverter : IValueConverter
{
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
    {
        if (value is not TaskTabViewModel task)
        {
            return Geometry.Empty;
        }

        var model = TaskCircleDecoratorEngine.CalculateCorona(
            task,
            UserSettingsManager.Instance.Current.EnableTelemetryCorona);

        if (model.Primitives.Count == 0)
        {
            return Geometry.Empty;
        }

        return WpfGeometryDecoratorInterpreter.Interpret(model);
    }

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        throw new NotSupportedException();
}
