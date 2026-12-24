using System.Runtime.CompilerServices;
using System.Text.RegularExpressions;
using WonderBuild.Core.Llm;
using WonderBuild.Core.Llm.Transport;

namespace WonderBuild.Core.Orchestration.Tests.Llm;

/// <summary>
/// Only chunks that carry model output count as the stream's first chunk: a handshake log (Gemini's "[HTTP 200 OK]")
/// or a usage report (Claude's last chunk) must not disarm the stall timer, set TTFT, or make the attempt succeed.
/// </summary>
public sealed class LlmTransportDispatcherContentChunkTests
{
    private static readonly IReadOnlyList<LlmChatMessage> Question = new[] { new LlmChatMessage(LlmRole.User, "Hello") };

    private static ModelProviderConfig Profile(TimeSpan? stall = null, TimeProvider? clock = null) => new()
    {
        ProfileName = "Chunked",
        ProviderId = "chunked",
        ModelName = "chunked-model",
        UseStreaming = true,
        SupportsForcedToolChoice = false,
        StallTimeoutOverride = stall,
        StallClock = clock,
    };

    private static LlmStreamChunk HandshakeLog() => new(null, null, LogMessage: "[HTTP 200 OK] Handshake established.");

    [Fact]
    public async Task HandshakeLogThenSilence_FiresTheStallTimeout()
    {
        var client = new ChunkClient(HandshakeLog(), ChunkClient.Wait(TimeSpan.FromSeconds(5)));

        var (attempt, progress) = await RunAsync(client, Profile(TimeSpan.FromMilliseconds(150)));

        Assert.False(attempt.Succeeded);
        Assert.IsType<LlmStallTimeoutException>(attempt.LastError);
        Assert.Contains(progress, p => p.LogMessage?.Contains("[HTTP 200 OK]") == true); // still forwarded
    }

    [Fact]
    public async Task HandshakeLogThenEndOfStream_DoesNotSucceed()
    {
        var client = new ChunkClient(HandshakeLog());

        var (attempt, progress) = await RunAsync(client, Profile());

        Assert.False(attempt.Succeeded);
        Assert.IsType<InvalidOperationException>(attempt.LastError);
        Assert.Contains(progress, p => p.LogMessage?.Contains("[HTTP 200 OK]") == true);
    }

    [Fact]
    public async Task UsageOnlyStream_DoesNotSucceed_ButForwardsTheUsage()
    {
        var usage = new TokenUsageInfo(1234, 0, 1234, 0);
        var client = new ChunkClient(new LlmStreamChunk(null, usage));

        var (attempt, progress) = await RunAsync(client, Profile());

        Assert.False(attempt.Succeeded);
        Assert.IsType<InvalidOperationException>(attempt.LastError);
        // Forwarded with the call's id, so a final usage passed on again at completion is counted once.
        Assert.Contains(progress, p => p.Usage is { CallId: { Length: > 0 } } forwarded && forwarded with { CallId = null } == usage);
    }

    [Fact]
    public async Task TextStream_Succeeds_WithTtftTakenAtTheFirstTextChunk()
    {
        var client = new ChunkClient(
            HandshakeLog(),
            ChunkClient.Wait(TimeSpan.FromMilliseconds(250)),
            new LlmStreamChunk("hello "),
            new LlmStreamChunk("world"));

        var (attempt, progress) = await RunAsync(client, Profile(TimeSpan.FromSeconds(30)));

        Assert.True(attempt.Succeeded);
        Assert.Null(attempt.LastError);
        Assert.Equal("hello world", attempt.Content);

        var firstText = Assert.Single(progress, p => p.Chunk == "hello ");
        var match = Regex.Match(firstText.LogMessage ?? string.Empty, @"First token received \(TTFT: (\d+)ms\)");
        Assert.True(match.Success, $"No first-token log on the first text chunk: '{firstText.LogMessage}'");
        Assert.True(long.Parse(match.Groups[1].Value) >= 200, $"TTFT {match.Groups[1].Value}ms was taken before the first text chunk.");
        Assert.Single(progress, p => p.LogMessage?.Contains("First token received") == true);
    }

