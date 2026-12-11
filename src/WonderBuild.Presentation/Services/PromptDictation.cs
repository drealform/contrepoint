using System.ComponentModel;
using WonderBuild.Core.Audio;
using WonderBuild.Core.Configuration;
using WonderBuild.Presentation.Abstractions;
using WonderBuild.Presentation.Common.Abstractions;
using WonderBuild.Presentation.ViewModels;
using WonderBuild.Presentation.ViewModels.Components;

namespace WonderBuild.Presentation.Services;

public sealed class PromptDictation
{
    private const string ModelDownloadSize = "148 MB";
    private readonly WhisperDictation _whisper;
    private readonly IMicrophoneRecorder _microphone;
    private readonly IUserConfirmationService _confirmation;
    private readonly ICueSoundPlayer? _cueSounds;
    private readonly IUserSettingsSource _settings;
    private readonly TaskCompletionSource _finish = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private int _started;
    private volatile bool _recording;

    public PromptDictation(
        WhisperDictation whisper, IMicrophoneRecorder microphone, IUserConfirmationService confirmation,
        IUserSettingsSource settings, ICueSoundPlayer? cueSounds = null)
    {
        _settings = settings ?? throw new ArgumentNullException(nameof(settings));
        _whisper = whisper ?? throw new ArgumentNullException(nameof(whisper));
        _microphone = microphone ?? throw new ArgumentNullException(nameof(microphone));
        _confirmation = confirmation ?? throw new ArgumentNullException(nameof(confirmation));
        _cueSounds = cueSounds;
    }

    public bool CanStop => _recording && !_finish.Task.IsCompleted;

    public void Stop()
    {
        if (CanStop)
        {
            _finish.TrySetResult();
        }
    }

    public async Task<string?> RunAsync(Func<bool> canRecord, Action<string> reportStatus, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(canRecord);
        ArgumentNullException.ThrowIfNull(reportStatus);
        cancellationToken.ThrowIfCancellationRequested();
        if (Interlocked.Exchange(ref _started, 1) != 0)
        {
            throw new InvalidOperationException("A dictation session can only run once.");
        }

        bool ready = await PrepareModelAsync(canRecord, reportStatus, cancellationToken);
        cancellationToken.ThrowIfCancellationRequested();
        if (!ready || !canRecord())
        {
            return null;
        }

        var samples = await RecordAsync(reportStatus, cancellationToken);
        cancellationToken.ThrowIfCancellationRequested();
        reportStatus("Transcribing…");
        return await _whisper.TranscribeAsync(samples, cancellationToken);
    }

    private async Task<bool> PrepareModelAsync(
        Func<bool> canRecord, Action<string> reportStatus, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        reportStatus("Preparing…");
        if (await _whisper.IsModelReadyAsync(cancellationToken))
        {
            return true;
        }

        cancellationToken.ThrowIfCancellationRequested();
        if (!canRecord())
        {
            return false;
        }

        reportStatus(string.Empty);
        int choice = await _confirmation.ChooseAsync(
            "Download Whisper Base?",
            $"Dictation needs a {ModelDownloadSize} model download. The model will be saved on this computer for offline dictation.",
            ["Download", "Cancel"],
            cancellationToken);
        cancellationToken.ThrowIfCancellationRequested();
        if (choice != 0 || !canRecord())
        {
            return false;
        }

        reportStatus($"Downloading model ({ModelDownloadSize})…");
        await _whisper.DownloadModelAsync(cancellationToken);
        return true;
    }

    internal async Task<ReadOnlyMemory<float>> RecordAsync(Action<string> reportStatus, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        // Wait for the start cue to finish so the microphone does not capture the cue tone itself.
        await PlayCueAsync(CueSound.DictationStart, cancellationToken);
        cancellationToken.ThrowIfCancellationRequested();
        _recording = true;
        try
        {
            reportStatus("Listening…");
            var samples = await _microphone.RecordAsync(_finish.Task, cancellationToken);
            // Silence, the button and the shortcut all end here; Esc cancels and stays quiet.
            cancellationToken.ThrowIfCancellationRequested();
            PlayCue(CueSound.DictationEnd);
            return samples;
        }
        finally
        {
            _recording = false;
        }
    }

    private void PlayCue(CueSound cue) => _cueSounds.PlayIfEnabled(_settings.Current, cue);

    private Task PlayCueAsync(CueSound cue, CancellationToken cancellationToken) =>
        _cueSounds.PlayIfEnabledAsync(_settings.Current, cue, cancellationToken);

    public static bool IsPromptAvailable(MainWindowViewModel viewModel) =>
        viewModel.CanConfigurePrompt && !viewModel.IsFocusModeActive && !viewModel.IsArmed &&
        !viewModel.History.IsRenamingSession;

    public static bool HasPromptContextChanged(PropertyChangedEventArgs args) =>
        args.PropertyName is nameof(MainWindowViewModel.IsGenerating) or nameof(MainWindowViewModel.IsFocusModeActive)
            or nameof(MainWindowViewModel.IsArmed) or nameof(SessionHistoryViewModel.IsRenamingSession)
            or nameof(SessionHistoryViewModel.SelectedSession) or nameof(SessionHistoryViewModel.SelectedTaskTab);

    public static string FormatInsertion(string text, int caretIndex, string transcript)
    {
        ArgumentNullException.ThrowIfNull(text);
        ArgumentNullException.ThrowIfNull(transcript);
        ArgumentOutOfRangeException.ThrowIfNegative(caretIndex);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(caretIndex, text.Length);
        string prefix = caretIndex > 0 && !char.IsWhiteSpace(text[caretIndex - 1]) ? " " : string.Empty;
        string suffix = caretIndex < text.Length && !char.IsWhiteSpace(text[caretIndex]) ? " " : string.Empty;
        return prefix + transcript + suffix;
    }
}
