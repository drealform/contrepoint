using System.Collections.Concurrent;
using System.Reflection;
using System.Runtime.CompilerServices;
using WonderBuild.Core.Configuration;
using WonderBuild.Core.Ipc;
using WonderBuild.Core.Llm;
using WonderBuild.Core.Llm.PromptCache;
using WonderBuild.Core.Orchestration.Pipelines;
using WonderBuild.Core.Orchestration.Pipelines.Phases;
using WonderBuild.Core.Orchestration.PromptCache.Sources;
using WonderBuild.Core.Orchestration.Schemas;

namespace WonderBuild.Core.Orchestration.Tests.Llm;

/// <summary>
/// Plan runs end to end through <see cref="PromptExecutionEngine"/> with a fake editor and a scripted model (1.0.3 items
/// 10 and 13, 1.1.0 item 3): the planner picks a few key files first (an Ask's own hydration with the plan's scope, at
/// most <see cref="PromptExecutionEngine.PlanDiscoveryMaxFiles"/>), plans on the lean outline plus the extended outlines of
/// those files, never their code, falls back to the outline alone when that fails, and writes task prompts in the run's style.
/// </summary>
public sealed class PlanDiscoveryTests
{
    private const string Root = "C:/Workspace";
    private const string PlanScopeMarker = "Workspace file discovery for a plan.";

    private const string PlanAnswer = """
        {
          "level": "Low",
          "notes": "One step.",
          "risks": [],
          "tasks": [
            { "id": "t1", "title": "Cache", "prompt": "Add the cache.", "files": ["Src/F0.cs"], "needs": [], "level": "Low" }
          ]
        }
        """;

    private readonly ModelProviderConfig _profile = new()
    {
        ProfileName = $"PlanDiscovery-{Guid.NewGuid():N}",
        ProviderId = "scripted",
        ModelName = "scripted-model",
        MaxErrorRetriesBeforeFallback = 1,
        SupportsForcedToolChoice = false,
    };

    [Fact]
    public async Task Plan_PicksKeyFilesFirst_ThenPlansOnTheWholeOutlineAndTheirSignatures_NotTheirCode()
    {
        var client = new ScriptedClient($$"""{"intent":"plan","required_files":["{{File(1)}}"]}""");

        var progress = await RunAsync(Peripheral(files: 3), client);

        Assert.Equal(2, client.Requests.Count);
        Assert.Contains(PlanScopeMarker, Prompt(client.Requests.First()));
        string planPrompt = Prompt(client.Requests.Last());
        Assert.DoesNotContain(PlanScopeMarker, planPrompt);
        Assert.Contains(RunContextSections.DesignFilesOutlineHeader, planPrompt);
        Assert.Contains("Read1(string) : int", planPrompt);
        Assert.DoesNotContain("Read0(string) : int", planPrompt); // not picked: its names only
        Assert.DoesNotContain("body", planPrompt);
        // The lean outline of the whole workspace, not the targeted outline of the file read.
        Assert.Contains("F0.cs", planPrompt);
        Assert.Contains("F2.cs", planPrompt);

        Assert.Equal(new[] { File(1) }, Assert.Single(progress, p => p.HydrationFiles != null).HydrationFiles!);
        Assert.Contains(progress, p => p.StructuredPayload is PromptCompositionRecord { PhaseId: PipelinePhases.Discovery });
        Assert.True(Assert.Single(progress, p => p.StructuredPayload is PlanDraftOutcome).StructuredPayload is PlanDraftOutcome { Succeeded: true });
    }

    [Fact]
    public async Task Plan_ReadsAtMostFourFiles_AndLogsTheOnesDropped()
    {
        var requested = Enumerable.Range(0, 10).Select(File).ToList();
        var client = new ScriptedClient($$"""{"intent":"plan","required_files":[{{string.Join(",", requested.Select(f => $"\"{f}\""))}}]}""");

        var progress = await RunAsync(Peripheral(files: 10), client);

        Assert.Equal(requested.Take(PromptExecutionEngine.PlanDiscoveryMaxFiles), Assert.Single(progress, p => p.HydrationFiles != null).HydrationFiles!);
        string cap = Assert.Single(progress, p => p.LogMessage?.Contains("[DISCOVERY CAP]") == true).LogMessage!;
        Assert.Contains($"dropped: {File(4)}, {File(5)}", cap);
        string planPrompt = Prompt(client.Requests.Last());
        Assert.Contains("Read3(string) : int", planPrompt);
        Assert.DoesNotContain("Read4(string) : int", planPrompt);
    }

