using System.Collections.Concurrent;
using System.Reflection;
using System.Runtime.CompilerServices;
using WonderBuild.Core.Configuration;
using WonderBuild.Core.Llm;
using WonderBuild.Core.Llm.PromptCache;
using WonderBuild.Core.Telemetry;

namespace WonderBuild.Core.Orchestration.Tests.Pipelines;

/// <summary>
/// Phase 1 and Phase 2 keep their proxy chats on a profile that keeps them, and report each with the profile that
/// made it (docs/ask-context-modes.md, AC-3). The scripted model answers with a kept-chat handle when asked to keep one.
/// </summary>
[Collection("UserSettingsTests")] // StageFailoverExecutor records failovers in the telemetry singleton
public sealed class KeptChatPhaseTests
{
    private const string PlanJson = """{"level":"Low","notes":"n","changes":[]}""";

    [Fact]
    public async Task Phase1_OnAProfileThatKeepsChats_ReportsTheDesignChat()
    {
        var gateway = Profile("Gateway", keeps: true);
        var client = new ScriptedClient(_ => PlanJson);

        var progress = await PlanAsync(gateway, (gateway, client));

        Assert.True(Assert.Single(client.Requests).KeepChat);
        var kept = Assert.Single(progress, p => p.KeptChat != null).KeptChat!;
        Assert.Equal(new KeptChatHandle("wbchat-Gateway-1", gateway.ProfileName, PipelinePhases.Design, null), kept);
    }

    [Fact]
    public async Task Phase1_FailingOverToAProfileThatKeepsNoChats_ReportsNone()
    {
        var plain = Profile("Plain", keeps: false);
        var gateway = Profile("Gateway", keeps: true) with { FallbackProfileName = plain.ProfileName };
        var gatewayClient = new ScriptedClient(_ => throw new InvalidOperationException("gateway down"));
        var plainClient = new ScriptedClient(_ => PlanJson);

        var progress = await PlanAsync(gateway, (gateway, gatewayClient), (plain, plainClient));

        Assert.True(Assert.Single(gatewayClient.Requests).KeepChat);
        Assert.False(Assert.Single(plainClient.Requests).KeepChat);
        Assert.DoesNotContain(progress, p => p.KeptChat != null);
    }

    [Fact]
    public async Task Phase1_FailingOverToAProfileThatKeepsChats_NamesTheFallbackProfile()
    {
        var gateway = Profile("Gateway", keeps: true);
        var plain = Profile("Plain", keeps: false) with { FallbackProfileName = gateway.ProfileName };
        var gatewayClient = new ScriptedClient(_ => PlanJson);

        var progress = await PlanAsync(plain, (plain, new ScriptedClient(_ => throw new InvalidOperationException("down"))), (gateway, gatewayClient));

        Assert.Equal(gateway.ProfileName, Assert.Single(progress, p => p.KeptChat != null).KeptChat!.ProfileName);
    }

    [Theory]
    [InlineData(false, "direct")]
    [InlineData(true, "preferred")]
    public async Task Phase2_KeepsOneChatPerChange_KeyedByScopeAndChangeId(bool alternatives, string scope)
    {
        var gateway = Profile("Gateway", keeps: true);
        var client = new ScriptedClient(SingleAnswer);

        var progress = await SynthesizeAsync(new MutationSynthesisPhase(OrchestrationJsonContext.Default.Options, TestPrompts.Catalog, keepChats: true), gateway, client, MutationSynthesisMode.Parallel, alternatives);

        Assert.All(client.Requests, r => Assert.True(r.KeepChat));
        var kept = progress.Where(p => p.KeptChat != null).Select(p => p.KeptChat!).ToList();
        Assert.Equal(new[] { "c1", "c2" }, kept.Select(k => k.ChangeKey).OrderBy(k => k));
        Assert.All(kept, k => Assert.Equal(scope, k.ChangeScopeId));
        Assert.All(kept, k => Assert.Equal((gateway.ProfileName, PipelinePhases.Synthesis), (k.ProfileName, k.PhaseId)));
        Assert.Equal(2, kept.Select(k => k.Handle).Distinct().Count());
    }

    [Fact]
    public async Task Phase2_ABatchCall_ReportsItsChatForEveryChangeItAnswered()
    {
        var gateway = Profile("Gateway", keeps: true);
        var client = new ScriptedClient(_ => """{"mutations":[{"target_id":"c1","code":"    public int X { get; }"},{"target_id":"c2","code":"    public int Z { get; }"}]}""");

        var progress = await SynthesizeAsync(new MutationSynthesisPhase(OrchestrationJsonContext.Default.Options, TestPrompts.Catalog, keepChats: true), gateway, client, MutationSynthesisMode.Batch);

        Assert.Single(client.Requests);
        var kept = progress.Where(p => p.KeptChat != null).Select(p => p.KeptChat!).ToList();
        Assert.Equal(new[] { "c1", "c2" }, kept.Select(k => k.ChangeKey));
        Assert.All(kept, k => Assert.Equal("wbchat-Gateway-1", k.Handle));
    }

    [Fact]
    public async Task Phase2_OutsideARun_KeepsNoChats()
    {
        var gateway = Profile("Gateway", keeps: true);
        var client = new ScriptedClient(SingleAnswer);

        var progress = await SynthesizeAsync(new MutationSynthesisPhase(OrchestrationJsonContext.Default.Options, TestPrompts.Catalog), gateway, client, MutationSynthesisMode.Parallel);

        Assert.All(client.Requests, r => Assert.False(r.KeepChat));
        Assert.DoesNotContain(progress, p => p.KeptChat != null);
    }

