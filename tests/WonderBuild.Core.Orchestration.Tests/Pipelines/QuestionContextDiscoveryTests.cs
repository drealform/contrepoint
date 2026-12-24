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
    // A path of this system: the outline walks up its folders to find the project.
    private static readonly string Root = OperatingSystem.IsWindows() ? "C:/Workspace" : "/Workspace";
    private static readonly string Alpha = Root + "/Src/AlphaService.cs";
    private static readonly string Beta = Root + "/Src/BetaRepository.cs";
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
    public async Task Discover_ForDesignOnly_AsksTheEditorForNoUsages_WhateverTheModelLists()
    {
        var client = new ScriptedClient($$"""{"intent":"plan","required_files":["{{Beta}}"],"usage_symbols":["BetaRepository.Save"]}""");
        int asked = 0;
        var peripheral = Peripheral();
        peripheral.GetReferenceExcerptsHandler = (_, _) =>
        {
            asked++;
            return Task.FromResult(new ReferenceExcerptsPayload(Array.Empty<ReferenceExcerpt>(), Array.Empty<string>()));
        };

        Assert.True((await Discovery(peripheral, client).DiscoverAsync(Request() with { DesignOnly = true }, CancellationToken.None)).Succeeded);
        Assert.Equal(0, asked);
        Assert.True((await Discovery(peripheral, client).DiscoverAsync(Request(), CancellationToken.None)).Succeeded);
        Assert.Equal(1, asked); // an Ask still gets them
    }

    [Fact]
    public async Task Discover_ForAPlan_AsksWithThePlanScope_KeepsTheLeanOutline_AndCapsTheFiles()
    {
        var client = new ScriptedClient($$"""{"intent":"plan","required_files":["{{Alpha}}","{{Beta}}"],"usage_symbols":["BetaRepository.Save","AlphaService.Run"]}""");
        var request = Request() with
        {
            ScopePromptId = PromptIds.PlanDiscoveryScope,
            KeepLeanOutline = true,
            MaxFiles = 1,
            PrecomputedOutline = "precomputed lean outline of the whole workspace",
        };

        var found = await Discovery(Peripheral(), client).DiscoverAsync(request, CancellationToken.None);

        Assert.True(found.Succeeded, found.FailureReason);
        Assert.Equal(new[] { Alpha }, found.Files);
        Assert.StartsWith("precomputed lean outline of the whole workspace", found.RunSegment!.R0_BaseContext);
        Assert.Contains("alpha body", found.RunSegment.R0_BaseContext);
        Assert.DoesNotContain("beta body", found.RunSegment.R0_BaseContext);
        var cap = Assert.Single(found.LogMessages, l => l.Contains("[DISCOVERY CAP]"));
        Assert.Contains("the first 1 read; dropped: " + Beta, cap);
        Assert.Contains("usages dropped with them: BetaRepository.Save", cap);

        string prompt = string.Join("\n", Assert.Single(client.Requests).Messages.Select(m => m.Content));
        Assert.Contains("Workspace file discovery for a plan.", prompt);
        Assert.DoesNotContain(AskScopeMarker, prompt);
    }

    [Fact]
    public void CapFiles_KeepsTheFirstFilesInTheModelsOrder_AndOnlyTheUsagesOfKeptOrUnplacedTypes()
    {
        var files = Enumerable.Range(0, 10).Select(i => $"{Root}/Src/F{i}.cs").ToList();
        var map = new WorkspaceSymbolMapPayload(
            files.Select((f, i) => new FileSymbolOutline(f, new List<OutlineSymbol>
            {
                new("Space", "Namespace", 1, 9, new List<OutlineSymbol> { new($"F{i}", "Class", 2, 8) }),
            })).ToList(),
            Root);

        var cap = QuestionContextDiscovery.CapFiles(files, new[] { "F1.Run", "F9.Save", "Gone.Call", "Space.F8.Load" }, 8, map);

        Assert.Equal(files.Take(8), cap.Files);
        Assert.Equal(files.Skip(8), cap.DroppedFiles);
        Assert.Equal(new[] { "F1.Run", "Gone.Call" }, cap.UsageSymbols);
        Assert.Equal(new[] { "F9.Save", "Space.F8.Load" }, cap.DroppedUsageSymbols);
    }

    [Fact]
    public void CapFiles_DoesNotLetBlankOrRepeatedEntriesTakeAPlace()
    {
        var files = new[] { Alpha, " ", Alpha.ToUpperInvariant(), Beta };

        var cap = QuestionContextDiscovery.CapFiles(files, Array.Empty<string>(), 2, new WorkspaceSymbolMapPayload(Array.Empty<FileSymbolOutline>(), Root));

        Assert.Equal(new[] { Alpha, Beta }, cap.Files);
        Assert.Empty(cap.DroppedFiles);
    }

    [Fact]
    public void CapFiles_CountsAPathWrittenWithEitherSeparatorOnce_AndSkipsNullUsageSymbols()
    {
        var files = new[] { Alpha, Alpha.Replace('/', '\\'), Beta, Root + "/Src/Gamma.cs" };
        var symbols = new[] { null!, " ", "BetaRepository.Save", "Gamma.Run" };

        var cap = QuestionContextDiscovery.CapFiles(files, symbols, 2, new WorkspaceSymbolMapPayload(Array.Empty<FileSymbolOutline>(), Root));

        Assert.Equal(new[] { Alpha, Beta }, cap.Files);
        Assert.Equal(new[] { Root + "/Src/Gamma.cs" }, cap.DroppedFiles);
        Assert.Equal(new[] { "BetaRepository.Save", "Gamma.Run" }, cap.UsageSymbols);
        Assert.Empty(cap.DroppedUsageSymbols);
    }

    [Fact]
    public void CapFiles_LeavesAnAnswerWithinTheCapAsItIs()
    {
        var files = new[] { Alpha, Beta };
        var symbols = new[] { "BetaRepository.Save" };

        var cap = QuestionContextDiscovery.CapFiles(files, symbols, 8, new WorkspaceSymbolMapPayload(Array.Empty<FileSymbolOutline>(), Root));

        Assert.Same(files, cap.Files);
        Assert.Same(symbols, cap.UsageSymbols);
        Assert.Empty(cap.DroppedFiles);
    }

    [Fact]
    public async Task Discover_RequestsTheSymbolMapWithTheRequestsScope()
    {
        var peripheral = Peripheral();
        var scope = new[] { "src/Core" };

        await Discovery(peripheral).DiscoverAsync(Request() with { ScopePatterns = scope }, CancellationToken.None);

        Assert.Equal(scope, peripheral.LastScopePatterns);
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
    public async Task Discover_ForAPlan_InAWorkspaceOfListedFilesOnly_AsksTheModel_AndKeepsTheListedSection()
    {
        var client = new ScriptedClient($$"""{"intent":"plan","required_files":["{{Readme}}"]}""");
        var peripheral = Peripheral(ListedOnlyMap());
        peripheral.ReadFilesBatchHandler = (paths, _) => Task.FromResult<IReadOnlyList<(string FilePath, string Content)>>(
            paths.Select(p => (p, "# readme body")).ToList());
        var request = Request() with { ScopePromptId = PromptIds.PlanDiscoveryScope, KeepLeanOutline = true };

        var found = await Discovery(peripheral, client).DiscoverAsync(request, CancellationToken.None);

        Assert.True(found.Succeeded, found.FailureReason);
        Assert.DoesNotContain(WorkspaceSymbolMapCollector.EmptyWorkspaceLog, found.LogMessages);
        string prompt = string.Join("\n", Assert.Single(client.Requests).Messages.Select(m => m.Content));
        Assert.Contains(WorkspaceSymbolFormatter.ListedFilesHeading, prompt);
        Assert.Contains("readme.md", prompt);
        Assert.Contains(WorkspaceSymbolFormatter.ListedFilesHeading, found.RunSegment!.R0_BaseContext);
        Assert.Contains("editor context", found.RunSegment.R0_BaseContext);
    }

    [Fact]
    public async Task DiscoveryStage_InAWorkspaceOfListedFilesOnly_RunsDiscoveryOnTheListedSection()
    {
        var precomputed = ListedOnlyMap();
        var run = TaskRun("Update the readme", precomputed);

        var progress = new List<PromptExecutionProgress>();
        await foreach (var item in Stage(Peripheral(precomputed), new PromptCacheLedger()).RunAsync(run, CancellationToken.None)) progress.Add(item);

        Assert.False(WorkspaceSymbolMapCollector.IsEmptyWorkspace(run.SymbolMap!));
        Assert.DoesNotContain(progress, p => p.LogMessage == WorkspaceSymbolMapCollector.EmptyWorkspaceLog);
        string prompt = string.Join("\n", Assert.Single(_client.Requests).Messages.Select(m => m.Content));
        Assert.Contains(WorkspaceSymbolFormatter.ListedFilesHeading, prompt);
        Assert.Contains("readme.md", prompt);
    }

    [Fact]
    public void IsEmptyWorkspace_OnlyWithoutSourceAndListedFiles()
    {
        Assert.True(WorkspaceSymbolMapCollector.IsEmptyWorkspace(EmptyMap(0)));
        Assert.False(WorkspaceSymbolMapCollector.IsEmptyWorkspace(ListedOnlyMap()));
        Assert.False(WorkspaceSymbolMapCollector.IsEmptyWorkspace(EmptyMap(0) with
        {
            CollapsedFolders = new[] { new CollapsedFolderSummary(Root + "/Assets", 900) },
        }));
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

    [Theory]
    [InlineData(",")] // between two paths: no string is open
    [InlineData("")]
    [InlineData(",\"C:/Work")]
    public async Task A_file_list_cut_off_between_or_inside_paths_is_asked_for_again(string cutAfter)
    {
        var client = new ScriptedClient(
            $$"""{"intent":"change","required_files":["{{Beta}}"{{cutAfter}}""",
            $$"""{"intent":"change","required_files":["{{Beta}}","{{Alpha}}"]}""");

        var found = await Discovery(Peripheral(), client).DiscoverAsync(Request(), CancellationToken.None);

        Assert.Equal(2, client.Requests.Count);
        Assert.Equal(new[] { Beta, Alpha }, found.Files);
    }

    [Fact]
    public async Task A_file_list_that_only_misses_its_last_brace_is_not_asked_for_again()
    {
        var client = new ScriptedClient($$"""{"intent":"change","required_files":["{{Beta}}"]""");

        var found = await Discovery(Peripheral(), client).DiscoverAsync(Request(), CancellationToken.None);

        Assert.Single(client.Requests);
        Assert.Equal(new[] { Beta }, found.Files);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)] // none of the files could be read
    public async Task DiscoveryStage_NamesTheFilesItCouldNotRead_ToTheModelAndInTheLog_AndKeepsTheirOutline(bool none)
    {
        var client = new ScriptedClient($$"""{"intent":"change","required_files":["{{Beta}}","{{Alpha}}"]}""");
        var peripheral = Peripheral();
        peripheral.ReadFilesBatchHandler = (paths, _) => Task.FromResult<IReadOnlyList<(string FilePath, string Content)>>(
            paths.Where(p => !none && p == Beta).Select(p => (p, "class BetaRepository { /* beta body */ }")).ToList());
        var run = TaskRun("Change BetaRepository");

        var progress = new List<PromptExecutionProgress>();
        await foreach (var item in Stage(peripheral, new PromptCacheLedger(), client).RunAsync(run, CancellationToken.None)) progress.Add(item);

        string context = run.RunSegment.R0_BaseContext!;
        string note = Assert.Single(context.Split('\n'), line => line.Contains("could not be read"));
        Assert.Contains("AlphaService.cs", note);
        Assert.Equal(none, note.Contains("BetaRepository.cs"));
        Assert.Contains(progress, p => p.LogMessage?.Contains("could not be read") == true && p.LogMessage.Contains("AlphaService.cs"));
        Assert.Equal(none ? Array.Empty<string>() : new[] { Beta }, run.HydratedFiles);
        // Not counted as loaded: the outline still shows what is in it.
        Assert.Matches(@"AlphaService\.cs[^\n]*\n\s+.*AlphaService", context);
    }

    [Theory]
    [InlineData("task")]
    [InlineData("ask")]
    [InlineData("plan")] // on top of the plan's own files
    public async Task A_document_the_knowledge_names_is_loaded_as_rules_when_the_model_picks_it(string mode)
    {
        string billing = Root + "/docs/billing.md";
        const string knowledge = "[File: CONTREPOINT.md]\n```\n- docs/billing.md — read for invoice rules\n```";
        var client = new ScriptedClient("{\"intent\":\"x\",\"required_files\":[\"docs/billing.md\",\"CONTREPOINT.md\",\"" + Beta + "\"]}");
        var peripheral = Peripheral(new WorkspaceSymbolMapPayload(
            [new FileSymbolOutline(Beta, new List<OutlineSymbol> { new("BetaRepository", "Class", 1, 3) })], Root) { ListedFiles = [billing, Root + "/CONTREPOINT.md"] });
        peripheral.ReadFilesBatchHandler = (paths, _) => Task.FromResult<IReadOnlyList<(string FilePath, string Content)>>(paths.Select(p => (p, "text of " + p)).ToList());

        string context;
        IReadOnlyList<string?> logs;
        if (mode == "task")
        {
            var run = TaskRun("Round invoices", knowledge: knowledge);
            var progress = new List<PromptExecutionProgress>();
            await foreach (var item in Stage(peripheral, new PromptCacheLedger(), client).RunAsync(run, CancellationToken.None)) progress.Add(item);
            context = run.RunSegment.R0_BaseContext!;
            logs = progress.Select(p => p.LogMessage).ToList();
        }
        else
        {
            var request = Request() with { Ledger = new LedgerSnapshot("sys", knowledge) };
            if (mode == "plan") request = request with { ScopePromptId = PromptIds.PlanDiscoveryScope, KeepLeanOutline = true, MaxFiles = 1, DesignOnly = true };
            var found = await Discovery(peripheral, client).DiscoverAsync(request, CancellationToken.None);
            Assert.Equal(new[] { Beta, billing }, found.Files.OrderByDescending(f => f == Beta));
            context = found.RunSegment!.R0_BaseContext!;
            logs = found.LogMessages;
        }

        Assert.Contains($"[File: docs/billing.md]\n{KnowledgeDocuments.FollowNote}\n```\ntext of {billing}", context.ReplaceLineEndings("\n"));
        Assert.DoesNotContain("text of " + Root + "/CONTREPOINT.md", context); // the prompt holds it in full already
        Assert.Contains("docs/billing.md", Assert.Single(logs, l => l?.Contains("[DOCUMENTS]") == true));
        string prompt = string.Join("\n", Assert.Single(client.Requests).Messages.Select(m => m.Content));
        Assert.Contains("Documents the workspace knowledge names", prompt);
    }

    [Fact]
    public async Task Requested_files_the_workspace_does_not_have_are_named_in_the_log()
    {
        const string absent = "Zzz/Qwertyuiop.xyz";
        ScriptedClient Client() => new($$"""{"intent":"change","required_files":["{{Beta}}","{{absent}}"]}""");

        var found = await Discovery(Peripheral(), Client()).DiscoverAsync(Request(), CancellationToken.None);
        var progress = new List<PromptExecutionProgress>();
        await foreach (var item in Stage(Peripheral(), new PromptCacheLedger(), Client()).RunAsync(TaskRun("Change BetaRepository"), CancellationToken.None)) progress.Add(item);

        Assert.Equal(new[] { Beta }, found.Files);
        Assert.Contains(absent, Assert.Single(found.LogMessages, l => l.Contains("not in the workspace")));
        Assert.Contains(absent, Assert.Single(progress, p => p.LogMessage?.Contains("not in the workspace") == true).LogMessage);
    }

    [Fact]
    public async Task Discover_ListsOnlyTheFilesRead()
    {
        var client = new ScriptedClient($$"""{"intent":"explain","required_files":["{{Beta}}","{{Alpha}}"]}""");
        var peripheral = Peripheral();
        peripheral.ReadFilesBatchHandler = (paths, _) => Task.FromResult<IReadOnlyList<(string FilePath, string Content)>>(
            paths.Where(p => p == Beta).Select(p => (p, "class BetaRepository { }")).ToList());

        var found = await Discovery(peripheral, client).DiscoverAsync(Request(), CancellationToken.None);

        Assert.Equal(new[] { Beta }, found.Files);
        Assert.Contains(found.LogMessages, l => l.Contains("could not be read") && l.Contains("AlphaService.cs"));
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

    private DiscoveryStage Stage(FakeEditorPeripheral peripheral, PromptCacheLedger ledger, ScriptedClient? client = null)
    {
        var astSource = new WorkspaceSymbolContextSource(peripheral);
        var hydration = new WorkspaceHydrationPhase(peripheral);
        return new DiscoveryStage(
            peripheral,
            astSource,
            new WorkspaceDiscoveryPhase(FactoryWith(_profile, client ?? _client), TestPrompts.Catalog),
            hydration,
            new ReferenceExcerptPhase(peripheral),
            new RunContextExpander(peripheral, hydration, astSource, ledger),
            _profile);
    }

    private PipelineRun TaskRun(string prompt, WorkspaceSymbolMapPayload? precomputedSymbolMap = null, string? precomputedOutline = null, string knowledge = "") => new(
        new LedgerSnapshot(L0_SystemInstruction: "sys", L1_WorkspaceKnowledge: knowledge),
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

    private static readonly string Readme = Root + "/Docs/readme.md";

    private static WorkspaceSymbolMapPayload ListedOnlyMap() => EmptyMap(0) with { ListedFiles = new[] { Readme } };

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
        private readonly string[] _requisitions;

        /// <summary>One answer per call, the last one again after that.</summary>
        public ScriptedClient(params string[] requisitions) => _requisitions = requisitions;

        public ConcurrentQueue<LlmRequest> Requests { get; } = new();
        public string ProviderId => "scripted";
        public string DefaultModel => "scripted";

        public Task<LlmResponse> GenerateAsync(LlmRequest request, CancellationToken ct = default) =>
            throw new NotSupportedException("Discovery streams.");

        public async IAsyncEnumerable<string> GenerateStreamAsync(LlmRequest request, [EnumeratorCancellation] CancellationToken ct = default)
        {
            Requests.Enqueue(request);
            await Task.Yield();
            yield return _requisitions[Math.Min(Requests.Count, _requisitions.Length) - 1];
        }
    }
}
