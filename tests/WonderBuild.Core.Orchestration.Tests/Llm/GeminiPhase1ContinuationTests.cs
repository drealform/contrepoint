using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using WonderBuild.Core.Llm;
using WonderBuild.Core.Llm.PromptCache;
using WonderBuild.Core.Llm.Providers;
using WonderBuild.Core.Llm.Schemas;
using WonderBuild.Core.Llm.Transport;
using WonderBuild.Core.Orchestration.Pipelines.Phases.Synthesis;
using WonderBuild.Core.Orchestration.PromptCache;
using WonderBuild.Core.Orchestration.Schemas;
using WonderBuild.Tests.Shared;
using Xunit;

namespace WonderBuild.Core.Tests.Llm;

/// <summary>
/// Gemini reuses a cached request only for a later one with the same request settings that is at least as long
/// (measured live, 2026-11). With "Reuse the run context in Phase 2" on, a native
/// Gemini profile in tool mode names no tool in the request (the prompt does) and Phase 2 resends Phase 1's request and
/// answer before its own message (RunChat.OverApi).
/// </summary>
public sealed class GeminiPhase1ContinuationTests
{
    private static readonly ModelProviderConfig Gemini = new()
    {
        ProfileName = "Hydrogen", ProviderId = "gemini", ModelName = "gemini-4-hydrogen", CacheRunContext = true,
        MaxConcurrentRequests = 4,
    };

    private static StructuredOutputSpec Spec() => OrchestrationToolSpecs.StageSynthesizedCode(TestPrompts.Catalog);

    private static LlmRequest Request(bool anyTool) => new(
        Messages: new List<LlmChatMessage> { new(LlmRole.System, "System."), new(LlmRole.User, "Do the task") },
        Output: Spec(),
        UseToolCall: true,
        AnyTool: anyTool);

    private static JsonElement ToolConfig(bool anyTool)
    {
        OrchestrationToolInitializer.Register(TestPrompts.Catalog);
        var payload = new GeminiClient(Gemini).BuildGeminiPayload(Request(anyTool), Gemini.ModelName);
        return JsonDocument.Parse(JsonSerializer.Serialize(payload["toolConfig"])).RootElement.GetProperty("functionCallingConfig").Clone();
    }

    [Fact]
    public void The_request_names_the_tool_unless_any_tool_is_asked()
    {
        Assert.Equal("ANY", ToolConfig(anyTool: true).GetProperty("mode").GetString());
        Assert.False(ToolConfig(anyTool: true).TryGetProperty("allowedFunctionNames", out _));
        Assert.Equal("stage_synthesized_code", ToolConfig(anyTool: false).GetProperty("allowedFunctionNames")[0].GetString());
    }

    [Theory]
    [InlineData("gemini", true, false, "low", true)]
    [InlineData("gemini", false, false, "low", false)]          // the setting is off
    [InlineData("gemini", true, true, "low", false)]            // proxy chats continue instead
    [InlineData("gemini-openai", true, false, "low", false)]    // only the native API continues Phase 1
    [InlineData("openai", true, false, "none", false)]
    public void Any_tool_only_for_native_gemini_in_tool_mode_with_the_run_context_cache(
        string provider, bool cacheRunContext, bool keepsChats, string effort, bool expected)
    {
        var profile = Gemini with { ProviderId = provider, CacheRunContext = cacheRunContext, KeepProxyChats = keepsChats };

        var request = LlmTransportDispatcher.BuildTransportRequest(
            new List<LlmChatMessage> { new(LlmRole.User, "Do the task") }, profile, effort, Spec(), cachedContentName: null);

        Assert.Equal(expected, request.AnyTool);
        Assert.True(request.UseToolCall);
    }

    [Fact]
    public void Json_mode_never_asks_for_any_tool()
    {
        var thinkingJson = Gemini with { ForcedToolChoiceOnlyWithoutReasoning = true };

        var request = LlmTransportDispatcher.BuildTransportRequest(
            new List<LlmChatMessage> { new(LlmRole.User, "Do the task") }, thinkingJson, "low", Spec(), cachedContentName: null);

        Assert.False(request.UseToolCall);
        Assert.False(request.AnyTool);
        Assert.False(PromptCacheShape.ContinuesPhase1(thinkingJson, "low"));
    }

    private sealed class ScriptedHandler : HttpMessageHandler
    {
        private readonly Queue<string> _bodies;
        public List<string> Requests { get; } = new();

