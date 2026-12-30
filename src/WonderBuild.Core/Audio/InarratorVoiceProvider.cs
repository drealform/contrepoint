using System;
using System.Threading;
using System.Threading.Tasks;

namespace WonderBuild.Core.Audio;

public interface INarratorVoiceProvider : IDisposable
{
    NarratorType ProviderType { get; }
    bool IsSpeaking { get; }

    /// <summary>What is missing before this voice can read (a sentence for the user), or null when it can.</summary>
    string? NotReadyReason => null;

    Task SpeakAsync(string text, CancellationToken ct = default);
    void Stop();
}