    private static string SingleAnswer(LlmRequest request)
    {
        string prompt = string.Join("\n", request.Messages.Select(m => m.Content));
        string id = prompt.Contains("Add Z") ? "c2" : "c1";
        return $$"""{"target_id":"{{id}}","code":"    public int {{(id == "c1" ? "X" : "Z")}} { get; }"}""";
    }

    private static ModelProviderConfig Profile(string name, bool keeps) => new()
    {
        ProfileName = $"{name}",
        ProviderId = "scripted",
        ModelName = "scripted",
        KeepProxyChats = keeps,
        SupportsForcedToolChoice = false,
        MaxErrorRetriesBeforeFallback = 1,
        MaxConcurrentRequests = 1, // one request after another, so the scripted steps are taken in order
    };

    private static async Task<List<PromptExecutionProgress>> PlanAsync(
        ModelProviderConfig initial, params (ModelProviderConfig Profile, ScriptedClient Client)[] clients)
    {
        var profiles = clients.Select(c => c.Profile).ToList();
        var phase = new DesignPhase(new StageFailoverExecutor(FactoryWith(clients), initial, profiles), TestPrompts.Catalog);
        var composed = PromptLayoutComposer.Compose(
            new LedgerSnapshot(L0_SystemInstruction: "sys", L1_WorkspaceKnowledge: string.Empty),
            new RunSegment(R0_BaseContext: "base"),
            new PhaseTail(UserPrompt: "Plan it", OutputSpec: phase.CreateOutputSpec()),
            supportsForcedTools: false);

        var progress = new List<PromptExecutionProgress>();
        await foreach (var item in phase.ExecuteComposedAsync(composed, null, null, allowMissingFilesEject: false, onEjectTriggered: null, CancellationToken.None, onCompleted: _ => { }))
        {
            progress.Add(item);
        }

        return progress;
    }

    private static async Task<List<PromptExecutionProgress>> SynthesizeAsync(
        MutationSynthesisPhase phase, ModelProviderConfig profile, ScriptedClient client, MutationSynthesisMode mode, bool alternatives = false)
    {
        var targets = new List<TargetChangeItem>
        {
            new("c1", "src/Options.cs", "Add X", "X", MutationAction.InsertBefore, "    public int Y { get; }"),
            new("c2", "src/Options.cs", "Add Z", "Z", MutationAction.InsertBefore, "    public int W { get; }", ExecutionOrder: 2),
        };
        var outline = new TaskOutlineSchema { ArchitecturalNotes = "Add properties.", TargetChanges = targets };
        if (alternatives)
        {
            outline = outline with
            {
                TargetChanges = null,
                Alternatives = [new("other", "Other", "", false, targets), new("preferred", "Preferred", "", true, targets)]
            };
        }

        var progress = new List<PromptExecutionProgress>();
        await foreach (var item in phase.ExecuteAsync(
            client, profile,
            new LedgerSnapshot(L0_SystemInstruction: "sys", L1_WorkspaceKnowledge: string.Empty),
            new RunSegment(R0_BaseContext: "base"),
            outline, targets, "Add properties", attachments: null, isFallback: false, cachedContentName: null,
            new Dictionary<string, string>(), reasoningEffort: null, mode, CancellationToken.None))
        {
            progress.Add(item);
        }

        return progress;
    }

    // LlmServiceFactory caches clients by profile name in a private dictionary; seeding it keeps the run off the network.
    private static LlmServiceFactory FactoryWith(params (ModelProviderConfig Profile, ScriptedClient Client)[] clients)
    {
        var factory = new LlmServiceFactory(TestSettings.NewManager());
        var field = typeof(LlmServiceFactory).GetField("_clients", BindingFlags.Instance | BindingFlags.NonPublic)
            ?? throw new InvalidOperationException("LlmServiceFactory._clients was renamed; update this test seam.");
        var cache = (ConcurrentDictionary<string, ILlmClient>)field.GetValue(factory)!;
        foreach (var (profile, client) in clients) cache[profile.ProfileName] = client;
        return factory;
    }

    /// <summary>Answers each request; a request that keeps or continues a chat gets a handle "wbchat-{model}-{n}".</summary>
    private sealed class ScriptedClient : ILlmClient
    {
        private readonly Func<LlmRequest, string> _answer;
        private int _calls;

        public ScriptedClient(Func<LlmRequest, string> answer) => _answer = answer;

        public ConcurrentQueue<LlmRequest> Requests { get; } = new();
        public string ProviderId => "scripted";
        public string DefaultModel => "scripted";

        public Task<LlmResponse> GenerateAsync(LlmRequest request, CancellationToken ct = default) =>
            throw new NotSupportedException("The phases stream.");

        public IAsyncEnumerable<string> GenerateStreamAsync(LlmRequest request, CancellationToken ct = default) =>
            throw new NotSupportedException("Read through GenerateStreamWithUsageAsync.");

        public async IAsyncEnumerable<LlmStreamChunk> GenerateStreamWithUsageAsync(LlmRequest request, [EnumeratorCancellation] CancellationToken ct = default)
        {
            Requests.Enqueue(request);
            int call = Interlocked.Increment(ref _calls);
            await Task.Yield();
            string text = _answer(request);
            string? handle = request.KeepChat ? $"wbchat-{Owner}-{call}" : null;
            yield return new LlmStreamChunk(text, ChatHandle: handle);
        }

        public string Owner { get; init; } = "Gateway";
    }
}