        public ScriptedHandler(params string[] bodies) => _bodies = new Queue<string>(bodies);

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Requests.Add(await request.Content!.ReadAsStringAsync(cancellationToken));
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(_bodies.Dequeue(), Encoding.UTF8, "text/event-stream") };
        }
    }

    private static string Reply(string tool, string args, int prompt, int output, int cached) =>
        "{\"candidates\":[{\"content\":{\"parts\":[{\"functionCall\":{\"name\":\"" + tool + "\",\"args\":" + args + "}}]},\"finishReason\":\"STOP\"}]," +
        $"\"usageMetadata\":{{\"promptTokenCount\":{prompt},\"candidatesTokenCount\":{output},\"totalTokenCount\":{prompt + output},\"cachedContentTokenCount\":{cached}}}}}";

    [Fact]
    public async Task A_streamed_call_to_another_tool_is_asked_once_more_and_usage_counts_both()
    {
        OrchestrationToolInitializer.Register(TestPrompts.Catalog);
        var handler = new ScriptedHandler(
            "data: " + Reply("request_workspace_files", "{\"files\":[\"a.cs\"]}", 100, 10, 50) + "\n\n",
            "data: " + Reply("stage_synthesized_code", "{\"code\":\"x\"}", 120, 20, 90) + "\n\n");
        var client = new GeminiClient(Gemini, new HttpClient(handler));

        var chunks = new List<LlmStreamChunk>();
        await foreach (var chunk in client.GenerateStreamWithUsageAsync(Request(anyTool: true))) chunks.Add(chunk);

        Assert.Equal("{\"code\":\"x\"}", string.Concat(chunks.Where(c => !c.IsReasoning).Select(c => c.Text)));
        Assert.Equal(2, handler.Requests.Count);
        Assert.Contains("tool with the complete result", handler.Requests[1]);   // the reminder (JSON escapes its backticks)
        var usage = chunks.Last(c => c.Usage != null).Usage!;
        Assert.Equal((220, 30, 140), (usage.InputTokens, usage.OutputTokens, usage.CachedTokens));
    }

    [Fact]
    public async Task A_call_to_another_tool_is_asked_once_more_without_streaming_too()
    {
        OrchestrationToolInitializer.Register(TestPrompts.Catalog);
        var handler = new ScriptedHandler(
            Reply("request_workspace_files", "{\"files\":[]}", 100, 10, 50),
            Reply("stage_synthesized_code", "{\"code\":\"x\"}", 120, 20, 90));
        var client = new GeminiClient(Gemini, new HttpClient(handler));

        var response = await client.GenerateAsync(Request(anyTool: true));

        Assert.Equal("{\"code\":\"x\"}", response.Content);
        Assert.Equal((220, 30, 140), (response.PromptTokens, response.CompletionTokens, response.CachedTokens));
    }

    [Fact]
    public async Task A_forced_tool_is_not_asked_again()
    {
        OrchestrationToolInitializer.Register(TestPrompts.Catalog);
        var handler = new ScriptedHandler(Reply("request_workspace_files", "{\"files\":[]}", 100, 10, 0));
        var client = new GeminiClient(Gemini, new HttpClient(handler));

        await Assert.ThrowsAsync<System.InvalidOperationException>(() => client.GenerateAsync(Request(anyTool: false)));
        Assert.Single(handler.Requests);
    }

    [Fact]
    public void Phase_2_over_the_api_resends_phase_1s_request_and_answer_before_its_follow_up()
    {
        var phase1 = new List<LlmChatMessage>
        {
            new(LlmRole.System, "System."), new(LlmRole.User, "Knowledge."), new(LlmRole.Assistant, "Ready."),
            new(LlmRole.User, "Run context."), new(LlmRole.User, "Plan it.\n\nOUTPUT: call submit_change_set"),
        };
        var chat = RunChat.OverApi(phase1, "{\"plan\":1}", Gemini.ProfileName, sentFiles: new string[0]);
        var ledger = new LedgerSnapshot(L0_SystemInstruction: "System.", L1_WorkspaceKnowledge: "Knowledge.");
        // Parts on the segment must not take the continue note out of the follow-up.
        var segment = new RunSegment(R0_BaseContext: "Run context.") { CacheParts = new[] { "Run context." } };
        var tail = new PhaseTail(UserPrompt: "Do the work", OutputSpec: Spec());

        var (messages, newFiles) = chat.FollowUp(TestPrompts.Catalog, ledger, segment, tail, true, "p2", "Phase 2");

        Assert.True(chat.TryClaim(Gemini));
        Assert.True(chat.TryClaim(Gemini));                       // every call continues; the API has no chat to share
        Assert.False(chat.TryClaim(Gemini with { ProfileName = "Other" }));
        Assert.Equal(phase1.Count + 2, messages.Count);
        Assert.Equal(phase1, messages.Take(phase1.Count));
        Assert.Equal(new LlmChatMessage(LlmRole.Assistant, "{\"plan\":1}"), messages[phase1.Count]);
        Assert.Contains(TestPrompts.Catalog.Get(WonderBuild.Core.Prompts.PromptIds.TaskSynthesisContinueChat).Trim(), messages[^1].Content);
        Assert.Empty(newFiles);
        Assert.Null(chat.Handle);
    }
}
