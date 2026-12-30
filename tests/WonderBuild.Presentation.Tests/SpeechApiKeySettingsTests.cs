using WonderBuild.Core.Audio;
using WonderBuild.Core.Configuration;
using WonderBuild.Core.Configuration.Secrets;
using WonderBuild.Presentation.ViewModels.Settings;

namespace WonderBuild.Presentation.Tests;

/// <summary>The narrator's API key is kept as the model profiles' keys are: in the key store, never in settings.json.</summary>
public sealed class SpeechApiKeySettingsTests
{
    [Fact]
    public async Task AKey_IsKeptInTheKeyStoreAndNeverInTheSettingsFile()
    {
        var settings = NewManager(new TestSecretStore());
        var section = Open(settings);
        section.SpeechApiKey = " sk-secret-123 ";
        section.SpeechApiVoice = "voice-x";

        await SaveAsync(section, settings);

        Assert.Equal("sk-secret-123", settings.GetSpeechApiKey());
        Assert.Equal("sk-secret-123", Open(settings).SpeechApiKey);
        string files = string.Concat(Directory.EnumerateFiles(settings.AppFolder, "*.json", SearchOption.AllDirectories).Select(File.ReadAllText));
        Assert.Contains("voice-x", files);
        Assert.DoesNotContain("sk-secret-123", files);
    }

    [Fact]
    public async Task ClearingTheBox_DeletesTheKey_AndResetKeepsIt()
    {
        var settings = NewManager(new TestSecretStore());
        settings.SetSpeechApiKey("sk-1");

        var section = Open(settings);
        section.SpeechApiModel = "other";
        section.ResetToDefaults();
        await SaveAsync(section, settings);
        Assert.Equal("sk-1", settings.GetStoredSpeechApiKey());
        Assert.Equal(UserSettings.DefaultSpeechApiModel, settings.Current.SpeechApiModel);

        section.SpeechApiKey = "";
        await SaveAsync(section, settings);
        Assert.Null(settings.GetStoredSpeechApiKey());
    }

    [Fact]
    public async Task AKeyThatCannotBeRead_IsNamedAndNotDeletedBySaving()
    {
        var store = new LockedStore();
        var settings = NewManager(store);
        var section = Open(settings);

        Assert.Equal("", section.SpeechApiKey);
        Assert.Contains("locked", section.SpeechApiKeyNote);
        Assert.Contains(UserSettingsManager.SpeechApiKeyVariable, section.SpeechApiKeyNote); // not the store's own name for it
        await SaveAsync(section, settings);
        Assert.Equal(0, store.Writes);
    }

    [Fact]
    public void TheRows_ShowOnlyForTheirNarrator_AndTheKeyIsMasked()
    {
        var section = new AudioSettingsSectionViewModel();
        SettingPropertyItemViewModel Row(string name) => section.PropertyItems.Single(p => p.PropertyName == name);
        var key = Assert.IsType<StringSettingPropertyViewModel>(Row(nameof(section.SpeechApiKey)));
        var edge = Row(nameof(section.EdgeVoiceName));
        Assert.True(key.IsSecret);
        Assert.False(((StringSettingPropertyViewModel)Row(nameof(section.SpeechApiModel))).IsSecret);
        Assert.False(key.IsVisible);
        Assert.False(edge.IsVisible);

        section.SelectedNarrator = NarratorType.LlmAudioApi;
        Assert.True(key.IsVisible);
        Assert.True(Row(nameof(section.SpeechApiBaseUrl)).IsVisible);
        Assert.False(edge.IsVisible);

        section.SelectedNarrator = NarratorType.EdgeNeural;
        Assert.False(key.IsVisible);
        Assert.True(edge.IsVisible);
        Assert.True(Row(nameof(section.ReadingVolume)).IsVisible);
    }

    private static UserSettingsManager NewManager(ISecretStore store) => new(TestSettings.NewManager().AppFolder, store);

    private static AudioSettingsSectionViewModel Open(UserSettingsManager settings)
    {
        var section = new AudioSettingsSectionViewModel(settingsManager: settings);
        section.LoadFrom(settings.Current);
        return section;
    }

    private static async Task SaveAsync(AudioSettingsSectionViewModel section, UserSettingsManager settings)
    {
        await settings.UpdateAsync(section.SaveTo);
        await section.SaveSecretsOrSideEffectsAsync();
    }

    private sealed class LockedStore : ISecretStore
    {
        public int Writes { get; private set; }
        public string? Get(string name) => throw new SecretStoreException($"The keyring is locked. Unlock it, or set the {name} environment variable instead.");
        public void Set(string name, string value) => Writes++;
        public void Delete(string name) => Writes++;
    }
}
