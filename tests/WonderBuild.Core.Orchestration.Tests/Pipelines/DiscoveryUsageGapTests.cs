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

/// <summary>Usages a task asked for are required: when the editor cannot look them up, discovery asks what to do.</summary>
public sealed class DiscoveryUsageGapTests
{
    private static readonly ModelProviderConfig Profile = new()
    {
        ProfileName = "TestProfile",
        ProviderId = "openai",
        ModelName = "gpt-4o",
        ApiKey = "test-key"
    };

    private const string DiscoveryReply = """{"intent":"rename","required_files":["src/Core/Billing.cs"],"usage_symbols":["BillingService.Charge"]}""";

    private static readonly LanguageIndexStatusPayload Incomplete = new("csharp", 3, new[] { "tests/Core.Tests/Core.Tests.csproj" });

    [Fact]
    public async Task Cancel_StopsTheRun_BeforePlanning_AndSaysWhy()
    {
        var asked = new List<UsageGap>();
        var (run, statuses, lookups) = await RunDiscoveryAsync(
            new[] { Incomplete }, (gap, _) => { asked.Add(gap); return Task.FromResult(UsageGapChoice.Cancel); });

        Assert.True(run.Stopped);
        var gap = Assert.Single(asked);
        Assert.Equal(new[] { "BillingService.Charge" }, gap.Symbols);
        Assert.Equal(Incomplete.UnloadedProjects, gap.UnloadedProjects);
        Assert.Single(lookups);
        var status = Assert.Single(statuses);
        Assert.StartsWith(PromptExecutionEngine.CancelledBeforeStartPrefix, status); // the task ends Cancelled, not Failed
        Assert.Contains("not loaded 1 of 3 C# projects", status);
    }

    [Fact]
    public async Task Retry_LooksTheUsagesUpAgain_AndGoesOnWithoutANote_OnceTheIndexIsComplete()
    {
        int asked = 0;
        var (run, statuses, lookups) = await RunDiscoveryAsync(
            new[] { Incomplete, null }, (_, _) => { asked++; return Task.FromResult(UsageGapChoice.Retry); });

        Assert.False(run.Stopped);
        Assert.Equal(1, asked);
        Assert.Equal(2, lookups.Count);
        Assert.Empty(statuses);
        Assert.Null(run.MissingUsages); // found on the retry: nothing missing for the check after the plan
        Assert.DoesNotContain("could not be looked up", run.HydratedContent);
    }

    [Fact]
    public async Task ContinueWithout_GoesOn_AndTellsTheModelWhichProjectsAreMissing()
    {
        var (run, statuses, lookups) = await RunDiscoveryAsync(
            new[] { Incomplete }, (_, _) => Task.FromResult(UsageGapChoice.ContinueWithout));

        Assert.False(run.Stopped);
        Assert.Single(lookups);
        Assert.Empty(statuses);
        Assert.Contains("tests/Core.Tests/Core.Tests.csproj", run.HydratedContent);
        Assert.Equal("the editor has not loaded 1 of 3 C# projects", run.MissingUsages); // the check after the plan says so too
    }

    [Fact]
    public async Task ACompleteIndex_AsksNothing()
    {
        int asked = 0;
        var (run, _, _) = await RunDiscoveryAsync(
            new LanguageIndexStatusPayload?[] { null }, (_, _) => { asked++; return Task.FromResult(UsageGapChoice.Cancel); });

        Assert.False(run.Stopped);
        Assert.Equal(0, asked);
    }

    [Fact]
    public async Task WithoutAPolicy_TheRunGoesOnWithoutAsking()
    {
        var (run, statuses, _) = await RunDiscoveryAsync(new[] { Incomplete }, policy: null);

        Assert.False(run.Stopped);
        Assert.Empty(statuses);
    }

    // Phase 0 read its call's progress and dropped it, so a long call on a large outline showed nothing until it ended.
    [Fact]
    public async Task ThePhase0Call_PassesItsLogLinesOnWhileItRuns_ButNeverItsText()
    {
        var factory = new LlmServiceFactory(TestSettings.NewManager());
        var clients = typeof(LlmServiceFactory).GetField("_clients", BindingFlags.Instance | BindingFlags.NonPublic)!;
        ((ConcurrentDictionary<string, ILlmClient>)clients.GetValue(factory)!)[Profile.ProfileName] = new ScriptedClient(DiscoveryReply);
        var discovery = new WorkspaceDiscoveryPhase(factory, TestPrompts.Catalog, OrchestrationJsonContext.Default.Options);
        var passedOn = new List<PromptExecutionProgress>();

        var result = await discovery.RequestFilesAsync(
            new LedgerSnapshot("sys", "knowledge"), "Rename Charge to Bill", attachments: null, "=== OUTLINE ===", Profile,
            reasoningEffort: null, conversationJournal: null, new[] { Profile }, CancellationToken.None, onProgress: passedOn.Add);

        Assert.True(result.Succeeded, result.FailureReason);
        Assert.Contains(passedOn, p => p.LogMessage != null);
        Assert.All(passedOn, p =>
        {
            Assert.Equal(string.Empty, p.ContentSnapshot);
            Assert.Null(p.Chunk);
            Assert.Null(p.StructuredPayload);
            Assert.True(p.Usage is not { IsFinal: true });
        });
    }

