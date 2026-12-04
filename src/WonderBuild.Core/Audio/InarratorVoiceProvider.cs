using System;
using System.Threading;
using System.Threading.Tasks;

namespace WonderBuild.Core.Audio;

public interface INarratorVoiceProvider : IDisposable
{
    NarratorType ProviderType { get; }
    bool IsSpeaking { get; }
    Task SpeakAsync(string text, CancellationToken ct = default);
    void Stop();
}