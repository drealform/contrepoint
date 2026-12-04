using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using Godot;
using WonderBuild.Core.Audio;
using WonderBuild.Core.Configuration;
using WonderBuild.Presentation.Common.Abstractions;

namespace WonderBuild.Brain.Godot.Adapters;

/// <summary>Plays the synthesised <see cref="CueSoundTones"/> of the current Sound Theme through a polyphonic player on the main thread.</summary>
public sealed partial class GodotCueSoundPlayer : Node, ICueSoundPlayer, ICueSoundPreviewer
{
    private static readonly TimeSpan PlaybackTimeoutMargin = TimeSpan.FromSeconds(2);

    private readonly Dictionary<(CueSoundTheme Theme, CueSound Cue), AudioStreamWav> _cache = new();
    private readonly HashSet<AwaitedPlayback> _awaitedPlaybacks = new();
    private AudioStreamPlayer? _player;

    public override void _Ready()
    {
        _player = new AudioStreamPlayer { MaxPolyphony = 4, ProcessMode = ProcessModeEnum.Always };
        AddChild(_player);
    }

    public void Play(CueSound cue) => Preview(CurrentTheme, cue, CurrentEffectsVolumePercent);

    public void Preview(CueSoundTheme theme, CueSound cue, int? volumePercent = null)
    {
        int resolved = Math.Clamp(
            volumePercent ?? CurrentEffectsVolumePercent,
            UserSettings.MinimumAudioVolumePercent,
            UserSettings.MaximumAudioVolumePercent);
        Callable.From(() => PlayNow(theme, cue, resolved)).CallDeferred();
    }

    public Task PlayAsync(CueSound cue, CancellationToken cancellationToken = default)
    {
        if (cancellationToken.IsCancellationRequested)
        {
            return Task.FromCanceled(cancellationToken);
        }

        int volumePercent = CurrentEffectsVolumePercent;
        if (volumePercent <= 0)
        {
            return Task.CompletedTask;
        }

        var playback = new AwaitedPlayback(this, CurrentTheme, cue, volumePercent, cancellationToken);
        playback.RegisterCancellation();
        if (OS.GetThreadCallerId() == OS.GetMainThreadId())
        {
            StartAwaitedPlayback(playback);
        }
        else
        {
            Callable.From(() =>
            {
                if (IsInstanceValid(this))
                {
                    StartAwaitedPlayback(playback);
                }
                else
                {
                    playback.Complete();
                }
            }).CallDeferred();
        }

        return WaitWithSafetyTimeoutAsync(playback, cancellationToken);
    }

    public override void _ExitTree()
    {
        foreach (var playback in _awaitedPlaybacks.ToArray())
        {
            playback.CompleteOnExit();
        }
    }

    private static CueSoundTheme CurrentTheme => UserSettingsManager.Instance.Current.SoundTheme;
    private static int CurrentEffectsVolumePercent => UserSettingsManager.Instance.Current.GetEffectsVolumePercent();

    private void PlayNow(CueSoundTheme theme, CueSound cue, int volumePercent)
    {
        if (volumePercent <= 0)
        {
            return;
        }

        try
        {
            if (_player == null || !IsInstanceValid(_player))
            {
                return;
            }

            _player.VolumeDb = (float)AudioVolumeMath.PercentToDecibels(volumePercent);
            _player.Stream = GetOrCreateStream(theme, cue);
            _player.Play();
        }
        catch (Exception ex)
        {
            Serilog.Log.Debug(ex, "[CueSound] Could not play {Cue}.", cue);
        }
    }

    private AudioStreamWav GetOrCreateStream(CueSoundTheme theme, CueSound cue)
    {
        if (!_cache.TryGetValue((theme, cue), out var stream))
        {
            stream = new AudioStreamWav
            {
                Format = AudioStreamWav.FormatEnum.Format16Bits,
                MixRate = CueSoundTones.SampleRate,
                Stereo = false,
                Data = MemoryMarshal.AsBytes(CueSoundTones.Samples(theme, cue).AsSpan()).ToArray()
            };
            _cache[(theme, cue)] = stream;
        }

        return stream;
    }

