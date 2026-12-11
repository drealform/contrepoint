using System.Collections.Concurrent;
using System.Net;
using System.Reflection;
using WonderBuild.Core.Configuration;
using WonderBuild.Core.Ipc;
using WonderBuild.Core.Llm;
using WonderBuild.Core.Orchestration.PromptCache.Sources;
using WonderBuild.Core.Orchestration.Tasks;

namespace WonderBuild.Core.Orchestration.Tests.Llm;

/// <summary>
/// An Ask in Continue chat mode end to end: the engine, the real adapter and OpenAI client, and the scripted gateway
/// (docs/ask-context-modes.md, AC-3, AC-4, AC-7).
/// </summary>
public sealed class ContinueChatAskTests
{
    private const string Handle = "wbchat-abc123def";
    private const string Question = "Why did the plan touch BetaRepository?";

    private readonly ModelProviderConfig _profile = new()
    {
        ProfileName = $"Gateway-{Guid.NewGuid():N}",
        ProviderId = "gateway",
        ModelName = "gemini-4-hydrogen",
        KeepProxyChats = true,
        SupportsForcedToolChoice = true,
        MaxErrorRetriesBeforeFallback = 3,
    };

    private int _editorReads;
    private readonly FakeEditorPeripheral _editor;

    public ContinueChatAskTests()
    {
        // Connected, but every read is counted: the kept chat holds the context, so the Ask reads nothing.
        _editor = new FakeEditorPeripheral
        {
            IsConnected = true,
            GetWorkspaceSymbolMapHandler = (_, _) => { Interlocked.Increment(ref _editorReads); return Task.FromResult<WorkspaceSymbolMapPayload?>(null); },
            GetActiveEditorContextHandler = _ => { Interlocked.Increment(ref _editorReads); return Task.FromResult<ActiveFileData?>(null); },
            GetWorkspaceKnowledgeHandler = _ => { Interlocked.Increment(ref _editorReads); return Task.FromResult<IReadOnlyList<WorkspaceKnowledgeFile>>(Array.Empty<WorkspaceKnowledgeFile>()); },
        };
    }

    [Fact]
    public async Task ContinueChatAsk_SendsOnlyTheShortQuestion_IntoTheKeptChat_AndReportsItsHandle()
    {
        var stub = new GatewayStub().Then(() => GatewayStub.Stream((Handle, "Because "), (Handle, "it reads it.")));

        var progress = await RunAsync(stub, Chat(_profile.ProfileName));

        var body = Assert.Single(stub.Bodies);
        Assert.Equal(Handle, body.GetProperty("wb_continue_chat").GetString());
        Assert.True(body.GetProperty("wb_keep_chat").GetBoolean());
        Assert.False(GatewayStub.Has(body, "tools"));
        var message = Assert.Single(body.GetProperty("messages").EnumerateArray());
        Assert.Equal("user", message.GetProperty("role").GetString());
        string text = message.GetProperty("content").GetString()!;
        Assert.StartsWith(TestPrompts.Catalog.Get(WonderBuild.Core.Prompts.PromptIds.AskContinueChat), text);
        Assert.Contains(TestPrompts.Catalog.Get(WonderBuild.Core.Prompts.PromptIds.AskConsultAsk), text);
        Assert.EndsWith(Question, text);

        Assert.Contains(progress, p => p.ContentSnapshot == "Because it reads it.");
        var kept = Assert.Single(progress, p => p.KeptChat != null).KeptChat!;
        Assert.Equal(new KeptChatHandle(Handle, _profile.ProfileName, ChatContinuation.AskPhaseId, null), kept);
        Assert.DoesNotContain(progress, p => p.StatusMessage?.StartsWith("Error:", StringComparison.Ordinal) == true);
        Assert.Equal(0, _editorReads);
    }

    [Fact]
    public async Task ContinueChatAsk_OnAnotherProfile_FailsWithoutSwitchingOrCalling()
    {
        var stub = new GatewayStub();

        var progress = await RunAsync(stub, Chat("Gemini Pro"));

        Assert.Equal("Error: The chat belongs to profile Gemini Pro; choose it to continue the chat.", Assert.Single(progress).StatusMessage);
        Assert.Empty(stub.Bodies);
    }

