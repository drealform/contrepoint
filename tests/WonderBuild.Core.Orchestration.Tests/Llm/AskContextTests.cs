using System.Collections.Concurrent;
using System.Reflection;
using System.Runtime.CompilerServices;
using WonderBuild.Core.Configuration;
using WonderBuild.Core.Ipc;
using WonderBuild.Core.Llm;
using WonderBuild.Core.Llm.PromptCache;
using WonderBuild.Core.Orchestration.Pipelines;
using WonderBuild.Core.Orchestration.PromptCache.Sources;

namespace WonderBuild.Core.Orchestration.Tests.Llm;

/// <summary>
/// Ask runs end to end through <see cref="PromptExecutionEngine"/> with a fake editor and a scripted model
/// (docs/ask-context-modes.md: the context rule and the selected task context).
/// </summary>
public sealed class AskContextTests : IDisposable
{
    private const string Root = "C:/Workspace";
    private const string Alpha = Root + "/Src/AlphaService.cs";
    private const string Beta = Root + "/Src/BetaRepository.cs";
    private const string Gone = "Removed/ZzqDeletedThing.txt";
    private const string DeletedNearBeta = Root + "/Src/BetaRepositor.cs";

    private readonly ModelProviderConfig _profile = new()
    {
        ProfileName = $"AskContext-{Guid.NewGuid():N}",
        ProviderId = "scripted",
        ModelName = "scripted-model",
        MaxErrorRetriesBeforeFallback = 1,
        SupportsForcedToolChoice = false,
    };

    private const string AskScopeMarker = "Workspace file discovery for a question.";
    private const string TaskScopeMarker = "select every file the change must read";

