using WonderBuild.Core.Audio;

namespace WonderBuild.Presentation.Common.Abstractions;

/// <summary>
/// Synthesised 16-bit mono PCM for each <see cref="CueSound"/> in each <see cref="CueSoundTheme"/>, shared so WPF and Godot sound the same.
/// </summary>
public static class CueSoundTones
{
    public const int SampleRate = 22_050;

    /// <summary>
    /// Silence before every cue: Bluetooth headphones drop the first few hundred ms of a new sound while they wake.
    /// </summary>
    public const int LeadInMs = 500;

    /// <summary>
    /// Trailing silence on the dictation start cue so output buffers drain and speaker echo decays before capture opens.
    /// </summary>
    public const int DictationStartTailMs = 200;

    private const double MaxPartialHz = SampleRate * 0.45;

    public static short[] Samples(CueSoundTheme theme, CueSound cue, double volumeScale = 1.0)
    {
        double clampedScale = Math.Clamp(volumeScale, 0.0, 1.0);
        CueTone tone = CueSoundThemeDefinitions.Get(theme, cue);
        int total = TotalSampleCount(tone, out int soundLimit);
        int ring = SampleRate * tone.Voice.RingMs / 1000;
        var mix = new double[total];
        int offset = LeadInSamples;
        foreach (var (hz, ms) in tone.Segments)
        {
            int count = SegmentSampleCount(ms);
            if (hz != 0)
            {
                WriteNote(mix.AsSpan(offset, Math.Min(count + ring, soundLimit - offset)), hz, tone.Volume * clampedScale, tone.Voice);
            }

            offset += count;
        }

        var samples = new short[total];
        for (int i = 0; i < total; i++)
        {
            samples[i] = (short)(Math.Clamp(mix[i], -1.0, 1.0) * short.MaxValue);
        }

        return samples;
    }

    public static TimeSpan Duration(CueSoundTheme theme, CueSound cue) =>
        TimeSpan.FromSeconds(TotalSampleCount(CueSoundThemeDefinitions.Get(theme, cue), out _) / (double)SampleRate);

    private static int LeadInSamples => SampleRate * LeadInMs / 1000;

    private static int SegmentSampleCount(int ms) => SampleRate * ms / 1000;

    /// <summary>
    /// Notes ring <see cref="CueVoice.RingMs"/> past their slot, through later notes and gaps. A cue that ends in silence
    /// (the dictation start tail) cuts the ringing where that silence starts, so the tail stays silent.
    /// </summary>
    private static int TotalSampleCount(CueTone tone, out int soundLimit)
    {
        int ring = SampleRate * tone.Voice.RingMs / 1000;
        int offset = LeadInSamples;
        int soundEnd = offset;
        int lastSoundingSlotEnd = offset;
        foreach (var (hz, ms) in tone.Segments)
        {
            int count = SegmentSampleCount(ms);
            if (hz != 0)
            {
                soundEnd = Math.Max(soundEnd, offset + count + ring);
                lastSoundingSlotEnd = offset + count;
            }

            offset += count;
        }

        bool endsInSilence = tone.Segments[^1].Hz == 0;
        soundLimit = endsInSilence ? lastSoundingSlotEnd : Math.Max(offset, soundEnd);
        return endsInSilence ? offset : soundLimit;
    }

    /// <summary>One note mixed into <paramref name="target"/>: partials of the voice under an attack/release envelope, each decaying at its own rate.</summary>
    private static void WriteNote(Span<double> target, int hz, double volume, CueVoice voice)
    {
        int count = target.Length;
        int attack = Math.Max(1, Math.Min(count / 2, SampleRate * voice.AttackMs / 1000));
        int release = Math.Max(1, Math.Min(count / 2, SampleRate * voice.ReleaseMs / 1000));
        double amplitudeSum = 0;
        foreach (var partial in voice.Partials)
        {
            amplitudeSum += partial.Amplitude;
        }

        double vibratoDepth = Math.Pow(2, voice.VibratoCents / 1200.0) - 1;
        for (int i = 0; i < count; i++)
        {
            double t = i / (double)SampleRate;
            // Phase of a pitch swinging by vibratoDepth: the integral of f(1 + d sin(2 pi v t)).
            double vibratoPhase = voice.VibratoHz == 0
                ? 0
                : vibratoDepth / voice.VibratoHz * (1 - Math.Cos(2 * Math.PI * voice.VibratoHz * t));
            double wave = 0;
            foreach (var partial in voice.Partials)
            {
                double partialHz = hz * partial.Ratio;
                if (partialHz >= MaxPartialHz)
                {
                    continue;
                }

                double decay = voice.DecayPerSecond == 0 ? 1.0 : Math.Exp(-voice.DecayPerSecond * partial.DecayScale * t);
                wave += partial.Amplitude * decay * Math.Sin(2 * Math.PI * partialHz * (t + vibratoPhase));
            }

            double envelope = Math.Min(1.0, i / (double)attack) * Math.Min(1.0, (count - 1 - i) / (double)release);
            double tremolo = voice.TremoloDepth == 0
                ? 1.0
                : 1.0 - voice.TremoloDepth * 0.5 * (1.0 - Math.Cos(2 * Math.PI * voice.TremoloHz * t));
            target[i] += wave / amplitudeSum * envelope * tremolo * volume;
        }
    }
}

/// <summary>A partial at <paramref name="Ratio"/> times the note's frequency; <paramref name="DecayScale"/> multiplies the voice's decay rate.</summary>
internal readonly record struct CuePartial(double Ratio, double Amplitude, double DecayScale = 1.0);

/// <summary>
/// An instrument: envelope, exponential decay (0 sustains), how long a note rings past its slot, and optional
/// amplitude tremolo and pitch vibrato.
/// </summary>
internal sealed record CueVoice(
    int AttackMs,
    int ReleaseMs,
    double DecayPerSecond,
    CuePartial[] Partials,
    int RingMs = 0,
    double TremoloHz = 0,
    double TremoloDepth = 0,
    double VibratoHz = 0,
    double VibratoCents = 0);

/// <summary>A cue in one theme: its voice, volume and (frequency Hz, length ms) segments; frequency 0 is silence.</summary>
internal sealed record CueTone(CueVoice Voice, double Volume, (int Hz, int Ms)[] Segments);
