using System;
using System.Threading;
using System.Threading.Tasks;

namespace WonderBuild.Core.Audio.Providers;

public sealed class LlmAudioApiNarratorProvider : INarratorVoiceProvider
{
    public NarratorType ProviderType => NarratorType.LlmAudioApi;
    public bool IsSpeaking { get; private set; }

    public Task SpeakAsync(string text, CancellationToken ct = default)
    {
        // Skeleton for future OpenAI TTS or ElevenLabs endpoint dispatch
        return Task.CompletedTask;
    }

    public void Stop()
    {
        IsSpeaking = false;
    }

    public void Dispose() => Stop();
}