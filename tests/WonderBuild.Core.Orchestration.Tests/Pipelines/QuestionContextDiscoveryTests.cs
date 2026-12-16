using System.Collections.Concurrent;
using System.Reflection;
using System.Runtime.CompilerServices;
using WonderBuild.Core.Configuration;
using WonderBuild.Core.Ipc;
using WonderBuild.Core.Llm;
using WonderBuild.Core.Llm.PromptCache;
using WonderBuild.Core.Orchestration.Pipelines;
using WonderBuild.Core.Orchestration.Pipelines.Phases;
using WonderBuild.Core.Orchestration.Pipelines.Stages;
using WonderBuild.Core.Orchestration.PromptCache.Sources;
using WonderBuild.Core.Prompts;
using WonderBuild.Core.Telemetry;

namespace WonderBuild.Core.Orchestration.Tests.Pipelines;

/// <summary>
/// Phase 0 discovery for a question (<see cref="QuestionContextDiscovery"/>) and for a task (<see cref="DiscoveryStage"/>),
/// which share their work: each asks with its own scope prompt, and only the task stores its context.
/// </summary>
public sealed class QuestionContextDiscoveryTests : IDisposable
{
    private const string Root = "C:/Workspace";
    private const string Alpha = Root + "/Src/AlphaService.cs";
    private const string Beta = Root + "/Src/BetaRepository.cs";
    private const string AskScopeMarker = "Workspace file discovery for a question.";
    private const string TaskScopeMarker = "select every file the change must read";

    private readonly ModelProviderConfig _profile = new()
    {
        ProfileName = $"QuestionDiscovery-{Guid.NewGuid():N}",
        ProviderId = "scripted",
        ModelName = "scripted-model",
        MaxErrorRetriesBeforeFallback = 1,
        SupportsForcedToolChoice = false,
    };

    private readonly ScriptedClient _client = new($$"""{"intent":"explain","required_files":["{{Beta}}"]}""");
    private readonly ConcurrentQueue<LlmDispatchTelemetry> _dispatches = new();

    public QuestionContextDiscoveryTests() => SystemHealthTelemetryStore.Instance.LlmDispatchRecorded += OnDispatch;

    public void Dispose() => SystemHealthTelemetryStore.Instance.LlmDispatchRecorded -= OnDispatch;

    private void OnDispatch(LlmDispatchTelemetry telemetry)
    {
        if (telemetry.ProfileName == _profile.ProfileName) _dispatches.Enqueue(telemetry);
    }

    [Fact]
    public async Task Discover_ComposesTheFoundFilesWithTheEditorContext_OnALedgerWithoutATracker()
    {
        var found = await Discovery(Peripheral()).DiscoverAsync(Request(), CancellationToken.None);

        Assert.True(found.Succeeded, found.FailureReason);
        Assert.Equal(new[] { Beta }, found.Files);
        Assert.Contains("class BetaRepository { /* beta body */ }", found.RunSegment!.R0_BaseContext);
        Assert.Contains("editor context", found.RunSegment.R0_BaseContext);
        Assert.DoesNotContain("alpha body", found.RunSegment.R0_BaseContext);
        Assert.Equal("journal", found.RunSegment.H0_ConversationJournal);
        Assert.Equal(PipelinePhases.Discovery, found.Composition!.PhaseId);
        Assert.NotEmpty(found.LogMessages);

        string prompt = string.Join("\n", Assert.Single(_client.Requests).Messages.Select(m => m.Content));
        Assert.Contains(AskScopeMarker, prompt);
        Assert.DoesNotContain(TaskScopeMarker, prompt);
    }

    [Fact]
    public async Task Discover_NamesItsCallWithTheCallersPhase()
    {
        await Discovery(Peripheral()).DiscoverAsync(Request() with { DispatchPhaseName = LlmDispatchPhases.QuickAsk }, CancellationToken.None);

        var dispatch = Assert.Single(_dispatches);
        Assert.Equal(LlmDispatchPhases.QuickAsk, dispatch.PhaseName);
        Assert.Null(dispatch.PhaseId);
    }

