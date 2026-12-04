using System.Runtime.CompilerServices;
using WonderBuild.Core.Configuration;
using WonderBuild.Core.Llm;
using WonderBuild.Core.Llm.PromptCache;

namespace WonderBuild.Core.Orchestration.Tests.Pipelines;

/// <summary>
/// A run's token usage is the sum of all its model calls (TaskRunner reports it from an <see cref="LlmUsageScope"/>),
/// not the last call's: two Phase 2 calls sent at once both count, and runs side by side keep their own totals.
/// </summary>
[Collection("UserSettingsTests")] // the transport records every call in the telemetry singleton
public sealed class RunTokenUsageTests
{
    [Fact]
    public async Task Every_call_of_a_run_adds_its_tokens_even_when_sent_at_once()
    {
        using var scope = LlmUsageScope.Begin();

        await SynthesizeTwoChangesAsync();

        Assert.Equal(2, scope.Calls);
        Assert.Equal(new TokenUsageInfo(300, 30, 330, 5, IsFinal: true), scope.Total);
    }

    [Fact]
    public async Task Runs_side_by_side_keep_their_own_totals()
    {
        async Task<(int Calls, TokenUsageInfo? Total)> RunAsync()
        {
            using var scope = LlmUsageScope.Begin();
            await SynthesizeTwoChangesAsync();
            return (scope.Calls, scope.Total);
        }

        var runs = await Task.WhenAll(Task.Run(RunAsync), Task.Run(RunAsync));

        Assert.All(runs, run => Assert.Equal((2, new TokenUsageInfo(300, 30, 330, 5, IsFinal: true)), run));
    }

    [Fact]
    public void A_run_without_calls_has_no_total_and_a_call_outside_a_run_is_ignored()
    {
        LlmUsageScope.Record(10, 1, 0);
        using var scope = LlmUsageScope.Begin();

        Assert.Equal(0, scope.Calls);
        Assert.Null(scope.Total);
    }

    // Two changes, one Phase 2 request each, at most three at once: c1 uses 100/10 (5 cached), c2 200/20.
    private static async Task SynthesizeTwoChangesAsync()
    {
        var profile = new ModelProviderConfig
        {
            ProfileName = "Usage",
            ProviderId = "scripted",
            ModelName = "scripted",
            SupportsForcedToolChoice = false,
            MaxErrorRetriesBeforeFallback = 1,
            MaxConcurrentRequests = 3,
        };
        var targets = new List<TargetChangeItem>
        {
            new("c1", "src/Options.cs", "Add X", "X", MutationAction.InsertBefore, "    public int Y { get; }"),
            new("c2", "src/Options.cs", "Add Z", "Z", MutationAction.InsertBefore, "    public int W { get; }", ExecutionOrder: 2),
        };
        var phase = new MutationSynthesisPhase(OrchestrationJsonContext.Default.Options, TestPrompts.Catalog);

        await foreach (var _ in phase.ExecuteAsync(
            new UsageClient(), profile,
            new LedgerSnapshot(L0_SystemInstruction: "sys", L1_WorkspaceKnowledge: string.Empty),
            new RunSegment(R0_BaseContext: "base"),
            new TaskOutlineSchema { ArchitecturalNotes = "Add properties.", TargetChanges = targets }, targets, "Add properties",
            attachments: null, isFallback: false, cachedContentName: null, new Dictionary<string, string>(), reasoningEffort: null,
            MutationSynthesisMode.Parallel, CancellationToken.None))
        {
        }
    }

    /// <summary>Answers each change and reports the provider's usage for it in a last chunk, as streaming APIs do.</summary>
    private sealed class UsageClient : ILlmClient
    {
        public string ProviderId => "scripted";
        public string DefaultModel => "scripted";

        public Task<LlmResponse> GenerateAsync(LlmRequest request, CancellationToken ct = default) =>
            throw new NotSupportedException("The phases stream.");

        public IAsyncEnumerable<string> GenerateStreamAsync(LlmRequest request, CancellationToken ct = default) =>
            throw new NotSupportedException("Read through GenerateStreamWithUsageAsync.");

        public async IAsyncEnumerable<LlmStreamChunk> GenerateStreamWithUsageAsync(LlmRequest request, [EnumeratorCancellation] CancellationToken ct = default)
        {
            await Task.Yield();
            bool second = string.Join("\n", request.Messages.Select(m => m.Content)).Contains("Add Z");
            string id = second ? "c2" : "c1";
            yield return new LlmStreamChunk($$"""{"target_id":"{{id}}","code":"    public int {{(second ? "Z" : "X")}} { get; }"}""");
            yield return new LlmStreamChunk(null, Usage: second ? new TokenUsageInfo(200, 20, 220) : new TokenUsageInfo(100, 10, 110, 5));
        }
    }
}
