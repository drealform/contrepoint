using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Threading.Tasks;
using WonderBuild.Core.Attributes;
using WonderBuild.Core.Audio;
using WonderBuild.Core.Audio.Phonon;
using WonderBuild.Core.Configuration;
using WonderBuild.Core.Configuration.Secrets;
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

    // The key store (null in tests and the fallback section, which neither load nor save a key), the key as loaded, and
    // why it could not be read.
    private readonly UserSettingsManager? _settingsManager;
    private string _loadedSpeechApiKey = string.Empty;
    private string? _speechApiKeyReadError;

    /// <param name="soundPreviewer">Plays a cue when the Sound Theme changes; null (tests, the fallback section) plays nothing.</param>
    /// <param name="license">Gates the key-benefit sound themes; null (tests, the fallback section) gates nothing.</param>
    /// <param name="settingsManager">Keeps the speech API key in the system's key store.</param>
    /// <param name="phonon">Installs Phonon; null (tests, the fallback section) shows no button.</param>
    /// <param name="narrators">The narrators this app has; only they are offered. None (tests, the fallback section) offers all.</param>
    public AudioSettingsSectionViewModel(
        ICueSoundPreviewer? soundPreviewer = null, LicenseService? license = null, UserSettingsManager? settingsManager = null,
        IEnumerable<INarratorVoiceProvider>? narrators = null, PhononInstall? phonon = null)
    {
        var inThisApp = narrators?.Select(narrator => narrator.ProviderType).ToHashSet() ?? [];
        AvailableNarrators = Enum.GetValues<NarratorType>()
            .Where(type => inThisApp.Count == 0 || type == NarratorType.Disabled || inThisApp.Contains(type)).ToArray();
        ShowNarrator(_savedNarrator);
        PropertyItems.OfType<EnumSettingPropertyViewModel>().Single(item => item.PropertyName == nameof(SelectedNarrator))
            .KeepOptions(type => AvailableNarrators.Contains((NarratorType)type));
        if (phonon != null) AddPhononButton(phonon);

        _settingsManager = settingsManager;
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

    [SettingProperty("Use Sounds", Description = "Play short cues for dictation, Arm & Locate, returning to Inspection Focus, and when the Errors pill appears", Order = 3)]
    [GenProp]
    private bool _useSounds = true;

    [SettingProperty("Sound Theme", Description = "The instrument every cue sound is played with: Musica Universalis (Kepler's pure tones and organ), Pythagorean Monochord (plucked string), Campanile Bells (Giotto's bell tower) or Glass Armonica (Franklin's glass bowls)", Order = 4, NoteSource = nameof(SoundThemeNote))]
    [GenProp]
    [AlsoNotify(nameof(SoundThemeNote))]
    private CueSoundTheme _soundTheme = KeyBenefits.FreeSoundTheme;

    [SettingProperty("Effects Volume (%)", Description = "Volume for UI cue and sound effects (0–100%)", Order = 5, Min = UserSettings.MinimumAudioVolumePercent, Max = UserSettings.MaximumAudioVolumePercent, Step = 5)]
    [GenProp]
    private int _effectsVolume = UserSettings.DefaultEffectsVolumePercent;

    [SettingProperty("Narrator Engine", Description = "Speech synthesis provider for verbal step notifications. EdgeNeural is an unofficial use of Microsoft Edge's online read-aloud service: the narrated text goes to Microsoft, and it can stop working whenever Microsoft changes the service. LlmAudioApi reads with an OpenAI-compatible speech API of your choice, online or on this machine. Phonon is an English voice that runs on this machine once you install it", Order = 6, NoteSource = nameof(NarratorNote))]
    [GenProp]
    [AlsoNotify(nameof(IsEdgeVoiceSelectionVisible))]
    [AlsoNotify(nameof(IsSpeechApiSelected))]
    [AlsoNotify(nameof(IsPhononSelected))]
    [AlsoNotify(nameof(NarratorNote))]
    private NarratorType _selectedNarrator = NarratorType.Disabled;

    internal const string EdgeNarratorNote =
        "Unofficial: Edge neural uses the online service Microsoft Edge reads aloud with, without Microsoft's endorsement. " +
        "The narrated text is sent to Microsoft, and the narrator can stop working whenever Microsoft changes the service.";

    internal const string LlmAudioApiNarratorNote =
"The narrated text is sent to the service at the base URL below, which may charge for it. " +
        "A server on your own machine keeps it there.";

    /// <summary>Shown under the narrator choice while a narrator that can send the text away is selected.</summary>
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

    [SettingProperty("Edge Neural Voice", Description = "Voice for the EdgeNeural narrator (Microsoft Edge's online read-aloud service)", Order = 7, OptionsSource = nameof(AvailableEdgeVoiceNames), VisibleSource = nameof(IsEdgeVoiceSelectionVisible))]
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

    public bool IsSpeechApiSelected => SelectedNarrator == NarratorType.LlmAudioApi;

    public bool IsPhononSelected => SelectedNarrator == NarratorType.Phonon;

    /// <summary>The Phonon voice by its display name, which is what the list shows.</summary>
    public IReadOnlyList<string> AvailablePhononVoices { get; } = PhononFiles.Voices.Select(voice => voice.DisplayName).ToArray();

    [SettingProperty("Phonon Voice", Description = "Voice for the Phonon narrator. All of them speak English", Order = 7, OptionsSource = nameof(AvailablePhononVoices), VisibleSource = nameof(IsPhononSelected))]
    [GenProp]
    private string _phononVoiceName = DisplayNameOf(PhononFiles.DefaultVoice);

    private static string DisplayNameOf(string? voice) =>
        (PhononFiles.Voices.FirstOrDefault(v => v.Name == voice) ?? PhononFiles.Voices.First(v => v.Name == PhononFiles.DefaultVoice)).DisplayName;

    private void AddPhononButton(PhononInstall phonon)
    {
        var button = new ActionSettingPropertyViewModel(
            "PhononInstall", "Phonon on This Computer",
            "Downloads Gradium's program from GitHub and its voice model from Hugging Face into Contrepoint's data folder, once. After that nothing goes online: what it reads stays on this machine.",
            order: 7, () => phonon.ButtonText, () => phonon.IsSupported, phonon.PressAsync);
        button.AttachNote(nameof(PhononInstall), () => phonon.Status);
        button.AttachVisibility(nameof(IsPhononSelected), () => IsPhononSelected);
        int narrator = PropertyItems.IndexOf(PropertyItems.Single(item => item.PropertyName == nameof(SelectedNarrator)));
        PropertyItems.Insert(narrator + 1, button);
        phonon.Changed += button.RefreshFromSource; // both live as long as the app
    }

    [SettingProperty("Speech API Base URL", Description = "The address before /audio/speech of an OpenAI-compatible speech API: OpenRouter, OpenAI (https://api.openai.com/v1) or a local server. Use https:// for anything that is not on your own machine", Order = 7, VisibleSource = nameof(IsSpeechApiSelected))]
    [GenProp]
    private string _speechApiBaseUrl = UserSettings.DefaultSpeechApiBaseUrl;

    [SettingProperty("Speech API Key", Description = "Sent only to the base URL. A local server usually needs none", Order = 7, IsSecret = true, NoteSource = nameof(SpeechApiKeyNote), VisibleSource = nameof(IsSpeechApiSelected))]
    [GenProp]
    [AlsoNotify(nameof(SpeechApiKeyNote))]
    private string _speechApiKey = string.Empty;

    /// <summary>Shown under the key box, as under a model profile's.</summary>
    public string? SpeechApiKeyNote => ApiKeyNotes.For(SpeechApiKey, _speechApiKeyReadError, UserSettingsManager.SpeechApiKeyVariable,
        UserSettingsManager.FindSecretEnvironmentVariable(UserSettingsManager.SpeechApiKeyVariable));

    [SettingProperty("Speech API Model", Description = "The model's name as the service writes it. It must be able to answer in MP3", Order = 7, VisibleSource = nameof(IsSpeechApiSelected))]
    [GenProp]
    private string _speechApiModel = UserSettings.DefaultSpeechApiModel;

    [SettingProperty("Speech API Voice", Description = "One of the model's own voices; each model has different ones. Change it when you change the model", Order = 7, VisibleSource = nameof(IsSpeechApiSelected))]
    [GenProp]
    private string _speechApiVoice = UserSettings.DefaultSpeechApiVoice;

    [SettingProperty("Reading Volume (%)", Description = "Volume for spoken narration and read-aloud playback (0–100%)", Order = 8, Min = UserSettings.MinimumAudioVolumePercent, Max = UserSettings.MaximumAudioVolumePercent, Step = 5)]
    [GenProp]
    private int _readingVolume = UserSettings.DefaultReadingVolumePercent;

    [SettingProperty("Flash on Task Synthesized", Description = "Flash the taskbar button when Task phase 2 finishes while the app is not focused", Order = 1)]
    [GenProp]
    private bool _flashOnTaskSynthesized = true;

    [SettingProperty("Desktop Notification on Task Synthesized", Description = "Show a desktop notification with the task name when Task phase 2 finishes while the app is not focused", Order = 2)]
    [GenProp]
    private bool _notifyOnTaskSynthesized = true;

    /// <summary>The narrators to choose from: Disabled and those this app has (the Windows voices are only in the Windows app).</summary>
    public IReadOnlyList<NarratorType> AvailableNarrators { get; }

    private NarratorType _savedNarrator = NarratorType.Disabled;

    // INVARIANT: both apps share one settings file. A saved narrator this app does not have shows as Disabled, which it is
    // here, and is saved back as it was unless the user picks another one, so the other app keeps its voice.
    private void ShowNarrator(NarratorType saved)
    {
        _savedNarrator = saved;
        SelectedNarrator = Shown(saved);
    }

    private NarratorType Shown(NarratorType saved) => AvailableNarrators.Contains(saved) ? saved : NarratorType.Disabled;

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
        ShowNarrator(settings.SelectedNarrator);
        ReadingVolume = settings.GetReadingVolumePercent();
        PhononVoiceName = DisplayNameOf(settings.PhononVoice);
        PropertyItems.OfType<ActionSettingPropertyViewModel>().FirstOrDefault()?.RefreshFromSource(); // the other app may have installed it
        SpeechApiBaseUrl = settings.SpeechApiBaseUrl;
        SpeechApiModel = settings.SpeechApiModel;
        SpeechApiVoice = settings.SpeechApiVoice;
        LoadSpeechApiKey();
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

    // INVARIANT: as for the profiles' keys, the box holds only the stored key (one from the environment is named, never
    // shown or saved), and a key that cannot be read leaves it empty, so saving does not delete that key.
    private void LoadSpeechApiKey()
    {
        _speechApiKeyReadError = null;
        try
        {
            _loadedSpeechApiKey = _settingsManager?.GetStoredSpeechApiKey() ?? string.Empty;
        }
        catch (SecretStoreException ex)
        {
            _loadedSpeechApiKey = string.Empty;
            _speechApiKeyReadError = ex.Message;
        }
        SpeechApiKey = _loadedSpeechApiKey;
        OnPropertyChanged(nameof(SpeechApiKeyNote));
    }

    /// <summary>Stores a new or edited speech API key and deletes a cleared one; an unchanged one is left alone.</summary>
    public override Task SaveSecretsOrSideEffectsAsync()
    {
        string key = SpeechApiKey.Trim();
        if (_settingsManager == null || string.Equals(key, _loadedSpeechApiKey, StringComparison.Ordinal)) return Task.CompletedTask;
        _settingsManager.SetSpeechApiKey(key);
        _loadedSpeechApiKey = key;
        return Task.CompletedTask;
    }

    public override void SaveTo(UserSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        settings.UseSounds = UseSounds;
        settings.SoundTheme = KeyBenefits.Allowed(SoundTheme, _license?.IsLicensed ?? true);
        settings.EffectsVolumePercent = Math.Clamp(EffectsVolume, UserSettings.MinimumAudioVolumePercent, UserSettings.MaximumAudioVolumePercent);
        settings.SelectedNarrator = SelectedNarrator == Shown(_savedNarrator) ? _savedNarrator : SelectedNarrator;
        settings.EdgeNarratorVoice = SelectedEdgeVoice?.ShortName ?? "en-US-ChristopherNeural";
        settings.PhononVoice = PhononFiles.Voices.First(voice => voice.DisplayName == PhononVoiceName).Name;
        settings.SpeechApiBaseUrl = SpeechApiBaseUrl.Trim();
        settings.SpeechApiModel = SpeechApiModel.Trim();
        settings.SpeechApiVoice = SpeechApiVoice.Trim();
        settings.ReadingVolumePercent = Math.Clamp(ReadingVolume, UserSettings.MinimumAudioVolumePercent, UserSettings.MaximumAudioVolumePercent);
        settings.FlashOnTaskSynthesized = FlashOnTaskSynthesized;
        settings.NotifyOnTaskSynthesized = NotifyOnTaskSynthesized;
    }

    /// <summary>Every setting but the speech API key, which stays like the profiles' keys.</summary>
    public override void ResetToDefaults()
    {
        PhononVoiceName = DisplayNameOf(PhononFiles.DefaultVoice);
        SpeechApiBaseUrl = UserSettings.DefaultSpeechApiBaseUrl;
        SpeechApiModel = UserSettings.DefaultSpeechApiModel;
        SpeechApiVoice = UserSettings.DefaultSpeechApiVoice;
        UseSounds = true;
        SoundTheme = CueSoundTheme.MusicaUniversalis;
        EffectsVolume = UserSettings.DefaultEffectsVolumePercent;
        ShowNarrator(NarratorType.Disabled);
        SelectedEdgeVoice = AvailableEdgeVoices.FirstOrDefault(v =>
            string.Equals(v.ShortName, "en-US-ChristopherNeural", StringComparison.OrdinalIgnoreCase))
            ?? AvailableEdgeVoices.FirstOrDefault();
        ReadingVolume = UserSettings.DefaultReadingVolumePercent;
        FlashOnTaskSynthesized = true;
        NotifyOnTaskSynthesized = true;
        OnPropertyChanged(nameof(EdgeVoiceName));
    }
}
