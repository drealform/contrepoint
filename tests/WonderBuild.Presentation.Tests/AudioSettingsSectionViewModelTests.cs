using Microsoft.Extensions.DependencyInjection;
using WonderBuild.Core.Audio;
using WonderBuild.Core.Configuration;
using WonderBuild.Presentation.Common.Abstractions;
using WonderBuild.Presentation.ViewModels.Settings;

namespace WonderBuild.Presentation.Tests;

public class AudioSettingsSectionViewModelTests
{
    [Theory]
    [InlineData("en-GB-RyanNeural", "en-GB-RyanNeural")]
    [InlineData("en-gb-ryanneural", "en-GB-RyanNeural")]
    [InlineData("non-existent-voice-xyz", "en-AU-NatashaNeural")]
    public void LoadFrom_ResolvesExpectedVoiceOrFallback(string configuredVoice, string expectedVoice)
    {
        var vm = new AudioSettingsSectionViewModel();
        var settings = new UserSettings
        {
            SelectedNarrator = NarratorType.EdgeNeural,
            EdgeNarratorVoice = configuredVoice
        };

        vm.LoadFrom(settings);

        Assert.Equal(NarratorType.EdgeNeural, vm.SelectedNarrator);
        Assert.NotNull(vm.SelectedEdgeVoice);
        Assert.Equal(expectedVoice, vm.SelectedEdgeVoice.ShortName);
    }

    [Fact]
    public void SaveAndReset_PersistsAndRestoresDefaultVoiceSettings()
    {
        var vm = new AudioSettingsSectionViewModel();
        var targetVoice = vm.AvailableEdgeVoices.First(v => v.ShortName == "en-US-AriaNeural");
        vm.SelectedNarrator = NarratorType.EdgeNeural;
        vm.SelectedEdgeVoice = targetVoice;

        var settings = new UserSettings();
        vm.SaveTo(settings);

        Assert.Equal(NarratorType.EdgeNeural, settings.SelectedNarrator);
        Assert.Equal("en-US-AriaNeural", settings.EdgeNarratorVoice);

        vm.ResetToDefaults();
        Assert.Equal(NarratorType.Disabled, vm.SelectedNarrator);
        Assert.Equal("en-US-ChristopherNeural", vm.SelectedEdgeVoice?.ShortName);
    }

    [Fact]
    public void ANarratorThisAppDoesNotHave_IsNotOffered_AndTheOtherAppKeepsIt()
    {
        var vm = new AudioSettingsSectionViewModel(narrators: [new Voice(NarratorType.EdgeNeural), new Voice(NarratorType.LlmAudioApi)]);
        var item = vm.PropertyItems.OfType<EnumSettingPropertyViewModel>().Single(p => p.PropertyName == nameof(AudioSettingsSectionViewModel.SelectedNarrator));
        Assert.Equal([NarratorType.Disabled, NarratorType.EdgeNeural, NarratorType.LlmAudioApi], item.AvailableOptions.Select(o => (NarratorType)o.Value).Order());

        var settings = new UserSettings { SelectedNarrator = NarratorType.WindowsOffline };
        vm.LoadFrom(settings);
        Assert.Equal(NarratorType.Disabled, item.SelectedOption?.Value);
        vm.SaveTo(settings);
        Assert.Equal(NarratorType.WindowsOffline, settings.SelectedNarrator); // one settings file for both apps

        item.SelectedOption = item.AvailableOptions.Single(o => Equals(o.Value, NarratorType.LlmAudioApi));
        vm.SaveTo(settings);
        Assert.Equal(NarratorType.LlmAudioApi, settings.SelectedNarrator);

        vm.LoadFrom(settings);
        vm.SelectedNarrator = NarratorType.Disabled;
        vm.SaveTo(settings);
        Assert.Equal(NarratorType.Disabled, settings.SelectedNarrator);
    }

    [Fact]
    public async Task TheAppsOwnNarrators_ReachTheSettingsPage()
    {
        await using var services = (ServiceProvider)PresentationHost.Create(
            s => s.AddSingleton<INarratorVoiceProvider>(new Voice(NarratorType.EdgeNeural)));

        var section = services.GetServices<ISettingsSectionViewModel>().OfType<AudioSettingsSectionViewModel>().Single();

        Assert.Equal([NarratorType.Disabled, NarratorType.EdgeNeural], section.AvailableNarrators.Order());
    }

