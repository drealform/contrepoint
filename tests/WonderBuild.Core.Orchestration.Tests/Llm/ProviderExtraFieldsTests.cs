using System.Text.Json;
using WonderBuild.Core.Llm;

namespace WonderBuild.Core.Orchestration.Tests.Llm;

/// <summary>
/// The provider-specific fields the adapter adds (reasoning level, Kimi's thinking, Ollama's context size) as they reach
/// the wire: the real adapter and OpenAI client send to <see cref="GatewayStub"/>, which records the serialized body.
/// </summary>
public sealed class ProviderExtraFieldsTests
{
    private static readonly IReadOnlyList<LlmChatMessage> Question = new[] { new LlmChatMessage(LlmRole.User, "Hello") };

    private static async Task<JsonElement> SentBody(string providerId, string model, string? effort)
    {
        var stub = new GatewayStub().Then(() => GatewayStub.Completion("chatcmpl-1", "ok"));
        await stub.Adapter(model, providerId).GenerateAsync(new LlmRequest(Question, ReasoningEffort: effort, UseToolCall: false));
        return stub.LastBody;
    }

    [Theory]
    [InlineData("deepseek", "deepseek-chat")]
    [InlineData("glm", "glm-5")]
    [InlineData("gemini-openai", "gemini-3.1-pro")]
    public async Task ReasoningEffort_IsSent(string providerId, string model)
    {
        var body = await SentBody(providerId, model, "high");

        Assert.Equal("high", body.GetProperty("reasoning_effort").GetString());
    }

    [Fact]
    public async Task Ollama_SendsReasoningEffort_AndItsContextSize()
    {
        var body = await SentBody("ollama", "qwen3", "low");

        Assert.Equal("low", body.GetProperty("reasoning_effort").GetString());
        Assert.Equal(16384, body.GetProperty("options").GetProperty("num_ctx").GetInt32());
    }

    [Fact]
    public async Task KimiK3_SendsItsReasoningEffort()
    {
        var body = await SentBody("kimi", "kimi-k3", "medium");

        Assert.Equal("high", body.GetProperty("reasoning_effort").GetString());
    }

    [Fact]
    public async Task Kimi_SendsItsThinkingObject()
    {
        var body = await SentBody("kimi", "kimi-k2.6", "none");

        Assert.Equal("disabled", body.GetProperty("thinking").GetProperty("type").GetString());
    }

    // The Minimal level (between None and Low). OpenAI's chat API has "minimal" on some models, and Meta's
    // OpenAI-compatible API (muse-ember-1.1, 2026-12-09) has it as its lowest level and rejects "none".
    [Fact]
    public async Task OpenAi_SendsMinimal_AsItsOwnLevel()
    {
        var body = await SentBody("openai", "muse-ember-1.1", "Minimal");

        Assert.Equal("minimal", body.GetProperty("reasoning_effort").GetString());
    }

    // These providers are not known to take "minimal" (Gemini's OpenAI-compatible endpoint rejects it): their lowest
    // level that still thinks is sent.
    [Theory]
    [InlineData("deepseek", "deepseek-chat")]
    [InlineData("glm", "glm-5")]
    [InlineData("gemini-openai", "gemini-3.1-pro")]
    [InlineData("ollama", "qwen3")]
    [InlineData("kimi", "kimi-k3")]
    public async Task Minimal_IsSentAsLow_WhereTheProviderHasNoMinimal(string providerId, string model)
    {
        var body = await SentBody(providerId, model, "Minimal");

        Assert.Equal("low", body.GetProperty("reasoning_effort").GetString());
    }

    [Fact]
    public async Task OpenAi_BodyHasNoExtraFields()
    {
        var body = await SentBody("openai", "gpt-6", null);

        Assert.False(GatewayStub.Has(body, "reasoning_effort"));
        Assert.False(GatewayStub.Has(body, "thinking"));
        Assert.False(GatewayStub.Has(body, "options"));
    }

    [Fact]
    public async Task GatewayChatFields_StillSent_AlongsideTheReasoningLevel()
    {
        var stub = new GatewayStub().Then(() => GatewayStub.Completion("wbchat-abc123def", "ok"));
        await stub.Adapter("deepseek-chat", "deepseek")
            .GenerateAsync(new LlmRequest(Question, ReasoningEffort: "low", UseToolCall: false, KeepChat: true));

        Assert.Equal("low", stub.LastBody.GetProperty("reasoning_effort").GetString());
        Assert.True(stub.LastBody.GetProperty("wb_keep_chat").GetBoolean());
    }
}
