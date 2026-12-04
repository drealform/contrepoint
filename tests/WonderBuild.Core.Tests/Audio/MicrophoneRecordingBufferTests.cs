using WonderBuild.Core.Audio;

namespace WonderBuild.Core.Tests.Audio;

public sealed class MicrophoneRecordingBufferTests
{
    [Fact]
    public void AppendSample_SpeechThenSilenceTimeout_TrimsTrailingSilenceAndCompletes()
    {
        const int sampleRate = 100;
        var buffer = new MicrophoneRecordingBuffer(sampleRate);
        int speechSamples = sampleRate; // 1 second of speech
        for (int i = 0; i < speechSamples; i++)
        {
            Assert.True(buffer.AppendSample(0.1f));
        }

        int silenceSamples = sampleRate * MicrophoneRecordingBuffer.SilenceTimeoutSeconds;
        for (int i = 0; i < silenceSamples - 1; i++)
        {
            Assert.True(buffer.AppendSample(0f));
        }

        Assert.False(buffer.AppendSample(0f));
        Assert.True(buffer.Completed.IsCompleted);
        Assert.Equal(speechSamples, buffer.Samples.Length);
        Assert.All(buffer.Samples.ToArray(), s => Assert.Equal(0.1f, s));
    }

    [Fact]
    public void AppendSample_OnlySilence_TrimsToEmptyAndCompletes()
    {
        const int sampleRate = 100;
        var buffer = new MicrophoneRecordingBuffer(sampleRate);
        int silenceSamples = sampleRate * MicrophoneRecordingBuffer.SilenceTimeoutSeconds;

        for (int i = 0; i < silenceSamples - 1; i++)
        {
            Assert.True(buffer.AppendSample(0f));
        }

        Assert.False(buffer.AppendSample(0f));
        Assert.True(buffer.Completed.IsCompleted);
        Assert.True(buffer.Samples.IsEmpty);
    }

    [Fact]
    public void AppendSample_ExceedsMaximumDuration_CompletesAtCapacity()
    {
        const int sampleRate = 50;
        const int maxSamples = sampleRate * 120;
        var buffer = new MicrophoneRecordingBuffer(sampleRate);

        for (int i = 0; i < maxSamples - 1; i++)
        {
            Assert.True(buffer.AppendSample(0.2f));
        }

        Assert.False(buffer.AppendSample(0.2f));
        Assert.False(buffer.AppendSample(0.2f));
        Assert.True(buffer.Completed.IsCompleted);
        Assert.Equal(maxSamples, buffer.Samples.Length);
    }

    [Fact]
    public void Append_Pcm16_ScalesToNormalizedFloats()
    {
        var buffer = new MicrophoneRecordingBuffer(100);
        ReadOnlySpan<short> pcm = [short.MaxValue, 0, short.MinValue];

        buffer.Append(pcm);

        var samples = buffer.Samples.Span;
        Assert.Equal(3, samples.Length);
        Assert.Equal(short.MaxValue / 32768f, samples[0]);
        Assert.Equal(0f, samples[1]);
        Assert.Equal(-1f, samples[2]);
    }

    [Fact]
    public void Constructor_SampleRateBelowMinimum_ThrowsArgumentOutOfRange()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new MicrophoneRecordingBuffer(49));
    }
}
