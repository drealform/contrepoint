using Microsoft.Extensions.DependencyInjection;
using WonderBuild.Core.Configuration;
using WonderBuild.Core.Llm;
using WonderBuild.Presentation.Abstractions;
using WonderBuild.Presentation.Services;
using WonderBuild.Presentation.ViewModels.Components;

namespace WonderBuild.Presentation.Tests;

public sealed class AgentProfileServiceTests : IDisposable
{
    private readonly string _folder = Path.Combine(Path.GetTempPath(), "wb_test_" + Guid.NewGuid().ToString("N"));
    private readonly UserSettingsManager _settings;

    public AgentProfileServiceTests()
    {
        _settings = new UserSettingsManager(_folder);
        _settings.Current.AgentProfiles = new List<ModelProviderConfig>
        {
            new() { ProfileName = "Flash", ModelName = "flash-model" },
            new() { ProfileName = "Pro", ModelName = "pro-model" },
        };
        _settings.Current.ActiveProfileName = "Flash";
        _settings.Current.LastReasoningLevel = "Medium";
    }

    public void Dispose()
    {
        if (Directory.Exists(_folder)) Directory.Delete(_folder, recursive: true);
    }

    [Fact]
    public async Task Choosing_a_profile_takes_effect_at_once_then_is_saved_and_announced()
    {
        var factory = new LlmServiceFactory(_settings);
        await factory.InitializeFromSettingsAsync();
        var profiles = new AgentProfileService(factory, _settings);
        profiles.RefreshFromSettings();
        Assert.Equal("flash-model", profiles.GetActiveProfileConfig()?.ModelName);
        Assert.Equal("Medium", profiles.SelectedReasoningLevel);
        var switched = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        profiles.ActiveProfileChanged += () => switched.TrySetResult();

        Assert.True(profiles.SelectProfile("Pro"));

        Assert.Equal("pro-model", profiles.GetActiveProfileConfig()?.ModelName);
        await switched.Task.WaitAsync(TimeSpan.FromSeconds(30));
        Assert.Equal("Pro", SavedSettings()?.ActiveProfileName);
        Assert.False(profiles.SelectProfile("Pro"));
    }

    /// <summary>The settings as saved on disk, or null while a save is replacing the file (<see cref="Tests.SavedSettings"/>).</summary>
    private UserSettings? SavedSettings() => Tests.SavedSettings.Read(_folder);

    [Fact]
    public async Task The_view_model_shows_and_edits_the_services_choice()
    {
        var profiles = new AgentProfileService(new LlmServiceFactory(_settings), _settings);
        using var vm = new AgentConfigViewModel(profiles, settingsManager: _settings);
        vm.RefreshFromSettings();
        var changed = new List<string?>();
        vm.PropertyChanged += (_, e) => changed.Add(e.PropertyName);
        // The profile's and the level's saves run in the background, either order; each raises SettingsChanged after
        // its file write, so the file is read at each of them until both landed.
        var bothSaved = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _settings.SettingsChanged += _ =>
        {
            if (SavedSettings() is { LastReasoningLevel: "High", ActiveProfileName: "Pro" }) bothSaved.TrySetResult();
        };

        vm.SelectedProfileName = "Pro";
        Assert.Equal("Pro", profiles.ActiveProfileName);

        profiles.SelectReasoningLevel("High"); // changed outside the view model
        Assert.Equal("High", vm.SelectedReasoningLevel);
        Assert.Equal(AgentProfileService.ReasoningLevels.Count - 1, vm.ReasoningSliderIndex); // High is the last level
        Assert.Contains(nameof(AgentConfigViewModel.SelectedProfileName), changed);
        Assert.Contains(nameof(AgentConfigViewModel.ReasoningSliderIndex), changed);

        await bothSaved.Task.WaitAsync(TimeSpan.FromSeconds(30));
    }

    [Fact]
    public void Services_read_the_profile_from_the_service_not_from_a_view_model()
    {
        var services = PresentationHost.Create();

        var provider = services.GetRequiredService<IAgentProfileProvider>();

        Assert.Same(services.GetRequiredService<AgentProfileService>(), provider);
        Assert.Same(provider, services.GetRequiredService<AgentConfigViewModel>().Profiles);
    }
}
