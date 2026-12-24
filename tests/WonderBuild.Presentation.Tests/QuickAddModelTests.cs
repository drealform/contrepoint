using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using WonderBuild.Core.Configuration;
using WonderBuild.Core.Llm;
using WonderBuild.Presentation.Abstractions;
using WonderBuild.Presentation.Services;
using WonderBuild.Presentation.ViewModels.Settings;
using Xunit;

namespace WonderBuild.Presentation.Tests;

/// <summary>
/// Quick add: each entry makes a profile with its endpoint, default model and preset; Settings adds it to the unsaved
/// list, and first start saves it at once as the active profile.
/// </summary>
public sealed class QuickAddModelTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "WonderBuildQuickAddTests_" + Guid.NewGuid().ToString("N"));
    private readonly UserSettingsManager _manager;

    public QuickAddModelTests()
    {
        _manager = new UserSettingsManager(_root, TestSecretStore.ForThisPlatform());
    }

    public void Dispose()
    {
        try { Directory.Delete(_root, recursive: true); } catch (IOException) { }
    }

    private static QuickAddModel Entry(string name) => QuickAddModels.All.Single(m => m.Name == name);

    private sealed class FakeDialog : IQuickAddModelDialogService
    {
        private readonly QuickAddChoice? _answer;
        public FakeDialog(QuickAddChoice? answer) => _answer = answer;
        public int Shown { get; private set; }
        public bool? ShownAsFirstStart { get; private set; }

        public Task<QuickAddChoice?> ShowAsync(bool isFirstStart)
        {
            Shown++;
            ShownAsFirstStart = isFirstStart;
            return Task.FromResult(_answer);
        }
    }

    [Theory]
    [InlineData("Gemini", "gemini", "", "gemini-helium", "Gemini API", "https://generativelanguage.googleapis.com/v1beta/models")]
    [InlineData("ChatGPT", "openai", "", "gpt-6-luna", "OpenAI API", "https://api.openai.com/v1")]
    [InlineData("Claude", "anthropic", "", "claude-haiku-5-5", "Claude API", "https://api.anthropic.com")]
    [InlineData("Muse", "openai", "https://api.meta.ai/v1", "muse-ember-1.1", "Meta Model API", "https://api.meta.ai/v1")]
    [InlineData("Qwen", "openai", "http://127.0.0.1:8080/v1", "qwen4-35b", "Local proxy", "http://127.0.0.1:8080/v1")]
    public void An_entry_makes_a_profile_with_its_endpoint_model_and_preset(
        string name, string provider, string baseUrl, string model, string preset, string endpoint)
    {
        var item = QuickAddModels.CreateProfile(Entry(name), " key ", Array.Empty<string>());

        Assert.Equal(name, item.ProfileName);
        Assert.Equal(provider, item.ProviderId);
        Assert.Equal(baseUrl, item.BaseUrl ?? string.Empty); // no base URL is kept as null: the provider's own endpoint
        Assert.Equal(model, item.ModelName);
        Assert.Equal(preset, item.ProviderPresetName);
        Assert.Equal(endpoint, QuickAddModels.EndpointOf(Entry(name)));
        Assert.Equal(endpoint, LlmServiceFactory.ResolveEndpoint(item.ToConfig()));
    }

    [Fact]
    public void The_dialog_offers_the_five_models_in_order()
    {
        Assert.Equal(new[] { "Gemini", "ChatGPT", "Claude", "Muse", "Qwen" }, QuickAddModels.All.Select(m => m.Name));
    }

    [Fact]
    public void The_key_is_trimmed_and_a_local_model_keeps_none()
    {
        Assert.Equal("key", QuickAddModels.CreateProfile(Entry("Claude"), " key ", Array.Empty<string>()).ApiKey);
        Assert.Equal(string.Empty, QuickAddModels.CreateProfile(Entry("Qwen"), "key", Array.Empty<string>()).ApiKey);
    }

    [Fact]
    public void The_local_model_gets_its_own_context_window()
    {
        Assert.Equal(256_000, QuickAddModels.CreateProfile(Entry("Qwen"), string.Empty, Array.Empty<string>()).ContextWindow);
        Assert.Equal(500_000, QuickAddModels.CreateProfile(Entry("Gemini"), "k", Array.Empty<string>()).ContextWindow);
    }

    [Fact]
    public void A_taken_name_gets_the_next_free_number()
    {
        Assert.Equal("Gemini", QuickAddModels.UniqueProfileName(Entry("Gemini"), new[] { "Claude" }));
        Assert.Equal("Gemini 2", QuickAddModels.UniqueProfileName(Entry("Gemini"), new[] { "gemini" }));
        Assert.Equal("Gemini 3", QuickAddModels.UniqueProfileName(Entry("Gemini"), new[] { "Gemini", "Gemini 2" }));
    }

    [Fact]
    public void Add_needs_a_key_unless_the_model_needs_none()
    {
        var dialog = new QuickAddModelViewModel();
        Assert.False(dialog.CanAdd);
        Assert.False(dialog.AddCommand.CanExecute(null));

        dialog.ApiKey = "  ";
        Assert.False(dialog.CanAdd);

        dialog.SelectedModel = Entry("Qwen");
        Assert.True(dialog.CanAdd);
        Assert.False(dialog.NeedsApiKey);
        Assert.Contains("qwen4-35b", dialog.Details);
        Assert.Contains("http://127.0.0.1:8080/v1", dialog.Details);

        dialog.SelectedModel = Entry("Muse");
        dialog.ApiKey = " k ";
        Assert.True(dialog.AddCommand.CanExecute(null));
    }

    [Fact]
    public void Add_closes_with_the_choice_and_Cancel_without_one()
    {
        var dialog = new QuickAddModelViewModel { ApiKey = " k " };
        dialog.SelectedModel = Entry("ChatGPT");
        bool? closedWith = null;
        dialog.RequestClose += added => closedWith = added;

        dialog.AddCommand.Execute(null);

        Assert.True(closedWith);
        Assert.Equal(new QuickAddChoice(Entry("ChatGPT"), "k"), dialog.Choice);

        var cancelled = new QuickAddModelViewModel(isFirstStart: true);
        cancelled.RequestClose += added => closedWith = added;
        cancelled.CancelCommand.Execute(null);

        Assert.False(closedWith);
        Assert.Null(cancelled.Choice);
        Assert.Equal("Not now", cancelled.CancelText);
    }

    [Fact]
    public async Task Settings_adds_the_profile_to_the_list_and_saves_it_with_its_key_on_Save()
    {
        var dialog = new FakeDialog(new QuickAddChoice(Entry("Claude"), "claude-key"));
        var section = new AgentProfilesSettingsSectionViewModel(_manager, quickAddDialogService: dialog);
        section.LoadFrom(new UserSettings());

        Assert.True(section.QuickAddProfileCommand.CanExecute(null));
        Assert.True(await section.QuickAddProfileAsync());

        Assert.False(dialog.ShownAsFirstStart);
        var added = Assert.Single(section.Profiles);
        Assert.Same(added, section.SelectedProfile);
        Assert.Equal("Claude", section.ActiveProfileName);
        Assert.Empty(_manager.Current.AgentProfiles); // nothing is saved before Save

        section.PrepareSave();
        await _manager.UpdateAsync(section.SaveTo);
        await section.SaveSecretsOrSideEffectsAsync();

        Assert.Equal("claude-haiku-5-5", Assert.Single(_manager.Current.AgentProfiles).ModelName);
        Assert.Equal("claude-key", _manager.GetStoredProfileApiKey("Claude"));
    }

    [Fact]
    public async Task Settings_keeps_the_active_profile_and_numbers_a_second_profile_of_one_model()
    {
        var dialog = new FakeDialog(new QuickAddChoice(Entry("Gemini"), "k"));
        var section = new AgentProfilesSettingsSectionViewModel(_manager, quickAddDialogService: dialog);
        section.LoadFrom(new UserSettings
        {
            ActiveProfileName = "Gemini",
            AgentProfiles = { new ModelProviderConfig { ProfileName = "Gemini", ProviderId = "gemini", ModelName = "m" } },
        });

        await section.QuickAddProfileAsync();

        Assert.Equal(new[] { "Gemini", "Gemini 2" }, section.Profiles.Select(p => p.ProfileName));
        Assert.Equal("Gemini", section.ActiveProfileName);
    }

    [Fact]
    public async Task Settings_adds_nothing_when_the_dialog_is_cancelled_and_has_no_command_without_a_dialog()
    {
        var section = new AgentProfilesSettingsSectionViewModel(_manager, quickAddDialogService: new FakeDialog(null));
        section.LoadFrom(new UserSettings());

        Assert.False(await section.QuickAddProfileAsync());
        Assert.Empty(section.Profiles);

        var withoutDialog = new AgentProfilesSettingsSectionViewModel(_manager);
        Assert.False(withoutDialog.QuickAddProfileCommand.CanExecute(null));
    }

    [Fact]
    public async Task First_start_saves_the_chosen_model_as_the_active_profile_with_its_key()
    {
        var dialog = new FakeDialog(new QuickAddChoice(Entry("ChatGPT"), "openai-key"));
        var factory = new LlmServiceFactory(_manager);
        var firstStart = new FirstStartQuickAdd(_manager, factory, dialog);

        Assert.True(await firstStart.OfferWhenNoProfilesAsync());

        Assert.True(dialog.ShownAsFirstStart);
        var saved = Assert.Single(_manager.Current.AgentProfiles);
        Assert.Equal("ChatGPT", saved.ProfileName);
        Assert.Equal("gpt-6-luna", saved.ModelName);
        Assert.Equal("ChatGPT", _manager.Current.ActiveProfileName);
        Assert.Equal("openai-key", _manager.GetStoredProfileApiKey("ChatGPT"));
        Assert.Null(firstStart.KeyError);
        Assert.Equal("ChatGPT", firstStart.AddedProfileName);
        Assert.NotNull(factory.Current);

        // Saved to the file, without the key.
        var reloaded = await new UserSettingsManager(_root, TestSecretStore.ForThisPlatform()).LoadAsync();
        Assert.Equal("ChatGPT", Assert.Single(reloaded.AgentProfiles).ProfileName);
        Assert.DoesNotContain("openai-key", File.ReadAllText(Path.Combine(_manager.AppFolder, "settings.json")));
    }

    [Fact]
    public async Task First_start_asks_nothing_when_a_profile_exists_and_saves_nothing_when_dismissed()
    {
        var dismissed = new FakeDialog(null);
        Assert.False(await new FirstStartQuickAdd(_manager, new LlmServiceFactory(_manager), dismissed).OfferWhenNoProfilesAsync());
        Assert.Equal(1, dismissed.Shown);
        Assert.Empty(_manager.Current.AgentProfiles);

        await _manager.UpdateAsync(s => s.AgentProfiles.Add(new ModelProviderConfig { ProfileName = "Mine", ProviderId = "openai", ModelName = "m" }));
        var notAsked = new FakeDialog(new QuickAddChoice(Entry("Gemini"), "k"));
        Assert.False(await new FirstStartQuickAdd(_manager, new LlmServiceFactory(_manager), notAsked).OfferWhenNoProfilesAsync());
        Assert.Equal(0, notAsked.Shown);
        Assert.Equal("Mine", Assert.Single(_manager.Current.AgentProfiles).ProfileName);
    }
}