    [Fact]
    public async Task Discover_WithoutAPhaseName_IsPhase0sCall()
    {
        await Discovery(Peripheral()).DiscoverAsync(Request(), CancellationToken.None);

        var dispatch = Assert.Single(_dispatches);
        Assert.Equal(PipelinePhases.Discovery, dispatch.PhaseId);
        Assert.Equal(PipelinePhases.DiscoveryName, dispatch.PhaseName);
    }

    [Fact]
    public async Task Discover_WhenTheModelGivesNoRequisition_FailsWithTheCallsUsageAndLog()
    {
        var client = new ScriptedClient("no requisition here");

        var found = await Discovery(Peripheral(), client).DiscoverAsync(Request(), CancellationToken.None);

        Assert.False(found.Succeeded);
        Assert.Null(found.RunSegment);
        Assert.Empty(found.Files);
        Assert.NotNull(found.FailureReason);
        Assert.NotNull(found.Composition);
        Assert.Contains(found.LogMessages, l => l.Contains("[PHASE 0 ERROR]"));
    }

    [Fact]
    public async Task Discover_WithoutTheEditor_FailsWithoutCallingTheModel()
    {
        var peripheral = Peripheral();
        peripheral.IsConnected = false;

        var found = await Discovery(peripheral).DiscoverAsync(Request(), CancellationToken.None);

        Assert.Equal(QuestionContextDiscovery.NoEditorReason, found.FailureReason);
        Assert.Empty(_client.Requests);
    }

    [Fact]
    public async Task Discover_WhenTheSymbolMapCannotBeCollected_FailsWithoutCallingTheModel()
    {
        var peripheral = Peripheral();
        peripheral.GetWorkspaceSymbolMapHandler = (_, _) => Task.FromResult<WorkspaceSymbolMapPayload?>(null);

        var found = await Discovery(peripheral).DiscoverAsync(Request(), CancellationToken.None);

        Assert.False(found.Succeeded);
        Assert.Contains("symbol outline", found.FailureReason);
        Assert.Empty(_client.Requests);
    }

    [Theory]
    [InlineData(null, "symbol outline")]
    [InlineData(3, "found 3 source file(s) but outlined none")]
    public async Task Discover_WhenNoFileIsOutlined_AndTheEditorDoesNotReportAnEmptyWorkspace_Fails(int? matched, string reason)
    {
        var found = await Discovery(Peripheral(EmptyMap(matched))).DiscoverAsync(Request(), CancellationToken.None);

        Assert.False(found.Succeeded);
        Assert.Contains(reason, found.FailureReason);
        Assert.Empty(_client.Requests);
    }

    [Fact]
    public async Task Discover_InAnEmptyWorkspace_SucceedsWithTheEditorContext_WithoutCallingTheModel()
    {
        var found = await Discovery(Peripheral(EmptyMap(0))).DiscoverAsync(Request(), CancellationToken.None);

        Assert.True(found.Succeeded, found.FailureReason);
        Assert.Empty(found.Files);
        Assert.Equal("editor context", found.RunSegment!.R0_BaseContext);
        Assert.Null(found.Composition);
        Assert.Equal(new[] { WorkspaceSymbolMapCollector.EmptyWorkspaceLog }, found.LogMessages);
        Assert.Empty(_client.Requests);
    }

