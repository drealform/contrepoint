using System.Collections.Concurrent;
using System.Runtime.CompilerServices;
using WonderBuild.Core.Configuration;
using WonderBuild.Core.Llm;
using WonderBuild.Core.Llm.PromptCache;
using WonderBuild.Core.Orchestration.Pipelines.Phases.Synthesis;

namespace WonderBuild.Core.Orchestration.Tests.Pipelines;

/// <summary>
/// Phase 2 continues the Phase 1 proxy chat with only its own part (ModelProviderConfig.CacheRunContext),
/// and falls back to today's complete request when continuing fails.
/// </summary>
public sealed class RunChatTests
{
    private const string Handle = "wbchat-plan-1";
    private const string Outline = "=== TARGET PROJECT SYMBOL OUTLINE (PHASE 1 EXTENDED) ===\n[src/Options.cs]\n  class Options\n=====";
    private const string OptionsBlock = "[File: src/Options.cs]\n```\nclass Options { public int Y { get; } }\n```\n";
    private const string ExampleBlock = "[File: src/Example.cs]\n```\nclass Example { }\n```\n";

    private static readonly string PlannedContext =
        $"{Outline}\n\n{RunContextSections.RequisitionedFilesHeader}\n{OptionsBlock}\n=====";

    // Phase 2 loaded an example file after the plan.
    private static readonly string Phase2Context =
        $"{Outline}\n\n{RunContextSections.RequisitionedFilesHeader}\n{OptionsBlock}\n{ExampleBlock}\n=====";

    [Fact]
    public void CanContinue_NeedsTheSetting_TheChatsProfile_AndNoFailure()
    {
        var chat = new RunChat(Handle, "Gateway", Array.Empty<string>());
        var gateway = Gateway();

        Assert.True(chat.CanContinue(gateway));
        Assert.True(chat.CanContinue(gateway with { MaxConcurrentRequests = 3 }));
        Assert.False(chat.CanContinue(gateway with { CacheRunContext = false }));
        Assert.False(chat.CanContinue(gateway with { KeepProxyChats = false }));
        Assert.False(chat.CanContinue(gateway with { ProfileName = "Other" }));

        chat.MarkFailed("gone");
        chat.MarkFailed("second reason is ignored");
        Assert.False(chat.CanContinue(gateway));
        Assert.False(chat.TryClaim(gateway));
        Assert.Equal("gone", chat.FailedReason);
    }

    [Fact]
    public void TryClaim_OneAtATime_EveryCallContinues_InParallel_OnlyTheFirst()
    {
        var sequential = new RunChat(Handle, "Gateway", Array.Empty<string>());
        Assert.True(sequential.TryClaim(Gateway()));
        Assert.True(sequential.TryClaim(Gateway()));

        var parallel = new RunChat(Handle, "Gateway", Array.Empty<string>());
        var threeAtOnce = Gateway() with { MaxConcurrentRequests = 3 };
        Assert.True(parallel.TryClaim(threeAtOnce));
        Assert.False(parallel.TryClaim(threeAtOnce));
        Assert.False(parallel.TryClaim(threeAtOnce));
    }

    [Fact]
    public async Task ParallelBatches_TheFirstContinuesTheChat_TheOthersSendTheCompleteRequestInFreshChats()
    {
        var client = new GatewayClient(BatchAnswerForPrompt);
        var chat = new RunChat(Handle, "Gateway", RunChat.FilesIn(PlannedContext));
        var targets = Enumerable.Range(1, 5)
            .Select(i => new TargetChangeItem($"c{i}", "src/Options.cs", $"Add P{i}", $"P{i}", MutationAction.InsertBefore,
                "    public int Y { get; }", ExecutionOrder: i))
            .ToList(); // two batches: c1-c3 and c4-c5

        var progress = await SynthesizeAsync(client, chat, MutationSynthesisMode.Batch, Gateway() with { MaxConcurrentRequests = 3 }, targets);

        var requests = client.Requests.ToList();
        Assert.Equal(2, requests.Count);
        var continued = Assert.Single(requests, r => r.ContinueChat == Handle);
        Assert.DoesNotContain(continued.Messages, m => m.Content.Contains("class Options"));
        var fresh = Assert.Single(requests, r => r.ContinueChat == null);
        Assert.True(fresh.KeepChat);
        Assert.Contains(fresh.Messages, m => m.Content.Contains("class Options"));
        Assert.Null(chat.FailedReason);
        Assert.Equal(5, progress.Count(p => p.StructuredPayload is MutationCodeResult { Succeeded: true }));
    }

