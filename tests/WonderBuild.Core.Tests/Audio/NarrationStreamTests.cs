using NAudio.Wave;
using WonderBuild.Core.Audio.Windows;

namespace WonderBuild.Core.Tests.Audio;

/// <summary>The sound a reading is played as, without a device: the parts, and the silence around them.</summary>
public sealed class NarrationStreamTests
{
    private const int SamplesPerSecond = 48_000 * 2;

    [Fact]
    public void TheDeviceIsWokenOnce_AndTheNextPartGoesOnInTheSameSound()
    {
        var stream = new NarrationStream();
        var first = stream.TryPlay(new Tone(seconds: 0.5))!;
        var heard = Read(stream, 1.0);

        Assert.All(heard[..Samples(NarrationStream.WakeUp)], sample => Assert.Equal(0, sample));
        Assert.Equal(Samples(TimeSpan.FromSeconds(0.5)), heard.Count(sample => sample != 0));
        Assert.True(first.IsCompletedSuccessfully);

        Assert.NotNull(stream.TryPlay(new Tone(seconds: 0.5)));
        Assert.NotEqual(0, Read(stream, 0.1)[0]); // at once: nothing new is opened
    }

    [Fact]
    public void APart_EndsOnlyWhenItsLastWordsAreOut()
    {
        var stream = new NarrationStream();
        var part = stream.TryPlay(new Tone(seconds: 0.5))!;

        Read(stream, 0.25 + 0.5 + 0.05);
        Assert.False(part.IsCompleted);
        Read(stream, 0.1);
        Assert.True(part.IsCompleted);
    }

    [Fact]
    public void WithoutANextPart_TheSoundEnds()
    {
        var stream = new NarrationStream();
        stream.TryPlay(new Tone(seconds: 0.1));

        var heard = Read(stream, 60);

        Assert.InRange(heard.Length, SamplesPerSecond * 2, SamplesPerSecond * 3);
        Assert.Null(stream.TryPlay(new Tone(seconds: 0.1)));
    }

    [Fact]
    public void AfterAPause_TheDeviceIsWokenAgain_AndNoWordIsLost()
    {
        var stream = new NarrationStream();
        stream.TryPlay(new Tone(seconds: 0.5));
        int before = Read(stream, 0.45).Count(sample => sample != 0);

        stream.WakeDevice();
        var heard = Read(stream, 1.0);

        Assert.All(heard[..Samples(NarrationStream.WakeUp)], sample => Assert.Equal(0, sample));
        Assert.Equal(Samples(TimeSpan.FromSeconds(0.5)), before + heard.Count(sample => sample != 0));
    }

    [Fact]
    public void Closed_ThePartIsCancelled_OrFailsWithTheReason()
    {
        var stopped = new NarrationStream();
        var part = stopped.TryPlay(new Tone(seconds: 1))!;
        stopped.Close();
        Assert.True(part.IsCanceled);
        Assert.Empty(Read(stopped, 1));

        var unplugged = new NarrationStream();
        part = unplugged.TryPlay(new Tone(seconds: 1))!;
        unplugged.Close(new IOException("gone"));
        Assert.Equal("gone", part.Exception!.InnerException!.Message);
    }

    [Fact]
    public void AMonoPartAtAnotherRate_KeepsItsLength()
    {
        var stream = new NarrationStream { Volume = 0.5f };
        stream.TryPlay(new Tone(seconds: 1, rate: 24_000, channels: 1));

        var heard = Read(stream, 2);

        Assert.InRange(heard.Count(sample => sample != 0), SamplesPerSecond * 0.98, SamplesPerSecond * 1.02);
        Assert.Equal(0.25f, heard[Samples(NarrationStream.WakeUp) + SamplesPerSecond / 2], 0.02f);
    }

    private static int Samples(TimeSpan time) => (int)(time.TotalSeconds * SamplesPerSecond);

    /// <summary>What a device would get, in its usual small bites.</summary>
    private static float[] Read(NarrationStream stream, double seconds)
    {
        var heard = new List<float>();
        var buffer = new float[960];
        int wanted = (int)(seconds * SamplesPerSecond);
        while (heard.Count < wanted)
        {
            int read = stream.Read(buffer, 0, Math.Min(buffer.Length, wanted - heard.Count));
            if (read == 0) break;
            heard.AddRange(buffer[..read]);
        }
        return heard.ToArray();
    }

    private sealed class Tone(double seconds, int rate = 48_000, int channels = 2) : ISampleProvider
    {
        private int _left = (int)(seconds * rate) * channels;

        public WaveFormat WaveFormat { get; } = WaveFormat.CreateIeeeFloatWaveFormat(rate, channels);

        public int Read(float[] buffer, int offset, int count)
        {
            int read = Math.Min(count, _left);
            Array.Fill(buffer, 0.5f, offset, read);
            _left -= read;
            return read;
        }
    }
}
