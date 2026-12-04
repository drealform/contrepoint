using System.ClientModel.Primitives;
using Microsoft.Extensions.AI;
using OpenAI;
using WonderBuild.Core.Llm;
using WonderBuild.Core.Llm.Providers;
using WonderBuild.Core.Llm.Schemas;

namespace WonderBuild.Core.Tests.Llm;

public sealed class OpenAiPayloadInspectionTests
{
    private sealed class CapturingHandler : HttpMessageHandler
    {
        public string? CapturedRequestBody { get; private set; }
        public Uri? CapturedUri { get; private set; }

        protected override HttpResponseMessage Send(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            CapturedUri = request.RequestUri;
            if (request.Content != null)
            {
                CapturedRequestBody = request.Content.ReadAsStringAsync().GetAwaiter().GetResult();
            }
            throw new InvalidOperationException("Intercepted before network: " + CapturedRequestBody);
        }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            CapturedUri = request.RequestUri;
            if (request.Content != null)
            {
                CapturedRequestBody = await request.Content.ReadAsStringAsync(cancellationToken);
            }
            throw new InvalidOperationException("Intercepted before network: " + CapturedRequestBody);
        }
    }

    [Theory]
    [InlineData("gpt-6-luna", true)]
    [InlineData("gpt-4o", false)]
    public async Task InspectWhatIsOpenAiClientSending_WhenPassReasoningEffortIsFalse(string model, bool expectNone)
    {
        var handler = new CapturingHandler();
        var clientOptions = new OpenAIClientOptions { Transport = new HttpClientPipelineTransport(new System.Net.Http.HttpClient(handler)) };
        var openAiClient = new OpenAIClient(new System.ClientModel.ApiKeyCredential("test-key"), clientOptions);
        var iclient = openAiClient.GetChatClient(model).AsIChatClient();

        var adapter = new ExtensionAiChatClientAdapter(
            providerId: "openai",
            defaultModel: model,
            innerClient: iclient,
            passReasoningEffort: false);

        var request = new LlmRequest(
            Messages: new[] { new LlmChatMessage(LlmRole.User, "Hello") },
            ReasoningEffort: "high",
            Output: new StructuredOutputSpec(typeof(TestSchema), ModelSchemaFactory.Create(typeof(TestSchema), WonderBuild.Tests.Shared.TestPrompts.Catalog), "test_tool", "desc"),
            UseToolCall: true);

        try
        {
            await adapter.GenerateAsync(request);
        }
        catch (InvalidOperationException ex) when (ex.Message.StartsWith("Intercepted before network: "))
        {
            // Successfully captured
        }

        var json = handler.CapturedRequestBody;
        Assert.NotNull(json);
        // Reasoning models are forced to "none"; standard models carry no reasoning_effort at all.
        Assert.Equal(expectNone, json.Contains("\"reasoning_effort\":\"none\""));
        Assert.Equal(expectNone, json.Contains("reasoning_effort"));
    }

    public sealed class TestSchema
    {
        public string Name { get; set; } = "";
    }

    [Fact]
    public async Task InspectCacheControlAndCacheKeySerialization_ForOpenAiAndOpenRouter()
    {
        var handler = new CapturingHandler();
        var clientOptions = new OpenAIClientOptions { Transport = new HttpClientPipelineTransport(new System.Net.Http.HttpClient(handler)) };
        clientOptions.AddPolicy(new OpenAiPromptCachePolicy(), PipelinePosition.PerCall);

        var openAiClient = new OpenAIClient(new System.ClientModel.ApiKeyCredential("test-key"), clientOptions);
        var chatClient = openAiClient.GetChatClient("gpt-6-luna");
        var iclient = chatClient.AsIChatClient();

        // 1. Native OpenAI endpoint: sends prompt_cache_key, does NOT send Anthropic cache_control (which causes HTTP 400 on api.openai.com)
        var openAiAdapter = new ExtensionAiChatClientAdapter(
            providerId: "openai",
            defaultModel: "gpt-6-luna",
            innerClient: iclient);

        var request = new LlmRequest(
            Messages: new[]
            {
                new LlmChatMessage(LlmRole.System, "You are an assistant."),
                new LlmChatMessage(LlmRole.User, "Cached prefix text", IsCacheBreakpoint: true),
                new LlmChatMessage(LlmRole.Assistant, "Workspace baseline loaded."),
                new LlmChatMessage(LlmRole.User, "Do the task.")
            },
            CachedContentName: "test-hash-12345");

        try
        {
            await openAiAdapter.GenerateAsync(request);
        }
        catch (InvalidOperationException ex) when (ex.Message.StartsWith("Intercepted before network: "))
        {
        }

        var openAiJson = handler.CapturedRequestBody;
        Assert.NotNull(openAiJson);
        Assert.Contains("\"prompt_cache_key\":\"test-hash-12345\"", openAiJson);
        Assert.DoesNotContain("\"cache_control\"", openAiJson);
        Assert.Contains("Cached prefix text", openAiJson);

        // 2. OpenRouter / Anthropic gateway: sends both prompt_cache_key and content block cache_control
        var openRouterAdapter = new ExtensionAiChatClientAdapter(
            providerId: "openrouter",
            defaultModel: "gpt-6-luna",
            innerClient: iclient);

        try
        {
            await openRouterAdapter.GenerateAsync(request);
        }
        catch (InvalidOperationException ex) when (ex.Message.StartsWith("Intercepted before network: "))
        {
        }

        var openRouterJson = handler.CapturedRequestBody;
        Assert.NotNull(openRouterJson);
        Assert.Contains("\"prompt_cache_key\":\"test-hash-12345\"", openRouterJson);
        Assert.Contains("\"cache_control\":{\"type\":\"ephemeral\"}", openRouterJson);
    }
}