    private sealed class Voice(NarratorType type) : INarratorVoiceProvider
    {
        public NarratorType ProviderType => type;
        public bool IsSpeaking => false;
        public Task SpeakAsync(string text, CancellationToken ct = default) => Task.CompletedTask;
        public void Stop() { }
        public void Dispose() { }
    }

    [Fact]
    public void IsEdgeVoiceSelectionVisible_ReflectsSelectedNarratorAndFiresNotifications()
    {
        var vm = new AudioSettingsSectionViewModel { SelectedNarrator = NarratorType.Disabled };
        Assert.False(vm.IsEdgeVoiceSelectionVisible);

        var notifiedProperties = new List<string>();
        vm.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName != null) notifiedProperties.Add(e.PropertyName);
        };

        vm.SelectedNarrator = NarratorType.EdgeNeural;
        Assert.True(vm.IsEdgeVoiceSelectionVisible);
        Assert.Contains(nameof(AudioSettingsSectionViewModel.IsEdgeVoiceSelectionVisible), notifiedProperties);

        vm.SelectedNarrator = NarratorType.WindowsOffline;
        Assert.False(vm.IsEdgeVoiceSelectionVisible);
    }

    [Fact]
    public void NarratorItem_ShowsANoteOnlyWhileEdgeNeuralOrLlmAudioApiIsSelected()
    {
        var vm = new AudioSettingsSectionViewModel();
        var item = vm.PropertyItems.Single(p => p.PropertyName == nameof(AudioSettingsSectionViewModel.SelectedNarrator));
        Assert.False(item.HasNote);

        var notified = new List<string>();
        item.PropertyChanged += (_, e) => { if (e.PropertyName != null) notified.Add(e.PropertyName); };

        vm.SelectedNarrator = NarratorType.EdgeNeural;
        Assert.True(item.HasNote);
        Assert.Contains("Unofficial", item.Note);
        Assert.Contains("sent to Microsoft", item.Note);
        Assert.Contains(nameof(SettingPropertyItemViewModel.HasNote), notified);

        vm.SelectedNarrator = NarratorType.LlmAudioApi;
        Assert.True(item.HasNote);
        Assert.Contains("sent to the service at the base URL", item.Note);

        vm.LoadFrom(new UserSettings { SelectedNarrator = NarratorType.WindowsOffline });
        Assert.False(item.HasNote);
        Assert.Null(item.Note);

        // The Sound Theme (a key benefit picked without a key) and the speech API key have notes of their own.
        Assert.All(vm.PropertyItems.Where(p => p != item && p.PropertyName is not (nameof(AudioSettingsSectionViewModel.SoundTheme) or nameof(AudioSettingsSectionViewModel.SpeechApiKey))), p => Assert.Null(p.NoteSourceName));
    }

    [Fact]
    public void UseSoundsAndSoundTheme_LoadFromSaveToAndReset()
    {
        var vm = new AudioSettingsSectionViewModel();
        Assert.True(vm.UseSounds);
        Assert.Equal(CueSoundTheme.MusicaUniversalis, vm.SoundTheme);
        Assert.Contains(vm.PropertyItems, p => p.PropertyName == nameof(AudioSettingsSectionViewModel.UseSounds));
        Assert.Contains(vm.PropertyItems, p => p.PropertyName == nameof(AudioSettingsSectionViewModel.SoundTheme));

        vm.LoadFrom(new UserSettings { UseSounds = false, SoundTheme = CueSoundTheme.CampanileBells });
        Assert.False(vm.UseSounds);
        Assert.Equal(CueSoundTheme.CampanileBells, vm.SoundTheme);

        var target = new UserSettings();
        vm.SaveTo(target);
        Assert.False(target.UseSounds);
        Assert.Equal(CueSoundTheme.CampanileBells, target.SoundTheme);

        vm.ResetToDefaults();
        Assert.True(vm.UseSounds);
        Assert.Equal(CueSoundTheme.MusicaUniversalis, vm.SoundTheme);
    }

    [Fact]
    public void SoundTheme_PreviewsOnPickButNotOnLoadOrWithSoundsOff()
    {
        var previewer = new RecordingPreviewer();
        var vm = new AudioSettingsSectionViewModel(previewer);

        vm.LoadFrom(new UserSettings { SoundTheme = CueSoundTheme.GlassArmonica });
        Assert.Empty(previewer.Played);

        vm.SoundTheme = CueSoundTheme.CampanileBells;
        Assert.Equal([(CueSoundTheme.CampanileBells, CueSound.CodingDone)], previewer.Played);

        vm.UseSounds = false;
        vm.SoundTheme = CueSoundTheme.PythagoreanMonochord;
        Assert.Single(previewer.Played);
    }

    [Fact]
    public void VolumeSettings_LoadClampSaveResetAndPreviewWithEffectsVolume()
    {
        var previewer = new RecordingPreviewer();
        var vm = new AudioSettingsSectionViewModel(previewer);

        Assert.Equal(100, vm.EffectsVolume);
        Assert.Equal(100, vm.ReadingVolume);
        Assert.Contains(vm.PropertyItems, p => p.PropertyName == nameof(AudioSettingsSectionViewModel.EffectsVolume));
        Assert.Contains(vm.PropertyItems, p => p.PropertyName == nameof(AudioSettingsSectionViewModel.ReadingVolume));

        vm.LoadFrom(new UserSettings { EffectsVolumePercent = -20, ReadingVolumePercent = 140 });
        Assert.Equal(0, vm.EffectsVolume);
        Assert.Equal(100, vm.ReadingVolume);

        vm.EffectsVolume = 35;
        vm.ReadingVolume = 65;
        vm.SoundTheme = CueSoundTheme.CampanileBells;
        Assert.Equal([(CueSoundTheme.CampanileBells, CueSound.CodingDone, (int?)35)], previewer.PlayedWithVolume);

        var target = new UserSettings();
        vm.SaveTo(target);
        Assert.Equal(35, target.EffectsVolumePercent);
        Assert.Equal(65, target.ReadingVolumePercent);

        vm.ResetToDefaults();
        Assert.Equal(100, vm.EffectsVolume);
        Assert.Equal(100, vm.ReadingVolume);
    }

    [Fact]
    public void NotificationSettings_ExposeSectionTitleLoadSaveAndReset()
    {
        var vm = new AudioSettingsSectionViewModel();

        Assert.Equal("Audio & Notifications", vm.SectionTitle);
        Assert.True(vm.FlashOnTaskSynthesized);
        Assert.True(vm.NotifyOnTaskSynthesized);
        Assert.Contains(vm.PropertyItems, p => p.PropertyName == nameof(AudioSettingsSectionViewModel.FlashOnTaskSynthesized));
        Assert.Contains(vm.PropertyItems, p => p.PropertyName == nameof(AudioSettingsSectionViewModel.NotifyOnTaskSynthesized));

        vm.LoadFrom(new UserSettings { FlashOnTaskSynthesized = false, NotifyOnTaskSynthesized = false });
        Assert.False(vm.FlashOnTaskSynthesized);
        Assert.False(vm.NotifyOnTaskSynthesized);

        var target = new UserSettings { FlashOnTaskSynthesized = true, NotifyOnTaskSynthesized = true };
        vm.SaveTo(target);
        Assert.False(target.FlashOnTaskSynthesized);
        Assert.False(target.NotifyOnTaskSynthesized);

        vm.ResetToDefaults();
        Assert.True(vm.FlashOnTaskSynthesized);
        Assert.True(vm.NotifyOnTaskSynthesized);
    }

    private sealed class RecordingPreviewer : ICueSoundPreviewer
    {
        public List<(CueSoundTheme Theme, CueSound Cue)> Played { get; } = new();
        public List<(CueSoundTheme Theme, CueSound Cue, int? VolumePercent)> PlayedWithVolume { get; } = new();

        public void Preview(CueSoundTheme theme, CueSound cue, int? volumePercent = null)
        {
            Played.Add((theme, cue));
            PlayedWithVolume.Add((theme, cue, volumePercent));
        }
    }
}