    [Fact]
    public void FollowUp_SendsOnlyTheFilesTheChatHasNotSeen_ThenTheTail()
    {
        var chat = new RunChat(Handle, "Gateway", RunChat.FilesIn(PlannedContext));

        var (messages, newFiles) = chat.FollowUp(TestPrompts.Catalog, Ledger(), new RunSegment(Phase2Context, H0_ConversationJournal: "HISTORY"),
            new PhaseTail(UserPrompt: "Add X", TargetScope: "TARGETS"), supportsForcedTools: false, "phase2", "Phase 2");

        string text = Assert.Single(messages).Content;
        Assert.Equal(new[] { "src/Example.cs" }, newFiles);
        Assert.Contains("class Example", text);
        Assert.Contains(RunContextSections.RequisitionedFilesHeader, text);
        Assert.DoesNotContain("class Options", text);
        Assert.DoesNotContain("SYMBOL OUTLINE", text);
        Assert.DoesNotContain("HISTORY", text);
        Assert.Contains("TARGETS", text);
        Assert.Contains("Request: Add X", text);
        Assert.StartsWith(TestPrompts.Catalog.Get(WonderBuild.Core.Prompts.PromptIds.TaskSynthesisContinueChat).Trim(), text);

        chat.Sent(newFiles);
        var (again, none) = chat.FollowUp(TestPrompts.Catalog, Ledger(), new RunSegment(Phase2Context),
            new PhaseTail(UserPrompt: "Add X"), supportsForcedTools: false, "phase2", "Phase 2");
        Assert.Empty(none);
        Assert.DoesNotContain(RunContextSections.RequisitionedFilesHeader, Assert.Single(again).Content);
    }

    [Fact]
    public async Task Batch_ContinuesThePlanningChat_WithOnlyItsOwnPart()
    {
        var client = new GatewayClient(_ => BatchAnswer);
        var chat = new RunChat(Handle, "Gateway", RunChat.FilesIn(PlannedContext));

        var progress = await SynthesizeAsync(client, chat, MutationSynthesisMode.Batch);

        var request = Assert.Single(client.Requests);
        Assert.Equal(Handle, request.ContinueChat);
        Assert.False(request.KeepChat);
        string sent = string.Join("\n", request.Messages.Select(m => m.Content));
        Assert.DoesNotContain("class Options", sent);
        Assert.Contains("class Example", sent);
        Assert.Null(chat.FailedReason);
        Assert.All(progress.Where(p => p.KeptChat != null), p => Assert.Equal(Handle, p.KeptChat!.Handle));
        Assert.Equal(2, progress.Count(p => p.KeptChat != null));
    }

    [Fact]
    public async Task Batch_CountsWhatTheChatAlreadyHoldsAsCachedInput()
    {
        var client = new GatewayClient(_ => BatchAnswer);
        var chat = new RunChat(Handle, "Gateway", RunChat.FilesIn(PlannedContext));

        var progress = await SynthesizeAsync(client, chat, MutationSynthesisMode.Batch);

        var usage = progress.Last(p => p.Usage?.IsFinal == true).Usage!;
        int sent = TokenEstimator.EstimateTokens(Assert.Single(client.Requests).Messages);
        Assert.True(usage.CachedTokens > 0);
        Assert.Equal(sent + usage.CachedTokens, usage.InputTokens);
    }

    [Fact]
    public void ReusedTokens_AreTheCompleteRequestLessTheFollowUp_AndNoneOverTheApi()
    {
        var fresh = new[] { new LlmChatMessage(LlmRole.User, new string('x', 4000)), new LlmChatMessage(LlmRole.User, "tail") };
        var followUp = new[] { new LlmChatMessage(LlmRole.User, "tail") };
        var browser = new RunChat(Handle, "Gateway", Array.Empty<string>());
        var api = RunChat.OverApi(fresh, "answer", "Gateway", Array.Empty<string>());

        Assert.Equal(TokenEstimator.EstimateTokens(fresh) - TokenEstimator.EstimateTokens(followUp), browser.ReusedTokens(followUp, fresh));
        Assert.Equal(0, browser.ReusedTokens(fresh, followUp));
        Assert.Equal(0, api.ReusedTokens(followUp, fresh));
    }

    [Fact]
    public async Task Parallel_ContinuesTheChatForEveryChange_AndSendsANewFileOnlyOnce()
    {
        var client = new GatewayClient(SingleAnswer);
        var chat = new RunChat(Handle, "Gateway", RunChat.FilesIn(PlannedContext));

        await SynthesizeAsync(client, chat, MutationSynthesisMode.Parallel);

        var requests = client.Requests.ToList();
        Assert.Equal(2, requests.Count);
        Assert.All(requests, r => Assert.Equal(Handle, r.ContinueChat));
        Assert.Single(requests, r => r.Messages.Any(m => m.Content.Contains("class Example")));
    }

