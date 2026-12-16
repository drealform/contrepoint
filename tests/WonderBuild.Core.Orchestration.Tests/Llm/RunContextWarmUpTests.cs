using System.Collections.Generic;
using System.Linq;
using System.Collections.Concurrent;
using WonderBuild.Core.Telemetry;
using WonderBuild.Core.Llm;
using WonderBuild.Core.Orchestration.Pipelines.Phases;

namespace WonderBuild.Core.Orchestration.Tests.Llm;

public sealed class RunContextWarmUpTests
{
    // "Meta Model API + cache": plain JSON, the run context reused, the warm-up on.
    private static ModelProviderConfig Meta() => new()
    {
        ProfileName = "Meta",
        ProviderId = "openai",
        ModelName = "muse-ember-1.1",
        BaseUrl = "https://api.meta.ai/v1",
        Temperature = 0.1,
        UseStrictJsonSchema = false,
        SendJsonSchemaInPrompt = true,
        SupportsForcedToolChoice = false,
        CacheRunContext = true,
        WarmRunContextCache = true
    };

    [Fact]
    public void WarmUp_Acts_WhenBothPhasesSendTheSameLevelAndPlainJson() =>
        Assert.Null(PromptCacheShape.WarmUpBlocker(Meta(), "low", "Meta", "Low"));

    [Theory]
    [InlineData("low", "minimal", "different thinking levels")]
    [InlineData("medium", null, "different thinking levels")]
    public void WarmUp_DoesNotAct_WhenDesignAndCodingThinkDifferently(string design, string? coding, string why) =>
        Assert.Contains(why, PromptCacheShape.WarmUpBlocker(Meta(), design, "Meta", coding));

    [Fact]
    public void WarmUp_DoesNotAct_WithTheStrictSchema_ToolCalls_KeptChats_OrAnotherCodingProfile()
    {
        Assert.Contains("strict JSON schema", PromptCacheShape.WarmUpBlocker(Meta() with { UseStrictJsonSchema = true }, "low", null, "low"));
        Assert.Contains("tool call", PromptCacheShape.WarmUpBlocker(Meta() with { SupportsForcedToolChoice = true }, "low", null, "low"));
        Assert.Contains("kept proxy chats", PromptCacheShape.WarmUpBlocker(Meta() with { KeepProxyChats = true }, "low", null, "low"));
        Assert.Contains("Reuse the run context", PromptCacheShape.WarmUpBlocker(Meta() with { CacheRunContext = false }, "low", null, "low"));
        Assert.Contains("Coding runs on Other", PromptCacheShape.WarmUpBlocker(Meta(), "low", "Other", "low"));
        Assert.Equal("the warm-up is off", PromptCacheShape.WarmUpBlocker(Meta() with { WarmRunContextCache = false }, "low", null, "low"));
    }

    [Fact]
    public void SettingsNote_SaysWhenTheWarmUpActs()
    {
        Assert.Null(PromptCacheShape.WarmUpSettingsNote(Meta() with { WarmRunContextCache = false }));
        Assert.Contains("Design and Coding: warmed on every run", PromptCacheShape.WarmUpSettingsNote(Meta()));
        Assert.Contains("Phase 0: never, \"Cache the Phase 0 outline", PromptCacheShape.WarmUpSettingsNote(Meta()));
        Assert.Contains("Phase 0: the outline is warmed once", PromptCacheShape.WarmUpSettingsNote(Meta() with { CacheDiscoveryOutline = true }));
        Assert.Contains("only while the prompt bar is at Minimal", PromptCacheShape.WarmUpSettingsNote(Meta() with { SynthesisReasoningEffort = "Minimal" }));
        Assert.Contains("Design and Coding: never, the strict JSON schema", PromptCacheShape.WarmUpSettingsNote(Meta() with { UseStrictJsonSchema = true }));
    }

