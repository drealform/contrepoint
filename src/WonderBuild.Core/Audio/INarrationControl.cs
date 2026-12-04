using System;

namespace WonderBuild.Core.Audio;

/// <summary>
/// App-wide control of the reading in progress (the floating reading pill). <see cref="StateChanged"/> may be raised
/// on any thread; listeners marshal to their UI thread.
/// </summary>
public interface INarrationControl
{
    /// <summary>True from the moment a text starts being read until it ends or is stopped, paused or not.</summary>
    bool IsReading { get; }

    bool IsPaused { get; }

    /// <summary>Whether the active voice can pause; one that cannot only stops.</summary>
    bool CanPause { get; }

    void Pause();
    void Resume();
    void Stop();

    event Action? StateChanged;
}