    [Fact]
    public async Task DiscoveryStage_InAnEmptyWorkspace_StoresTheEditorContext_WithoutCallingTheModel()
    {
        var ledger = new PromptCacheLedger();
        var run = TaskRun("Create a console app");

        var progress = new List<PromptExecutionProgress>();
        await foreach (var item in Stage(Peripheral(EmptyMap(0)), ledger).RunAsync(run, CancellationToken.None)) progress.Add(item);

        Assert.Empty(_client.Requests);
        Assert.Empty(Assert.Single(progress).HydrationFiles!);
        Assert.Equal(WorkspaceSymbolMapCollector.EmptyWorkspaceLog, progress[0].LogMessage);
        Assert.Empty(run.HydratedFiles);
        Assert.Equal(Root, run.SymbolMap!.WorkspaceRoot);
        Assert.Equal("editor context", run.RunSegment.R0_BaseContext);
        Assert.True(ledger.TryGetActiveRunContext(out _, out var stored));
        Assert.Same(run.RunSegment, stored);
    }

    [Fact]
    public async Task DiscoveryStage_WithTheLargeOutlineChecksMap_UsesIt_WithoutRequestingAnother()
    {
        int requests = 0;
        var peripheral = Peripheral();
        var fetch = peripheral.GetWorkspaceSymbolMapHandler!;
        var precomputed = await fetch(0, CancellationToken.None);
        peripheral.GetWorkspaceSymbolMapHandler = (max, ct) => { requests++; return fetch(max, ct); };
        var run = TaskRun("Change BetaRepository", precomputed, precomputedOutline: "precomputed lean outline");

        await foreach (var _ in Stage(peripheral, new PromptCacheLedger()).RunAsync(run, CancellationToken.None)) { }

        Assert.Equal(0, requests);
        Assert.Same(precomputed, run.SymbolMap);
        Assert.Contains("precomputed lean outline", string.Join("\n", Assert.Single(_client.Requests).Messages.Select(m => m.Content)));
        Assert.Equal(new[] { Beta }, run.HydratedFiles);
    }

    [Theory]
    [InlineData(0, 0)]
    [InlineData(2, 1)]
    public async Task DiscoveryStage_WithAnEmptyPrecomputedMap_UsesItOnlyForAnEmptyWorkspace(int matchedFiles, int expectedRequests)
    {
        int requests = 0;
        var peripheral = Peripheral(EmptyMap(0));
        var fetch = peripheral.GetWorkspaceSymbolMapHandler!;
        peripheral.GetWorkspaceSymbolMapHandler = (max, ct) => { requests++; return fetch(max, ct); };
        var run = TaskRun("Create a console app", EmptyMap(matchedFiles));

        await foreach (var _ in Stage(peripheral, new PromptCacheLedger()).RunAsync(run, CancellationToken.None)) { }

        Assert.Equal(expectedRequests, requests);
        Assert.True(WorkspaceSymbolMapCollector.IsEmptyWorkspace(run.SymbolMap!));
        Assert.Empty(_client.Requests);
    }

    [Fact]
    public async Task DiscoveryStage_WhenFilesAreFoundButNoneOutlined_Throws()
    {
        var run = TaskRun("Change BetaRepository");

        var ex = await Assert.ThrowsAsync<InvalidOperationException>(async () =>
        {
            await foreach (var _ in Stage(Peripheral(EmptyMap(2)), new PromptCacheLedger()).RunAsync(run, CancellationToken.None)) { }
        });

        Assert.Contains("found 2 source file(s) but outlined none", ex.Message);
        Assert.Empty(_client.Requests);
    }

    [Fact]
    public async Task DiscoveryStage_AsksWithTheTaskScope_AndStoresTheComposedContext()
    {
        var peripheral = Peripheral();
        var ledger = new PromptCacheLedger();
        var stage = Stage(peripheral, ledger);
        var run = TaskRun("Change BetaRepository");

        var progress = new List<PromptExecutionProgress>();
        await foreach (var item in stage.RunAsync(run, CancellationToken.None)) progress.Add(item);

        string prompt = string.Join("\n", Assert.Single(_client.Requests).Messages.Select(m => m.Content));
        Assert.Contains(TaskScopeMarker, prompt);
        Assert.DoesNotContain(AskScopeMarker, prompt);
        Assert.Equal(new[] { Beta }, Assert.Single(progress, p => p.HydrationFiles != null).HydrationFiles!);
        Assert.Equal(new[] { Beta }, run.HydratedFiles);
        Assert.Contains("class BetaRepository { /* beta body */ }", run.RunSegment.R0_BaseContext);
        Assert.Contains("editor context", run.RunSegment.R0_BaseContext);
        Assert.True(ledger.TryGetActiveRunContext(out _, out var stored));
        Assert.Same(run.RunSegment, stored);
        var dispatch = Assert.Single(_dispatches);
        Assert.Equal(PipelinePhases.Discovery, dispatch.PhaseId);
        Assert.Equal(PipelinePhases.DiscoveryName, dispatch.PhaseName);
    }

