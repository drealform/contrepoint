using WonderBuild.Core.Audio;
using WonderBuild.Core.Configuration;
using WonderBuild.Presentation.Common.Abstractions;

namespace WonderBuild.Presentation.Tests.Services;

public sealed class CueSoundTonesTests
{
    public static TheoryData<CueSoundTheme> Themes()
    {
        var data = new TheoryData<CueSoundTheme>();
        foreach (CueSoundTheme theme in Enum.GetValues<CueSoundTheme>())
        {
            data.Add(theme);
        }

        return data;
    }

    [Theory]
    [MemberData(nameof(Themes))]
    public void DictationStart_EndsWithSilentTail(CueSoundTheme theme)
    {
        short[] samples = CueSoundTones.Samples(theme, CueSound.DictationStart);
        int leadInSamples = CueSoundTones.SampleRate * CueSoundTones.LeadInMs / 1000;
        int tailSamples = CueSoundTones.SampleRate * CueSoundTones.DictationStartTailMs / 1000;
        int toneLength = samples.Length - leadInSamples - tailSamples;

        Assert.True(toneLength > 0);
        Assert.Contains(samples.AsSpan(leadInSamples, toneLength).ToArray(), s => s != 0);
        Assert.All(samples.AsSpan(samples.Length - tailSamples).ToArray(), s => Assert.Equal(0, s));
    }

    [Theory]
    [MemberData(nameof(Themes))]
    public void EveryCue_IsAudibleAndDurationMatchesSampleCount(CueSoundTheme theme)
    {
        int leadInSamples = CueSoundTones.SampleRate * CueSoundTones.LeadInMs / 1000;
        foreach (CueSound cue in Enum.GetValues<CueSound>())
        {
            short[] samples = CueSoundTones.Samples(theme, cue);
            double sampleDurationMs = samples.Length * 1000.0 / CueSoundTones.SampleRate;
            Assert.InRange(Math.Abs(CueSoundTones.Duration(theme, cue).TotalMilliseconds - sampleDurationMs), 0.0, 1.0);
            Assert.All(samples.AsSpan(0, leadInSamples).ToArray(), s => Assert.Equal(0, s));
            Assert.InRange(samples.Max(s => Math.Abs((int)s)), short.MaxValue / 20, short.MaxValue);
        }
    }

    [Fact]
    public void Themes_SoundDifferentForEveryCue()
    {
        CueSoundTheme[] themes = Enum.GetValues<CueSoundTheme>();
        foreach (CueSound cue in Enum.GetValues<CueSound>())
        {
            var distinct = themes.Select(theme => CueSoundTones.Samples(theme, cue)).Distinct(SampleComparer.Instance).Count();
            Assert.Equal(themes.Length, distinct);
        }
    }

    [Fact]
    public void DefaultTheme_IsMusicaUniversalis()
    {
        Assert.Equal(CueSoundTheme.MusicaUniversalis, new UserSettings().SoundTheme);
    }

    [Fact]
    public void Samples_ScalesAmplitudeByVolumeScale_AndZeroMutes()
    {
        short[] full = CueSoundTones.Samples(CueSoundTheme.MusicaUniversalis, CueSound.CodingDone, 1.0);
        short[] half = CueSoundTones.Samples(CueSoundTheme.MusicaUniversalis, CueSound.CodingDone, 0.5);
        short[] muted = CueSoundTones.Samples(CueSoundTheme.MusicaUniversalis, CueSound.CodingDone, 0.0);

        Assert.All(muted, s => Assert.Equal(0, s));
        int fullPeak = full.Max(s => Math.Abs((int)s));
        int halfPeak = half.Max(s => Math.Abs((int)s));
        Assert.InRange(halfPeak, (int)(fullPeak * 0.45), (int)(fullPeak * 0.55));
    }

    private sealed class SampleComparer : IEqualityComparer<short[]>
    {
        public static readonly SampleComparer Instance = new();

        public bool Equals(short[]? x, short[]? y) => x.AsSpan().SequenceEqual(y);

        public int GetHashCode(short[] obj) => obj.Length;
    }
}
