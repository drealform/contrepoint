using System.Runtime.Versioning;
using NAudio.CoreAudioApi;
using NAudio.Wave;

namespace WonderBuild.Core.Audio.Windows;

/// <summary>
/// One sound on the default output device. INVARIANT: the output stream is open only from <see cref="Start"/> until the
/// sound ends, pauses or is stopped: Windows does not sleep while an app holds a running stream, even a silent one.
/// </summary>
[SupportedOSPlatform("windows")]
public sealed class WindowsSoundPlayback
{
    private const int LatencyMilliseconds = 50;

    private readonly object _lock = new();
    private readonly WasapiOut _output;
    private readonly TaskCompletionSource _ended = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private bool _closed;
    private volatile bool _paused;

    private WindowsSoundPlayback(WasapiOut output) => _output = output;

    /// <summary>
    /// Ends when the sound does or <see cref="Stop"/> is called, with the stream closed; fails when the device goes away.
    /// </summary>
    public Task Completion { get; private set; } = Task.CompletedTask;

    /// <summary>Opens the stream and plays <paramref name="source"/>; held until <see cref="Resume"/> when paused.</summary>
    public static WindowsSoundPlayback Start(IWaveProvider source, bool paused = false)
    {
        // WasapiOut posts PlaybackStopped to the synchronization context it is created on: with none, an app that is
        // busy or closing cannot hold the stream open.
        var context = SynchronizationContext.Current;
        SynchronizationContext.SetSynchronizationContext(null);
        WasapiOut output;
        try
        {
            output = new WasapiOut(AudioClientShareMode.Shared, useEventSync: true, LatencyMilliseconds);
        }
        finally
        {
            SynchronizationContext.SetSynchronizationContext(context);
        }

        var playback = new WindowsSoundPlayback(output);
        try
        {
            output.PlaybackStopped += playback.OnStopped;
            output.Init(source);
            playback.Completion = playback.CloseWhenEndedAsync();
            playback._paused = paused;
            if (!paused) output.Play();
            return playback;
        }
        catch
        {
            playback._ended.TrySetResult();
            playback.Close();
            throw;
        }
    }

    public void Pause()
    {
        lock (_lock)
        {
            if (_closed || _paused) return;
            // WasapiOut.Pause keeps the stream running on silence; Stop ends it, and Play goes on where the source is.
            _paused = true;
            _output.Stop();
        }
    }

    public void Resume()
    {
        lock (_lock)
        {
            if (_closed || !_paused) return;
            _paused = false;
            _output.Play();
        }
    }

    public void Stop() => _ended.TrySetResult();

    private void OnStopped(object? sender, StoppedEventArgs e)
    {
        if (e.Exception != null) _ended.TrySetException(e.Exception);
        else if (!_paused) _ended.TrySetResult();
    }

    private async Task CloseWhenEndedAsync()
    {
        try
        {
            await _ended.Task.ConfigureAwait(false);
        }
        finally
        {
            Close();
        }
    }

    private void Close()
    {
        lock (_lock)
        {
            if (_closed) return;
            _closed = true;
            _output.PlaybackStopped -= OnStopped;
            _output.Dispose();
        }
    }
}
