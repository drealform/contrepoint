using System;
using System.Collections.Generic;
using System.IO;
using System.Media;
using System.Text;
using WonderBuild.Core.Audio;
using WonderBuild.Core.Configuration;
using WonderBuild.Presentation.Common.Abstractions;

namespace WonderBuild.Brain.Wpf.Audio;

/// <summary>
/// Plays the synthesised <see cref="CueSoundTones"/> (no audio files) of the current Sound Theme as in-memory WAVs.
/// </summary>
public sealed class WpfCueSoundPlayer : ICueSoundPlayer, ICueSoundPreviewer
{
    private readonly Dictionary<(CueSoundTheme Theme, CueSound Cue), byte[]> _cache = new();
    private readonly object _lock = new();
    private int _cachedVolumePercent = -1;

    public void Play(CueSound cue) => PlayInTheme(
        UserSettingsManager.Instance.Current.SoundTheme,
        cue,
        UserSettingsManager.Instance.Current.GetEffectsVolumePercent());

    public void Preview(CueSoundTheme theme, CueSound cue, int? volumePercent = null) => PlayInTheme(
        theme,
        cue,
        volumePercent ?? UserSettingsManager.Instance.Current.GetEffectsVolumePercent());

    private void PlayInTheme(CueSoundTheme theme, CueSound cue, int volumePercent)
    {
        int clamped = Math.Clamp(volumePercent, UserSettings.MinimumAudioVolumePercent, UserSettings.MaximumAudioVolumePercent);
        if (clamped <= 0) return;

        try
        {
            byte[] wav = GetOrCreateWav(theme, cue, clamped);
            var player = new SoundPlayer(new MemoryStream(wav, writable: false));
            player.Play();
        }
        catch (Exception ex)
        {
            Serilog.Log.Debug(ex, "[CueSound] Could not play {Cue}.", cue);
        }
    }

    public Task PlayAsync(CueSound cue, CancellationToken cancellationToken = default)
    {
        if (cancellationToken.IsCancellationRequested)
        {
            return Task.FromCanceled(cancellationToken);
        }

        return Task.Run(() => PlaySync(cue, cancellationToken), cancellationToken)
            .WaitAsync(cancellationToken);
    }

    private void PlaySync(CueSound cue, CancellationToken cancellationToken)
    {
        if (cancellationToken.IsCancellationRequested)
        {
            return;
        }

        int volumePercent = UserSettingsManager.Instance.Current.GetEffectsVolumePercent();
        if (volumePercent <= 0)
        {
            return;
        }

        try
        {
            byte[] wav = GetOrCreateWav(UserSettingsManager.Instance.Current.SoundTheme, cue, volumePercent);
            using var stream = new MemoryStream(wav, writable: false);
            using var player = new SoundPlayer(stream);
            player.Load();
            using var stopOnCancel = cancellationToken.Register(() => StopQuietly(player));
            if (cancellationToken.IsCancellationRequested)
            {
                return;
            }

            player.PlaySync();
        }
        catch (Exception ex) when (!cancellationToken.IsCancellationRequested)
        {
            Serilog.Log.Debug(ex, "[CueSound] Could not play {Cue}.", cue);
        }
        catch (Exception)
        {
            // Ignored when cancelled.
        }
    }

    private static void StopQuietly(SoundPlayer player)
    {
        try
        {
            player.Stop();
        }
        catch (Exception ex)
        {
            Serilog.Log.Debug(ex, "[CueSound] Could not stop cue playback.");
        }
    }

    private byte[] GetOrCreateWav(CueSoundTheme theme, CueSound cue, int volumePercent)
    {
        int clamped = Math.Clamp(volumePercent, UserSettings.MinimumAudioVolumePercent, UserSettings.MaximumAudioVolumePercent);
        var key = (theme, cue);
        lock (_lock)
        {
            if (_cachedVolumePercent != clamped)
            {
                _cache.Clear();
                _cachedVolumePercent = clamped;
            }

            if (!_cache.TryGetValue(key, out var wav))
            {
                wav = ToWav(CueSoundTones.Samples(theme, cue, AudioVolumeMath.PercentToLinear(clamped)));
                _cache[key] = wav;
            }

            return wav;
        }
    }

    private static byte[] ToWav(short[] samples)
    {
        const int sampleRate = CueSoundTones.SampleRate;
        using var stream = new MemoryStream();
        using var writer = new BinaryWriter(stream, Encoding.ASCII);
        int dataBytes = samples.Length * 2;
        writer.Write(Encoding.ASCII.GetBytes("RIFF"));
        writer.Write(36 + dataBytes);
        writer.Write(Encoding.ASCII.GetBytes("WAVE"));
        writer.Write(Encoding.ASCII.GetBytes("fmt "));
        writer.Write(16);
        writer.Write((short)1);
        writer.Write((short)1);
        writer.Write(sampleRate);
        writer.Write(sampleRate * 2);
        writer.Write((short)2);
        writer.Write((short)16);
        writer.Write(Encoding.ASCII.GetBytes("data"));
        writer.Write(dataBytes);
        foreach (short s in samples) writer.Write(s);
        writer.Flush();
        return stream.ToArray();
    }
}
