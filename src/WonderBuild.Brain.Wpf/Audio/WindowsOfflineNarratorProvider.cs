using System;
using System.Runtime.Versioning;
using System.Speech.Synthesis;
using System.Threading;
using System.Threading.Tasks;
using WonderBuild.Core.Audio;
using WonderBuild.Core.Configuration;

namespace WonderBuild.Brain.Wpf.Audio;

[SupportedOSPlatform("windows")]
public sealed class WindowsOfflineNarratorProvider : IVolumeConfigurableNarratorProvider, IPausableNarratorProvider
{
    // Created on the first read-aloud: constructing it enumerates the installed voices (~20 ms at startup otherwise).
    private readonly Lazy<SpeechSynthesizer> _lazySynthesizer;
    private readonly EventHandler<SpeakStartedEventArgs> _startedHandler;
    private readonly EventHandler<SpeakCompletedEventArgs> _completedHandler;
    private bool _isSpeaking;
    private int _disposed;
    private int _volumePercent = UserSettings.DefaultReadingVolumePercent;

    public NarratorType ProviderType => NarratorType.WindowsOffline;
    public bool IsSpeaking => _isSpeaking;

    public int VolumePercent
    {
        get => Volatile.Read(ref _volumePercent);
        set
        {
            int clamped = Math.Clamp(value, UserSettings.MinimumAudioVolumePercent, UserSettings.MaximumAudioVolumePercent);
            Volatile.Write(ref _volumePercent, clamped);
            if (Volatile.Read(ref _disposed) == 0 && HasSynthesizer)
            {
                Synthesizer.Volume = clamped;
            }
        }
    }

    public WindowsOfflineNarratorProvider()
    {
        _startedHandler = (_, _) => _isSpeaking = true;
        _completedHandler = (_, _) => _isSpeaking = false;
        _lazySynthesizer = new Lazy<SpeechSynthesizer>(CreateSynthesizer, LazyThreadSafetyMode.ExecutionAndPublication);
    }

    private SpeechSynthesizer CreateSynthesizer()
    {
        var synthesizer = new SpeechSynthesizer();
        synthesizer.SetOutputToDefaultAudioDevice();
        synthesizer.Volume = VolumePercent;
        synthesizer.SpeakStarted += _startedHandler;
        synthesizer.SpeakCompleted += _completedHandler;
        return synthesizer;
    }

    private SpeechSynthesizer Synthesizer => _lazySynthesizer.Value;

    // Stop, Pause and Resume have nothing to do before the first read-aloud, so they never create the synthesizer.
    private bool HasSynthesizer => _lazySynthesizer.IsValueCreated;

    public Task SpeakAsync(string text, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(text)) return Task.CompletedTask;

        Stop();

        var tcs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var prompt = new Prompt(text);
        EventHandler<SpeakCompletedEventArgs>? handler = null;
        handler = (_, e) =>
        {
            // The Stop above cancelled the previous reading, and its completion arrives after this one started: only
            // this reading's own completion ends it.
            if (!ReferenceEquals(e.Prompt, prompt)) return;
            Synthesizer.SpeakCompleted -= handler;
            tcs.TrySetResult();
        };

        Synthesizer.Volume = VolumePercent;
        Synthesizer.SpeakCompleted += handler;
        Synthesizer.SpeakAsync(prompt);

        ct.Register(() =>
        {
            Stop();
            tcs.TrySetCanceled(ct);
        });

        return tcs.Task;
    }

    /// <summary>Safe after disposal: a cancelled SpeakAsync can call it once the provider is gone.</summary>
    public void Stop()
    {
        _isSpeaking = false;
        if (Volatile.Read(ref _disposed) != 0 || !HasSynthesizer) return;
        ResumeIfPaused(); // a paused synthesizer does not complete its cancelled prompts until it runs again
        Synthesizer.SpeakAsyncCancelAll();
    }

    public void Pause()
    {
        if (Volatile.Read(ref _disposed) != 0 || !HasSynthesizer) return;
        if (Synthesizer.State == SynthesizerState.Speaking) Synthesizer.Pause();
    }

    public void Resume()
    {
        if (Volatile.Read(ref _disposed) != 0 || !HasSynthesizer) return;
        ResumeIfPaused();
    }

    private void ResumeIfPaused()
    {
        if (Synthesizer.State == SynthesizerState.Paused) Synthesizer.Resume();
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
        if (!HasSynthesizer) return;

        ResumeIfPaused();
        Synthesizer.SpeakAsyncCancelAll();
        Synthesizer.SpeakStarted -= _startedHandler;
        Synthesizer.SpeakCompleted -= _completedHandler;
        Synthesizer.Dispose();
    }
}