    [Theory]
    [InlineData(PromptType.Task, false, false, false)]
    [InlineData(PromptType.Task, true, true, false)]
    [InlineData(PromptType.Bug, false, false, true)]
    [InlineData(PromptType.Bug, true, true, true)]
    public async Task DiscoveryStage_AddsTheProblemsHint_OnlyWhenThePromptListsPillProblems(
        PromptType type, bool listsProblems, bool expectHint, bool expectBug)
    {
        const string hintMarker = "start from the files they name";
        const string bugMarker = "MODE: BUG FIX";
        var peripheral = Peripheral();
        var ledger = new PromptCacheLedger();
        var astSource = new WorkspaceSymbolContextSource(peripheral);
        var hydration = new WorkspaceHydrationPhase(peripheral);
        var stage = new DiscoveryStage(
            peripheral,
            astSource,
            new WorkspaceDiscoveryPhase(FactoryWith(_profile, _client), TestPrompts.Catalog),
            hydration,
            new ReferenceExcerptPhase(peripheral),
            new RunContextExpander(peripheral, hydration, astSource, ledger),
            _profile,
            TaskPromptSet.For(type, listsProblems));
        var run = new PipelineRun(
            new LedgerSnapshot(L0_SystemInstruction: "sys", L1_WorkspaceKnowledge: string.Empty),
            new RunSegment(R0_BaseContext: "editor context"),
            "Fix these errors:\n- src/Beta.cs:1:1 CS0103: boom",
            attachments: null,
            AttachmentPhases.Default,
            reasoningEffort: null,
            scopePatterns: null,
            isQuickMode: false,
            precomputedPhase0Ast: null,
            Settings());

        await foreach (var _ in stage.RunAsync(run, CancellationToken.None)) { }

        string prompt = string.Join("\n", Assert.Single(_client.Requests).Messages.Select(m => m.Content));
        Assert.Equal(expectHint, prompt.Contains(hintMarker, StringComparison.Ordinal));
        Assert.Equal(expectBug, prompt.Contains(bugMarker, StringComparison.Ordinal));
        if (expectHint && expectBug)
            Assert.True(prompt.IndexOf(hintMarker, StringComparison.Ordinal) < prompt.IndexOf(bugMarker, StringComparison.Ordinal));
    }

