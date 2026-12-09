using Microsoft.Extensions.AI;
using WonderBuild.Core.Llm;
using WonderBuild.Core.Llm.Providers;

namespace WonderBuild.Core.Tests.Llm;

public sealed class ReasoningEffortConfigurationTests
{
    private sealed class DummyChatClient : IChatClient
    {
        public ChatClientMetadata Metadata => new();
        public Task<ChatResponse> GetResponseAsync(IEnumerable<ChatMessage> chatMessages, ChatOptions? options = null, CancellationToken cancellationToken = default) =>
            Task.FromResult(new ChatResponse(new ChatMessage(ChatRole.Assistant, "test response")));
        public IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(IEnumerable<ChatMessage> chatMessages, ChatOptions? options = null, CancellationToken cancellationToken = default) =>
            throw new NotImplementedException();
        public object? GetService(Type serviceType, object? serviceKey = null) => null;
        public void Dispose() { }
    }

    [Theory]
    // OpenAI, pass on: effort goes to Reasoning, never to AdditionalProperties
    [InlineData("openai", "o3-mini", true, "medium", ReasoningEffort.Medium, null)]
    [InlineData("openai", "o3-mini", true, "low", ReasoningEffort.Low, null)]
    [InlineData("openai", "o3-mini", true, "high", ReasoningEffort.High, null)]
    [InlineData("openai", "o3-mini", true, "off", ReasoningEffort.None, null)]
    // OpenAI, Minimal: the library's levels have no Minimal, so it goes to AdditionalProperties (patched into the body)
    [InlineData("openai", "muse-ember-1.1", true, "minimal", null, "minimal")]
    // Other providers, pass on: effort goes to AdditionalProperties["reasoning_effort"]
    [InlineData("deepseek", "deepseek-reasoner", true, "high", null, "high")]
    [InlineData("deepseek", "deepseek-reasoner", true, "minimal", null, "low")]
    [InlineData("ollama", "deepseek-r1", true, "off", null, "none")]
    // OpenAI reasoning models, pass off: forced to None
    [InlineData("openai", "gpt-6-luna", false, "high", ReasoningEffort.None, null)]
    [InlineData("openai", "o3-mini", false, "high", ReasoningEffort.None, null)]
    [InlineData("openai", "o1-preview", false, "high", ReasoningEffort.None, null)]
    // Non-OpenAI or standard models, pass off: omitted entirely
    [InlineData("openai", "gpt-4o", false, "high", null, null)]
    [InlineData("deepseek", "deepseek-reasoner", false, "high", null, null)]
    public void ExtensionAiChatClientAdapter_CreateChatOptions_AppliesReasoningEffort(
        string provider, string model, bool passReasoningEffort, string requestedEffort,
        ReasoningEffort? expectedReasoning, string? expectedAdditional)
    {
        var adapter = new ExtensionAiChatClientAdapter(
            providerId: provider,
            defaultModel: model,
            innerClient: new DummyChatClient(),
            passReasoningEffort: passReasoningEffort);

        var request = new LlmRequest(
            Messages: new List<LlmChatMessage> { new(LlmRole.User, "Hello") },
            ReasoningEffort: requestedEffort);

        var options = adapter.CreateChatOptions(request);

        Assert.Equal(expectedReasoning, options.Reasoning?.Effort);
        object? actualAdditional = null;
        options.AdditionalProperties?.TryGetValue("reasoning_effort", out actualAdditional);
        Assert.Equal(expectedAdditional, actualAdditional);
        Assert.False(options.AdditionalProperties?.ContainsKey("thinking") ?? false);
    }

    [Theory]
    [InlineData(true, true)]
    [InlineData(false, false)]
    public void GeminiClient_PassReasoningEffort_ControlsThinkingConfig(bool passReasoningEffort, bool expectThinkingConfig)
    {
        var config = new ModelProviderConfig
        {
            ProviderId = "gemini",
            ModelName = "gemini-2.5-flash",
            PassReasoningEffort = passReasoningEffort
        };

        var client = new GeminiClient(config);
        var request = new LlmRequest(
            Messages: new List<LlmChatMessage> { new(LlmRole.User, "Test") },
            ReasoningEffort: "medium");

        var payload = client.BuildGeminiPayload(request, "gemini-2.5-flash");
        var genConfig = Assert.IsAssignableFrom<Dictionary<string, object>>(payload["generationConfig"]);

        Assert.Equal(expectThinkingConfig, genConfig.ContainsKey("thinkingConfig"));
    }

    [Theory]
    [InlineData(false, null)]
    [InlineData(true, "high")]
    public void PromptExecutionEngine_BuildTransportRequest_PassReasoningEffort_ConfiguresRequest(bool passEffort, string? expectedEffort)
    {
        var profile = new ModelProviderConfig
        {
            ProfileName = "TestProfile",
            ProviderId = "openai",
            ModelName = "o3-mini",
            PassReasoningEffort = passEffort
        };

        var messages = new List<LlmChatMessage> { new(LlmRole.User, "Hello") };
        var request = PromptExecutionEngine.BuildTransportRequest(
            messages,
            profile,
            reasoningEffort: "high",
            output: null,
            cachedContentName: null);

        Assert.Equal(expectedEffort, request.ReasoningEffort);
    }
}
