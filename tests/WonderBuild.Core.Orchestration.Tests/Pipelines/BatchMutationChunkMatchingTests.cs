using WonderBuild.Core.Llm;
using WonderBuild.Core.Orchestration.Pipelines.Phases.Synthesis;
using WonderBuild.Core.Orchestration.Schemas;

namespace WonderBuild.Core.Orchestration.Tests.Pipelines;

public sealed class BatchMutationChunkMatchingTests
{
    private static TargetChangeItem Target(string id) =>
        new(id, "src/A.cs", "desc", "A", MutationAction.ReplaceBlock, "anchor");

    private static MutationCodeResult Result(string id, string code = "code") => new(id, code);

    [Fact]
    public void MatchResultsToChunk_DropsResultsForTargetsOutsideTheChunk()
    {
        var chunk = new[] { Target("test-a"), Target("test-b") };
        var results = new[] { Result("add-prop"), Result("test-a"), Result("replace-parse"), Result("test-b") };

        var matched = BatchMutationSynthesisStrategy.MatchResultsToChunk(results, chunk, out var strays);

        Assert.Equal(new[] { "test-a", "test-b" }, matched.Select(m => m.Target.Id));
        Assert.Equal(new[] { "add-prop", "replace-parse" }, strays);
    }

    [Fact]
    public void MatchResultsToChunk_KeepsFirstAnswerAndCanonicalTargetId()
    {
        var chunk = new[] { Target("Test-A") };
        var results = new[] { Result("test-a", "first"), Result("TEST-A", "second"), Result("  ") };

        var matched = BatchMutationSynthesisStrategy.MatchResultsToChunk(results, chunk, out var strays);

        var single = Assert.Single(matched);
        Assert.Equal("first", single.Result.ReplacementCode);
        Assert.Equal("Test-A", single.Target.Id);
        Assert.Empty(strays);
    }

