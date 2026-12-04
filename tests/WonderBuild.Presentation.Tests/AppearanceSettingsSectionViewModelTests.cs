using WonderBuild.Core.Configuration;
using WonderBuild.Presentation.ViewModels.Settings;
using Xunit;

namespace WonderBuild.Presentation.Tests;

public class AppearanceSettingsSectionViewModelTests
{
    [Fact]
    public void Load_CapsSpinnerIntensityAtOne()
    {
        var vm = new AppearanceSettingsSectionViewModel();

        vm.LoadFrom(new UserSettings { SpinnerIntensity = 1.8 });

        Assert.Equal(1.0, vm.SpinnerIntensity);
    }

    [Fact]
    public void LoadAndSave_RoundTripsTheDecorativeSettings()
    {
        var source = new UserSettings
        {
            TaskCircleDecorator = TaskCircleDecoratorStyle.LissajousCurve,
            EnableTelemetryCorona = false,
            SpinnerIntensity = 0.4,
            GraphDescriptionFontFamily = "Consolas"
        };
        var vm = new AppearanceSettingsSectionViewModel();
        vm.LoadFrom(source);

        var target = new UserSettings();
        vm.SaveTo(target);

        Assert.Equal(source.TaskCircleDecorator, target.TaskCircleDecorator);
        Assert.False(target.EnableTelemetryCorona);
        Assert.Equal(0.4, target.SpinnerIntensity);
        Assert.Equal("Consolas", target.GraphDescriptionFontFamily);
    }
}