    [Fact]
    public void Build_SendsTheSharedStart_AsComposed_ForOneToken()
    {
        var composed = new List<LlmChatMessage>
        {
            new(LlmRole.System, "system"),
            new(LlmRole.User, "knowledge"),
            new(LlmRole.Assistant, "ack"),
            new(LlmRole.User, "run context"),
            new(LlmRole.User, "Phase 1's own part")
        };

        var request = RunContextWarmUp.Build(Meta(), composed, output: null, "low", "key-1")!;

        // Unchanged: no JSON instruction joined to the run context, which Phase 1 and Phase 2 send without one.
        Assert.Equal(composed.Take(4), request.Messages);
        Assert.Equal(1, request.MaxTokens);
        Assert.Equal("low", request.ReasoningEffort);
        Assert.Equal("key-1", request.CachedContentName);
        Assert.Equal("muse-ember-1.1", request.ModelOverride);
        Assert.Equal(0.1, request.Temperature);
        Assert.False(request.UseToolCall);
        Assert.Null(RunContextWarmUp.Build(Meta() with { PassReasoningEffort = false }, composed, null, "low", "k")!.ReasoningEffort);
    }

    [Fact]
    public void Build_SendsNothing_WithoutASharedStart()
    {
        Assert.Null(RunContextWarmUp.Build(Meta(), new[] { new LlmChatMessage(LlmRole.User, "only") }, null, "low", "k"));
        Assert.Null(RunContextWarmUp.Build(Meta(), new[] { new LlmChatMessage(LlmRole.System, "s"), new LlmChatMessage(LlmRole.User, "u") }, null, "low", "k"));
    }

    // A warm-up is in Health under its own id (General thresholds, never part of a run); a failed one too, and neither throws.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async System.Threading.Tasks.Task SendAsync_RecordsTheWarmUpInHealth(bool fails)
    {
        var profile = Meta() with { ProfileName = $"Meta-{System.Guid.NewGuid():N}", UseStreaming = false };
        var request = RunContextWarmUp.ForPrefix(profile, new[] { new LlmChatMessage(LlmRole.User, "shared start") }, null, "low", "k")!;
        var recorded = new ConcurrentQueue<LlmDispatchTelemetry>();
        void OnDispatch(LlmDispatchTelemetry t) { if (t.ProfileName == profile.ProfileName) recorded.Enqueue(t); }
        SystemHealthTelemetryStore.Instance.LlmDispatchRecorded += OnDispatch;
        try
        {
            bool answered = await RunContextWarmUp.SendAsync(new OneShotClient(fails), profile, request, System.Threading.CancellationToken.None,
                "PHASE 0 WARM-UP", RunContextWarmUp.Phase0Name);
            Assert.Equal(!fails, answered);
        }
        finally
        {
            SystemHealthTelemetryStore.Instance.LlmDispatchRecorded -= OnDispatch;
        }

        var call = Assert.Single(recorded);
        Assert.Equal(LlmDispatchPhases.WarmUp, call.PhaseId);
        Assert.Equal(RunContextWarmUp.Phase0Name, call.PhaseName);
        Assert.Equal(!fails, call.WasSuccessful);
        Assert.Equal(fails ? 0 : 900, call.InputTokens);
        Assert.Equal(fails ? 0 : 800, call.CachedTokens);
        Assert.Equal(fails ? "boom" : null, call.ErrorMessage);
    }

    private sealed class OneShotClient(bool fails) : ILlmClient
    {
        public string ProviderId => "scripted";
        public string DefaultModel => "scripted";

        public System.Threading.Tasks.Task<LlmResponse> GenerateAsync(LlmRequest request, System.Threading.CancellationToken ct = default) =>
            fails ? throw new System.Net.Http.HttpRequestException("boom")
                  : System.Threading.Tasks.Task.FromResult(new LlmResponse("x", "scripted", PromptTokens: 900, CompletionTokens: 1, CachedTokens: 800));

        public IAsyncEnumerable<string> GenerateStreamAsync(LlmRequest request, System.Threading.CancellationToken ct = default) =>
            throw new System.NotSupportedException("The profile does not stream.");
    }
}
