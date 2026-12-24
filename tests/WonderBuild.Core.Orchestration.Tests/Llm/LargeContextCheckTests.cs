using System.Collections.Concurrent;
using System.Reflection;
using System.Runtime.CompilerServices;
using WonderBuild.Core.Configuration;
using WonderBuild.Core.Ipc;
using WonderBuild.Core.Llm;
using WonderBuild.Core.Llm.PromptCache;
using WonderBuild.Core.Models;
using WonderBuild.Core.Orchestration.PromptCache.Sources;

namespace WonderBuild.Core.Orchestration.Tests.Llm;

/// <summary>The question before a very large context is sent, in every mode that sends one.</summary>
public sealed class LargeContextCheckTests
{
    private const string File = "C:/Workspace/Src/Alpha.cs";

    [Theory]
    [InlineData(PromptType.Task, AskContextMode.Outline, 1)] // the file-picking call is made before
    [InlineData(PromptType.Plan, AskContextMode.Outline, 1)]
    [InlineData(PromptType.Ask, AskContextMode.OwnHydration, 1)]
    [InlineData(PromptType.Ask, AskContextMode.Outline, 0)]
    public async Task No_stops_the_run_before_its_main_call(PromptType type, AskContextMode mode, int callsBefore)
    {
        var asked = new List<int>();

        var (progress, client) = await RunAsync(type, mode, knowledgeWords: 200_000, tokens => { asked.Add(tokens); return false; });

        Assert.True(Assert.Single(asked) > LargeContextCheck.AskAboveTokens);
        Assert.Equal(callsBefore, client.Calls);
        Assert.StartsWith(PromptExecutionEngine.CancelledBeforeStartPrefix, progress.Last(p => p.StatusMessage != null).StatusMessage);
    }

    [Theory]
    [InlineData(200_000, 1)]
    [InlineData(100, 0)] // an ordinary context asks nothing
    public async Task Yes_goes_on(int knowledgeWords, int expectedAsked)
    {
        int asked = 0;

        var (progress, client) = await RunAsync(PromptType.Ask, AskContextMode.Outline, knowledgeWords, _ => { asked++; return true; });

        Assert.Equal(expectedAsked, asked);
        Assert.Equal(1, client.Calls);
        Assert.DoesNotContain(progress, p => p.StatusMessage?.StartsWith(PromptExecutionEngine.CancelledBeforeStartPrefix) == true);
    }

    private static async Task<(List<PromptExecutionProgress> Progress, Client Client)> RunAsync(
        PromptType type, AskContextMode mode, int knowledgeWords, Func<int, bool> answer)
    {
        var profile = new ModelProviderConfig
        {
            ProfileName = $"Large-{Guid.NewGuid():N}", ProviderId = "scripted", ModelName = "m", MaxErrorRetriesBeforeFallback = 1, SupportsForcedToolChoice = false,
        };
        string knowledge = string.Join(' ', Enumerable.Repeat("words", knowledgeWords));
        var peripheral = new FakeEditorPeripheral
        {
            IsConnected = true,
            GetWorkspaceKnowledgeHandler = _ => Task.FromResult<IReadOnlyList<WorkspaceKnowledgeFile>>([new("AGENTS.md", knowledge)]),
            GetWorkspaceSymbolMapHandler = (_, _) => Task.FromResult<WorkspaceSymbolMapPayload?>(
                new([new FileSymbolOutline(File, new List<OutlineSymbol> { new("Alpha", "Class", 1, 3) })], "C:/Workspace")),
            ReadFilesBatchHandler = (paths, _) => Task.FromResult<IReadOnlyList<(string FilePath, string Content)>>(paths.Select(p => (p, "class Alpha { }")).ToList()),
        };
        var client = new Client();
        var factory = new LlmServiceFactory(TestSettings.NewManager());
        var clients = typeof(LlmServiceFactory).GetField("_clients", BindingFlags.Instance | BindingFlags.NonPublic)!;
        ((ConcurrentDictionary<string, ILlmClient>)clients.GetValue(factory)!)[profile.ProfileName] = client;
        var engine = new PromptExecutionEngine(factory, TestPrompts.Catalog, TestSettings.NewManager(), peripheral,
            sessionLedger: new PromptCacheLedger(), astSource: new WorkspaceSymbolContextSource(peripheral));

        var progress = new List<PromptExecutionProgress>();
        await foreach (var item in engine.ExecuteStreamAsync(new PromptExecutionOptions(
            "What does Alpha do?", PromptType: type,
            Settings: new RunSettings([profile], profile.ProfileName, false, MutationSynthesisMode.Parallel, false),
            AskContext: new AskContextRequest(mode, []),
            ConfirmLargeContext: (tokens, _) => Task.FromResult(answer(tokens))))) progress.Add(item);
        return (progress, client);
    }

    private sealed class Client : ILlmClient
    {
        private int _calls;
        public int Calls => _calls;
        public string ProviderId => "scripted";
        public string DefaultModel => "scripted";

        public Task<LlmResponse> GenerateAsync(LlmRequest request, CancellationToken ct = default) => throw new NotSupportedException();

        public async IAsyncEnumerable<string> GenerateStreamAsync(LlmRequest request, [EnumeratorCancellation] CancellationToken ct = default)
        {
            Interlocked.Increment(ref _calls);
            await Task.Yield();
            yield return $$"""{"intent":"x","required_files":["{{File}}"]}""";
        }
    }
}