    [Fact]
    public async Task DiscoveryStage_InAnotherWorkspace_StartsAFreshOutline_WhileAScopeChangeKeepsTheCachedOne()
    {
        var profile = new ModelProviderConfig
        {
            ProfileName = $"OutlineCache-{Guid.NewGuid():N}",
            ProviderId = "scripted",
            ModelName = "scripted-model",
            MaxErrorRetriesBeforeFallback = 1,
            SupportsForcedToolChoice = false,
            CacheDiscoveryOutline = true,
        };
        var client = new ScriptedClient("""{"intent":"explain","required_files":["Src/F0.cs"]}""");

        async Task<(string Prompt, IReadOnlyList<string> Chunks, List<string> Logs)> Phase0(string root, int files)
        {
            var outlines = Enumerable.Range(0, files)
                .Select(i => new FileSymbolOutline($"{root}/Src/F{i}.cs", new List<OutlineSymbol> { new($"F{i}", "class", 1, 3) }))
                .ToList();
            var map = new WorkspaceSymbolMapPayload(outlines, root);
            var peripheral = new FakeEditorPeripheral
            {
                IsConnected = true,
                GetWorkspaceSymbolMapHandler = (_, _) => Task.FromResult<WorkspaceSymbolMapPayload?>(map),
                ReadFilesBatchHandler = (paths, _) => Task.FromResult<IReadOnlyList<(string FilePath, string Content)>>(
                    paths.Select(p => (p, "class F0 {}")).ToList()),
            };
            // Large entries: the other workspace's removal notes stay under the share that would sort the outline again.
            string outline = "=== WORKSPACE SYMBOL OUTLINE (PHASE 0 LEAN) ===\nLegend: [path] then the file's symbols.\n"
                + string.Join("\n", outlines.Select(o => $"[{o.FilePath}]\n  class {o.Symbols[0].Name}\n"
                    + string.Join("\n", Enumerable.Range(0, 80).Select(m => $"    Method{m}(int value, string name)"))))
                + "\n================================================";
            var ledger = new PromptCacheLedger();
            var astSource = new WorkspaceSymbolContextSource(peripheral);
            var hydration = new WorkspaceHydrationPhase(peripheral);
            var stage = new DiscoveryStage(peripheral, astSource, new WorkspaceDiscoveryPhase(FactoryWith(profile, client), TestPrompts.Catalog),
                hydration, new ReferenceExcerptPhase(peripheral), new RunContextExpander(peripheral, hydration, astSource, ledger), profile);
            var run = new PipelineRun(
                new LedgerSnapshot(L0_SystemInstruction: "sys", L1_WorkspaceKnowledge: string.Empty),
                new RunSegment(R0_BaseContext: "editor context"),
                "Change F0",
                attachments: null,
                AttachmentPhases.Default,
                reasoningEffort: null,
                scopePatterns: null,
                isQuickMode: false,
                precomputedPhase0Ast: outline,
                new RunSettings(new[] { profile }, profile.ProfileName, false, MutationSynthesisMode.Parallel, false))
            {
                PrecomputedSymbolMap = map,
            };

            var logs = new List<string>();
            await foreach (var p in stage.RunAsync(run, CancellationToken.None))
            {
                if (p.LogMessage != null) logs.Add(p.LogMessage);
            }
            var request = client.Requests.Last();
            return (string.Join("\n", request.Messages.Select(m => m.Content)), request.Messages.Select(m => m.Content).ToList(), logs);
        }

        var large = await Phase0("C:/WorkspaceLarge", files: 10);
        var narrowed = await Phase0("C:/WorkspaceLarge", files: 9);   // a narrower folder scope in the same workspace
        var small = await Phase0("C:/WorkspaceSmall", files: 1);

        Assert.Contains(large.Chunks.First(c => c.Contains("[C:/WorkspaceLarge/Src/F0.cs]")), narrowed.Chunks);
        Assert.DoesNotContain(narrowed.Logs, l => l.Contains("first Phase 0"));
        Assert.DoesNotContain("C:/WorkspaceLarge", small.Prompt);
        Assert.Contains(small.Logs, l => l.Contains("first Phase 0 of this profile in this workspace"));
    }

    private DiscoveryStage Stage(FakeEditorPeripheral peripheral, PromptCacheLedger ledger)
    {
        var astSource = new WorkspaceSymbolContextSource(peripheral);
        var hydration = new WorkspaceHydrationPhase(peripheral);
        return new DiscoveryStage(
            peripheral,
            astSource,
            new WorkspaceDiscoveryPhase(FactoryWith(_profile, _client), TestPrompts.Catalog),
            hydration,
            new ReferenceExcerptPhase(peripheral),
            new RunContextExpander(peripheral, hydration, astSource, ledger),
            _profile);
    }

