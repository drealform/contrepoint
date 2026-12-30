using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using WonderBuild.Core.Audio;
using WonderBuild.Core.Configuration;
using WonderBuild.Presentation.Abstractions;
using WonderBuild.Presentation.Services.Audio;

namespace WonderBuild.Presentation.Services;

/// <summary>
/// Says why Read read nothing: no voice can read (<see cref="Narrator.VoiceMissing"/>) or the reading failed
/// (<see cref="Narrator.ReadingFailed"/>), and offers the Settings page of the narrator and, without a voice, Phonon.
/// INVARIANT: it picks or installs a voice only when the user presses the button that says so.
/// </summary>
public sealed class NarrationNotice : IDisposable
{
    public const string NoVoiceTitle = "Voice is not configured";
    public const string FailedTitle = "Reading aloud failed";
    internal const string UsePhonon = "Use Phonon";
    private const string OpenSettings = "Open Settings";
    private const string Close = "Close";

    private readonly Narrator _narrator;
    private readonly IUserConfirmationService _dialogs;
    private readonly IUiDispatcher _dispatcher;
    private readonly PhononInstall _phonon;
    private readonly UserSettingsManager _settings;
    private bool _isShown;

    /// <summary>The user asked for Settings › Audio &amp; Notifications. Raised on the UI thread.</summary>
    public event Action? AudioTabRequested;

    public NarrationNotice(Narrator narrator, IUserConfirmationService dialogs, IUiDispatcher dispatcher, PhononInstall phonon, UserSettingsManager settings)
    {
        _narrator = narrator ?? throw new ArgumentNullException(nameof(narrator));
        _dialogs = dialogs ?? throw new ArgumentNullException(nameof(dialogs));
        _dispatcher = dispatcher ?? throw new ArgumentNullException(nameof(dispatcher));
        _phonon = phonon ?? throw new ArgumentNullException(nameof(phonon));
        _settings = settings ?? throw new ArgumentNullException(nameof(settings));
        _narrator.VoiceMissing += OnVoiceMissing;
        _narrator.ReadingFailed += OnReadingFailed;
    }

    /// <summary>The button that brings Phonon, or null when it cannot run here or is being installed already.</summary>
    private string? PhononChoice => !_phonon.IsSupported || _phonon.IsInstalling ? null : _phonon.IsInstalled ? UsePhonon : _phonon.ButtonText;

    private string NoVoiceMessage(NarratorType selected, string? missing)
    {
        string reason = missing ?? (selected == NarratorType.Disabled
            ? "Reading aloud is turned off."
            : "No narrator is chosen for this app."); // the saved one, the Windows voices, is only in the Windows app
        string phonon =
            _phonon.IsInstalling ? "Phonon is being installed: Settings shows how far it is."
            : PhononChoice == null ? string.Empty
            : _phonon.IsInstalled ? "Phonon, the English voice on your own computer, is installed and can read."
            : $"Suggested: Phonon, a free English voice that runs on your own computer. Installing it downloads {_phonon.Size} from GitHub and Hugging Face.";
        return string.Join("\n\n", new[] { reason, phonon, "Every narrator is in Settings › Audio & Notifications." }.Where(part => part.Length > 0));
    }

    private void OnVoiceMissing(NarratorType selected, string? missing) =>
        Show(() => (NoVoiceTitle, NoVoiceMessage(selected, missing), PhononChoice));

    private void OnReadingFailed(string reason) =>
        Show(() => (FailedTitle, reason + "\n\nThe narrator is set in Settings › Audio & Notifications.", null));

    private void Show(Func<(string Title, string Message, string? PhononChoice)> notice) => _ = _dispatcher.InvokeAsync(() => { _ = ShowAsync(notice); });

    private async Task ShowAsync(Func<(string Title, string Message, string? PhononChoice)> notice)
    {
        if (_isShown) return;
        _isShown = true;
        try
        {
            var (title, message, phonon) = notice();
            List<string> choices = phonon != null ? [phonon, OpenSettings, Close] : [OpenSettings, Close];
            string chosen = choices[await _dialogs.ChooseAsync(title, message, choices)];
            if (chosen == phonon) await UsePhononAsync();
            else if (chosen == OpenSettings) await _dispatcher.InvokeAsync(() => AudioTabRequested?.Invoke());
        }
        catch (Exception ex)
        {
            Serilog.Log.Warning(ex, "[ReadAloud] The message about the narrator could not be shown.");
        }
        finally
        {
            _isShown = false;
        }
    }

    /// <summary>Makes Phonon the narrator and, when it is not here yet, installs it with Settings open to show how far it is.</summary>
    private async Task UsePhononAsync()
    {
        await _settings.UpdateAsync(settings => settings.SelectedNarrator = NarratorType.Phonon);
        _narrator.UpdateFromSettings();
        if (_phonon.IsInstalled) return;
        _ = _phonon.InstallAsync();
        await _dispatcher.InvokeAsync(() => AudioTabRequested?.Invoke());
    }

    public void Dispose()
    {
        _narrator.VoiceMissing -= OnVoiceMissing;
        _narrator.ReadingFailed -= OnReadingFailed;
    }
}
