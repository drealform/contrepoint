using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using WonderBuild.Core.Llm;
using WonderBuild.Core.Llm.Providers;
using WonderBuild.Core.Llm.Schemas;
using WonderBuild.Core.Orchestration.Schemas;
using WonderBuild.Tests.Shared;
using Xunit;

namespace WonderBuild.Core.Tests.Llm;

/// <summary>
/// The Gemini API key travels in the x-goog-api-key header, never in the URL, where proxies and logs could keep it.
/// </summary>
public sealed class GeminiApiKeyTransportTests
{
    private const string Key = "test-gemini-key-123";

    private static readonly ModelProviderConfig Gemini = new()
    {
        ProfileName = "Hydrogen", ProviderId = "gemini", ModelName = "gemini-4-hydrogen", ApiKey = Key,
    };

    private sealed class RecordingHandler : HttpMessageHandler
    {
        private readonly string _body;
        public List<HttpRequestMessage> Requests { get; } = new();

        public RecordingHandler(string body) => _body = body;

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Requests.Add(request);
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(_body, Encoding.UTF8, "text/event-stream"),
            });
        }
    }

    private const string Answer =
        "{\"candidates\":[{\"content\":{\"parts\":[{\"text\":\"ok\"}]},\"finishReason\":\"STOP\"}]," +
        "\"usageMetadata\":{\"promptTokenCount\":1,\"candidatesTokenCount\":1,\"totalTokenCount\":2}}";

    private static LlmRequest Request() => new(
        Messages: new List<LlmChatMessage> { new(LlmRole.User, "Hello") },
        Output: OrchestrationToolSpecs.StageSynthesizedCode(TestPrompts.Catalog),
        UseToolCall: false,
        AnyTool: false);

    private static void AssertKeyOnlyInHeader(HttpRequestMessage request)
    {
        Assert.DoesNotContain(Key, request.RequestUri!.ToString());
        Assert.True(request.Headers.TryGetValues("x-goog-api-key", out var values));
        Assert.Equal(Key, Assert.Single(values!));
    }

    [Fact]
    public async Task A_call_sends_the_key_in_the_header_and_not_the_url()
    {
        OrchestrationToolInitializer.Register(TestPrompts.Catalog);
        var handler = new RecordingHandler(Answer);

        await new GeminiClient(Gemini, new HttpClient(handler)).GenerateAsync(Request());

        AssertKeyOnlyInHeader(Assert.Single(handler.Requests));
    }

    private const string ThinkingAnswer =
        "{\"candidates\":[{\"content\":{\"parts\":[{\"text\":\"ok\"}]},\"finishReason\":\"STOP\"}]," +
        "\"usageMetadata\":{\"promptTokenCount\":100,\"candidatesTokenCount\":20,\"thoughtsTokenCount\":80,\"totalTokenCount\":200}}";

    [Fact]
    public async Task Thinking_tokens_count_as_output_in_a_call()
    {
        OrchestrationToolInitializer.Register(TestPrompts.Catalog);

        var response = await new GeminiClient(Gemini, new HttpClient(new RecordingHandler(ThinkingAnswer))).GenerateAsync(Request());

        Assert.Equal(100, response.PromptTokens);
        Assert.Equal(100, response.CompletionTokens); // 20 answer + 80 thinking
    }

    [Fact]
    public async Task Thinking_tokens_count_as_output_in_a_streamed_call()
    {
        OrchestrationToolInitializer.Register(TestPrompts.Catalog);
        TokenUsageInfo? usage = null;

        await foreach (var chunk in new GeminiClient(Gemini, new HttpClient(new RecordingHandler("data: " + ThinkingAnswer + "\n\n")))
                           .GenerateStreamWithUsageAsync(Request()))
        {
            usage = chunk.Usage ?? usage;
        }

        Assert.Equal(100, usage!.InputTokens);
        Assert.Equal(100, usage.OutputTokens);
        Assert.Equal(200, usage.TotalTokens);
    }

    [Fact]
    public async Task A_streamed_call_sends_the_key_in_the_header_and_not_the_url()
    {
        OrchestrationToolInitializer.Register(TestPrompts.Catalog);
        var handler = new RecordingHandler("data: " + Answer + "\n\n");

        await foreach (var _ in new GeminiClient(Gemini, new HttpClient(handler)).GenerateStreamWithUsageAsync(Request())) { }

        AssertKeyOnlyInHeader(handler.Requests.Single());
    }
}

public sealed class GeminiHttpClientSharingTests
{
    [Fact]
    public void ClientsMadeWithoutAnHttpClient_ShareOne()
    {
        var config = new ModelProviderConfig { ProviderId = "gemini", ModelName = "gemini-3.8-flash" };

        Assert.Same(new GeminiClient(config).Http, new GeminiClient(config).Http);
    }

    [Fact]
    public void AGivenHttpClient_IsUsedAndGetsTheTimeout()
    {
        var given = new HttpClient();

        Assert.Same(given, new GeminiClient(new ModelProviderConfig { ProviderId = "gemini" }, given).Http);
        Assert.Equal(TimeSpan.FromMinutes(3), given.Timeout);
    }
}

public sealed class GeminiCachedContentPayloadTests
{
    private const string PromptCacheHash = "87E94848B4F0453B560DFA7C697907C0F3A691753A33DEC4355D39D3";

    private static Dictionary<string, object> Build(string? cacheName, StructuredOutputSpec? output = null)
    {
        var client = new GeminiClient(new ModelProviderConfig { ProviderId = "gemini", ModelName = "gemini-3.8-flash" });
        var request = new LlmRequest(
            Messages: new List<LlmChatMessage> { new(LlmRole.System, "SYSTEM RULES"), new(LlmRole.User, "Do the task") },
            CachedContentName: cacheName,
            Output: output);
        return client.BuildGeminiPayload(request, "gemini-3.8-flash");
    }

    [Fact]
    public void PromptCacheKey_IsNotSentAsCachedContent_AndKeepsSystemInstructionAndTools()
    {
        var output = new StructuredOutputSpec(typeof(SamplePayload), ModelSchemaFactory.Create(typeof(SamplePayload), TestPrompts.Catalog), "stage_synthesized_code", "Submits code.");

        var payload = Build(PromptCacheHash, output);

        Assert.False(payload.ContainsKey("cachedContent"));
        Assert.True(payload.ContainsKey("systemInstruction"));
        Assert.True(payload.ContainsKey("tools"));
    }

    public sealed record SamplePayload(string Code);
}
