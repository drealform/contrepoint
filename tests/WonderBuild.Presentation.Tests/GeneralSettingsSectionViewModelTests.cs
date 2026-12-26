using WonderBuild.Core.Configuration;
using WonderBuild.Presentation.ViewModels.Settings;
using Xunit;

namespace WonderBuild.Presentation.Tests;

public class GeneralSettingsSectionViewModelTests
{
    [Fact]
    public void MinimizeToShowEditor_IsOnByDefault_PersistsOff_AndIsShownOnlyOnLinux()
    {
        Assert.True(new UserSettings().MinimizeToShowEditor);
        var vm = new GeneralSettingsSectionViewModel();
        // Linux only: a row that changes nothing on Windows or macOS is left out there.
        Assert.Equal(OperatingSystem.IsLinux(), vm.PropertyItems.Any(item => item.PropertyName == nameof(vm.MinimizeToShowEditor)));

        vm.LoadFrom(new UserSettings { MinimizeToShowEditor = false });
        Assert.False(vm.MinimizeToShowEditor);

        var target = new UserSettings();
        vm.SaveTo(target);
        Assert.False(target.MinimizeToShowEditor);
    }
}
