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
            await gate.Task.WaitAsync(TimeSpan.FromSeconds(30), ct);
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

    // The expression engine plan of 2026-12-09: c4 (the parser) needs c1-c3, which a parallel batch was still writing.
    private static TargetChangeItem PlanTarget(string id, string[]? needs = null, string[]? provides = null, string[]? consumes = null) =>
        new(id, $"src/{id}.cs", "desc", $"{id}.cs", MutationAction.CreateFile, string.Empty,
            DependsOn: needs, Provides: provides, Consumes: consumes);

    private static readonly TargetChangeItem[] ExpressionPlan =
    {
        PlanTarget("c1", provides: new[] { "BinaryOperator" }),
        PlanTarget("c2", needs: new[] { "c1" }, provides: new[] { "ExpressionNode", "BinaryOperationNode" }, consumes: new[] { "BinaryOperator" }),
        PlanTarget("c3", provides: new[] { "ExpressionParseException" }),
        PlanTarget("c4", needs: new[] { "c1", "c2", "c3" }, provides: new[] { "ExpressionParser" },
            consumes: new[] { "BinaryOperator", "BinaryOperationNode", "ExpressionParseException" }),
        PlanTarget("c5", needs: new[] { "c4" }, provides: new[] { "ExpressionParserTests" }, consumes: new[] { "ExpressionParser" }),
    };

    private static IReadOnlyDictionary<string, TargetChangeItem> Lookup(IEnumerable<TargetChangeItem> targets) =>
        targets.ToDictionary(t => t.Id, StringComparer.OrdinalIgnoreCase);

    private static IReadOnlyList<IReadOnlyList<TargetChangeItem>> Chunks(params TargetChangeItem[][] chunks) =>
        chunks.Select(c => (IReadOnlyList<TargetChangeItem>)c).ToList();

    [Fact]
    public void ChunkPrerequisites_LinksAChunkToTheEarlierChunkHoldingWhatItNeeds()
    {
        var chunks = Chunks(ExpressionPlan[..3], ExpressionPlan[3..]);

        var waitFor = BatchMutationSynthesisStrategy.ChunkPrerequisites(chunks, Lookup(ExpressionPlan));

        Assert.Empty(waitFor[0]);
        Assert.Equal(new[] { 0 }, waitFor[1]);
    }

    [Fact]
    public void ChunkPrerequisites_FollowsAConsumedNameWhenThePlanForgotTheNeed()
    {
        var parser = PlanTarget("parser", consumes: new[] { "BinaryOperationNode" });
        var node = PlanTarget("node", provides: new[] { "BinaryOperationNode" });
        var other = PlanTarget("other");

        var waitFor = BatchMutationSynthesisStrategy.ChunkPrerequisites(Chunks(new[] { node }, new[] { other }, new[] { parser }),
            Lookup(new[] { node, other, parser }));

        Assert.Empty(waitFor[1]); // unlinked chunks stay parallel
        Assert.Equal(new[] { 0 }, waitFor[2]);
    }

    [Fact]
    public void ChunkPrerequisites_NeverWaitsForALaterChunk()
    {
        var first = PlanTarget("first", needs: new[] { "second" });
        var second = PlanTarget("second", needs: new[] { "first" });

        var waitFor = BatchMutationSynthesisStrategy.ChunkPrerequisites(Chunks(new[] { first }, new[] { second }), Lookup(new[] { first, second }));

        Assert.Empty(waitFor[0]);
        Assert.Equal(new[] { 0 }, waitFor[1]);
    }

    [Fact]
    public void FormatPrerequisiteCode_ShowsTheCodeOfPrerequisitesOutsideTheChunk_AndCutsALongOne()
    {
        var snippets = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["c2"] = "public sealed record BinaryOperationNode(BinaryOperator Operator, ExpressionNode Left, ExpressionNode Right);",
            ["c3"] = new string('x', BatchMutationSynthesisStrategy.MaxPrerequisiteCodeChars + 50),
            ["c4"] = "in the chunk itself",
        };

        string shown = BatchMutationSynthesisStrategy.FormatPrerequisiteCode(ExpressionPlan[3..], Lookup(ExpressionPlan), snippets)!;

        Assert.Contains("--- Prerequisite c2: src/c2.cs (CreateFile c2.cs) ---", shown);
        Assert.Contains("BinaryOperationNode(BinaryOperator Operator, ExpressionNode Left, ExpressionNode Right)", shown);
        Assert.Contains("50 more characters not shown", shown);
        Assert.DoesNotContain("--- Prerequisite c1", shown); // no code yet
        Assert.DoesNotContain("in the chunk itself", shown);
    }

    [Fact]
    public void FormatPrerequisiteCode_IsNullWithoutPrerequisiteCode()
    {
        Assert.Null(BatchMutationSynthesisStrategy.FormatPrerequisiteCode(ExpressionPlan[..3], Lookup(ExpressionPlan),
            new Dictionary<string, string> { ["c4"] = "later" }));
    }

    [Fact]
    public async Task RunConcurrently_StartsADependentChunkOnlyAfterItsPrerequisiteChunk_AndKeepsOthersParallel()
    {
        var chunks = Chunks(new[] { Target("node") }, new[] { Target("other") }, new[] { Target("parser") });
        var waitFor = new IReadOnlyList<int>[] { Array.Empty<int>(), Array.Empty<int>(), new[] { 0 } };
        var order = new List<string>();
        var otherRunning = new TaskCompletionSource();
        var releaseOther = new TaskCompletionSource();

        async IAsyncEnumerable<PromptExecutionProgress> Process(IReadOnlyList<TargetChangeItem> chunk, [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken ct)
        {
            string id = chunk[0].Id;
            lock (order) order.Add("start " + id);
            if (id == "other") { otherRunning.TrySetResult(); await releaseOther.Task.WaitAsync(TimeSpan.FromSeconds(30), ct); }
            if (id == "node") { await otherRunning.Task.WaitAsync(TimeSpan.FromSeconds(30), ct); await Task.Delay(50, ct); }
            lock (order) order.Add("end " + id);
            if (id == "parser") releaseOther.TrySetResult();
            yield return new PromptExecutionProgress(id);
        }

        await foreach (var _ in BatchMutationSynthesisStrategy.RunConcurrentlyAsync(chunks, Process, 3, CancellationToken.None, waitFor)) { }

        // "other" ran alongside "node" (it was still running when "parser" ended); "parser" started after "node" ended.
        Assert.True(order.IndexOf("end node") < order.IndexOf("start parser"), string.Join(", ", order));
        Assert.True(order.IndexOf("start other") < order.IndexOf("end node"), string.Join(", ", order));
        Assert.True(order.IndexOf("end parser") < order.IndexOf("end other"), string.Join(", ", order));
    }

    [Fact]
    public async Task RunConcurrently_StartsADependentChunkEvenWhenItsPrerequisiteFailed()
    {
        var chunks = Chunks(new[] { Target("bad") }, new[] { Target("after") });
        var started = new List<string>();

        async IAsyncEnumerable<PromptExecutionProgress> Process(IReadOnlyList<TargetChangeItem> chunk, [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken ct)
        {
            await Task.Yield();
            lock (started) started.Add(chunk[0].Id);
            if (chunk[0].Id == "bad") throw new InvalidOperationException("batch failed");
            yield return new PromptExecutionProgress(chunk[0].Id);
        }

        await Assert.ThrowsAsync<InvalidOperationException>(async () =>
        {
            await foreach (var _ in BatchMutationSynthesisStrategy.RunConcurrentlyAsync(chunks, Process, 3, CancellationToken.None,
                new IReadOnlyList<int>[] { Array.Empty<int>(), new[] { 0 } })) { }
        });
        for (int i = 0; i < 3000 && !Started("after"); i++) await Task.Delay(10);
        Assert.True(Started("after")); // never left waiting for a prerequisite that will not finish

        bool Started(string id) { lock (started) return started.Contains(id); }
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