    private PipelineRun TaskRun(string prompt, WorkspaceSymbolMapPayload? precomputedSymbolMap = null, string? precomputedOutline = null) => new(
        new LedgerSnapshot(L0_SystemInstruction: "sys", L1_WorkspaceKnowledge: string.Empty),
        new RunSegment(R0_BaseContext: "editor context"),
        prompt,
        attachments: null,
        AttachmentPhases.Default,
        reasoningEffort: null,
        scopePatterns: null,
        isQuickMode: false,
        precomputedPhase0Ast: precomputedOutline,
        Settings())
    {
        PrecomputedSymbolMap = precomputedSymbolMap,
    };

    private static WorkspaceSymbolMapPayload EmptyMap(int? matchedFileCount) =>
        new(Array.Empty<FileSymbolOutline>(), Root, MatchedFileCount: matchedFileCount);

    private QuestionContextDiscovery Discovery(FakeEditorPeripheral peripheral, ScriptedClient? client = null) =>
        new(FactoryWith(_profile, client ?? _client), TestPrompts.Catalog, peripheral, new WorkspaceSymbolContextSource(peripheral));

    private QuestionContextRequest Request() => new(
        "What does BetaRepository store?",
        new LedgerSnapshot(L0_SystemInstruction: "sys", L1_WorkspaceKnowledge: string.Empty),
        new RunSegment(R0_BaseContext: "editor context", H0_ConversationJournal: "journal"),
        _profile,
        ReasoningEffort: null,
        Settings());

    private RunSettings Settings() => new(new[] { _profile }, _profile.ProfileName, false, MutationSynthesisMode.Parallel, false);

    private static FakeEditorPeripheral Peripheral(WorkspaceSymbolMapPayload? symbolMap = null)
    {
        var outlines = new[] { Alpha, Beta }
            .Select(path => new FileSymbolOutline(path, new List<OutlineSymbol> { new(Path.GetFileNameWithoutExtension(path), "Class", 1, 3) }))
            .ToList();
        symbolMap ??= new WorkspaceSymbolMapPayload(outlines, Root);
        var contents = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            [Alpha] = "class AlphaService { /* alpha body */ }",
            [Beta] = "class BetaRepository { /* beta body */ }",
        };

        return new FakeEditorPeripheral
        {
            IsConnected = true,
            GetWorkspaceSymbolMapHandler = (_, _) => Task.FromResult<WorkspaceSymbolMapPayload?>(symbolMap),
            ReadFilesBatchHandler = (paths, _) => Task.FromResult<IReadOnlyList<(string FilePath, string Content)>>(
                paths.Where(contents.ContainsKey).Select(p => (p, contents[p])).ToList()),
        };
    }

    // LlmServiceFactory caches clients by profile name in a private dictionary; seeding it keeps the run off the network.
    private static LlmServiceFactory FactoryWith(ModelProviderConfig profile, ILlmClient client)
    {
        var factory = new LlmServiceFactory(TestSettings.NewManager());
        var field = typeof(LlmServiceFactory).GetField("_clients", BindingFlags.Instance | BindingFlags.NonPublic)
            ?? throw new InvalidOperationException("LlmServiceFactory._clients was renamed; update this test seam.");
        ((ConcurrentDictionary<string, ILlmClient>)field.GetValue(factory)!)[profile.ProfileName] = client;
        return factory;
    }

    /// <summary>Answers every call with the given requisition (the discovery call is the only one made here).</summary>
    private sealed class ScriptedClient : ILlmClient
    {
        private readonly string _requisition;

        public ScriptedClient(string requisition) => _requisition = requisition;

        public ConcurrentQueue<LlmRequest> Requests { get; } = new();
        public string ProviderId => "scripted";
        public string DefaultModel => "scripted";

        public Task<LlmResponse> GenerateAsync(LlmRequest request, CancellationToken ct = default) =>
            throw new NotSupportedException("Discovery streams.");

        public async IAsyncEnumerable<string> GenerateStreamAsync(LlmRequest request, [EnumeratorCancellation] CancellationToken ct = default)
        {
            Requests.Enqueue(request);
            await Task.Yield();
            yield return _requisition;
        }
    }
}