    private void StartAwaitedPlayback(AwaitedPlayback playback)
    {
        if (playback.IsCompleted)
        {
            playback.DisposeOnMainThread();
            return;
        }

        if (!IsInstanceValid(this) || !IsInsideTree())
        {
            playback.FinishOnMainThread();
            return;
        }

        try
        {
            var player = new AudioStreamPlayer
            {
                Stream = GetOrCreateStream(playback.Theme, playback.Cue),
                VolumeDb = (float)AudioVolumeMath.PercentToDecibels(playback.VolumePercent),
                ProcessMode = ProcessModeEnum.Always
            };
            playback.Attach(player);
            player.Play();
            if (!player.Playing)
            {
                playback.FinishOnMainThread();
            }
        }
        catch (Exception ex)
        {
            Serilog.Log.Debug(ex, "[CueSound] Could not play {Cue}.", playback.Cue);
            playback.FinishOnMainThread();
        }
    }

    private static async Task WaitWithSafetyTimeoutAsync(
        AwaitedPlayback playback, CancellationToken cancellationToken)
    {
        TimeSpan timeout = CueSoundTones.Duration(playback.Theme, playback.Cue) + PlaybackTimeoutMargin;
        try
        {
            await playback.Task.WaitAsync(timeout, cancellationToken).ConfigureAwait(false);
        }
        catch (TimeoutException)
        {
            Serilog.Log.Debug("[CueSound] Timed out waiting for {Cue} playback.", playback.Cue);
            playback.ScheduleDispose();
        }
    }

    private sealed class AwaitedPlayback
    {
        private readonly GodotCueSoundPlayer _owner;
        private readonly CancellationToken _cancellationToken;
        private readonly TaskCompletionSource _completed = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private CancellationTokenRegistration _tokenRegistration;
        private AudioStreamPlayer? _player;

        public AwaitedPlayback(GodotCueSoundPlayer owner, CueSoundTheme theme, CueSound cue, int volumePercent, CancellationToken cancellationToken)
        {
            _owner = owner;
            Theme = theme;
            Cue = cue;
            VolumePercent = volumePercent;
            _cancellationToken = cancellationToken;
        }

        public CueSoundTheme Theme { get; }
        public CueSound Cue { get; }
        public int VolumePercent { get; }
        public Task Task => _completed.Task;
        public bool IsCompleted => _completed.Task.IsCompleted;

        public void RegisterCancellation() =>
            _tokenRegistration = _cancellationToken.Register(static state => ((AwaitedPlayback)state!).Cancel(), this);

        public void Attach(AudioStreamPlayer player)
        {
            _player = player;
            _owner._awaitedPlaybacks.Add(this);
            player.Finished += OnFinished;
            _owner.AddChild(player);
        }

        public void OnFinished() => FinishOnMainThread();

        public void FinishOnMainThread()
        {
            _completed.TrySetResult();
            DisposeOnMainThread();
        }

        public void Complete()
        {
            _completed.TrySetResult();
            _tokenRegistration.Unregister();
        }

        public void CompleteOnExit()
        {
            if (_cancellationToken.IsCancellationRequested)
            {
                _completed.TrySetCanceled(_cancellationToken);
            }
            else
            {
                _completed.TrySetResult();
            }

            DisposeOnMainThread();
        }

        public void ScheduleDispose()
        {
            Callable.From(() =>
            {
                if (GodotObject.IsInstanceValid(_owner))
                {
                    DisposeOnMainThread();
                }
                else
                {
                    _tokenRegistration.Unregister();
                }
            }).CallDeferred();
        }

        public void DisposeOnMainThread()
        {
            _owner._awaitedPlaybacks.Remove(this);
            _tokenRegistration.Unregister();
            if (_player == null)
            {
                return;
            }

            var player = _player;
            _player = null;
            if (GodotObject.IsInstanceValid(player))
            {
                player.Finished -= OnFinished;
                player.Stop();
                player.QueueFree();
            }
        }

        private void Cancel()
        {
            _completed.TrySetCanceled(_cancellationToken);
            ScheduleDispose();
        }
    }
}
