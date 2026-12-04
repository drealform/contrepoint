using WonderBuild.Core.Audio;
using WonderBuild.Presentation.Services.Audio;
using WonderBuild.Presentation.Services.Audio.EdgeReadAloud;
using WonderBuild.Tests.Shared;

namespace WonderBuild.Presentation.Tests;

public sealed class EdgeNeuralNarratorProviderTests
{
    [Fact]
    public void SplitIntoChunks_RespectsParagraphsAndMaxLength()
    {
        string text = "First sentence here. Second sentence here!\n\nThird paragraph with more text.";
        var chunks = EdgeNeuralNarratorProvider.SplitIntoChunks(text, 30).ToList();

        Assert.True(chunks.Count >= 3);
        Assert.All(chunks, c => Assert.True(c.Length <= 30));
    }

    [Fact]
    public void VolumePercent_ClampsAndUpdatesAudioPlayerLinearVolume()
    {
        var player = new FakeAudioPlayer();
        using var provider = new EdgeNeuralNarratorProvider(new ImmediateUiDispatcher(), player);

        Assert.Equal(1.0, player.Volume, precision: 6);

        provider.VolumePercent = 35;
        Assert.Equal(35, provider.VolumePercent);
        Assert.Equal(0.35, player.Volume, precision: 6);

        provider.VolumePercent = -20;
        Assert.Equal(0, provider.VolumePercent);
        Assert.Equal(0.0, player.Volume, precision: 6);

        provider.VolumePercent = 150;
        Assert.Equal(100, provider.VolumePercent);
        Assert.Equal(1.0, player.Volume, precision: 6);
    }

    private static EdgeReadAloudException Busy(TimeSpan? retryAfter = null) =>
        new("The speech service refused the connection (HTTP 429).", 429, null, null, retryAfter);

    [Fact]
    public void RetryDelay_BusyServiceWaitsOneTwoFourSecondsThenGivesUp()
    {
        Assert.Equal(TimeSpan.FromSeconds(1), EdgeNeuralNarratorProvider.RetryDelay(Busy(), 1, TimeSpan.Zero, jitter: 0));
        Assert.Equal(TimeSpan.FromSeconds(2), EdgeNeuralNarratorProvider.RetryDelay(Busy(), 2, TimeSpan.FromSeconds(1), jitter: 0));
        Assert.Equal(TimeSpan.FromSeconds(4), EdgeNeuralNarratorProvider.RetryDelay(Busy(), 3, TimeSpan.FromSeconds(3), jitter: 0));
        Assert.Null(EdgeNeuralNarratorProvider.RetryDelay(Busy(), 4, TimeSpan.FromSeconds(7), jitter: 0));
    }

    [Fact]
    public void RetryDelay_BusyServiceWaitsStayUnderTheBudgetEvenWithFullJitter()
    {
        var waited = TimeSpan.Zero;
        for (int attempt = 1; EdgeNeuralNarratorProvider.RetryDelay(Busy(), attempt, waited, jitter: 1) is TimeSpan delay; attempt++)
            waited += delay;

        Assert.Equal(TimeSpan.FromSeconds(8.5), waited);
        Assert.True(waited < EdgeNeuralNarratorProvider.RateLimitWaitBudget);
    }

    [Fact]
    public void RetryDelay_FollowsRetryAfterOnlyWithinTheBudget()
    {
        Assert.Equal(TimeSpan.FromSeconds(3), EdgeNeuralNarratorProvider.RetryDelay(Busy(TimeSpan.FromSeconds(3)), 1, TimeSpan.Zero, jitter: 0));
        Assert.Null(EdgeNeuralNarratorProvider.RetryDelay(Busy(TimeSpan.FromSeconds(12)), 1, TimeSpan.Zero, jitter: 0));
        Assert.Null(EdgeNeuralNarratorProvider.RetryDelay(Busy(TimeSpan.FromSeconds(4)), 2, TimeSpan.FromSeconds(7), jitter: 0));
    }

