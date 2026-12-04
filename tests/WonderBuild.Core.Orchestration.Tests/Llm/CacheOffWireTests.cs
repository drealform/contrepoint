using System.ClientModel.Primitives;
using System.Net;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.AI;
using OpenAI;
using WonderBuild.Core.Llm;
using WonderBuild.Core.Llm.Providers;
using WonderBuild.Core.Llm.Transport;
using WonderBuild.Core.Orchestration.Schemas;
using WonderBuild.Tests.Shared;

namespace WonderBuild.Core.Tests.Llm;

/// <summary>
/// With both cache settings off, the wire requests carry no cache machinery: OpenAI stays on chat completions (JSON while
/// thinking, as before Responses), no breakpoints, no unnamed tool, and the Responses route, when the run-context cache takes
/// it there, never asks OpenAI to keep the response. Review of 2026-11-25. (Claude's workspace-knowledge marker predates
/// the cache settings and stays on: docs/reference.md.)
/// </summary>
public sealed class CacheOffWireTests
{
    private sealed class CapturingHandler : HttpMessageHandler
    {
        private readonly string? _reply;
        public string? Body { get; private set; }

        public CapturingHandler(string? reply = null) => _reply = reply;

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Body = request.Content == null ? null : await request.Content.ReadAsStringAsync(cancellationToken);
            if (_reply == null) throw new InvalidOperationException("captured");
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(_reply, Encoding.UTF8, "text/event-stream") };
        }
    }

    private static ModelProviderConfig Off(string provider, string? baseUrl = null) => new()
    {
        ProfileName = provider, ProviderId = provider, ModelName = "gpt-6-luna", BaseUrl = baseUrl,
        CacheRunContext = false, CacheDiscoveryOutline = false, ForcedToolChoiceOnlyWithoutReasoning = true,
    };

    private static readonly LlmChatMessage[] Messages =
    {
        new(LlmRole.System, "System."),
        new(LlmRole.User, "Workspace knowledge.", IsCacheBreakpoint: true),
        new(LlmRole.Assistant, "Ready."),
        new(LlmRole.User, "Run context and task."),
    };

    private static (ExtensionAiChatClientAdapter Adapter, CapturingHandler Handler) Responses(ModelProviderConfig profile, string? reply = null)
    {
        var handler = new CapturingHandler(reply);
        var options = new OpenAIClientOptions { Transport = new HttpClientPipelineTransport(new HttpClient(handler)) };
        options.AddPolicy(new OpenAiPromptCachePolicy(), PipelinePosition.PerCall);
#pragma warning disable OPENAI001
        var chat = new OpenAIClient(new System.ClientModel.ApiKeyCredential("test"), options).GetResponsesClient().AsIChatClient(profile.ModelName);
#pragma warning restore OPENAI001
        var adapter = new ExtensionAiChatClientAdapter("openai", profile.ModelName, chat,
            explicitCacheBreakpoints: LlmServiceFactory.UsesOpenAiCacheBreakpoints(profile), useResponsesApi: true);
        return (adapter, handler);
    }

    [Fact]
    public async Task Openai_responses_without_breakpoints_sends_store_false_and_names_the_tool()
    {
        OrchestrationToolInitializer.Register(TestPrompts.Catalog);
        var (adapter, handler) = Responses(Off("openai"));

        await Assert.ThrowsAnyAsync<Exception>(() => adapter.GenerateAsync(new LlmRequest(Messages, ReasoningEffort: "low",
            Output: OrchestrationToolSpecs.SubmitChangeSet(TestPrompts.Catalog), UseToolCall: true)));
        var body = JsonDocument.Parse(handler.Body!).RootElement;

        Assert.False(body.GetProperty("store").GetBoolean());
        Assert.DoesNotContain("prompt_cache_breakpoint", handler.Body);
        Assert.Equal("submit_change_set", body.GetProperty("tool_choice").GetProperty("name").GetString());
    }

    [Theory]
    [InlineData("openai", null)]
    [InlineData("gemini", null)]
    [InlineData("gemini-openai", null)]
    [InlineData("anthropic", null)]
    [InlineData("openai", "http://127.0.0.1:8000/v1")]
    public void With_the_cache_off_no_request_asks_for_an_unnamed_tool_or_markers(string provider, string? baseUrl)
    {
        var profile = Off(provider, baseUrl);

        foreach (var effort in new[] { "none", "low" })
        {
            var request = LlmTransportDispatcher.BuildTransportRequest(Messages, profile, effort,
                OrchestrationToolSpecs.StageSynthesizedCode(TestPrompts.Catalog), cachedContentName: null);
            Assert.False(request.AnyTool);
        }
        Assert.False(LlmServiceFactory.UsesOpenAiCacheBreakpoints(profile));
        Assert.False(PromptCacheShape.ContinuesPhase1(profile, "low"));
        Assert.False(profile.UsesOpenAiResponsesWhen(forceChatCompletions: false));   // chat completions, as before
    }

    [Fact]
    public void Gemini_with_the_cache_off_names_the_tool()
    {
        OrchestrationToolInitializer.Register(TestPrompts.Catalog);
        var profile = Off("gemini") with { ModelName = "gemini-4-hydrogen", ForcedToolChoiceOnlyWithoutReasoning = false };
        var request = LlmTransportDispatcher.BuildTransportRequest(Messages, profile, "low",
            OrchestrationToolSpecs.StageSynthesizedCode(TestPrompts.Catalog), cachedContentName: null);

        var payload = new GeminiClient(profile).BuildGeminiPayload(request, profile.ModelName);
        var config = JsonDocument.Parse(JsonSerializer.Serialize(payload["toolConfig"])).RootElement.GetProperty("functionCallingConfig");

        Assert.Equal("stage_synthesized_code", config.GetProperty("allowedFunctionNames")[0].GetString());
    }

    private static string Sse(params (string Type, string Json)[] events) =>
        string.Concat(events.Select(e => $"event: {e.Type}\ndata: {e.Json}\n\n"));

    private static string Response(string status, string? reason) =>
        "{\"id\":\"resp_1\",\"object\":\"response\",\"created_at\":1,\"status\":\"" + status + "\",\"model\":\"gpt-6-luna\",\"output\":[]," +
        (reason == null ? "\"incomplete_details\":null," : "\"incomplete_details\":{\"reason\":\"" + reason + "\"},") +
        "\"usage\":{\"input_tokens\":10,\"input_tokens_details\":{\"cached_tokens\":0},\"output_tokens\":5,\"output_tokens_details\":{\"reasoning_tokens\":0},\"total_tokens\":15}}";

    private static string CutStream(string reason) => Sse(
        ("response.created", "{\"type\":\"response.created\",\"sequence_number\":0,\"response\":" + Response("in_progress", null) + "}"),
        ("response.output_text.delta", "{\"type\":\"response.output_text.delta\",\"sequence_number\":1,\"item_id\":\"msg_1\",\"output_index\":0,\"content_index\":0,\"delta\":\"{\\\"files\\\":[\\\"a\"}"),
        ("response.incomplete", "{\"type\":\"response.incomplete\",\"sequence_number\":2,\"response\":" + Response("incomplete", reason) + "}"));

    [Fact]
    public async Task A_responses_stream_cut_at_the_output_limit_ends_like_finish_reason_length()
    {
        var (adapter, _) = Responses(Off("openai"), CutStream("max_output_tokens"));

        var text = new StringBuilder();
        await foreach (var chunk in adapter.GenerateStreamWithUsageAsync(new LlmRequest(Messages, UseToolCall: false)))
        {
            if (!chunk.IsReasoning) text.Append(chunk.Text);
        }

        Assert.Equal("{\"files\":[\"a", text.ToString());   // Phase 0 sees the cut list and retries it
    }

    [Fact]
    public async Task A_responses_stream_cut_for_another_reason_still_fails()
    {
        var (adapter, _) = Responses(Off("openai"), CutStream("content_filter"));

        await Assert.ThrowsAsync<InvalidOperationException>(async () =>
        {
            await foreach (var _ in adapter.GenerateStreamWithUsageAsync(new LlmRequest(Messages, UseToolCall: false))) { }
        });
    }
}