    [Fact]
    public async Task PlainTextStream_IsUnchanged()
    {
        var client = new ChunkClient(new LlmStreamChunk("hello "), new LlmStreamChunk("world"), new LlmStreamChunk(null, new TokenUsageInfo(10, 2, 12, 0)));

        var (attempt, progress) = await RunAsync(client, Profile(TimeSpan.FromSeconds(30)));

        Assert.True(attempt.Succeeded);
        Assert.Equal("hello world", attempt.Content);
        var first = Assert.Single(progress, p => p.LogMessage?.Contains("First token received") == true);
        Assert.Equal("hello ", first.Chunk);
    }

    [Fact]
    public async Task ReasoningChunk_DisarmsTheStallTimer()
    {
        // The stall clock moves only after the reasoning chunk was taken, and then well past the timeout: the timer must
        // have been disarmed by then. However slow the runner, it cannot fire before the first chunk.
        var clock = new ManualTimeProvider();
        var client = new ChunkClient(
            new LlmStreamChunk("thinking...", IsReasoning: true),
            ChunkClient.Run(() => clock.Advance(TimeSpan.FromSeconds(1))),
            new LlmStreamChunk("answer"));

        var (attempt, _) = await RunAsync(client, Profile(TimeSpan.FromMilliseconds(150), clock));

        Assert.True(attempt.Succeeded);
        Assert.Equal("answer", attempt.Content);
    }

    [Fact]
    public async Task ReasoningOnlyStream_DoesNotSucceed()
    {
        var client = new ChunkClient(
            new LlmStreamChunk("thinking...", IsReasoning: true),
            new LlmStreamChunk("still thinking", IsReasoning: true),
            new LlmStreamChunk(null, new TokenUsageInfo(10, 40, 50, 0)));

        var (attempt, progress) = await RunAsync(client, Profile(TimeSpan.FromSeconds(30)));

        Assert.False(attempt.Succeeded);
        var error = Assert.IsType<InvalidOperationException>(attempt.LastError);
        Assert.Contains("reasoning only", error.Message);
        Assert.Equal(string.Empty, attempt.Content);
        // The reasoning still counted as the first token and was forwarded as progress.
        Assert.Single(progress, p => p.LogMessage?.Contains("First token received") == true);
        Assert.Contains(progress, p => p.IsReasoningChunk && p.Chunk == "thinking...");
    }

    [Fact]
    public async Task ReasoningThenReplacementAnswer_Succeeds()
    {
        var client = new ChunkClient(
            new LlmStreamChunk("thinking...", IsReasoning: true),
            new LlmStreamChunk(null, ReplacementContent: "final answer"));

        var (attempt, _) = await RunAsync(client, Profile(TimeSpan.FromSeconds(30)));

        Assert.True(attempt.Succeeded);
        Assert.Equal("final answer", attempt.Content);
    }

    [Theory]
    [InlineData("text", false, null, true)]
    [InlineData("thinking", true, null, false)]
    [InlineData("thinking", true, "final answer", true)]
    [InlineData(null, false, "final answer", true)]
    [InlineData("", false, null, false)]
    [InlineData(null, false, null, false)]
    public void IsAnswer_CountsOnlyNonReasoningOutput(string? text, bool reasoning, string? replacement, bool expected)
    {
        var chunk = new LlmStreamChunk(text, null, IsReasoning: reasoning, ReplacementContent: replacement);

        Assert.Equal(expected, LlmTransportDispatcher.IsAnswer(chunk));
    }

    [Theory]
    [InlineData("text", null, true)]
    [InlineData(null, "final answer", true)]
    [InlineData("", null, false)]
    [InlineData(null, null, false)]
    public void IsContent_CountsOnlyChunksWithOutput(string? text, string? replacement, bool expected)
    {
        var chunk = new LlmStreamChunk(text, new TokenUsageInfo(1, 1, 2, 0), LogMessage: "log", ReplacementContent: replacement);

        Assert.Equal(expected, LlmTransportDispatcher.IsContent(chunk));
    }

