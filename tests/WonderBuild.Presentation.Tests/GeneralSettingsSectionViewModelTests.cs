using System.Text.Json;
using WonderBuild.Core.Configuration;
using WonderBuild.Presentation.ViewModels.Settings;
using Xunit;

namespace WonderBuild.Presentation.Tests;

public class GeneralSettingsSectionViewModelTests
{
    [Fact]
    public void LoadAndSave_UsesConatusLabelForExistingThemeSelection()
    {
        const string persistedTheme = "\"RenaissanceCodexDrafting\"";
        var theme = JsonSerializer.Deserialize<CelestialGraphTheme>(persistedTheme);
        var vm = new GeneralSettingsSectionViewModel();
        var settings = new UserSettings { GraphTheme = theme };

        vm.LoadFrom(settings);
        Assert.Equal(theme, vm.SelectedGraphTheme);
        var selector = Assert.IsType<EnumSettingPropertyViewModel>(Assert.Single(
            vm.PropertyItems, item => item.PropertyName == nameof(vm.SelectedGraphTheme)));
        // Conatus is a key benefit: offered from day one, marked as such.
        Assert.Equal("Spinoza's Conatus (key benefit)", selector.SelectedOption?.DisplayName);

        var targetSettings = new UserSettings();
        vm.SaveTo(targetSettings);
        Assert.Equal(persistedTheme, JsonSerializer.Serialize(targetSettings.GraphTheme));
    }

    [Fact]
    public void ThemePicker_PlacesAquinasImmediatelyBeforeTabulaRasa()
    {
        var vm = new GeneralSettingsSectionViewModel();
        var selector = Assert.IsType<EnumSettingPropertyViewModel>(Assert.Single(
            vm.PropertyItems, item => item.PropertyName == nameof(vm.SelectedGraphTheme)));
        var names = selector.AvailableOptions.Select(option => option.DisplayName).ToList();
        Assert.Equal(names.IndexOf("Aquinas Natural Law") + 1, names.IndexOf("Tabula Rasa"));
        Assert.Equal(CelestialGraphTheme.TabulaRasa, JsonSerializer.Deserialize<CelestialGraphTheme>("4"));
    }

    [Fact]
    public void LoadAndSave_PersistsDisableVisualEffects_AndExposesSettingProperty()
    {
        var vm = new GeneralSettingsSectionViewModel();
        Assert.Contains(vm.PropertyItems, item => item.PropertyName == nameof(vm.DisableVisualEffects));

        vm.LoadFrom(new UserSettings { DisableVisualEffects = true });
        Assert.True(vm.DisableVisualEffects);

        var target = new UserSettings();
        vm.SaveTo(target);
        Assert.True(target.DisableVisualEffects);
    }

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

    [Fact]
    public void LoadAndSave_PersistsEnableCraftMode_AndExposesSettingProperty()
    {
        var vm = new GeneralSettingsSectionViewModel();
        Assert.Contains(vm.PropertyItems, item => item.PropertyName == nameof(vm.EnableCraftMode));
        Assert.False(new UserSettings().EnableCraftMode);

        vm.LoadFrom(new UserSettings { EnableCraftMode = true });
        Assert.True(vm.EnableCraftMode);

        var target = new UserSettings();
        vm.SaveTo(target);
        Assert.True(target.EnableCraftMode);
    }
}
