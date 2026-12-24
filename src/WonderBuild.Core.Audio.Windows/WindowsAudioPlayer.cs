using System.Runtime.Versioning;
using NAudio.Wave;
using NAudio.Wave.SampleProviders;

namespace WonderBuild.Core.Audio.Windows;

/// <summary>
/// Plays narration files (MP3) through Windows, one at a time. For the Godot app on Windows: Godot's own audio keeps a
/// stream open for as long as the app runs, which keeps the PC awake (<see cref="WindowsSoundPlayback"/>).
/// </summary>
[SupportedOSPlatform("windows")]
public sealed class WindowsAudioPlayer : IAudioPlayer
{
    // The device sleeps between readings and would swallow the first word: the first file after a stop starts later.
    private static readonly TimeSpan WakeUp = TimeSpan.FromMilliseconds(250);

    private readonly object _lock = new();
    private Playing? _current;
    private bool _isPaused;
    private bool _deviceAwake;
    private double _volume = 1.0;

    private sealed record Playing(CancellationTokenSource Stopped)
    {
        public WindowsSoundPlayback? Playback { get; set; }
        public VolumeSampleProvider? Volume { get; set; }
    }

    public bool IsPlaying
    {
        get { lock (_lock) return _current != null; }
    }

    public double Volume
    {
        get { lock (_lock) return _volume; }
        set
        {
            lock (_lock)
            {
                _volume = Math.Clamp(value, 0.0, 1.0);
                if (_current?.Volume is { } playing) playing.Volume = (float)_volume;
            }
        }
    }

    public async Task PlayFileAsync(string filePath, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        if (string.IsNullOrWhiteSpace(filePath) || !File.Exists(filePath)) return;

        using var stopped = CancellationTokenSource.CreateLinkedTokenSource(ct);
        var playing = new Playing(stopped);
        lock (_lock)
        {
            _current?.Stopped.Cancel();
            _current = playing;
        }

        try
        {
            await Task.Run(() => PlayAsync(playing, filePath, stopped.Token), stopped.Token).ConfigureAwait(false);
        }
        finally
        {
            lock (_lock)
            {
                if (ReferenceEquals(_current, playing)) _current = null;
            }
        }
        ct.ThrowIfCancellationRequested();
    }

    private async Task PlayAsync(Playing playing, string filePath, CancellationToken stopped)
    {
        using var reader = new MediaFoundationReader(filePath);
        WindowsSoundPlayback playback;
        lock (_lock)
        {
            stopped.ThrowIfCancellationRequested();
            var volume = new VolumeSampleProvider(reader.ToSampleProvider()) { Volume = (float)_volume };
            var source = new OffsetSampleProvider(volume) { DelayBy = _deviceAwake ? TimeSpan.Zero : WakeUp };
            playback = WindowsSoundPlayback.Start(source.ToWaveProvider(), _isPaused);
            _deviceAwake = true;
            playing.Volume = volume;
            playing.Playback = playback;
        }

        // The reader outlives the playback, which reads from it on its own thread until it has closed.
        using (stopped.Register(playback.Stop)) await playback.Completion.ConfigureAwait(false);
        stopped.ThrowIfCancellationRequested();
    }

    public void Pause()
    {
        lock (_lock)
        {
            _isPaused = true;
            _current?.Playback?.Pause();
        }
    }

    public void Resume()
    {
        lock (_lock)
        {
            _isPaused = false;
            _current?.Playback?.Resume();
        }
    }

    public void Stop()
    {
        lock (_lock)
        {
            _isPaused = false;
            _deviceAwake = false;
            _current?.Stopped.Cancel();
            _current = null;
        }
    }

    public void Dispose() => Stop();
}
