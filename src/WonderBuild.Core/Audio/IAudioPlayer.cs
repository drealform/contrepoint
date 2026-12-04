using System;
using System.Threading;
using System.Threading.Tasks;

namespace WonderBuild.Core.Audio;

public interface IAudioPlayer : IDisposable
{
    bool IsPlaying { get; }
    double Volume { get; set; }
    Task PlayFileAsync(string filePath, CancellationToken ct = default);

    /// <summary>Holds playback; a file started while paused stays held until <see cref="Resume"/>.</summary>
    void Pause();

    void Resume();
    void Stop();
}
