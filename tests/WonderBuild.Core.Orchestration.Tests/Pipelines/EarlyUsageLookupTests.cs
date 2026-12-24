using System.Collections.Concurrent;
using System.Reflection;
using System.Runtime.CompilerServices;
using WonderBuild.Core.Configuration;
using WonderBuild.Core.Ipc;
using WonderBuild.Core.Llm;
using WonderBuild.Core.Llm.PromptCache;
using WonderBuild.Core.Orchestration.Pipelines.Stages;
using WonderBuild.Core.Orchestration.PromptCache.Sources;

namespace WonderBuild.Core.Orchestration.Tests.Pipelines;

/// <summary>The usages of what the prompt names are looked up while the discovery call runs.</summary>
public sealed class EarlyUsageLookupTests
{
    private static readonly string[] None = Array.Empty<string>();

    private static ReferenceExcerpt Excerpt(string symbol, string file) => new(symbol, file, 1, 3, null, $"uses {symbol}");

    private static ReferenceExcerptsPayload Found(ReferenceExcerptsRequest request) =>
        new(request.Symbols.Select(s => Excerpt(s, $"src/{s}.cs")).ToList(), None);

    private static (ReferenceExcerptPhase Phase, List<string> Asked) PhaseAnswering(params Func<ReferenceExcerptsRequest, Task<ReferenceExcerptsPayload>>[] answers)
    {
        var asked = new List<string>();
        return (new ReferenceExcerptPhase(new FakeEditorPeripheral
        {
            GetReferenceExcerptsHandler = (request, _) =>
            {
                asked.Add(string.Join("+", request.Symbols));
                return answers[Math.Min(asked.Count, answers.Length) - 1](request);
            }
        }), asked);
    }

    private static Task<ReferenceExcerptPhase.Result> Fetch(ReferenceExcerptPhase phase, ReferenceExcerptPhase.EarlyLookup? early, params string[] symbols) =>
        phase.FetchAsync(symbols, None, null, null, CancellationToken.None, early);

    [Fact]
    public async Task OnlyTheOtherSymbolsAreAsked_AndTheAnswerIsAsOneLookupGivesIt()
    {
        var (phase, asked) = PhaseAnswering(r => Task.FromResult(Found(r)));
        var early = phase.StartLookUp(new[] { "A.Early", "A.NotNeeded" }, CancellationToken.None);

        var result = await Fetch(phase, early, "B.Model", "A.Early");
        var plain = await Fetch(phase, null, "B.Model", "A.Early");

        Assert.Equal(new[] { "A.Early+A.NotNeeded", "B.Model", "B.Model+A.Early" }, asked);
        Assert.Equal(plain.Context, result.Context);
        Assert.Equal(new[] { "B.Model", "A.Early" }, result.Lookup!.Symbols);
        Assert.Equal(new[] { "B.Model", "A.Early" }, result.Lookup.Excerpts.Select(e => e.Symbol));
        Assert.Null(result.Gap);
    }

    public static TheoryData<string> PartialAnswers => new() { "failed", "unresolved", "not checked", "projects not loaded" };

    [Theory]
    [MemberData(nameof(PartialAnswers))]
    public async Task AnEarlyLookupThatEndedWithoutAFullAnswer_IsAskedAgain(string kind)
    {
        var (phase, asked) = PhaseAnswering(
            r => kind switch
            {
                "failed" => Task.FromException<ReferenceExcerptsPayload>(new InvalidOperationException("loading")),
                "unresolved" => Task.FromResult(new ReferenceExcerptsPayload(Array.Empty<ReferenceExcerpt>(), r.Symbols)),
                "not checked" => Task.FromResult(new ReferenceExcerptsPayload(Array.Empty<ReferenceExcerpt>(), None, NotCheckedSymbols: r.Symbols)),
                _ => Task.FromResult(Found(r) with { LanguageIndex = new LanguageIndexStatusPayload("csharp", 2, new[] { "a.csproj" }) })
            },
            r => Task.FromResult(Found(r)));
        var early = phase.StartLookUp(new[] { "A.Early" }, CancellationToken.None);

        var result = await Fetch(phase, early, "B.Model", "A.Early");

        Assert.Equal(new[] { "A.Early", "B.Model+A.Early" }, asked);
        Assert.Equal(2, result.Lookup!.Excerpts.Count);
        Assert.Null(result.Gap);
    }

    [Fact]
    public async Task OneStillRunning_IsWaitedFor_AndTakenAsItIs_WhileTheOthersAreAsked()
    {
        var slow = new TaskCompletionSource<ReferenceExcerptsPayload>(TaskCreationOptions.RunContinuationsAsynchronously);
        var (phase, asked) = PhaseAnswering(_ => slow.Task, r => Task.FromResult(Found(r)));
        var early = phase.StartLookUp(new[] { "A.Early" }, CancellationToken.None);

        var fetching = Fetch(phase, early, "B.Model", "A.Early");
        Assert.False(fetching.IsCompleted);
        Assert.Equal(new[] { "A.Early", "B.Model" }, asked); // at the same time, not after it
        slow.SetResult(new ReferenceExcerptsPayload(Array.Empty<ReferenceExcerpt>(), None, NotCheckedSymbols: new[] { "A.Early" }));
        var result = await fetching;

        Assert.Equal(2, asked.Count);
        Assert.Contains("could not look up all usages of A.Early", result.Context);
        Assert.Equal(new[] { "B.Model" }, result.Lookup!.Symbols);
    }

