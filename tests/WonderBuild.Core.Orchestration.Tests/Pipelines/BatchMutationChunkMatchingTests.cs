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
}
