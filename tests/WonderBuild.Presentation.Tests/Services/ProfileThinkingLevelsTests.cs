using System.Text.Json;
using WonderBuild.Core.Configuration;
using WonderBuild.Core.Llm;
using WonderBuild.Presentation.Abstractions;
using WonderBuild.Presentation.Services;
using WonderBuild.Presentation.ViewModels.Components;
using WonderBuild.Presentation.ViewModels.Settings;

namespace WonderBuild.Presentation.Tests.Services;

/// <summary>
/// A profile says whether its model takes None and Minimal (HasNone, HasMinimal); a level it lacks leaves every effort
/// picker while that profile is chosen, and the level chosen before moves to the closest one the profile has.
/// </summary>
public sealed class ProfileThinkingLevelsTests : IDisposable
{
    private readonly string _folder = Path.Combine(Path.GetTempPath(), "wb_test_" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        // A profile switch is saved in the background and may still be writing.
        try { Directory.Delete(_folder, recursive: true); } catch (IOException) { }
    }

    [Fact]
    public void A_profile_offers_only_the_levels_its_model_takes()
    {
        Assert.Equal(ThinkingLevels.All, ThinkingLevels.For(new ModelProviderConfig()));
        Assert.Equal(ThinkingLevels.All, ThinkingLevels.For(profile: null));
        Assert.Equal(new[] { "Minimal", "Low", "Medium", "High" }, ThinkingLevels.For(new ModelProviderConfig { HasNone = false }));
        Assert.Equal(new[] { "None", "Low", "Medium", "High" }, ThinkingLevels.For(new ModelProviderConfig { HasMinimal = false }));
        Assert.Equal(new[] { "Low", "Medium", "High" }, ThinkingLevels.For(hasNone: false, hasMinimal: false));
    }

    [Fact]
    public void A_profile_saved_before_the_flags_keeps_every_level()
    {
        var profile = JsonSerializer.Deserialize<ModelProviderConfig>("""{ "ProfileName": "Old" }""")!;

        Assert.True(profile.HasNone);
        Assert.True(profile.HasMinimal);
    }

    [Theory]
    [InlineData("None", false, true, "Minimal")]
    [InlineData("None", false, false, "Low")]
    [InlineData("Minimal", true, false, "Low")] // a tie goes up, as a client without Minimal sends its lowest thinking level
    [InlineData("Minimal", false, false, "Low")]
    [InlineData("Medium", false, false, "Medium")]
    [InlineData("turbo", false, true, "Minimal")]
    public void A_level_the_profile_lacks_becomes_the_closest_it_has(string level, bool hasNone, bool hasMinimal, string expected)
    {
        Assert.Equal(expected, ThinkingLevels.Nearest(level, ThinkingLevels.For(hasNone, hasMinimal)));
    }

    [Fact]
    public void The_prompt_bar_follows_the_profile_and_keeps_the_choice_for_one_that_has_it()
    {
        var settings = new UserSettingsManager(_folder);
        settings.Current.AgentProfiles = new List<ModelProviderConfig>
        {
            new() { ProfileName = "Flash" },
            new() { ProfileName = "Thinker", HasNone = false, HasMinimal = false },
        };
        settings.Current.ActiveProfileName = "Flash";
        settings.Current.LastReasoningLevel = "None";
        var profiles = new AgentProfileService(new LlmServiceFactory(settings), settings);
        using var vm = new AgentConfigViewModel(profiles, settingsManager: settings);
        vm.RefreshFromSettings();
        Assert.Equal(ThinkingLevels.All, vm.AvailableReasoningLevels);

        vm.SelectedProfileName = "Thinker";

        Assert.Equal(new[] { "Low", "Medium", "High" }, vm.AvailableReasoningLevels);
        Assert.Equal("Low", vm.SelectedReasoningLevel);
        Assert.Equal("Low", profiles.SelectedReasoningLevel); // what prompts run with
        Assert.Equal(2, vm.ReasoningSliderMaximum);
        Assert.Equal(0, vm.ReasoningSliderIndex);

        vm.ReasoningSliderIndex = 0; // the slider writing back its own position keeps the choice
        vm.SelectedProfileName = "Flash";

        Assert.Equal(ThinkingLevels.All, vm.AvailableReasoningLevels);
        Assert.Equal("None", vm.SelectedReasoningLevel);
        Assert.Equal(4, vm.ReasoningSliderMaximum);
    }