    [Fact]
    public void NothingNamed_StartsNothing()
    {
        var (phase, asked) = PhaseAnswering(r => Task.FromResult(Found(r)));
        Assert.Null(phase.StartLookUp(new[] { " " }, CancellationToken.None));
        Assert.Empty(asked);
    }

    [Fact]
    public async Task ATask_StartsTheLookupBeforeTheDiscoveryCallAnswers_AndAsksOnce()
    {
        var profile = new ModelProviderConfig { ProfileName = "TestProfile", ProviderId = "openai", ModelName = "gpt-4o", ApiKey = "test-key" };
        var map = new WorkspaceSymbolMapPayload(new[]
        {
            new FileSymbolOutline("src/Core/Billing.cs", new[]
            {
                new OutlineSymbol("BillingService", "class", 1, 20, new[] { new OutlineSymbol("ChargeCustomer()", "method", 5, 10) })
            })
        }, WorkspaceRoot: "C:/Fake");
        var events = new ConcurrentQueue<string>();
        var lookupAsked = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var peripheral = new FakeEditorPeripheral
        {
            ReadFilesBatchHandler = (paths, _) => Task.FromResult<IReadOnlyList<(string, string)>>(paths.Select(p => (p, "class BillingService { }")).ToList()),
            GetReferenceExcerptsHandler = (request, _) =>
            {
                events.Enqueue("lookup " + string.Join("+", request.Symbols));
                lookupAsked.TrySetResult();
                return Task.FromResult(new ReferenceExcerptsPayload(new[] { Excerpt("BillingService.ChargeCustomer", "src/Core/Caller.cs") }, None));
            }
        };
        var factory = new LlmServiceFactory(TestSettings.NewManager());
        var clients = typeof(LlmServiceFactory).GetField("_clients", BindingFlags.Instance | BindingFlags.NonPublic)!;
        ((ConcurrentDictionary<string, ILlmClient>)clients.GetValue(factory)!)[profile.ProfileName] = new WaitingClient(
            lookupAsked.Task, () => events.Enqueue("discovery answers"),
            """{"intent":"rename","required_files":["src/Core/Billing.cs"],"usage_symbols":["BillingService.ChargeCustomer"]}""");

        var astSource = new WorkspaceSymbolContextSource(peripheral);
        var hydration = new WorkspaceHydrationPhase(peripheral);
        var stage = new DiscoveryStage(
            peripheral, astSource, new WorkspaceDiscoveryPhase(factory, TestPrompts.Catalog, OrchestrationJsonContext.Default.Options), hydration,
            new ReferenceExcerptPhase(peripheral), new RunContextExpander(peripheral, hydration, astSource, null), profile);
        var run = new PipelineRun(
            new LedgerSnapshot("sys", "knowledge"), new RunSegment(string.Empty), "Rename BillingService.ChargeCustomer to Bill",
            attachments: null, AttachmentPhases.Default, reasoningEffort: null, scopePatterns: null, isQuickMode: false,
            precomputedPhase0Ast: "=== OUTLINE ===", settings: new RunSettings(
                AgentProfiles: new[] { profile }, ActiveProfileName: profile.ProfileName, NarrowPhase2Outline: true,
                MutationSynthesisMode: MutationSynthesisMode.Batch, LimitFileInventoryToScope: true, EnableArchitectureDag: false))
        {
            PrecomputedSymbolMap = map
        };

        await foreach (var _ in stage.RunAsync(run, CancellationToken.None)) { }

        Assert.Equal(new[] { "lookup BillingService.ChargeCustomer", "discovery answers" }, events);
        Assert.Contains("uses BillingService.ChargeCustomer", run.HydratedContent);
    }

    /// <summary>Answers once the lookup was asked; after 5 s without one it answers anyway, and the order shows the failure.</summary>
    private sealed class WaitingClient(Task before, Action answering, string reply) : ILlmClient
    {
        public string ProviderId => "scripted";
        public string DefaultModel => "scripted";

        public Task<LlmResponse> GenerateAsync(LlmRequest request, CancellationToken ct = default) => throw new NotSupportedException();

        public async IAsyncEnumerable<string> GenerateStreamAsync(LlmRequest request, [EnumeratorCancellation] CancellationToken ct = default)
        {
            await Task.WhenAny(before, Task.Delay(TimeSpan.FromSeconds(5), ct));
            answering();
            yield return reply;
        }
    }
}