    [Fact]
    public async Task NonStreamingEmptyAnswer_FailsSoFailoverCanTakeOver()
    {
        var profile = Profile(TimeSpan.FromSeconds(30)) with { UseStreaming = false };
        var client = new NonStreamingClient(string.Empty);

        var (attempt, _) = await RunAsync(client, profile);

        Assert.False(attempt.Succeeded);
        var error = Assert.IsType<InvalidOperationException>(attempt.LastError);
        Assert.Contains("empty non-streaming", error.Message);
    }

    [Fact]
    public async Task NonStreamingAnswer_Succeeds()
    {
        var profile = Profile(TimeSpan.FromSeconds(30)) with { UseStreaming = false };
        var client = new NonStreamingClient("complete answer");

        var (attempt, _) = await RunAsync(client, profile);

        Assert.True(attempt.Succeeded);
        Assert.Equal("complete answer", attempt.Content);
    }

    [Theory]
    [InlineData("length")]
    [InlineData("max_tokens")]
    [InlineData("MAX_TOKENS")]
    public async Task StreamCutAtTheOutputLimit_SucceedsAndSaysSoOnTheResultAndTheClosingProgress(string stopReason)
    {
        var client = new ChunkClient(
            new LlmStreamChunk("half an ans"),
            new LlmStreamChunk(null, LogMessage: "[OUTPUT LIMIT] cut", StopReason: stopReason),
            new LlmStreamChunk(null, new TokenUsageInfo(10, 4, 14, 0)));

        var (attempt, progress) = await RunAsync(client, Profile(TimeSpan.FromSeconds(30)));

        Assert.True(attempt.Succeeded);
        Assert.Equal("half an ans", attempt.Content); // the cut answer is handed on as it came
        Assert.Equal(stopReason, attempt.StopReason);
        Assert.True(attempt.CutAtOutputLimit);
        var closing = Assert.Single(progress, p => p.CutAtOutputLimit);
        Assert.Same(progress[^1], closing);
        Assert.Equal("half an ans", closing.ContentSnapshot);
        Assert.Contains(progress, p => p.LogMessage == "[OUTPUT LIMIT] cut"); // the run's log line is still forwarded
    }

    [Fact]
    public async Task StreamedSnapshots_AreRebuiltAtMostEvery50Ms_AndTheClosingOneHoldsTheWholeAnswer()
    {
        var clock = new ManualTimeProvider();
        var client = new ChunkClient(
            new LlmStreamChunk("a"),
            new LlmStreamChunk("b"),
            ChunkClient.Run(() => clock.Advance(TimeSpan.FromMilliseconds(50))),
            new LlmStreamChunk("c"),
            new LlmStreamChunk("d"),
            new LlmStreamChunk(null, new TokenUsageInfo(10, 4, 14, 0)));

        var (attempt, progress) = await RunAsync(client, Profile(TimeSpan.FromSeconds(30), clock));

        Assert.True(attempt.Succeeded);
        string SnapshotOf(string chunk) => progress.Single(p => p.Chunk == chunk).ContentSnapshot;
        Assert.Equal("a", SnapshotOf("a")); // the first answer text goes out at once
        Assert.Same(SnapshotOf("a"), SnapshotOf("b")); // within the interval the snapshot is reused, not copied
        Assert.Equal("abc", SnapshotOf("c"));
        Assert.Same(SnapshotOf("c"), SnapshotOf("d"));
        Assert.Equal("abcd", progress[^1].ContentSnapshot);
        Assert.Equal("abcd", attempt.Content);
    }

    [Fact]
    public async Task CompleteStream_ReportsNoOutputLimit()
    {
        var client = new ChunkClient(new LlmStreamChunk("whole answer"), new LlmStreamChunk(null, new TokenUsageInfo(10, 2, 12, 0)));

        var (attempt, progress) = await RunAsync(client, Profile(TimeSpan.FromSeconds(30)));

        Assert.True(attempt.Succeeded);
        Assert.Null(attempt.StopReason);
        Assert.False(attempt.CutAtOutputLimit);
        Assert.DoesNotContain(progress, p => p.CutAtOutputLimit);
    }