    [Fact]
    public async Task Plan_ReadsAFileWithoutAnOutlineInFull()
    {
        const string note = Root + "/docs/cache-design.md";
        var peripheral = Peripheral(files: 2, (note, "The cache is per workspace."));
        var client = new ScriptedClient($$"""{"intent":"plan","required_files":["{{File(1)}}","{{note}}"]}""");

        var progress = await RunAsync(peripheral, client);

        string planPrompt = Prompt(client.Requests.Last());
        Assert.Contains("The cache is per workspace.", planPrompt);
        Assert.Contains("Read1(string) : int", planPrompt);
        Assert.DoesNotContain("body 1", planPrompt);
        Assert.Equal(new[] { File(1), note }, Assert.Single(progress, p => p.HydrationFiles != null).HydrationFiles!);
        Assert.Contains(progress, p => p.LogMessage?.Contains($"[KEY FILES] as outlines: {File(1)}; as text: {note}") == true);
    }

    [Fact]
    public async Task Plan_NeverReadsCodeOrMarkupWithoutAnOutline_AndCutsALongTextFile()
    {
        const string view = Root + "/Src/Broken.xaml", script = Root + "/Src/tool.py", data = Root + "/data/prices.json";
        var peripheral = Peripheral(files: 1, (view, "<Grid Marker='view'/>"), (script, "marker = 'script'"), (data, "start" + new string('x', 50_000) + "tail"));
        var client = new ScriptedClient($$"""{"intent":"plan","required_files":["{{view}}","{{script}}","{{data}}"]}""");

        var progress = await RunAsync(peripheral, client);

        string planPrompt = Prompt(client.Requests.Last());
        Assert.DoesNotContain("Marker='view'", planPrompt);
        Assert.DoesNotContain("marker = 'script'", planPrompt);
        Assert.Contains("startxxx", planPrompt);
        Assert.DoesNotContain("xxxtail", planPrompt);
        Assert.Contains($"[cut: the first {QuestionContextDiscovery.DesignTextMaxChars} of 50009 characters]", planPrompt);
        Assert.Equal(new[] { data }, Assert.Single(progress, p => p.HydrationFiles != null).HydrationFiles!);
        Assert.Contains(progress, p => p.LogMessage?.Contains($"as text: {data}; by name only (code without an outline): {view}, {script}") == true);
    }

    [Fact]
    public async Task Plan_WhenReadingKeyFilesFails_PlansOnTheOutlineAlone()
    {
        var client = new ScriptedClient("no requisition here");

        var progress = await RunAsync(Peripheral(files: 2), client);

        Assert.Equal(2, client.Requests.Count);
        Assert.Contains(progress, p => p.LogMessage?.Contains("Reading key files failed") == true);
        Assert.DoesNotContain(progress, p => p.HydrationFiles != null);
        Assert.Contains("F1.cs", Prompt(client.Requests.Last()));
        Assert.True(Assert.Single(progress, p => p.StructuredPayload is PlanDraftOutcome).StructuredPayload is PlanDraftOutcome { Succeeded: true });
    }

    [Fact]
    public async Task Plan_WithoutTheEditor_PlansWithoutReading()
    {
        var peripheral = Peripheral(files: 2);
        peripheral.IsConnected = false;
        var client = new ScriptedClient("unused");

        var progress = await RunAsync(peripheral, client);

        Assert.Single(client.Requests);
        Assert.DoesNotContain(progress, p => p.LogMessage?.Contains("Reading key files failed") == true);
        Assert.True(Assert.Single(progress, p => p.StructuredPayload is PlanDraftOutcome).StructuredPayload is PlanDraftOutcome { Succeeded: true });
    }

    [Theory]
    [InlineData(PlanTaskPromptStyle.Direction, "DESIGN, NOT IMPLEMENTATION", "SELF-CONTAINED PROMPTS")]
    [InlineData(PlanTaskPromptStyle.Exact, "SELF-CONTAINED PROMPTS", "DESIGN, NOT IMPLEMENTATION")]
    public async Task Plan_WritesTaskPromptsInTheRunsStyle(PlanTaskPromptStyle style, string sent, string notSent)
    {
        var client = new ScriptedClient($$"""{"intent":"plan","required_files":["{{File(0)}}"]}""");

        await RunAsync(Peripheral(files: 1), client, style);

        string planPrompt = Prompt(client.Requests.Last());
        Assert.Contains(sent, planPrompt);
        Assert.DoesNotContain(notSent, planPrompt);
    }