    [Fact]
    public async Task ContinueChatAsk_OnAGoneChat_FailsOnce_WithTheReason()
    {
        var stub = new GatewayStub().Then(() => GatewayStub.Error(HttpStatusCode.NotFound, "Chat abc123def is no longer available"));

        var progress = await RunAsync(stub, Chat(_profile.ProfileName));

        Assert.Single(stub.Bodies); // no retry: a retry could ask the question twice in the chat
        Assert.Equal(
            "Error: The proxy chat is no longer available. (Chat abc123def is no longer available)",
            Assert.Single(progress, p => p.StatusMessage?.StartsWith("Error:", StringComparison.Ordinal) == true).StatusMessage);
        Assert.DoesNotContain(progress, p => p.KeptChat != null);
    }

    [Fact]
    public async Task ContinueChatAsk_WithoutAKeptChat_Fails()
    {
        var progress = await RunAsync(new GatewayStub(), new AskContextRequest(AskContextMode.ContinueChat, Array.Empty<string>()));

        Assert.Equal(PromptExecutionEngine.NoKeptChatError, Assert.Single(progress).StatusMessage);
    }

    [Fact]
    public async Task TaskRunner_ReportsTheKeptChat_AndAFailedContinueFailsTheRun()
    {
        var stub = new GatewayStub()
            .Then(() => GatewayStub.Completion(Handle, "First answer."))
            .Then(() => GatewayStub.Error(HttpStatusCode.ServiceUnavailable, "Continue chat busy: retry in about 20 s"));
        var runner = new TaskRunner(Engine(stub));
        var profile = _profile with { UseStreaming = false };

        var answered = await runner.RunAsync(Request(profile, Chat(profile.ProfileName)));
        var busy = await runner.RunAsync(Request(profile, Chat(profile.ProfileName)));

        Assert.Equal(TaskRunStatus.Completed, answered.Status);
        Assert.Equal(new[] { new KeptChatHandle(Handle, profile.ProfileName, ChatContinuation.AskPhaseId, null) }, answered.KeptChats);
        Assert.Equal(TaskRunStatus.Failed, busy.Status);
        Assert.Contains("Continue chat busy", busy.ErrorMessage);
        Assert.Empty(busy.KeptChats);
    }

    private static AskContextRequest Chat(string profileName) =>
        new(AskContextMode.ContinueChat, Array.Empty<string>(), new KeptChatHandle(Handle, profileName, PipelinePhases.Design, null));

    private TaskRequest Request(ModelProviderConfig profile, AskContextRequest ask) => new(
        Guid.NewGuid(), Question, Settings(profile), PromptType: PromptType.Ask, AskContext: ask);

    private static RunSettings Settings(ModelProviderConfig profile) =>
        new(new[] { profile }, profile.ProfileName, false, MutationSynthesisMode.Parallel, false);

    private async Task<List<PromptExecutionProgress>> RunAsync(GatewayStub stub, AskContextRequest ask)
    {
        var options = new PromptExecutionOptions(Question, PromptType: PromptType.Ask, Settings: Settings(_profile), AskContext: ask);
        var progress = new List<PromptExecutionProgress>();
        await foreach (var item in Engine(stub).ExecuteStreamAsync(options)) progress.Add(item);
        return progress;
    }

    private PromptExecutionEngine Engine(GatewayStub stub) =>
        new(FactoryWith(_profile.ProfileName, stub.Adapter()), TestPrompts.Catalog, TestSettings.NewManager(), _editor, astSource: new WorkspaceSymbolContextSource(_editor));

    // LlmServiceFactory caches clients by profile name in a private dictionary; seeding it keeps the run off the network.
    private static LlmServiceFactory FactoryWith(string profileName, ILlmClient client)
    {
        var factory = new LlmServiceFactory(TestSettings.NewManager());
        var field = typeof(LlmServiceFactory).GetField("_clients", BindingFlags.Instance | BindingFlags.NonPublic)
            ?? throw new InvalidOperationException("LlmServiceFactory._clients was renamed; update this test seam.");
        ((ConcurrentDictionary<string, ILlmClient>)field.GetValue(factory)!)[profileName] = client;
        return factory;
    }
}
