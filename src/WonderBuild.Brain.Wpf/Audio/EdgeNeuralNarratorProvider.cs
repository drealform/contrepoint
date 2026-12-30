using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using WonderBuild.Core.Audio;
using WonderBuild.Core.Audio.Windows;
using WonderBuild.Presentation.Abstractions;

namespace WonderBuild.Brain.Wpf.Audio;

/// <summary>
/// Backwards-compatible WPF wrapper delegating to <see cref="WonderBuild.Presentation.Services.Audio.EdgeNeuralNarratorProvider"/>
/// and <see cref="WindowsAudioPlayer"/>.
/// </summary>
public sealed class EdgeNeuralNarratorProvider : IVoiceConfigurableNarratorProvider, IVolumeConfigurableNarratorProvider, IPausableNarratorProvider
{
    private readonly WindowsAudioPlayer? _ownedAudioPlayer;
    private readonly WonderBuild.Presentation.Services.Audio.EdgeNeuralNarratorProvider _inner;

    public static IReadOnlyList<WonderBuild.Presentation.Services.Audio.EdgeNeuralNarratorProvider.VoiceOption> MajorVoices =>
        WonderBuild.Presentation.Services.Audio.EdgeNeuralNarratorProvider.MajorVoices;

    public string Voice
    {
        get => _inner.Voice;
        set => _inner.Voice = value;
    }

    public string Rate
    {
        get => _inner.Rate;
        set => _inner.Rate = value;
    }

    public string Pitch
    {
        get => _inner.Pitch;
        set => _inner.Pitch = value;
    }

    public string Volume
    {
        get => _inner.Volume;
        set => _inner.Volume = value;
    }

    public int VolumePercent
    {
        get => _inner.VolumePercent;
        set => _inner.VolumePercent = value;
    }

    public NarratorType ProviderType => _inner.ProviderType;
    public bool IsSpeaking => _inner.IsSpeaking;

    public event EventHandler<string>? StatusChanged
    {
        add => _inner.StatusChanged += value;
        remove => _inner.StatusChanged -= value;
    }

    public event EventHandler<bool>? IsSpeakingChanged
    {
        add => _inner.IsSpeakingChanged += value;
        remove => _inner.IsSpeakingChanged -= value;
    }

    public EdgeNeuralNarratorProvider(IUiDispatcher uiDispatcher)
    {
        ArgumentNullException.ThrowIfNull(uiDispatcher);
        _ownedAudioPlayer = new WindowsAudioPlayer();
        _inner = new WonderBuild.Presentation.Services.Audio.EdgeNeuralNarratorProvider(uiDispatcher, _ownedAudioPlayer);
    }

    public EdgeNeuralNarratorProvider(IUiDispatcher uiDispatcher, IAudioPlayer audioPlayer)
    {
        ArgumentNullException.ThrowIfNull(uiDispatcher);
        ArgumentNullException.ThrowIfNull(audioPlayer);
        _inner = new WonderBuild.Presentation.Services.Audio.EdgeNeuralNarratorProvider(uiDispatcher, audioPlayer);
    }

    public Task SpeakAsync(string text, CancellationToken ct = default) => _inner.SpeakAsync(text, ct);

    public void Pause() => _inner.Pause();

    public void Resume() => _inner.Resume();

    public void Stop() => _inner.Stop();

    public void Dispose()
    {
        _inner.Dispose();
        _ownedAudioPlayer?.Dispose();
    }
}
