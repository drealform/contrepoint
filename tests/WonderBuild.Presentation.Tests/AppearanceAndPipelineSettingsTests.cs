using System.Text.Json;
using WonderBuild.Core.Configuration;
using WonderBuild.Core.Llm.Schemas;
using WonderBuild.Core.Models;
using WonderBuild.Presentation.ViewModels.Components;
using WonderBuild.Presentation.ViewModels.Settings;
using Xunit;

namespace WonderBuild.Presentation.Tests;

public class AppearanceAndPipelineSettingsTests
{
    [Fact]
    public void LoadAndSave_UsesConatusLabelForExistingThemeSelection()
    {
        const string persistedTheme = "\"RenaissanceCodexDrafting\"";
        var theme = JsonSerializer.Deserialize<CelestialGraphTheme>(persistedTheme);
        var vm = new AppearanceSettingsSectionViewModel();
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
        var vm = new AppearanceSettingsSectionViewModel();
        var selector = Assert.IsType<EnumSettingPropertyViewModel>(Assert.Single(
            vm.PropertyItems, item => item.PropertyName == nameof(vm.SelectedGraphTheme)));
        var names = selector.AvailableOptions.Select(option => option.DisplayName).ToList();
        Assert.Equal(names.IndexOf("Aquinas Natural Law") + 1, names.IndexOf("Tabula Rasa"));
        Assert.Equal(CelestialGraphTheme.TabulaRasa, JsonSerializer.Deserialize<CelestialGraphTheme>("4"));
    }

    [Fact]
    public void LoadAndSave_PersistsDisableVisualEffects_AndExposesSettingProperty()
    {
        var vm = new AppearanceSettingsSectionViewModel();
        Assert.Contains(vm.PropertyItems, item => item.PropertyName == nameof(vm.DisableVisualEffects));

        vm.LoadFrom(new UserSettings { DisableVisualEffects = true });
        Assert.True(vm.DisableVisualEffects);

        var target = new UserSettings();
        vm.SaveTo(target);
        Assert.True(target.DisableVisualEffects);
    }

    [Fact]
    public void Appearance_loads_and_saves_the_text_size_and_which_cards_start_open()
    {
        var vm = new AppearanceSettingsSectionViewModel();
        vm.LoadFrom(new UserSettings
        {
            GlobalFontSizeOffset = -2,
            DefaultMutationExpandThreshold = MutationExpandThreshold.Integration,
            DefaultCollapseSeverityThreshold = ChallengeSeverity.Minor,
        });
        Assert.Equal("-2", vm.GlobalFontSizeOffset);

        vm.GlobalFontSizeOffset = "+3";
        var target = new UserSettings();
        vm.SaveTo(target);

        Assert.Equal(3, target.GlobalFontSizeOffset);
        Assert.Equal(MutationExpandThreshold.Integration, target.DefaultMutationExpandThreshold);
        Assert.Equal(ChallengeSeverity.Minor, target.DefaultCollapseSeverityThreshold);

        vm.ResetToDefaults();
        Assert.Equal("0 (Default)", vm.GlobalFontSizeOffset);
    }

    [Fact]
    public void The_pipeline_settings_come_in_two_groups_with_the_heading_on_the_first_of_each()
    {
        var items = new PipelineSettingsSectionViewModel().PropertyItems;

        Assert.Equal(
            new[] { ("SynthesisMode", "Generating"), ("ArmNextChangeAtOnce", "Applying") },
            items.Where(i => i.Heading != null).Select(i => (i.PropertyName, i.Heading!)));
        Assert.All(new AppearanceSettingsSectionViewModel().PropertyItems, i => Assert.Null(i.Heading));
    }

    [Fact]
    public void LoadAndSave_PersistsEnableCraftMode_AndExposesSettingProperty()
    {
        var vm = new PipelineSettingsSectionViewModel();
        Assert.Contains(vm.PropertyItems, item => item.PropertyName == nameof(vm.EnableCraftMode));
        Assert.False(new UserSettings().EnableCraftMode);

        vm.LoadFrom(new UserSettings { EnableCraftMode = true });
        Assert.True(vm.EnableCraftMode);

        var target = new UserSettings();
        vm.SaveTo(target);
        Assert.True(target.EnableCraftMode);
    }

    [Fact]
    public async Task The_attachment_tray_starts_with_the_phases_chosen_last()
    {
        string folder = Directory.CreateTempSubdirectory("wb-tray-").FullName;
        try
        {
            var tray = new PromptAttachmentTrayViewModel(new UserSettingsManager(folder, TestSecretStore.ForThisPlatform()));
            Assert.Equal(AttachmentPhases.Planning, tray.ResolvePhases());

            tray.PassAttachmentsToCodeGen = true;

            // A start of its own reads the settings file again.
            AttachmentPhases Restarted() =>
                new PromptAttachmentTrayViewModel(new UserSettingsManager(folder, TestSecretStore.ForThisPlatform())).ResolvePhases();
            for (int i = 0; i < 600 && Restarted() != tray.ResolvePhases(); i++) await Task.Delay(50); // 30 s at most
            Assert.Equal(AttachmentPhases.Planning | AttachmentPhases.CodeGen, Restarted());
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }
}
