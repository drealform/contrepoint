using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Godot;
using WonderBuild.Core.Audio;

namespace WonderBuild.Brain.Godot.Adapters;

public sealed partial class GodotAudioPlayer : Node, IAudioPlayer
{
    private AudioStreamPlayer? _player;
    private TaskCompletionSource? _playback;
    private volatile bool _isPlaying;
    private bool _isPaused;
    private double _volume = 1.0;

    public bool IsPlaying => _isPlaying;

    public double Volume
    {
        get => Volatile.Read(ref _volume);
        set
        {
            Volatile.Write(ref _volume, Math.Clamp(value, 0.0, 1.0));
            RunOnMainThread(ApplyVolume);
        }
    }

    public override void _Ready()
    {
        _player = new AudioStreamPlayer();
        AddChild(_player);
        ApplyVolume();
        _player.Finished += OnPlaybackFinished;
    }

    private void ApplyVolume()
    {
        if (_player != null && GodotObject.IsInstanceValid(_player))
        {
            _player.VolumeDb = (float)AudioVolumeMath.LinearToDecibels(Volume);
        }
    }

    public async Task PlayFileAsync(string filePath, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        if (string.IsNullOrWhiteSpace(filePath) || !File.Exists(filePath))
        {
            return;
        }

        var playback = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var cancellation = ct.Register(() => RunOnMainThread(() =>
        {
            if (ReferenceEquals(_playback, playback))
            {
                StopPlayback(resetPause: true, ct);
            }
            playback.TrySetCanceled(ct);
        }));

        try
        {
            RunOnMainThread(() => StartPlayback(filePath, playback, ct));
            await playback.Task.ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            Serilog.Log.Warning(ex, "[GodotAudioPlayer] Failed to load or play audio: {Path}", filePath);
            throw;
        }
    }

    private void StartPlayback(string filePath, TaskCompletionSource playback, CancellationToken ct)
    {
        if (ct.IsCancellationRequested)
        {
            playback.TrySetCanceled(ct);
            return;
        }

        try
        {
            var player = _player;
            if (player == null || !GodotObject.IsInstanceValid(player))
            {
                throw new InvalidOperationException("The Godot audio player is not available.");
            }

            AudioStream stream = LoadAudioStream(filePath);
            ct.ThrowIfCancellationRequested();
            StopPlayback(resetPause: false);
            _playback = playback;
            player.Stream = stream;
            ApplyVolume();
            player.Play();
            player.StreamPaused = _isPaused;
            _isPlaying = true;
        }
        catch (OperationCanceledException)
        {
            // Cancelled while loading: report it as a cancellation, not as a playback failure.
            playback.TrySetCanceled(ct);
            if (ReferenceEquals(_playback, playback)) StopPlayback(resetPause: false);
        }
        catch (Exception ex)
        {
            playback.TrySetException(ex);
            if (ReferenceEquals(_playback, playback)) StopPlayback(resetPause: false);
        }
    }

    private static AudioStream LoadAudioStream(string filePath)
    {
        if (filePath.EndsWith(".mp3", StringComparison.OrdinalIgnoreCase))
        {
            return new AudioStreamMP3 { Data = File.ReadAllBytes(filePath) };
        }

        if (filePath.EndsWith(".wav", StringComparison.OrdinalIgnoreCase))
        {
            return AudioStreamWav.LoadFromFile(filePath) ?? throw new InvalidDataException($"Could not load audio from '{filePath}'.");
        }

        return ResourceLoader.Load<AudioStream>(filePath)
            ?? throw new InvalidDataException($"Could not load audio from '{filePath}'.");
    }

    public void Pause() => RunOnMainThread(() => SetPaused(true));

    public void Resume() => RunOnMainThread(() => SetPaused(false));

    public void Stop() => RunOnMainThread(() => StopPlayback(resetPause: true));

    private void SetPaused(bool paused)
    {
        _isPaused = paused;
        if (_player != null && GodotObject.IsInstanceValid(_player)) _player.StreamPaused = paused;
    }

    private void StopPlayback(bool resetPause, CancellationToken ct = default)
    {
        if (resetPause) _isPaused = false;
        if (_player != null && GodotObject.IsInstanceValid(_player))
        {
            // A paused player may not report Playing, so unpause and stop it either way.
            _player.StreamPaused = false;
            _player.Stop();
        }

        _isPlaying = false;
        _playback?.TrySetCanceled(ct);
        _playback = null;
    }

    private void OnPlaybackFinished()
    {
        _isPlaying = false;
        _playback?.TrySetResult();
        _playback = null;
    }

    private static void RunOnMainThread(Action action)
    {
        if (OS.GetMainThreadId() == OS.GetThreadCallerId()) action();
        else Callable.From(action).CallDeferred();
    }

    public override void _ExitTree() => ReleasePlayer();

    public new void Dispose() => RunOnMainThread(DisposeOnMainThread);

    private void DisposeOnMainThread()
    {
        ReleasePlayer();
        base.Dispose();
    }

    private void ReleasePlayer()
    {
        StopPlayback(resetPause: true);
        if (_player != null && GodotObject.IsInstanceValid(_player))
        {
            _player.Finished -= OnPlaybackFinished;
            _player.QueueFree();
            _player = null;
        }
    }
}