    [Fact]
    public async Task NonStreamingAnswerCutAtTheOutputLimit_SaysSoAndTellsTheRunLog()
    {
        var profile = Profile(TimeSpan.FromSeconds(30)) with { UseStreaming = false };
        var client = new NonStreamingClient("half an ans", stopReason: "max_tokens");

        var (attempt, progress) = await RunAsync(client, profile);

        Assert.True(attempt.Succeeded);
        Assert.Equal("max_tokens", attempt.StopReason);
        Assert.True(attempt.CutAtOutputLimit);
        Assert.True(progress[^1].CutAtOutputLimit);
        Assert.Contains(progress, p => p.LogMessage?.Contains("[OUTPUT LIMIT]") == true);
    }

    [Fact]
    public async Task NonStreamingCompleteAnswer_KeepsItsStopReasonWithoutAnOutputLimit()
    {
        var profile = Profile(TimeSpan.FromSeconds(30)) with { UseStreaming = false };
        var client = new NonStreamingClient("complete answer", stopReason: "end_turn");

        var (attempt, progress) = await RunAsync(client, profile);

        Assert.True(attempt.Succeeded);
        Assert.Equal("end_turn", attempt.StopReason);
        Assert.False(attempt.CutAtOutputLimit);
        Assert.DoesNotContain(progress, p => p.CutAtOutputLimit);
        Assert.DoesNotContain(progress, p => p.LogMessage?.Contains("[OUTPUT LIMIT]") == true);
    }

    private static async Task<(TransportAttemptResult Attempt, List<PromptExecutionProgress> Progress)> RunAsync(ILlmClient client, ModelProviderConfig profile)
    {
        var attempt = await LlmTransportDispatcher.DispatchAttemptAsync(
            client, profile, Question, isFallback: false, reasoningEffort: null, recordTelemetry: false, logToPromptsFile: false);

        var progress = new List<PromptExecutionProgress>();
        await Task.Run(async () =>
        {
            await foreach (var item in attempt.ProgressReader.ReadAllAsync(CancellationToken.None)) progress.Add(item);
        }).WaitAsync(TimeSpan.FromSeconds(30));
        return (attempt, progress);
    }

    /// <summary>Streams scripted chunks; an entry made by <see cref="Wait"/> pauses (cancellably) instead.</summary>
    private sealed class ChunkClient : ILlmClient
    {
        private readonly object[] _steps;

        public ChunkClient(params object[] steps) => _steps = steps;

        public static object Wait(TimeSpan pause) => pause;

        /// <summary>A step that runs between chunks (after the dispatcher took the one before it).</summary>
        public static object Run(Action action) => action;

        public string ProviderId => "chunked";
        public string DefaultModel => "chunked-model";

        public Task<LlmResponse> GenerateAsync(LlmRequest request, CancellationToken ct = default) =>
            throw new NotSupportedException("Profiles here stream.");

        public IAsyncEnumerable<string> GenerateStreamAsync(LlmRequest request, CancellationToken ct = default) =>
            throw new NotSupportedException("The dispatcher reads chunks with usage.");

        public async IAsyncEnumerable<LlmStreamChunk> GenerateStreamWithUsageAsync(LlmRequest request, [EnumeratorCancellation] CancellationToken ct = default)
        {
            await Task.Yield();
            foreach (var step in _steps)
            {
                if (step is TimeSpan pause)
                {
                    await Task.Delay(pause, ct);
                    continue;
                }
                if (step is Action action)
                {
                    action();
                    continue;
                }
                yield return (LlmStreamChunk)step;
            }
        }
    }

    private sealed class NonStreamingClient(string? content, string? stopReason = null) : ILlmClient
    {
        public string ProviderId => "non-streaming";
        public string DefaultModel => "non-streaming-model";

        public Task<LlmResponse> GenerateAsync(LlmRequest request, CancellationToken ct = default) =>
            Task.FromResult(new LlmResponse(content ?? string.Empty, DefaultModel, PromptTokens: 10, CompletionTokens: content?.Length ?? 0, StopReason: stopReason));

        public IAsyncEnumerable<string> GenerateStreamAsync(LlmRequest request, CancellationToken ct = default) =>
            throw new NotSupportedException("Non-streaming test client.");

        public IAsyncEnumerable<LlmStreamChunk> GenerateStreamWithUsageAsync(LlmRequest request, CancellationToken ct = default) =>
            throw new NotSupportedException("Non-streaming test client.");
    }
}