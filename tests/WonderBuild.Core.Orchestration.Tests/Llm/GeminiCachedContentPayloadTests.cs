using System.Collections.Generic;
using WonderBuild.Core.Llm;
using WonderBuild.Core.Llm.Providers;
using WonderBuild.Core.Llm.Schemas;
using Xunit;

namespace WonderBuild.Core.Tests.Llm;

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
        var output = new StructuredOutputSpec(typeof(SamplePayload), ModelSchemaFactory.Create(typeof(SamplePayload), WonderBuild.Tests.Shared.TestPrompts.Catalog), "stage_synthesized_code", "Submits code.");

        var payload = Build(PromptCacheHash, output);

        Assert.False(payload.ContainsKey("cachedContent"));
        Assert.True(payload.ContainsKey("systemInstruction"));
        Assert.True(payload.ContainsKey("tools"));
    }

    public sealed record SamplePayload(string Code);
}
