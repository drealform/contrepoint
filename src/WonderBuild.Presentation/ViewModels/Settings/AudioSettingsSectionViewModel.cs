using System;
using System.Collections.ObjectModel;
using System.Linq;
using WonderBuild.Core.Attributes;
using WonderBuild.Core.Audio;
using WonderBuild.Core.Configuration;
using WonderBuild.Presentation.Common.Abstractions;
using WonderBuild.Presentation.Licensing;
using WonderBuild.Presentation.Services.Audio;

namespace WonderBuild.Presentation.ViewModels.Settings;

[GenViewModel]
public sealed partial class AudioSettingsSectionViewModel : AutoSettingsSectionViewModel
{
    private readonly ICueSoundPreviewer? _soundPreviewer;
    private bool _isLoading;

    private readonly LicenseService? _license;

    /// <param name="soundPreviewer">Plays a cue when the Sound Theme changes; null (tests, the fallback section) plays nothing.</param>
    /// <param name="license">Gates the key-benefit sound themes; null (tests, the fallback section) gates nothing.</param>
    public AudioSettingsSectionViewModel(ICueSoundPreviewer? soundPreviewer = null, LicenseService? license = null)
    {
        _soundPreviewer = soundPreviewer;
        _license = license;
        // A key registered or removed with Settings open: the note follows (the section lives as long as the licence).
        if (_license != null) _license.Changed += () => OnPropertyChanged(nameof(SoundThemeNote));
    }

    /// <summary>Shown under the sound theme while a key benefit is picked without a key: Save keeps the free theme.</summary>
    public string? SoundThemeNote =>
        _license != null && !_license.IsLicensed && KeyBenefits.IsKeyBenefit(SoundTheme)
            ? KeyBenefits.LockedNote(SettingPropertyInspector.Humanize(SoundTheme.ToString()))
            : null;

    public override string SectionTitle => "Audio & Notifications";

    [SettingProperty("Use Sounds", Description = "Play short cues for dictation, Arm & Locate, returning to Inspection Focus, and when the Errors pill appears", Order = 1)]
    [GenProp]
    private bool _useSounds = true;

    [SettingProperty("Sound Theme", Description = "The instrument every cue sound is played with: Musica Universalis (Kepler's pure tones and organ), Pythagorean Monochord (plucked string), Campanile Bells (Giotto's bell tower) or Glass Armonica (Franklin's glass bowls)", Order = 2, NoteSource = nameof(SoundThemeNote))]
    [GenProp]
    [AlsoNotify(nameof(SoundThemeNote))]
    private CueSoundTheme _soundTheme = KeyBenefits.FreeSoundTheme;

    [SettingProperty("Effects Volume (%)", Description = "Volume for UI cue and sound effects (0–100%)", Order = 3, Min = UserSettings.MinimumAudioVolumePercent, Max = UserSettings.MaximumAudioVolumePercent, Step = 5)]
    [GenProp]
    private int _effectsVolume = UserSettings.DefaultEffectsVolumePercent;

    [SettingProperty("Narrator Engine", Description = "Speech synthesis provider for verbal step notifications. WindowsOffline uses the voices installed in Windows, on this machine. EdgeNeural is an unofficial use of Microsoft Edge's online read-aloud service: the narrated text goes to Microsoft, and it can stop working whenever Microsoft changes the service", Order = 4, NoteSource = nameof(NarratorNote))]
    [GenProp]
    [AlsoNotify(nameof(IsEdgeVoiceSelectionVisible))]
    [AlsoNotify(nameof(NarratorNote))]
    private NarratorType _selectedNarrator = NarratorType.WindowsOffline;

    internal const string EdgeNarratorNote =
        "Unofficial: Edge neural uses the online service Microsoft Edge reads aloud with, without Microsoft's endorsement. " +
        "The narrated text is sent to Microsoft, and the narrator can stop working whenever Microsoft changes the service.";

    internal const string LlmAudioApiNarratorNote =
        "Not implemented yet: the LlmAudioApi narrator reads nothing aloud. Pick WindowsOffline or EdgeNeural to hear narration.";

    /// <summary>Shown under the narrator choice while Edge neural or the unfinished LlmAudioApi narrator is selected.</summary>
    public string? NarratorNote => SelectedNarrator switch
    {
        NarratorType.EdgeNeural => EdgeNarratorNote,
        NarratorType.LlmAudioApi => LlmAudioApiNarratorNote,
        _ => null
    };

    [GenProp]
    private EdgeNeuralNarratorProvider.VoiceOption? _selectedEdgeVoice;

    public bool IsEdgeVoiceSelectionVisible => SelectedNarrator == NarratorType.EdgeNeural;

    public ObservableCollection<string> AvailableEdgeVoiceNames { get; } =
        new(EdgeNeuralNarratorProvider.MajorVoices.Select(v => v.ShortName));