    [Fact]
    public void A_replans_discovery_is_asked_the_goal_and_the_notes()
    {
        var revision = new PlanRevisionRequest(
            new PlanDraftSchema(PlanLevel.Low, "One step.", null, Array.Empty<PlanDraftTask>()),
            Array.Empty<string>(),
            new[] { "plan: Add tests", "t1: Use the settings store" });

        string question = PromptExecutionEngine.PlanDiscoveryQuestion(new PromptExecutionOptions("Add a cache", PlanRevision: revision));

        Assert.Equal("Add a cache\n\n- plan: Add tests\n- t1: Use the settings store", question);
        Assert.Equal("Add a cache", PromptExecutionEngine.PlanDiscoveryQuestion(new PromptExecutionOptions("Add a cache")));
    }

    private static string File(int i) => $"{Root}/Src/F{i}.cs";

    private static string Prompt(LlmRequest request) => string.Join("\n", request.Messages.Select(m => m.Content));

    private static FakeEditorPeripheral Peripheral(int files, params (string Path, string Text)[] listed)
    {
        var outlines = Enumerable.Range(0, files)
            .Select(i => new FileSymbolOutline(File(i), new List<OutlineSymbol> { new($"F{i}", "Class", 1, 3, new[] { new OutlineSymbol($"Read{i}(string) : int", "method", 2, 2) }) }))
            .ToList();
        var contents = Enumerable.Range(0, files).ToDictionary(File, i => $"class F{i} {{ /* body {i} */ }}", StringComparer.OrdinalIgnoreCase);
        foreach (var (path, text) in listed) contents[path] = text;

        return new FakeEditorPeripheral
        {
            IsConnected = true,
            GetWorkspaceSymbolMapHandler = (_, _) => Task.FromResult<WorkspaceSymbolMapPayload?>(new(outlines, Root, ListedFiles: listed.Select(l => l.Path).ToList())),
            ReadFilesBatchHandler = (paths, _) => Task.FromResult<IReadOnlyList<(string FilePath, string Content)>>(
                paths.Where(contents.ContainsKey).Select(p => (p, contents[p])).ToList()),
        };
    }

    private async Task<List<PromptExecutionProgress>> RunAsync(
        FakeEditorPeripheral peripheral, ScriptedClient client, PlanTaskPromptStyle style = PlanTaskPromptStyle.Direction)
    {
        var astSource = new WorkspaceSymbolContextSource(peripheral);
        var engine = new PromptExecutionEngine(FactoryWith(_profile, client), TestPrompts.Catalog, TestSettings.NewManager(), peripheral,
            sessionLedger: new PromptCacheLedger(), astSource: astSource);
        var settings = new RunSettings(new[] { _profile }, _profile.ProfileName, false, MutationSynthesisMode.Parallel, false);
        var options = new PromptExecutionOptions(
            "Add a cache to the outline reads",
            PromptType: PromptType.Plan,
            Settings: settings,
            PlanTaskPromptStyle: style);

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

    /// <summary>The plan's discovery call (its scope in the prompt) gets the requisition; the planning call gets the plan.</summary>
    private sealed class ScriptedClient : ILlmClient
    {
        private readonly string _requisition;

        public ScriptedClient(string requisition) => _requisition = requisition;

        public ConcurrentQueue<LlmRequest> Requests { get; } = new();
        public string ProviderId => "scripted";
        public string DefaultModel => "scripted";

        public Task<LlmResponse> GenerateAsync(LlmRequest request, CancellationToken ct = default) =>
            throw new NotSupportedException("Plan runs stream.");

        public async IAsyncEnumerable<string> GenerateStreamAsync(LlmRequest request, [EnumeratorCancellation] CancellationToken ct = default)
        {
            Requests.Enqueue(request);
            await Task.Yield();
            yield return Prompt(request).Contains(PlanScopeMarker, StringComparison.Ordinal) ? _requisition : PlanAnswer;
        }
    }
}
