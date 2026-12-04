using System;
using System.IO;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Media;
using WonderBuild.Core.Audio;
using WonderBuild.Presentation.Abstractions;

namespace WonderBuild.Brain.Wpf.Audio;

public sealed class WpfAudioPlayer : IAudioPlayer
{
    private readonly IUiDispatcher _uiDispatcher;
    private readonly object _stateLock = new();
    private MediaPlayer? _mediaPlayer;
    private TaskCompletionSource<bool>? _currentPlaybackTcs;
    private bool _isPlaying;
    private bool _deviceAwake;
    private bool _isPaused;
    private double _volume = 1.0;

    public bool IsPlaying
    {
        get { lock (_stateLock) return _isPlaying; }
        private set { lock (_stateLock) _isPlaying = value; }
    }

    public double Volume
    {
        get { lock (_stateLock) return _volume; }
        set
        {
            double clamped = Math.Clamp(value, 0.0, 1.0);
            lock (_stateLock) _volume = clamped;
            _uiDispatcher.Invoke(() =>
            {
                if (_mediaPlayer != null && _mediaPlayer.CheckAccess())
                {
                    _mediaPlayer.Volume = clamped;
                }
            });
        }
    }

    public WpfAudioPlayer(IUiDispatcher uiDispatcher)
    {
        _uiDispatcher = uiDispatcher ?? throw new ArgumentNullException(nameof(uiDispatcher));
        // The MediaPlayer is created on the first playback (PlayFileAsync), not at startup when nothing is read aloud.
    }

    private void EnsureMediaPlayer()
    {
        _uiDispatcher.Invoke(() =>
        {
            if (_mediaPlayer == null)
            {
                _mediaPlayer = new MediaPlayer
                {
                    Volume = Volume
                };
                _mediaPlayer.MediaOpened += OnMediaOpened;
                _mediaPlayer.MediaEnded += OnMediaEnded;
                _mediaPlayer.MediaFailed += OnMediaFailed;
            }
        });
    }

    private void OnMediaOpened(object? sender, EventArgs e)
    {
        // A chunk that opens while paused stays held until Resume.
        bool paused;
        lock (_stateLock) paused = _isPaused;
        if (!paused) _mediaPlayer?.Play();
    }

    public void Pause()
    {
        lock (_stateLock) _isPaused = true;
        _uiDispatcher.Invoke(() => _mediaPlayer?.Pause());
    }

    public void Resume()
    {
        lock (_stateLock) _isPaused = false;
        _uiDispatcher.Invoke(() =>
        {
            if (_mediaPlayer?.Source != null) _mediaPlayer.Play();
        });
    }

    private void OnMediaEnded(object? sender, EventArgs e)
    {
        IsPlaying = false;
        _currentPlaybackTcs?.TrySetResult(true);
    }

    private void OnMediaFailed(object? sender, ExceptionEventArgs args)
    {
        IsPlaying = false;
        Serilog.Log.Warning("[WpfAudioPlayer] Media playback failed: {Error}", args.ErrorException?.Message);
        _currentPlaybackTcs?.TrySetException(args.ErrorException ?? new Exception("Media playback failed"));
    }

    public async Task PlayFileAsync(string filePath, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(filePath) || !File.Exists(filePath))
        {
            return;
        }

        // Wake the output device once per playback session: the warm-up is a
        // 250ms silent WAV, so running it before every chunk inserts an audible
        // pause at the start of each file.
        if (!_deviceAwake)
        {
            WakeUpAudioDevice(250);
            _deviceAwake = true;
        }
        EnsureMediaPlayer();

        var tcs = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        IsPlaying = true;

        await _uiDispatcher.InvokeAsync(() =>
        {
            _currentPlaybackTcs = tcs;
            if (_mediaPlayer != null)
            {
                _mediaPlayer.Volume = Volume;
                _mediaPlayer.Stop();
                _mediaPlayer.Open(new Uri(filePath, UriKind.Absolute));
            }
        });

        using var reg = ct.Register(() =>
        {
            _uiDispatcher.Invoke(() => _mediaPlayer?.Stop());
            IsPlaying = false;
            tcs.TrySetCanceled(ct);
        });

        try
        {
            await tcs.Task;
        }
        finally
        {
            IsPlaying = false;
            await _uiDispatcher.InvokeAsync(() =>
            {
                _mediaPlayer?.Stop();
            });
        }
    }

    public void Stop()
    {
        lock (_stateLock)
        {
            _isPlaying = false;
            _isPaused = false;
            _deviceAwake = false;
            _currentPlaybackTcs?.TrySetCanceled();
            _currentPlaybackTcs = null;
        }

        _uiDispatcher.Invoke(() =>
        {
            // At app exit the dispatcher runs this inline on the teardown thread, which cannot touch the UI-owned
            // player at all; the process is ending, so just drop it.
            if (_mediaPlayer != null && !_mediaPlayer.CheckAccess())
            {
                _mediaPlayer = null;
            }

            if (_mediaPlayer != null)
            {
                try
                {
                    _mediaPlayer.MediaOpened -= OnMediaOpened;
                    _mediaPlayer.MediaEnded -= OnMediaEnded;
                    _mediaPlayer.MediaFailed -= OnMediaFailed;
                    _mediaPlayer.Stop();
                    _mediaPlayer.Close();
                }
                catch
                {
                }
                _mediaPlayer = null;
            }
        });
    }

    private static void WakeUpAudioDevice(int durationMs = 250)
    {
        try
        {
            const int sampleRate = 22050;
            const short bitsPerSample = 16;
            const short channels = 1;

            int byteRate = sampleRate * channels * (bitsPerSample / 8);
            short blockAlign = (short)(channels * (bitsPerSample / 8));
            int subChunk2Size = (durationMs * byteRate) / 1000;
            int chunkSize = 36 + subChunk2Size;

            using var stream = new MemoryStream(44 + subChunk2Size);
            using var writer = new BinaryWriter(stream);

            writer.Write(Encoding.ASCII.GetBytes("RIFF"));
            writer.Write(chunkSize);
            writer.Write(Encoding.ASCII.GetBytes("WAVE"));

            writer.Write(Encoding.ASCII.GetBytes("fmt "));
            writer.Write(16);
            writer.Write((short)1);
            writer.Write(channels);
            writer.Write(sampleRate);
            writer.Write(byteRate);
            writer.Write(blockAlign);
            writer.Write(bitsPerSample);

            writer.Write(Encoding.ASCII.GetBytes("data"));
            writer.Write(subChunk2Size);
            writer.Write(new byte[subChunk2Size]);

            stream.Position = 0;
            using var player = new System.Media.SoundPlayer(stream);
            player.PlaySync();
        }
        catch (Exception ex)
        {
            Serilog.Log.Debug(ex, "[WpfAudioPlayer] Audio warm-up bypassed: {Message}", ex.Message);
        }
    }

    public void Dispose() => Stop();
}