    [Fact]
    public async Task AFailedContinue_SendsTheCompleteRequest_AndStopsContinuing()
    {
        var client = new GatewayClient(r => r.ContinueChat != null ? throw new InvalidOperationException("Chat is no longer available") : SingleAnswer(r));
        var chat = new RunChat(Handle, "Gateway", RunChat.FilesIn(PlannedContext));

        var progress = await SynthesizeAsync(client, chat, MutationSynthesisMode.Parallel);

        var requests = client.Requests.ToList();
        Assert.Equal(3, requests.Count); // one failed continue, then two complete requests
        Assert.Equal(Handle, requests[0].ContinueChat);
        Assert.All(requests.Skip(1), r =>
        {
            Assert.Null(r.ContinueChat);
            Assert.True(r.KeepChat);
            Assert.Contains(r.Messages, m => m.Content.Contains("class Options"));
        });
        Assert.Contains("no longer available", chat.FailedReason);
        Assert.Equal(2, progress.Count(p => p.StructuredPayload is MutationCodeResult { Succeeded: true }));
    }

    [Fact]
    public async Task WithoutARunChat_Phase2SendsTheCompleteRequestAsBefore()
    {
        var client = new GatewayClient(_ => BatchAnswer);

        await SynthesizeAsync(client, runChat: null, MutationSynthesisMode.Batch);

        var request = Assert.Single(client.Requests);
        Assert.Null(request.ContinueChat);
        Assert.True(request.KeepChat);
        Assert.Contains(request.Messages, m => m.Content.Contains("class Options"));
    }

    private const string BatchAnswer =
        """{"mutations":[{"target_id":"c1","code":"    public int X { get; }"},{"target_id":"c2","code":"    public int Z { get; }"}]}""";

    private static string BatchAnswerForPrompt(LlmRequest request)
    {
        string prompt = string.Join("\n", request.Messages.Select(m => m.Content));
        var ids = Enumerable.Range(1, 9).Select(i => $"c{i}").Where(id => prompt.Contains($"Add P{id[1..]}"));
        return "{\"mutations\":[" + string.Join(",", ids.Select(id => $$"""{"target_id":"{{id}}","code":"    public int P{{id[1..]}} { get; }"}""")) + "]}";
    }

    private static string SingleAnswer(LlmRequest request)
    {
        string prompt = string.Join("\n", request.Messages.Select(m => m.Content));
        string id = prompt.Contains("Add Z") ? "c2" : "c1";
        return $$"""{"target_id":"{{id}}","code":"    public int {{(id == "c1" ? "X" : "Z")}} { get; }"}""";
    }

    private static ModelProviderConfig Gateway() => new()
    {
        ProfileName = "Gateway",
        ProviderId = "scripted",
        ModelName = "scripted",
        KeepProxyChats = true,
        CacheRunContext = true,
        SupportsForcedToolChoice = false,
        MaxErrorRetriesBeforeFallback = 1,
        MaxConcurrentRequests = 1,
    };

    private static LedgerSnapshot Ledger() => new(L0_SystemInstruction: "sys", L1_WorkspaceKnowledge: "KNOWLEDGE");

    private static async Task<List<PromptExecutionProgress>> SynthesizeAsync(
        GatewayClient client, RunChat? runChat, MutationSynthesisMode mode, ModelProviderConfig? profile = null,
        List<TargetChangeItem>? targets = null)
    {
        targets ??= new List<TargetChangeItem>
        {
            new("c1", "src/Options.cs", "Add X", "X", MutationAction.InsertBefore, "    public int Y { get; }"),
            new("c2", "src/Options.cs", "Add Z", "Z", MutationAction.InsertBefore, "    public int Y { get; }", ExecutionOrder: 2),
        };
        var outline = new TaskOutlineSchema { ArchitecturalNotes = "Add properties.", TargetChanges = targets };
        var phase = new MutationSynthesisPhase(OrchestrationJsonContext.Default.Options, TestPrompts.Catalog, keepChats: true);

        var progress = new List<PromptExecutionProgress>();
        await foreach (var item in phase.ExecuteAsync(
            client, profile ?? Gateway(), Ledger(), new RunSegment(Phase2Context),
            outline, targets, "Add properties", attachments: null, isFallback: false, cachedContentName: null,
            new Dictionary<string, string>(), reasoningEffort: null, mode, CancellationToken.None, runChat))
        {
            progress.Add(item);
        }

        return progress;
    }

    /// <summary>Like the gateway: a kept chat gets a new handle, a continued one answers with the handle it continued.</summary>
    private sealed class GatewayClient : ILlmClient
    {
        private readonly Func<LlmRequest, string> _answer;
        private int _calls;

        public GatewayClient(Func<LlmRequest, string> answer) => _answer = answer;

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
            string? handle = request.ContinueChat ?? (request.KeepChat ? $"wbchat-fresh-{call}" : null);
            yield return new LlmStreamChunk(text, ChatHandle: handle);
        }
    }
}