    /// <summary>One discovery run; each lookup answers with the next index status (the last one repeats).</summary>
    private static async Task<(PipelineRun Run, List<string> Statuses, List<ReferenceExcerptsRequest> Lookups)> RunDiscoveryAsync(
        IReadOnlyList<LanguageIndexStatusPayload?> indexPerLookup, UsageGapPolicy? policy)
    {
        var map = new WorkspaceSymbolMapPayload(new[]
        {
            new FileSymbolOutline("src/Core/Billing.cs", new[]
            {
                new OutlineSymbol("BillingService", "class", 1, 20, new[] { new OutlineSymbol("Charge()", "method", 5, 10) })
            })
        }, WorkspaceRoot: "C:/Fake");

        var lookups = new List<ReferenceExcerptsRequest>();
        var peripheral = new FakeEditorPeripheral
        {
            ReadFilesBatchHandler = (paths, _) => Task.FromResult<IReadOnlyList<(string, string)>>(
                paths.Select(p => (p, "class BillingService { void Charge() {} }")).ToList()),
            GetReferenceExcerptsHandler = (request, _) =>
            {
                lookups.Add(request);
                var index = indexPerLookup[Math.Min(lookups.Count, indexPerLookup.Count) - 1];
                return Task.FromResult(new ReferenceExcerptsPayload(
                    Array.Empty<ReferenceExcerpt>(), Array.Empty<string>(), Array.Empty<string>(), index));
            }
        };

        var factory = new LlmServiceFactory(TestSettings.NewManager());
        var clients = typeof(LlmServiceFactory).GetField("_clients", BindingFlags.Instance | BindingFlags.NonPublic)!;
        ((ConcurrentDictionary<string, ILlmClient>)clients.GetValue(factory)!)[Profile.ProfileName] = new ScriptedClient(DiscoveryReply);

        var astSource = new WorkspaceSymbolContextSource(peripheral);
        var hydration = new WorkspaceHydrationPhase(peripheral);
        var context = new RunContextExpander(peripheral, hydration, astSource, null);
        var discovery = new WorkspaceDiscoveryPhase(factory, TestPrompts.Catalog, OrchestrationJsonContext.Default.Options);
        var stage = new DiscoveryStage(peripheral, astSource, discovery, hydration, new ReferenceExcerptPhase(peripheral), context, Profile);

        var settings = new RunSettings(
            AgentProfiles: new[] { Profile },
            ActiveProfileName: Profile.ProfileName,
            NarrowPhase2Outline: true,
            MutationSynthesisMode: MutationSynthesisMode.Batch,
            LimitFileInventoryToScope: true,
            EnableArchitectureDag: false);

        // Names no symbol of the map, so nothing is looked up early (EarlyUsageLookupTests) and every lookup counted is the
        // one discovery's answer asked for.
        var run = new PipelineRun(
            new LedgerSnapshot("sys", "knowledge"), new RunSegment(string.Empty), "Use the word the invoices use",
            attachments: null, AttachmentPhases.Default, reasoningEffort: null, scopePatterns: null, isQuickMode: false,
            precomputedPhase0Ast: "=== OUTLINE ===", settings: settings)
        {
            PrecomputedSymbolMap = map,
            ResolveUsageGap = policy
        };

        var statuses = new List<string>();
        await foreach (var progress in stage.RunAsync(run, CancellationToken.None))
        {
            if (!string.IsNullOrEmpty(progress.StatusMessage)) statuses.Add(progress.StatusMessage);
        }

        return (run, statuses, lookups);
    }

    private sealed class ScriptedClient : ILlmClient
    {
        private readonly string _reply;

        public ScriptedClient(string reply) => _reply = reply;
        public string ProviderId => "scripted";
        public string DefaultModel => "scripted";

        public Task<LlmResponse> GenerateAsync(LlmRequest request, CancellationToken ct = default) => throw new NotSupportedException();

        public async IAsyncEnumerable<string> GenerateStreamAsync(LlmRequest request, [EnumeratorCancellation] CancellationToken ct = default)
        {
            await Task.Yield();
            yield return _reply;
        }
    }
}
