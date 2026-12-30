using System.Runtime.Versioning;
using NAudio.Wave;

namespace WonderBuild.Core.Audio.Windows;

/// <summary>
/// Plays narration files (MP3, WAV) through Windows, one at a time and without a break between them
/// (<see cref="NarrationStream"/>). For both apps: Godot's own audio keeps a stream open for as long as the app runs, which
/// keeps the PC awake (<see cref="WindowsSoundPlayback"/>).
/// </summary>
[SupportedOSPlatform("windows")]
public sealed class WindowsAudioPlayer : IAudioPlayer
{
    private readonly object _lock = new();
    private (NarrationStream Stream, WindowsSoundPlayback Playback)? _sound;
    private int _playing;
    private bool _isPaused;
    private double _volume = 1.0;

    public bool IsPlaying => Volatile.Read(ref _playing) > 0;

    public double Volume
    {
        get { lock (_lock) return _volume; }
        set
        {
            lock (_lock)
            {
                _volume = Math.Clamp(value, 0.0, 1.0);
                if (_sound is { } sound) sound.Stream.Volume = (float)_volume;
            }
        }
    }

    public async Task PlayFileAsync(string filePath, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        if (string.IsNullOrWhiteSpace(filePath) || !File.Exists(filePath)) return;

        Interlocked.Increment(ref _playing);
        try
        {
            await Task.Run(() => PlayAsync(filePath, ct), ct).ConfigureAwait(false);
        }
        finally
        {
            Interlocked.Decrement(ref _playing);
        }
    }

    private async Task PlayAsync(string filePath, CancellationToken ct)
    {
        // The reader outlives the part: the stream lets go of it before the task ends.
        using var reader = new MediaFoundationReader(filePath);
        Task ended;
        NarrationStream stream;
        lock (_lock)
        {
            ct.ThrowIfCancellationRequested();
            var part = reader.ToSampleProvider();
            if (_sound is { } open && open.Stream.TryPlay(part) is { } next) (stream, ended) = (open.Stream, next);
            else (stream, ended) = StartSound(part);
        }

        using (ct.Register(() => StopSound(stream))) await ended.ConfigureAwait(false);
    }

    private (NarrationStream, Task) StartSound(ISampleProvider part)
    {
        var stream = new NarrationStream { Volume = (float)_volume };
        var ended = stream.TryPlay(part)!;
        var playback = WindowsSoundPlayback.Start(stream.ToWaveProvider(), _isPaused);
        _sound = (stream, playback);
        // When the device goes away, the part playing fails with the reason instead of never ending.
        _ = playback.Completion.ContinueWith(
            closed => stream.Close(closed.Exception?.GetBaseException()), CancellationToken.None, TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
        return (stream, ended);
    }

    /// <summary>Stops the sound of <paramref name="stream"/>, unless a newer one has taken its place.</summary>
    private void StopSound(NarrationStream stream)
    {
        lock (_lock)
        {
            if (_sound is { } sound && ReferenceEquals(sound.Stream, stream)) StopSound();
        }
    }

    private void StopSound()
    {
        if (_sound is not { } sound) return;
        _sound = null;
        sound.Stream.Close();
        sound.Playback.Stop();
    }

    public void Pause()
    {
        lock (_lock)
        {
            _isPaused = true;
            _sound?.Playback.Pause();
        }
    }

    public void Resume()
    {
        lock (_lock)
        {
            if (_isPaused) _sound?.Stream.WakeDevice();
            _isPaused = false;
            _sound?.Playback.Resume();
        }
    }

    public void Stop()
    {
        lock (_lock)
        {
            _isPaused = false;
            StopSound();
        }
    }

    public void Dispose() => Stop();
}