    private readonly ScriptedClient _client = new("The answer.", $$"""{"intent":"explain","required_files":["{{Beta}}"]}""");
    private readonly PromptCacheLedger _ledger = new();
    private readonly string _diskRoot = Path.Combine(Path.GetTempPath(), "WB_AskContext_" + Guid.NewGuid().ToString("N"));
    private int _symbolMapCalls;
    private int _confirmations;

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(_diskRoot)) Directory.Delete(_diskRoot, recursive: true);
        }
        catch (IOException) { }
    }

    [Fact]
    public async Task SelectedTaskAsk_ReadsFilesOutsideTheOutline_ThatExistAtTheirExactPath()
    {
        Directory.CreateDirectory(Path.Combine(_diskRoot, "docs"));
        string notes = Path.Combine(_diskRoot, "docs", "Notes.md");
        string config = Path.Combine(_diskRoot, "docs", "settings.json");
        await File.WriteAllTextAsync(notes, "markdown notes body");
        await File.WriteAllTextAsync(config, "{ \"json\": \"settings body\" }");

        var progress = await RunAsync(Peripheral(_diskRoot), Selected("docs/Notes.md", config, "docs/Note.md"));

        string prompt = string.Join("\n", Assert.Single(_client.Requests).Messages.Select(m => m.Content));
        Assert.Contains("markdown notes body", prompt);
        Assert.Contains("settings body", prompt);
        Assert.Equal(new[] { notes, config }, Assert.Single(progress, p => p.HydrationFiles != null).HydrationFiles!);
        Assert.Contains("docs/Note.md", Assert.Single(progress, p => p.LogMessage?.Contains("[WARN]") == true).LogMessage!);
    }

    [Fact]
    public async Task OutlineAsk_LeavesTheStoredTaskRunContextUntouched()
    {
        var earlierLedger = new LedgerSnapshot(L0_SystemInstruction: "task-sys", L1_WorkspaceKnowledge: string.Empty);
        var earlierRun = new RunSegment(R0_BaseContext: "task run context with hydrated files");
        _ledger.StoreActiveRunContext(earlierLedger, earlierRun);

        var progress = await RunAsync(Peripheral(), ask: null);

        Assert.Contains(progress, p => p.ContentSnapshot == "The answer.");
        Assert.True(_ledger.TryGetActiveRunContext(out var ledger, out var run));
        Assert.Same(earlierLedger, ledger);
        Assert.Same(earlierRun, run);
    }

    [Fact]
    public async Task SelectedTaskAsk_SendsTheFilesAndTheirOutline_WithoutTheLeanOutline()
    {
        var progress = await RunAsync(Peripheral(), Selected(Alpha, Beta));

        var sent = Assert.Single(_client.Requests);
        string prompt = string.Join("\n", sent.Messages.Select(m => m.Content));
        Assert.Contains("class AlphaService { /* alpha body */ }", prompt);
        Assert.Contains("class BetaRepository { /* beta body */ }", prompt);
        Assert.DoesNotContain(RunContextSections.Phase0SymbolOutlineHeader, prompt);
        Assert.Equal(1, _symbolMapCalls);
        Assert.Equal(0, _confirmations);
        var reported = Assert.Single(progress, p => p.HydrationFiles != null).HydrationFiles!;
        Assert.Equal(new[] { Alpha, Beta }, reported);
        Assert.DoesNotContain(progress, p => p.StatusMessage?.StartsWith("Error:", StringComparison.Ordinal) == true);
    }

    [Fact]
    public async Task SelectedTaskAsk_LeavesOutAndLogsFilesGoneSinceTheRun()
    {
        var progress = await RunAsync(Peripheral(), Selected(Alpha, Gone));

        var warning = Assert.Single(progress, p => p.LogMessage?.Contains("[WARN]") == true).LogMessage!;
        Assert.Contains(Gone, warning);
        Assert.Equal(new[] { Alpha }, Assert.Single(progress, p => p.HydrationFiles != null).HydrationFiles!);
        Assert.Single(_client.Requests);
    }

    [Fact]
    public async Task SelectedTaskAsk_DeletedFile_IsNotTakenForAFileWithANearName()
    {
        var progress = await RunAsync(Peripheral(), Selected(Alpha, DeletedNearBeta));

        Assert.Contains(DeletedNearBeta, Assert.Single(progress, p => p.LogMessage?.Contains("[WARN]") == true).LogMessage!);
        Assert.Equal(new[] { Alpha }, Assert.Single(progress, p => p.HydrationFiles != null).HydrationFiles!);
        string prompt = string.Join("\n", Assert.Single(_client.Requests).Messages.Select(m => m.Content));
        Assert.DoesNotContain("beta body", prompt);
    }

    [Fact]
    public async Task SelectedTaskAsk_WhenNoFileIsLeft_FailsWithoutCallingTheModel()
    {
        var progress = await RunAsync(Peripheral(), Selected(Gone));

        Assert.Equal(SelectedTaskContextBuilder.NoneLeftError, Assert.Single(progress).StatusMessage);
        Assert.Empty(_client.Requests);
    }

    [Fact]
    public async Task SelectedTaskAsk_WithoutTheEditor_FailsWithoutCallingTheModel()
    {
        var peripheral = Peripheral();
        peripheral.IsConnected = false;

        var progress = await RunAsync(peripheral, Selected(Alpha));

        Assert.Equal("Error: Selected task context needs the editor connected.", Assert.Single(progress).StatusMessage);
        Assert.Empty(_client.Requests);
    }

    [Fact]
    public async Task SelectedTaskAsk_WithNoFiles_FailsWithoutCallingTheModel()
    {
        var progress = await RunAsync(Peripheral(), Selected());

        Assert.Equal("Error: The selected task read no files; choose AST outline.", Assert.Single(progress).StatusMessage);
        Assert.Empty(_client.Requests);
        Assert.Equal(0, _symbolMapCalls);
    }

    [Fact]
    public async Task OwnHydrationAsk_DiscoversWithTheAskScope_ThenAnswersOnTheFoundFiles()
    {
        var progress = await RunAsync(Peripheral(), OwnHydration);

        Assert.Equal(2, _client.Requests.Count);
        var discovery = _client.Requests.First();
        string discoveryPrompt = string.Join("\n", discovery.Messages.Select(m => m.Content));
        Assert.NotNull(discovery.Output);
        Assert.Contains(AskScopeMarker, discoveryPrompt);
        Assert.DoesNotContain(TaskScopeMarker, discoveryPrompt);

        var answer = _client.Requests.Last();
        string answerPrompt = string.Join("\n", answer.Messages.Select(m => m.Content));
        Assert.Null(answer.Output);
        Assert.Contains("class BetaRepository { /* beta body */ }", answerPrompt);
        Assert.DoesNotContain("alpha body", answerPrompt);

        Assert.Equal(new[] { Beta }, Assert.Single(progress, p => p.HydrationFiles != null).HydrationFiles!);
        Assert.Contains(progress, p => p.ContentSnapshot == "The answer.");
        Assert.Contains(progress, p => p.StructuredPayload is PromptCompositionRecord { PhaseId: PipelinePhases.Discovery });
        // The large-outline check is kept, and discovery reuses its outline and its symbol map: one request in all.
        Assert.Equal(1, _confirmations);
        Assert.Equal(1, _symbolMapCalls);
    }

    [Fact]
    public async Task OwnHydrationAsk_LeavesTheStoredTaskRunContextUntouched()
    {
        var earlierLedger = new LedgerSnapshot(L0_SystemInstruction: "task-sys", L1_WorkspaceKnowledge: string.Empty);
        var earlierRun = new RunSegment(R0_BaseContext: "task run context with hydrated files");
        _ledger.StoreActiveRunContext(earlierLedger, earlierRun);

        var progress = await RunAsync(Peripheral(), OwnHydration);

        Assert.Contains(progress, p => p.ContentSnapshot == "The answer.");
        Assert.True(_ledger.TryGetActiveRunContext(out var ledger, out var run));
        Assert.Same(earlierLedger, ledger);
        Assert.Same(earlierRun, run);
    }

    [Fact]
    public async Task OwnHydrationAsk_WhenDiscoveryFails_FailsWithoutAnswering()
    {
        var client = new ScriptedClient("The answer.", "no requisition here");

        var progress = await RunAsync(Peripheral(), OwnHydration, client);

        Assert.Single(client.Requests);
        var status = Assert.Single(progress, p => p.StatusMessage?.StartsWith("Error:", StringComparison.Ordinal) == true).StatusMessage!;
        Assert.StartsWith("Error: Own hydration failed:", status);
        Assert.DoesNotContain(progress, p => p.ContentSnapshot == "The answer.");
        Assert.DoesNotContain(progress, p => p.HydrationFiles != null);
    }

    [Fact]
    public async Task OwnHydrationAsk_WithoutTheEditor_FailsWithoutCallingTheModel()
    {
        var peripheral = Peripheral();
        peripheral.IsConnected = false;

        var progress = await RunAsync(peripheral, OwnHydration);

        Assert.Equal(PromptExecutionEngine.OwnHydrationNoEditorError, Assert.Single(progress).StatusMessage);
        Assert.Equal("Error: Own hydration needs the editor connected.", PromptExecutionEngine.OwnHydrationNoEditorError);
        Assert.Empty(_client.Requests);
        Assert.Equal(0, _confirmations);
    }

    private static readonly AskContextRequest OwnHydration = new(AskContextMode.OwnHydration, Array.Empty<string>());

    private static AskContextRequest Selected(params string[] files) => new(AskContextMode.SelectedTaskContext, files);

    private FakeEditorPeripheral Peripheral(string root = Root)
    {
        var outlines = new[] { Alpha, Beta }
            .Select(path => new FileSymbolOutline(path, new List<OutlineSymbol> { new(Path.GetFileNameWithoutExtension(path), "Class", 1, 3) }))
            .ToList();
        var contents = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            [Alpha] = "class AlphaService { /* alpha body */ }",
            [Beta] = "class BetaRepository { /* beta body */ }",
        };

        return new FakeEditorPeripheral
        {
            IsConnected = true,
            GetWorkspaceSymbolMapHandler = (_, _) =>
            {
                Interlocked.Increment(ref _symbolMapCalls);
                return Task.FromResult<WorkspaceSymbolMapPayload?>(new(outlines, root));
            },
            ReadFilesBatchHandler = (paths, _) => Task.FromResult<IReadOnlyList<(string FilePath, string Content)>>(
                paths.Where(p => contents.ContainsKey(p) || File.Exists(p))
                    .Select(p => (p, contents.TryGetValue(p, out var text) ? text : File.ReadAllText(p)))
                    .ToList()),
        };
    }

    private async Task<List<PromptExecutionProgress>> RunAsync(FakeEditorPeripheral peripheral, AskContextRequest? ask, ScriptedClient? client = null)
    {
        var astSource = new WorkspaceSymbolContextSource(peripheral) { LargeAstTokenThreshold = 1 };
        var engine = new PromptExecutionEngine(FactoryWith(_profile, client ?? _client), TestPrompts.Catalog, TestSettings.NewManager(), peripheral, sessionLedger: _ledger, astSource: astSource);
        var settings = new RunSettings(new[] { _profile }, _profile.ProfileName, false, MutationSynthesisMode.Parallel, false);
        var options = new PromptExecutionOptions(
            "What does AlphaService do?",
            PromptType: PromptType.Ask,
            ConfirmLargeAst: (_, _) => { Interlocked.Increment(ref _confirmations); return Task.FromResult(true); },
            Settings: settings,
            AskContext: ask);

        var progress = new List<PromptExecutionProgress>();
        await foreach (var item in engine.ExecuteStreamAsync(options)) progress.Add(item);
        return progress;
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

    private sealed class ScriptedClient : ILlmClient
    {
        private readonly string _answer;
        private readonly string _requisition;

        // A structured request is the discovery call: it gets the requisition; the rest get the answer.
        public ScriptedClient(string answer, string requisition)
        {
            _answer = answer;
            _requisition = requisition;
        }

        public ConcurrentQueue<LlmRequest> Requests { get; } = new();
        public string ProviderId => "scripted";
        public string DefaultModel => "scripted";

        public Task<LlmResponse> GenerateAsync(LlmRequest request, CancellationToken ct = default) =>
            throw new NotSupportedException("The Ask streams.");

        public async IAsyncEnumerable<string> GenerateStreamAsync(LlmRequest request, [EnumeratorCancellation] CancellationToken ct = default)
        {
            Requests.Enqueue(request);
            await Task.Yield();
            yield return request.Output != null ? _requisition : _answer;
        }
    }
}