    [Fact]
    public void Quick_ask_has_its_own_levels_for_its_own_profile()
    {
        var app = new FakeAppChoice { SelectedProfileName = "Flash", SelectedReasoningLevel = "Minimal" };
        var catalog = new FakeCatalog(new ModelProviderConfig { ProfileName = "Flash" }, new ModelProviderConfig { ProfileName = "Gem", HasMinimal = false });
        var choice = new ModelChoiceViewModel(app, catalog);
        var changed = new List<string?>();
        choice.PropertyChanged += (_, e) => changed.Add(e.PropertyName);

        choice.SelectedProfileName = "Gem";

        Assert.Equal(new[] { "None", "Low", "Medium", "High" }, choice.AvailableReasoningLevels);
        Assert.Equal("Low", choice.SelectedReasoningLevel);
        Assert.Equal(3, choice.ReasoningSliderMaximum);
        Assert.Contains(nameof(IModelChoice.ReasoningSliderMaximum), changed);
        Assert.Equal(ThinkingLevels.All, app.AvailableReasoningLevels); // the app's list is not touched

        choice.CycleReasoningLevelCommand.Execute(null);
        Assert.Equal("Medium", choice.SelectedReasoningLevel);
    }

    [Fact]
    public void A_list_moves_its_choice_to_a_new_level_before_the_old_one_leaves()
    {
        var list = new System.Collections.ObjectModel.ObservableCollection<string>(ThinkingLevels.For(hasNone: false, hasMinimal: true));
        string selected = "Minimal";
        bool selectedWasListed = true;
        list.CollectionChanged += (_, _) => selectedWasListed &= list.Contains(selected);

        bool changed = ReasoningLevelCollection.Sync(list, ThinkingLevels.For(hasNone: true, hasMinimal: false),
            () => selected = ThinkingLevels.Nearest(selected, ThinkingLevels.For(hasNone: true, hasMinimal: false)));

        Assert.True(changed);
        Assert.Equal(new[] { "None", "Low", "Medium", "High" }, list);
        Assert.Equal("Low", selected);
        Assert.True(selectedWasListed);
    }

    [Fact]
    public void The_phase_thinking_choices_follow_the_profile_each_phase_runs_on()
    {
        var section = new AgentProfilesSettingsSectionViewModel(new UserSettingsManager(_folder, TestSecretStore.ForThisPlatform()));
        section.LoadFrom(new UserSettings
        {
            ActiveProfileName = "Main",
            AgentProfiles =
            {
                new ModelProviderConfig { ProfileName = "Main", HasMinimal = false, DiscoveryProfileName = "Lite", PlanReasoningEffort = "Minimal" },
                new ModelProviderConfig { ProfileName = "Lite", HasNone = false },
            },
        });
        var main = section.Profiles.Single(p => p.ProfileName == "Main");
        string useSelected = AgentProfilesSettingsSectionViewModel.UseSelectedOption;

        Assert.Equal(new[] { useSelected, "Minimal", "Low", "Medium", "High" }, main.DiscoveryThinkingLevels); // Lite's
        Assert.Equal(new[] { useSelected, "None", "Low", "Medium", "High" }, main.SynthesisThinkingLevels); // its own
        // The level set stays offered though the model lacks it, so opening Settings never drops it.
        Assert.Equal(new[] { useSelected, "None", "Minimal", "Low", "Medium", "High" }, main.PlanThinkingLevels);

        section.Profiles.Single(p => p.ProfileName == "Lite").HasNone = true;
        Assert.Equal(ThinkingLevels.All.Prepend(useSelected), main.DiscoveryThinkingLevels);

        main.HasNone = false;
        Assert.Equal(new[] { useSelected, "Low", "Medium", "High" }, main.SynthesisThinkingLevels);
        Assert.False(main.ToConfig().HasNone);
    }

    /// <summary>An app choice with every level (the prompt bar's, on a profile that has them all).</summary>
    private sealed class FakeAppChoice : IModelChoice
    {
        public event System.ComponentModel.PropertyChangedEventHandler? PropertyChanged { add { } remove { } }
        public System.Collections.ObjectModel.ObservableCollection<string> AvailableProfiles { get; } = new() { "Flash", "Gem" };
        public string? SelectedProfileName { get; set; }
        public System.Collections.ObjectModel.ObservableCollection<string> AvailableReasoningLevels { get; } = new(ThinkingLevels.All);
        public int ReasoningSliderMaximum => AvailableReasoningLevels.Count - 1;
        public string SelectedReasoningLevel { get; set; } = "None";
        public int ReasoningSliderIndex { get; set; }
        public System.Windows.Input.ICommand CycleReasoningLevelCommand { get; } = new WonderBuild.Presentation.Common.RelayCommand(() => { });
    }

    private sealed class FakeCatalog(params ModelProviderConfig[] profiles) : IModelProfileCatalog
    {
        public ModelProviderConfig? Find(string? profileName) =>
            profiles.FirstOrDefault(p => string.Equals(p.ProfileName, profileName, StringComparison.OrdinalIgnoreCase));
    }
}
