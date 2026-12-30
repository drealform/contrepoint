using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using WonderBuild.Core.Configuration;

namespace WonderBuild.Core.Audio;

public sealed class Narrator : INarrationControl, IDisposable
{
    private static readonly Lazy<Narrator> _instance = new(() => new Narrator(UserSettingsManager.Instance));
    public static Narrator Instance => _instance.Value;

    private readonly Dictionary<NarratorType, INarratorVoiceProvider> _providers = new();
    private INarratorVoiceProvider? _activeProvider;
    private CancellationTokenSource? _currentCts;
    private readonly object _sessionLock = new();
    private bool _isReading;
    private bool _isPaused;

    public bool IsSpeaking => _activeProvider?.IsSpeaking ?? false;

    public bool IsReading { get { lock (_sessionLock) return _isReading; } }
    public bool IsPaused { get { lock (_sessionLock) return _isPaused; } }
    public bool CanPause => _activeProvider is IPausableNarratorProvider;

    /// <summary>Reading started, ended, was stopped, paused or resumed. May be raised on any thread.</summary>
    public event Action? StateChanged;

    /// <summary>
    /// A text was to be read, but no voice can read it: the narrator is off, or the selected one (the first argument)
    /// does not work in this app, such as the Windows voices in the Godot app, or is not set up (the second argument
    /// says what is missing, else null). Raised on the thread that asked.
    /// </summary>
    public event Action<NarratorType, string?>? VoiceMissing;

    /// <summary>A reading ended with an error, such as a refused API key; the argument says why. May be raised on any thread.</summary>
    public event Action<string>? ReadingFailed;

    private readonly IUserSettingsSource _settings;

    // INVARIANT: the app-wide narrator (Instance) is built from the app-wide settings; tests build their own.
    public Narrator(IUserSettingsSource settings)
    {
        _settings = settings ?? throw new ArgumentNullException(nameof(settings));
    }

    /// <summary>
    /// Adds a provider the caller owns: the narrator uses it but never disposes it (a DI singleton is disposed by its
    /// container).
    /// </summary>
    public void RegisterProvider(INarratorVoiceProvider provider)
    {
        ArgumentNullException.ThrowIfNull(provider);
        _providers[provider.ProviderType] = provider;
        UpdateFromSettings();
    }

    public void UpdateFromSettings()
    {
        Stop();
        var settings = _settings.Current;
        var selectedType = settings.SelectedNarrator;

        foreach (var p in _providers.Values)
        {
            if (p is IVoiceConfigurableNarratorProvider voiceConfigurable &&
                !string.IsNullOrWhiteSpace(settings.EdgeNarratorVoice))
            {
                voiceConfigurable.Voice = settings.EdgeNarratorVoice;
            }

            if (p is IVolumeConfigurableNarratorProvider volumeConfigurable)
            {
                volumeConfigurable.VolumePercent = settings.GetReadingVolumePercent();
            }
        }

        if (selectedType == NarratorType.Disabled)
        {
            _activeProvider = null;
            return;
        }

        if (_providers.TryGetValue(selectedType, out var provider))
        {
            _activeProvider = provider;
            return;
        }

        // Fallback: the configured provider isn't supported on this host (e.g. WindowsOffline in the Godot Brain).
        // INVARIANT: only the voices on this machine are a fallback. Edge neural and the speech API send the text away (and
        // the API may cost money), so they read only when the user picked them.
        _activeProvider = _providers.GetValueOrDefault(NarratorType.WindowsOffline);

        if (_activeProvider != null)
        {
            Serilog.Log.Information(
                "[Narrator] Provider '{Requested}' is not registered on this platform. Falling back to '{Fallback}'.",
                selectedType,
                _activeProvider.ProviderType);
        }
    }

    public async Task SpeakAsync(string text)
    {
        Stop();
        if (string.IsNullOrWhiteSpace(text)) return;
        string? notReady = _activeProvider?.NotReadyReason;
        if (_activeProvider == null || notReady != null)
        {
            VoiceMissing?.Invoke(_settings.Current.SelectedNarrator, notReady);
            return;
        }

        var provider = _activeProvider;
        var cts = new CancellationTokenSource();
        _currentCts = cts;
        SetSession(reading: true, paused: false);
        try
        {
            await provider.SpeakAsync(text, cts.Token);
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            Serilog.Log.Warning(ex, "[Narrator] Error in {Provider}", provider.ProviderType);
            if (ReferenceEquals(_currentCts, cts)) ReadingFailed?.Invoke(ex.Message); // not when stopped or replaced
        }
        finally
        {
            // A newer reading (or a Stop) has already replaced this session; only the current one ends it.
            if (ReferenceEquals(_currentCts, cts))
            {
                _currentCts = null;
                cts.Dispose();
                SetSession(reading: false, paused: false);
            }
        }
    }

    public void Stop()
    {
        var cts = _currentCts;
        _currentCts = null;
        try { cts?.Cancel(); } catch (ObjectDisposedException) { }
        cts?.Dispose();
        _activeProvider?.Stop();
        SetSession(reading: false, paused: false);
    }

    public void Pause()
    {
        if (!IsReading || IsPaused || _activeProvider is not IPausableNarratorProvider pausable) return;
        pausable.Pause();
        SetSession(reading: true, paused: true);
    }

    public void Resume()
    {
        if (!IsReading || !IsPaused || _activeProvider is not IPausableNarratorProvider pausable) return;
        pausable.Resume();
        SetSession(reading: true, paused: false);
    }

    private void SetSession(bool reading, bool paused)
    {
        lock (_sessionLock)
        {
            if (_isReading == reading && _isPaused == paused) return;
            _isReading = reading;
            _isPaused = paused;
        }
        StateChanged?.Invoke();
    }

    public void Dispose()
    {
        Stop();
        _providers.Clear();
    }
}