    [Fact]
    public void RetryDelay_OtherFailuresWaitOneAndTwoSecondsAndInvalidSettingsNotAtAll()
    {
        var error = new EdgeReadAloudException("The speech service finished without sending audio.");

        Assert.Equal(TimeSpan.FromSeconds(1), EdgeNeuralNarratorProvider.RetryDelay(error, 1, TimeSpan.Zero, jitter: 0));
        Assert.Equal(TimeSpan.FromSeconds(2), EdgeNeuralNarratorProvider.RetryDelay(error, 2, TimeSpan.FromSeconds(1), jitter: 0));
        Assert.Null(EdgeNeuralNarratorProvider.RetryDelay(error, 3, TimeSpan.FromSeconds(3), jitter: 0));
        Assert.Null(EdgeNeuralNarratorProvider.RetryDelay(new ArgumentException("Rate"), 1, TimeSpan.Zero, jitter: 0));
    }

    [Fact]
    public async Task SpeakAsync_BusyServiceThreeTimesStillPlaysTheChunkAndSaysWhy()
    {
        var player = new FakeAudioPlayer();
        var waits = new List<TimeSpan>();
        int calls = 0;
        using var provider = new EdgeNeuralNarratorProvider(new ImmediateUiDispatcher(), player,
            async (request, output, ct) =>
            {
                if (++calls <= 3) throw Busy();
                await output.WriteAsync(new byte[] { 1, 2, 3 }, ct);
            },
            (delay, ct) => { waits.Add(delay); return Task.CompletedTask; });
        var statuses = new List<string>();
        provider.StatusChanged += (_, status) => statuses.Add(status);

        await provider.SpeakAsync("Hello there.");

        Assert.Equal(4, calls);
        Assert.Single(player.Played);
        Assert.Equal(3, waits.Count);
        Assert.True(waits.Aggregate(TimeSpan.Zero, (sum, wait) => sum + wait) < EdgeNeuralNarratorProvider.RateLimitWaitBudget);
        Assert.Contains(statuses, s => s.StartsWith("Speech service busy, retrying in", StringComparison.Ordinal));
        Assert.Equal("Playback finished.", statuses[^1]);
    }

    [Fact]
    public async Task SpeakAsync_ChunkThatStaysBusyIsSkippedWithAStatusAndTheRestPlays()
    {
        var player = new FakeAudioPlayer();
        var waits = new List<TimeSpan>();
        string first = "First. " + new string('a', 1500);
        string second = "Second. " + new string('b', 1500);
        using var provider = new EdgeNeuralNarratorProvider(new ImmediateUiDispatcher(), player,
            async (request, output, ct) =>
            {
                if (request.Text.StartsWith("First", StringComparison.Ordinal)) throw Busy();
                await output.WriteAsync(new byte[] { 7 }, ct);
            },
            (delay, ct) => { waits.Add(delay); return Task.CompletedTask; });
        var statuses = new List<string>();
        provider.StatusChanged += (_, status) => statuses.Add(status);

        await provider.SpeakAsync(first + "\n\n" + second);

        Assert.Single(player.Played);
        Assert.True(waits.Aggregate(TimeSpan.Zero, (sum, wait) => sum + wait) < EdgeNeuralNarratorProvider.RateLimitWaitBudget);
        Assert.Contains("Skipped part 1 of 2: speech service busy.", statuses);
        Assert.Equal("Playback finished; part 1 of 2 was skipped (speech service unavailable).", statuses[^1]);
    }

    [Fact]
    public void RetryAfter_IsReadAsSecondsOrAnHttpDate()
    {
        var now = new DateTimeOffset(2026, 11, 26, 12, 0, 0, TimeSpan.Zero);

        Assert.Equal(TimeSpan.FromSeconds(5), EdgeReadAloudClient.ParseRetryAfter("5", now));
        Assert.Equal(TimeSpan.FromSeconds(30), EdgeReadAloudClient.ParseRetryAfter("Thu, 26 Nov 2026 12:00:30 GMT", now));
        Assert.Null(EdgeReadAloudClient.ParseRetryAfter(null, now));
        Assert.Null(EdgeReadAloudClient.ParseRetryAfter("soon", now));
    }

    private sealed class FakeAudioPlayer : IAudioPlayer
    {
        public List<byte[]> Played { get; } = [];
        public bool IsPlaying => false;
        public double Volume { get; set; }
        public Task PlayFileAsync(string filePath, CancellationToken ct = default)
        {
            Played.Add(File.ReadAllBytes(filePath));
            return Task.CompletedTask;
        }
        public void Pause() { }
        public void Resume() { }
        public void Stop() { }
        public void Dispose() { }
    }
}
