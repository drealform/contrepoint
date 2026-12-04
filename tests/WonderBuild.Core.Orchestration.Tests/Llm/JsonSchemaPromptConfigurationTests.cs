using WonderBuild.Core.Llm;
using WonderBuild.Core.Llm.Schemas;
using WonderBuild.Tests.Shared;
using WonderBuild.Core.Prompts;

namespace WonderBuild.Core.Tests.Llm;

public sealed class JsonSchemaPromptConfigurationTests
{
    public sealed class SamplePayload : IStructuredPayload
    {
        public string Summary { get; set; } = string.Empty;
    }

    private static readonly StructuredOutputSpec Spec =
        StructuredOutputSpec.FromCatalog(TestPrompts.Catalog, typeof(SamplePayload), "submit_sample", PromptIds.SystemToolSubmitChangeSet);

    private static LlmRequest Build(ModelProviderConfig profile, string? effort = null) =>
        PromptExecutionEngine.BuildTransportRequest(
            new List<LlmChatMessage> { new(LlmRole.User, "Execute task") },
            profile,
            reasoningEffort: effort,
            output: Spec,
            cachedContentName: null);

    private static ModelProviderConfig Profile(bool toolsOnlyWithoutReasoning, bool supportsForcedToolChoice = true) => new()
    {
        ProfileName = "Luna",
        ProviderId = "openai",
        ModelName = "gpt-6-luna",
        SupportsForcedToolChoice = supportsForcedToolChoice,
        ForcedToolChoiceOnlyWithoutReasoning = toolsOnlyWithoutReasoning
    };

    [Theory]
    [InlineData(true, true, true)]
    [InlineData(true, false, false)]
    [InlineData(false, false, true)] // without strict schema the prompt must carry it even if the setting says otherwise
    public void BuildTransportRequest_WhenForcedToolDisabled_PutsSchemaInPromptOnlyWhenNeeded(
        bool useStrictJsonSchema, bool sendJsonSchemaInPrompt, bool expectSchemaInPrompt)
    {
        var request = Build(new ModelProviderConfig
        {
            ProfileName = "JsonSchemaProfile",
            ProviderId = "openai",
            ModelName = "gpt-4o",
            SupportsForcedToolChoice = false,
            UseStrictJsonSchema = useStrictJsonSchema,
            SendJsonSchemaInPrompt = sendJsonSchemaInPrompt
        });

        Assert.NotNull(request.Output);
        Assert.False(request.UseToolCall);
        Assert.Single(request.Messages);
        string content = request.Messages[0].Content;
        if (expectSchemaInPrompt)
        {
            // The user text is kept and the schema (its "summary" property) is appended.
            Assert.StartsWith("Execute task", content, StringComparison.Ordinal);
            Assert.Contains("summary", content, StringComparison.OrdinalIgnoreCase);
        }
        else
        {
            Assert.Equal("Execute task", content);
        }
    }

    [Fact]
    public void BuildTransportRequest_WhenForcedToolEnabled_EmitsToolChoiceDirective()
    {
        var request = Build(new ModelProviderConfig
        {
            ProfileName = "ToolChoiceProfile",
            ProviderId = "openai",
            ModelName = "gpt-4o",
            SupportsForcedToolChoice = true,
            SendJsonSchemaInPrompt = false
        });

        Assert.NotNull(request.Output);
        Assert.True(request.UseToolCall);
        Assert.Contains("submit_sample", request.Messages[0].Content);
    }

    [Theory]
    [InlineData("Low")]
    public void WithReasoning_FallsBackToJsonSchemaMode(string effort)
    {
        // Chat completions (here another OpenAI-compatible endpoint) refuse tools with reasoning on newer models.
        var request = Build(Profile(toolsOnlyWithoutReasoning: true) with { BaseUrl = "https://openai-gateway.example/v1" }, effort);

        Assert.False(request.UseToolCall);
        Assert.Contains("summary", request.Messages[0].Content, StringComparison.OrdinalIgnoreCase); // schema is in the prompt
    }

    [Theory]
    [InlineData("Low")]
    public void WithReasoning_OnOpenAisResponsesApi_KeepsTheForcedToolCall(string effort)
    {
        var profile = Profile(toolsOnlyWithoutReasoning: true) with { CacheRunContext = true };   // OpenAI's own API, cache on

        var request = Build(profile, effort);

        Assert.True(profile.UsesOpenAiResponsesWhen(forceChatCompletions: false));
        Assert.True(request.UseToolCall);
    }

    [Theory]
    [InlineData("Low")]
    public void WithReasoning_OnOpenAisApi_WithTheCacheOff_SendsJsonAsBefore(string effort)
    {
        var profile = Profile(toolsOnlyWithoutReasoning: true) with { CacheRunContext = false, CacheDiscoveryOutline = false };

        var request = Build(profile, effort);

        Assert.False(profile.UsesOpenAiResponsesWhen(forceChatCompletions: false));
        Assert.False(request.UseToolCall);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("None")]
    [InlineData("off")]
    public void AtNoneLevel_KeepsForcedToolCall(string? effort)
    {
        var request = Build(Profile(toolsOnlyWithoutReasoning: true), effort);

        Assert.True(request.UseToolCall);
        Assert.Contains("submit_sample", request.Messages[0].Content); // directive names the tool
    }

    [Fact]
    public void FlagOff_KeepsForcedToolCallAtAnyLevel()
    {
        Assert.True(Build(Profile(toolsOnlyWithoutReasoning: false), "High").UseToolCall);
    }

    [Fact]
    public void ToolCallingDisabled_IsNotReenabledByNoneLevel()
    {
        Assert.False(Profile(toolsOnlyWithoutReasoning: true, supportsForcedToolChoice: false).UsesForcedToolChoice("None"));
    }
}