    [SettingProperty("Edge Neural Voice", Description = "Voice for the EdgeNeural narrator (Microsoft Edge's online read-aloud service)", Order = 5, OptionsSource = nameof(AvailableEdgeVoiceNames))]
    public string EdgeVoiceName
    {
        get => SelectedEdgeVoice?.ShortName ?? "en-US-ChristopherNeural";
        set
        {
            SelectedEdgeVoice = AvailableEdgeVoices.FirstOrDefault(v => string.Equals(v.ShortName, value, StringComparison.OrdinalIgnoreCase))
                ?? AvailableEdgeVoices.FirstOrDefault();
            OnPropertyChanged(nameof(EdgeVoiceName));
        }
    }

    [SettingProperty("Reading Volume (%)", Description = "Volume for spoken narration and read-aloud playback (0–100%)", Order = 6, Min = UserSettings.MinimumAudioVolumePercent, Max = UserSettings.MaximumAudioVolumePercent, Step = 5)]
    [GenProp]
    private int _readingVolume = UserSettings.DefaultReadingVolumePercent;

    [SettingProperty("Flash on Task Synthesized", Description = "Flash the taskbar button when Task phase 2 finishes while the app is not focused", Order = 7)]
    [GenProp]
    private bool _flashOnTaskSynthesized = true;

    [SettingProperty("Desktop Notification on Task Synthesized", Description = "Show a desktop notification with the task name when Task phase 2 finishes while the app is not focused", Order = 8)]
    [GenProp]
    private bool _notifyOnTaskSynthesized = true;

    public ObservableCollection<NarratorType> AvailableNarrators { get; } =
        new(Enum.GetValues<NarratorType>());

    public ObservableCollection<EdgeNeuralNarratorProvider.VoiceOption> AvailableEdgeVoices { get; } =
        new(EdgeNeuralNarratorProvider.MajorVoices);

    /// <summary>Lets the user hear a picked theme before saving; skipped while loading and when Use Sounds is off in the dialog.</summary>
    partial void OnSoundThemeChanged(CueSoundTheme value)
    {
        if (!_isLoading && UseSounds)
        {
            int volume = Math.Clamp(EffectsVolume, UserSettings.MinimumAudioVolumePercent, UserSettings.MaximumAudioVolumePercent);
            _soundPreviewer?.Preview(value, CueSound.CodingDone, volume);
        }
    }

    public override void LoadFrom(UserSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        _isLoading = true;
        try
        {
            LoadValuesFrom(settings);
        }
        finally
        {
            _isLoading = false;
        }
    }

    private void LoadValuesFrom(UserSettings settings)
    {
        UseSounds = settings.UseSounds;
        SoundTheme = settings.SoundTheme;
        EffectsVolume = settings.GetEffectsVolumePercent();
        SelectedNarrator = settings.SelectedNarrator;
        ReadingVolume = settings.GetReadingVolumePercent();
        FlashOnTaskSynthesized = settings.FlashOnTaskSynthesized;
        NotifyOnTaskSynthesized = settings.NotifyOnTaskSynthesized;

        var targetVoice = !string.IsNullOrWhiteSpace(settings.EdgeNarratorVoice)
            ? settings.EdgeNarratorVoice
            : "en-US-ChristopherNeural";

        SelectedEdgeVoice = AvailableEdgeVoices.FirstOrDefault(v =>
            string.Equals(v.ShortName, targetVoice, StringComparison.OrdinalIgnoreCase))
            ?? AvailableEdgeVoices.FirstOrDefault();
        OnPropertyChanged(nameof(EdgeVoiceName));
    }

    public override void SaveTo(UserSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        settings.UseSounds = UseSounds;
        settings.SoundTheme = KeyBenefits.Allowed(SoundTheme, _license?.IsLicensed ?? true);
        settings.EffectsVolumePercent = Math.Clamp(EffectsVolume, UserSettings.MinimumAudioVolumePercent, UserSettings.MaximumAudioVolumePercent);
        settings.SelectedNarrator = SelectedNarrator;
        settings.EdgeNarratorVoice = SelectedEdgeVoice?.ShortName ?? "en-US-ChristopherNeural";
        settings.ReadingVolumePercent = Math.Clamp(ReadingVolume, UserSettings.MinimumAudioVolumePercent, UserSettings.MaximumAudioVolumePercent);
        settings.FlashOnTaskSynthesized = FlashOnTaskSynthesized;
        settings.NotifyOnTaskSynthesized = NotifyOnTaskSynthesized;
    }

    public override void ResetToDefaults()
    {
        UseSounds = true;
        SoundTheme = CueSoundTheme.MusicaUniversalis;
        EffectsVolume = UserSettings.DefaultEffectsVolumePercent;
        SelectedNarrator = NarratorType.WindowsOffline;
        SelectedEdgeVoice = AvailableEdgeVoices.FirstOrDefault(v =>
            string.Equals(v.ShortName, "en-US-ChristopherNeural", StringComparison.OrdinalIgnoreCase))
            ?? AvailableEdgeVoices.FirstOrDefault();
        ReadingVolume = UserSettings.DefaultReadingVolumePercent;
        FlashOnTaskSynthesized = true;
        NotifyOnTaskSynthesized = true;
        OnPropertyChanged(nameof(EdgeVoiceName));
    }
}
