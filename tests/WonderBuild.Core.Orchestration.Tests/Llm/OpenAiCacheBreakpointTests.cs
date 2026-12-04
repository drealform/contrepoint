using System.ClientModel.Primitives;
using System.Text.Json;
using Microsoft.Extensions.AI;
using OpenAI;
using WonderBuild.Core.Llm;
using WonderBuild.Core.Llm.Providers;

namespace WonderBuild.Core.Tests.Llm;

/// <summary>
/// OpenAI's newer models write the prompt cache only at the end of the last user message unless the request marks
/// explicit breakpoints; Brain sends them for api.openai.com profiles with a
/// cache setting on, and nowhere else.
/// </summary>
public sealed class OpenAiCacheBreakpointTests
{
    private sealed class CapturingHandler : HttpMessageHandler
    {
        public string? Body { get; private set; }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Body = request.Content == null ? null : await request.Content.ReadAsStringAsync(cancellationToken);
            throw new InvalidOperationException("captured");
        }
    }

    private static readonly LlmChatMessage[] Messages =
    {
        new(LlmRole.System, "System."),
        new(LlmRole.User, "Workspace knowledge.", IsCacheBreakpoint: true),
        new(LlmRole.Assistant, "Ready."),
        new(LlmRole.User, "chunk 1", IsCacheBreakpoint: true),
        new(LlmRole.User, "chunk 2", IsCacheBreakpoint: true),
        new(LlmRole.User, "chunk 3", IsCacheBreakpoint: true),
        new(LlmRole.User, "chunk 4", IsCacheBreakpoint: true),
        new(LlmRole.User, "The task."),
    };

    private static async Task<JsonElement> SendAsync(bool explicitBreakpoints, string providerId = "openai")
    {
        var handler = new CapturingHandler();
        var options = new OpenAIClientOptions { Transport = new HttpClientPipelineTransport(new HttpClient(handler)) };
        options.AddPolicy(new OpenAiPromptCachePolicy(), PipelinePosition.PerCall);
        var chat = new OpenAIClient(new System.ClientModel.ApiKeyCredential("test"), options).GetChatClient("gpt-6-luna").AsIChatClient();
        var adapter = new ExtensionAiChatClientAdapter(providerId, "gpt-6-luna", chat, explicitCacheBreakpoints: explicitBreakpoints);

        await Assert.ThrowsAnyAsync<Exception>(() => adapter.GenerateAsync(new LlmRequest(Messages, UseToolCall: false)));
        return JsonDocument.Parse(handler.Body!).RootElement.Clone();
    }

    [Fact]
    public async Task The_responses_route_sends_input_items_with_markers_tools_and_thinking_without_temperature()
    {
        WonderBuild.Core.Orchestration.Schemas.OrchestrationToolInitializer.Register(WonderBuild.Tests.Shared.TestPrompts.Catalog);
        var handler = new CapturingHandler();
        var options = new OpenAIClientOptions { Transport = new HttpClientPipelineTransport(new HttpClient(handler)) };
        options.AddPolicy(new OpenAiPromptCachePolicy(), PipelinePosition.PerCall);
#pragma warning disable OPENAI001
        var responses = new OpenAIClient(new System.ClientModel.ApiKeyCredential("test"), options).GetResponsesClient().AsIChatClient("gpt-6-luna");
#pragma warning restore OPENAI001
        var adapter = new ExtensionAiChatClientAdapter("openai", "gpt-6-luna", responses, explicitCacheBreakpoints: true, useResponsesApi: true);
        var spec = WonderBuild.Core.Orchestration.Schemas.OrchestrationToolSpecs.StageSynthesizedCode(WonderBuild.Tests.Shared.TestPrompts.Catalog);

        var thrown = await Assert.ThrowsAnyAsync<Exception>(() => adapter.GenerateAsync(new LlmRequest(Messages, Temperature: 1, ReasoningEffort: "low",
            CachedContentName: "run-key", Output: spec, UseToolCall: true)));
        Assert.True(handler.Body != null, $"No request was sent: {thrown}");
        var body = JsonDocument.Parse(handler.Body!).RootElement;

        var items = body.GetProperty("input").EnumerateArray().Where(i => i.TryGetProperty("role", out _)).ToList();
        var marked = items.Select((item, i) => (item, i))
            .Where(x => x.item.GetProperty("content").ValueKind == JsonValueKind.Array
                && x.item.GetProperty("content").EnumerateArray().Any(p => p.TryGetProperty("prompt_cache_breakpoint", out _)))
            .Select(x => x.i).ToList();
        Assert.Equal(Messages.Length, items.Count);
        Assert.Equal(new[] { 1, 3, 5, 6 }, marked);   // the same messages the chat route marks
        Assert.Equal("Workspace knowledge.", items[1].GetProperty("content")[0].GetProperty("text").GetString());
        Assert.Equal("stage_synthesized_code", body.GetProperty("tool_choice").GetProperty("name").GetString());
        Assert.Contains(body.GetProperty("tools").EnumerateArray(), t => t.GetProperty("name").GetString() == "request_workspace_files");
        Assert.Equal("low", body.GetProperty("reasoning").GetProperty("effort").GetString());
        Assert.False(body.TryGetProperty("temperature", out _));
        Assert.Equal("run-key", body.GetProperty("prompt_cache_key").GetString());
    }

    [Theory]
    [InlineData(null, false, false, true)]
    [InlineData("https://api.openai.com/v1", false, false, true)]
    [InlineData("http://127.0.0.1:8000/v1", false, false, false)]   // the browser proxy stays on chat completions
    [InlineData(null, true, false, false)]                            // keeps proxy chats
    [InlineData(null, false, true, false)]                            // the hidden kill switch
    public void Openai_api_profiles_with_a_cache_setting_use_the_responses_api_unless_switched_off(string? baseUrl, bool keepsChats, bool killSwitch, bool expected)
    {
        var profile = new ModelProviderConfig { ProviderId = "openai", BaseUrl = baseUrl, KeepProxyChats = keepsChats, CacheRunContext = true };

        Assert.Equal(expected, profile.UsesOpenAiResponsesWhen(killSwitch));
        Assert.False((profile with { ProviderId = "gemini-openai" }).UsesOpenAiResponsesWhen(false));
        Assert.DoesNotContain("UsesOpenAiResponses", JsonSerializer.Serialize(profile));   // never written to settings.json
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]   // the outline cache works on chat completions too
    public void Openai_api_profiles_without_the_run_context_cache_stay_on_chat_completions(bool cacheRunContext, bool cacheOutline)
    {
        // Same quality on both routes (Luna comparison, 2026-11-25): Responses is used only for Phase 2 reusing Phase 1.
        var profile = new ModelProviderConfig { ProviderId = "openai", CacheRunContext = cacheRunContext, CacheDiscoveryOutline = cacheOutline };

        Assert.False(profile.UsesOpenAiResponsesWhen(forceChatCompletions: false));
    }

    private static List<int> MarkedIndexes(JsonElement body) =>
        body.GetProperty("messages").EnumerateArray()
            .Select((m, i) => (m, i))
            .Where(x => x.m.GetProperty("content").ValueKind == JsonValueKind.Array
                && x.m.GetProperty("content").EnumerateArray().Any(p => p.TryGetProperty("prompt_cache_breakpoint", out _)))
            .Select(x => x.i)
            .ToList();

    [Fact]
    public async Task Explicit_breakpoints_go_on_at_most_four_marked_messages()
    {
        var body = await SendAsync(explicitBreakpoints: true);

        var marked = MarkedIndexes(body);
        Assert.Equal(4, marked.Count);
        Assert.Equal(1, marked[0]);
        Assert.Equal(6, marked[^1]);
        var part = body.GetProperty("messages")[1].GetProperty("content")[0];
        Assert.Equal("Workspace knowledge.", part.GetProperty("text").GetString());
        Assert.Equal("explicit", part.GetProperty("prompt_cache_breakpoint").GetProperty("mode").GetString());
        Assert.False(part.TryGetProperty("cache_control", out _));
    }

    [Fact]
    public async Task Without_the_switch_the_request_is_unchanged()
    {
        var body = await SendAsync(explicitBreakpoints: false);

        Assert.Empty(MarkedIndexes(body));
        Assert.Equal(JsonValueKind.String, body.GetProperty("messages")[1].GetProperty("content").ValueKind);
    }

    [Fact]
    public async Task Other_providers_never_get_the_openai_marker()
    {
        var body = await SendAsync(explicitBreakpoints: true, providerId: "gemini-openai");

        Assert.Empty(MarkedIndexes(body));
    }

    [Theory]
    [InlineData("openai", null, false, true, true)]
    [InlineData("openai", "https://api.openai.com/v1", false, false, true)]
    [InlineData("openai", null, false, false, false)]                         // no cache setting
    [InlineData("openai", "http://127.0.0.1:8000/v1", false, true, false)]   // local local proxy / proxy
    [InlineData("openai", null, true, true, false)]                           // keeps proxy chats
    [InlineData("gemini-openai", null, false, true, false)]
    public void Markers_only_for_openai_api_profiles_with_a_cache_setting(
        string provider, string? baseUrl, bool keepsChats, bool cacheOutline, bool expected)
    {
        var profile = new ModelProviderConfig
        {
            ProviderId = provider, BaseUrl = baseUrl, KeepProxyChats = keepsChats,
            CacheDiscoveryOutline = cacheOutline, CacheRunContext = baseUrl != null && !cacheOutline,
        };

        Assert.Equal(expected, LlmServiceFactory.UsesOpenAiCacheBreakpoints(profile));
    }

    [Fact]
    public void Phase_2_on_another_effort_or_profile_cannot_reuse_phase_1()
    {
        var luna = new ModelProviderConfig { ProfileName = "Luna", ProviderId = "openai", ForcedToolChoiceOnlyWithoutReasoning = true, CacheRunContext = true };
        var lunaChat = luna with { BaseUrl = "https://openai-gateway.example/v1" };   // chat completions

        // OpenAI's own API goes through Responses: tools with thinking, the forced tool outside the key (rtools R2).
        Assert.Null(PromptCacheShape.RunContextMismatch(luna, "Low", luna, "low"));
        Assert.Null(PromptCacheShape.RunContextMismatch(luna, "None", luna, "none"));
        Assert.Equal("Phase 1 sends thinking low + tools, Phase 2 sends thinking None + tools",
            PromptCacheShape.RunContextMismatch(luna, "Low", luna, "None"));
        // On chat completions thinking means JSON, and each phase's strict schema is in the request (shape J1: 0).
        Assert.Contains("own strict JSON schema", PromptCacheShape.RunContextMismatch(lunaChat, "Low", lunaChat, "low"));
        Assert.Equal("Phase 1 sends thinking low + JSON, Phase 2 sends thinking None + tools",
            PromptCacheShape.RunContextMismatch(lunaChat, "Low", lunaChat, "None"));
        Assert.StartsWith("Phase 2 runs on another profile (Haiku)",
            PromptCacheShape.RunContextMismatch(luna, "Low", luna with { ProfileName = "Haiku" }, "Low"));
    }

    [Fact]
    public void Settings_notes_name_what_keeps_the_cache_from_holding()
    {
        var api = new ModelProviderConfig { ProfileName = "Luna", ProviderId = "openai", CacheRunContext = true };

        Assert.Empty(PromptCacheShape.SettingsNotes(api));
        Assert.Contains("not used", PromptCacheShape.SettingsNotes(api with { SynthesisReasoningEffort = "None" }).Single());   // Responses keeps Phase 1's
        Assert.Contains(PromptCacheShape.SettingsNotes(api with { BaseUrl = "https://openai-gateway.example/v1", SynthesisReasoningEffort = "None" }),
            note => note.Contains("fixed at None"));
        Assert.Empty(PromptCacheShape.SettingsNotes(api with { ForcedToolChoiceOnlyWithoutReasoning = true }));   // tools with thinking
        Assert.Contains("not used", PromptCacheShape.SettingsNotes(api with { ProviderId = "anthropic", SynthesisReasoningEffort = "None" }).Single());
        Assert.Contains("runs on Haiku", PromptCacheShape.SettingsNotes(api with { SynthesisProfileName = "Haiku" }).Single());
        Assert.Empty(PromptCacheShape.SettingsNotes(api with { KeepProxyChats = true, SynthesisReasoningEffort = "None" }));
        Assert.Empty(PromptCacheShape.SettingsNotes(api with { ProviderId = "gemini" }));   // tool mode: Phase 2 continues Phase 1
        Assert.Contains("native `gemini` provider", PromptCacheShape.SettingsNotes(api with { ProviderId = "gemini-openai" }).Single());
        var geminiJson = PromptCacheShape.SettingsNotes(api with { ProviderId = "gemini", SupportsForcedToolChoice = false });
        Assert.Contains("own strict JSON schema", geminiJson[0]);
        Assert.Contains("turn on forced tool choice", geminiJson[1]);
        Assert.Contains("not used while the run context is reused",
            PromptCacheShape.SettingsNotes(api with { ProviderId = "gemini", SynthesisReasoningEffort = "None" }).Single());
        Assert.Contains("Phase 2 cannot reuse Phase 1's cache",   // chat completions elsewhere: a forced tool or JSON per phase
            PromptCacheShape.SettingsNotes(api with { ForcedToolChoiceOnlyWithoutReasoning = true, ProviderId = "deepseek" }).Single());
    }
}