    [Fact]
    public async Task RunConcurrently_OverlapsChunksUpToTheLimitAndYieldsEveryProgress()
    {
        var chunks = Enumerable.Range(1, 5).Select(i => (IReadOnlyList<TargetChangeItem>)new[] { Target($"t{i}") }).ToList();
        int running = 0, peak = 0;
        var gate = new TaskCompletionSource();

        async IAsyncEnumerable<PromptExecutionProgress> Process(IReadOnlyList<TargetChangeItem> chunk, [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken ct)
        {
            int now = Interlocked.Increment(ref running);
            lock (chunks) peak = Math.Max(peak, now);
            if (now == 3) gate.TrySetResult(); // the first three are in flight together
            await gate.Task.WaitAsync(TimeSpan.FromSeconds(5), ct);
            Interlocked.Decrement(ref running);
            yield return new PromptExecutionProgress(chunk[0].Id);
        }

        var seen = new List<string>();
        await foreach (var progress in BatchMutationSynthesisStrategy.RunConcurrentlyAsync(chunks, Process, 3, CancellationToken.None))
        {
            seen.Add(progress.ContentSnapshot);
        }

        Assert.Equal(3, peak);
        Assert.Equal(new[] { "t1", "t2", "t3", "t4", "t5" }, seen.OrderBy(s => s));
    }

    [Fact]
    public async Task RunConcurrently_EndsWithTheErrorOfAFailedChunk()
    {
        var chunks = new[] { (IReadOnlyList<TargetChangeItem>)new[] { Target("ok") }, new[] { Target("bad") } };

        async IAsyncEnumerable<PromptExecutionProgress> Process(IReadOnlyList<TargetChangeItem> chunk, [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken ct)
        {
            await Task.Yield();
            if (chunk[0].Id == "bad") throw new InvalidOperationException("batch failed");
            yield return new PromptExecutionProgress(chunk[0].Id);
        }

        var error = await Assert.ThrowsAsync<InvalidOperationException>(async () =>
        {
            await foreach (var _ in BatchMutationSynthesisStrategy.RunConcurrentlyAsync(chunks, Process, 3, CancellationToken.None)) { }
        });
        Assert.Equal("batch failed", error.Message);
    }

    private sealed class CapturingFallbackStrategy : IMutationSynthesisStrategy
    {
        public List<string> RequestedIds { get; } = new();

        public async IAsyncEnumerable<PromptExecutionProgress> SynthesizeAsync(
            ILlmClient client,
            ModelProviderConfig profile,
            WonderBuild.Core.Llm.PromptCache.LedgerSnapshot ledger,
            WonderBuild.Core.Llm.PromptCache.RunSegment runSegment,
            TaskOutlineSchema outline,
            IReadOnlyList<TargetChangeItem> targets,
            string userPrompt,
            IReadOnlyList<WonderBuild.Core.Models.PromptAttachment>? attachments,
            bool isFallback,
            string? cachedContentName,
            Dictionary<string, string> snippetLookup,
            string? reasoningEffort,
            [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken ct,
            RunChat? runChat = null,
            string? architecturalScope = null)
        {
            foreach (var target in targets)
            {
                RequestedIds.Add(target.Id);
                snippetLookup[target.Id] = "rebound-fallback-code";
                yield return new PromptExecutionProgress(string.Empty, StatusMessage: "Fallback");
            }
            await Task.CompletedTask;
        }
    }

    private sealed class StubBatchLlmClient : ILlmClient
    {
        private readonly string _json;
        public StubBatchLlmClient(string json) => _json = json;

        public string ProviderId => "stub";
        public string DefaultModel => "m";

        public Task<LlmResponse> GenerateAsync(LlmRequest request, CancellationToken ct = default) =>
            Task.FromResult(new LlmResponse(_json, "stub"));

        public async IAsyncEnumerable<string> GenerateStreamAsync(LlmRequest request, [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken ct = default)
        {
            yield return _json;
            await Task.CompletedTask;
        }

        public async IAsyncEnumerable<LlmStreamChunk> GenerateStreamWithUsageAsync(LlmRequest request, [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken ct = default)
        {
            yield return new LlmStreamChunk(_json);
            await Task.CompletedTask;
        }
    }

    [Fact]
    public async Task Rebound_batch_falls_back_for_omitted_target_even_when_snippet_lookup_has_pass1_code()
    {
        var fallback = new CapturingFallbackStrategy();
        var batchJson = """{"mutations":[{"target_id":"m1","code":"updated-m1"}]}""";
        var strategy = new BatchMutationSynthesisStrategy(
            new System.Text.Json.JsonSerializerOptions { PropertyNameCaseInsensitive = true },
            WonderBuild.Tests.Shared.TestPrompts.Catalog,
            fallback);

        // Pass 1 already populated snippetLookup for both m1 and m2.
        var snippetLookup = new Dictionary<string, string>
        {
            ["m1"] = "stale-pass1-m1",
            ["m2"] = "stale-pass1-m2"
        };

        var targets = new[] { Target("m1"), Target("m2") };
        var outline = new TaskOutlineSchema
        {
            ChallengeLevel = ChallengeLevel.Moderate,
            ArchitecturalNotes = "notes",
            TargetChanges = targets.ToList()
        };
        var profile = new ModelProviderConfig { ProfileName = "test", ProviderId = "openai", ModelName = "m" };
        var ledger = new WonderBuild.Core.Llm.PromptCache.LedgerSnapshot("sys", "knowledge");
        var segment = new WonderBuild.Core.Llm.PromptCache.RunSegment("ctx");

        await foreach (var _ in strategy.SynthesizeAsync(
            new StubBatchLlmClient(batchJson),
            profile,
            ledger,
            segment,
            outline,
            targets,
            "Fix both",
            attachments: null,
            isFallback: false,
            cachedContentName: null,
            snippetLookup,
            reasoningEffort: null,
            CancellationToken.None))
        { }

        Assert.Equal(new[] { "m2" }, fallback.RequestedIds);
        Assert.Equal("updated-m1", snippetLookup["m1"]);
        Assert.Equal("rebound-fallback-code", snippetLookup["m2"]);
    }
}
