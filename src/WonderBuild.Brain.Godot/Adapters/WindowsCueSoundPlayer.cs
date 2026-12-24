using System;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using NAudio.Wave;
using WonderBuild.Core.Audio;
using WonderBuild.Core.Audio.Windows;
using WonderBuild.Core.Configuration;
using WonderBuild.Presentation.Common.Abstractions;

namespace WonderBuild.Brain.Godot.Adapters;

/// <summary>
/// Cue sounds on Windows, played through Windows itself: each opens an output stream and closes it at its end, so the PC
/// can sleep (<see cref="WindowsSoundPlayback"/>). Sounds may overlap.
/// </summary>
[SupportedOSPlatform("windows")]
public sealed class WindowsCueSoundPlayer : ICueSoundPlayer, ICueSoundPreviewer
{
    public void Play(CueSound cue) => _ = PlayAsync(cue);

    public Task PlayAsync(CueSound cue, CancellationToken cancellationToken = default)
    {
        var settings = UserSettingsManager.Instance.Current;
        return PlayAsync(settings.SoundTheme, cue, settings.GetEffectsVolumePercent(), cancellationToken);
    }

    public void Preview(CueSoundTheme theme, CueSound cue, int? volumePercent = null) =>
        _ = PlayAsync(theme, cue, volumePercent ?? UserSettingsManager.Instance.Current.GetEffectsVolumePercent(), CancellationToken.None);

    private static Task PlayAsync(CueSoundTheme theme, CueSound cue, int volumePercent, CancellationToken cancellationToken)
    {
        int volume = Math.Clamp(volumePercent, UserSettings.MinimumAudioVolumePercent, UserSettings.MaximumAudioVolumePercent);
        if (volume <= 0 && !cancellationToken.IsCancellationRequested) return Task.CompletedTask;
        return Task.Run(async () =>
        {
            try
            {
                short[] samples = CueSoundTones.Samples(theme, cue, AudioVolumeMath.PercentToLinear(volume));
                var pcm = new MemoryStream(MemoryMarshal.AsBytes(samples.AsSpan()).ToArray(), writable: false);
                var playback = WindowsSoundPlayback.Start(new RawSourceWaveStream(pcm, new WaveFormat(CueSoundTones.SampleRate, 16, 1)));
                using (cancellationToken.Register(playback.Stop)) await playback.Completion.ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                Serilog.Log.Debug(ex, "[CueSound] Could not play {Cue}.", cue);
            }
            cancellationToken.ThrowIfCancellationRequested();
        }, cancellationToken);
    }
}
