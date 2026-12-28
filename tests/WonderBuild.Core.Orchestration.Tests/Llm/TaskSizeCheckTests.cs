using System.Collections.Concurrent;
using System.Reflection;
using System.Runtime.CompilerServices;
using WonderBuild.Core.Configuration;
using WonderBuild.Core.Ipc;
using WonderBuild.Core.Llm;
using WonderBuild.Core.Llm.PromptCache;
using WonderBuild.Core.Models;
using WonderBuild.Core.Orchestration.PromptCache.Sources;
using WonderBuild.Core.Prompts;

namespace WonderBuild.Core.Orchestration.Tests.Llm;

/// <summary>The question after a task's design, before any code is generated.</summary>
public sealed class TaskSizeCheckTests
{
    private const string File = "src/Alpha.cs";
    private const int CallsUpToTheDesign = 2; // the file-picking call and the design

    [Theory]
    [InlineData(PromptType.Task)]
    [InlineData(PromptType.Bug)]
    public async Task No_StopsTheRun_BeforeAnyCodeIsGenerated(PromptType type)
    {
        var (asked, progress, client) = await RunAsync(type, changes: TaskSizeCheck.AskAboveChanges + 1, goOn: false);

        Assert.Equal(TaskSizeCheck.AskAboveChanges + 1, Assert.Single(asked));
        Assert.Equal(CallsUpToTheDesign, client.Calls);
        string status = progress.Last(p => p.StatusMessage != null).StatusMessage!;
        Assert.StartsWith(PromptExecutionEngine.CancelledBeforeStartPrefix, status); // the task ends Cancelled, not Failed
        Assert.Contains("Plan mode", status);
    }

    [Theory]
    [InlineData(TaskSizeCheck.AskAboveChanges + 1, 1)]
    [InlineData(TaskSizeCheck.AskAboveChanges, 0)] // the limit itself asks nothing
    public async Task Yes_GoesOnToTheCode(int changes, int expectedAsked)
    {
        var (asked, _, client) = await RunAsync(PromptType.Task, changes, goOn: true);

        Assert.Equal(expectedAsked, asked.Count);
        Assert.True(client.Calls > CallsUpToTheDesign);
    }

    [Fact]
    public void TheDesignPrompt_NamesTheSameNumber() =>
        Assert.Contains($"at most {TaskSizeCheck.AskAboveChanges} changes", TestPrompts.Catalog.Get(PromptIds.TaskPlanningRules));

    private static async Task<(List<int> Asked, List<PromptExecutionProgress> Progress, Client Client)> RunAsync(PromptType type, int changes, bool goOn)
    {
        var profile = new ModelProviderConfig
        {
            ProfileName = $"Size-{Guid.NewGuid():N}", ProviderId = "scripted", ModelName = "m", MaxErrorRetriesBeforeFallback = 1, SupportsForcedToolChoice = false,
        };
        var peripheral = new FakeEditorPeripheral
        {
            IsConnected = true,
            GetWorkspaceSymbolMapHandler = (_, _) => Task.FromResult<WorkspaceSymbolMapPayload?>(
                new([new FileSymbolOutline(File, new List<OutlineSymbol> { new("Alpha", "Class", 1, 3) })], "C:/Workspace")),
            ReadFilesBatchHandler = (paths, _) => Task.FromResult<IReadOnlyList<(string FilePath, string Content)>>(paths.Select(p => (p, "class Alpha { }")).ToList()),
        };
        var client = new Client(changes);
        var factory = new LlmServiceFactory(TestSettings.NewManager());
        var clients = typeof(LlmServiceFactory).GetField("_clients", BindingFlags.Instance | BindingFlags.NonPublic)!;
        ((ConcurrentDictionary<string, ILlmClient>)clients.GetValue(factory)!)[profile.ProfileName] = client;
        var engine = new PromptExecutionEngine(factory, TestPrompts.Catalog, TestSettings.NewManager(), peripheral,
            sessionLedger: new PromptCacheLedger(), astSource: new WorkspaceSymbolContextSource(peripheral));

        var asked = new List<int>();
        var progress = new List<PromptExecutionProgress>();
        await foreach (var item in engine.ExecuteStreamAsync(new PromptExecutionOptions(
            "Change Alpha.", PromptType: type,
            Settings: new RunSettings([profile], profile.ProfileName, MutationSynthesisMode.Batch, false),
            ConfirmTaskSize: (count, _) => { asked.Add(count); return Task.FromResult(goOn); }))) progress.Add(item);
        return (asked, progress, client);
    }

    /// <summary>Picks the file, designs the changes, then answers every code call with nothing usable.</summary>
    private sealed class Client(int changes) : ILlmClient
    {
        private int _calls;
        public int Calls => _calls;
        public string ProviderId => "scripted";
        public string DefaultModel => "scripted";

        public Task<LlmResponse> GenerateAsync(LlmRequest request, CancellationToken ct = default) => throw new NotSupportedException();

        public async IAsyncEnumerable<string> GenerateStreamAsync(LlmRequest request, [EnumeratorCancellation] CancellationToken ct = default)
        {
            int call = Interlocked.Increment(ref _calls);
            await Task.Yield();
            yield return call switch
            {
                1 => $$"""{"intent":"x","required_files":["{{File}}"]}""",
                CallsUpToTheDesign => Design(),
                _ => "{}"
            };
        }

        private string Design()
        {
            var items = Enumerable.Range(1, changes).Select(i =>
                $$"""{"id":"c{{i}}","path":"{{File}}","desc":"d","symbol":"M{{i}}","action":"InsertBefore","anchor":"class Alpha { }","level":"Low","needs":[],"provides":[],"consumes":[],"kind":"CoreLogic"}""");
            return $$"""{"missing_files":[],"level":"Low","notes":"n","risks":[],"options":null,"changes":[{{string.Join(",", items)}}]}""";
        }
    }
}
