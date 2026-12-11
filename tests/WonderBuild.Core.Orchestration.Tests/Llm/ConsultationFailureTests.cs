using System.Collections.Concurrent;
using System.Reflection;
using System.Runtime.CompilerServices;
using WonderBuild.Core.Configuration;
using WonderBuild.Core.Ipc;
using WonderBuild.Core.Llm;
using WonderBuild.Core.Orchestration.PromptCache.Sources;
using WonderBuild.Core.Orchestration.Tasks;

namespace WonderBuild.Core.Orchestration.Tests.Llm;

/// <summary>A consultation or plan draft whose every attempt fails must end with an "Error:" status, not look completed.</summary>
public sealed class ConsultationFailureTests
{
    private const string Question = "What does AlphaService do?";

    private readonly ModelProviderConfig _profile = new()
    {
        ProfileName = $"Failing-{Guid.NewGuid():N}",
        ProviderId = "ollama",
        ModelName = "test-model",
        UseStreaming = true,
        MaxErrorRetriesBeforeFallback = 1, // one attempt: no delay between retries
    };

    private readonly FailingClient _client = new();

    [Fact]
    public async Task AnAsk_WhoseEveryAttemptFails_EndsWithAnErrorStatus()
    {
        var progress = await RunAsync(PromptType.Ask);

        Assert.True(_client.Calls >= 1);
        var error = Assert.Single(progress, p => p.StatusMessage?.StartsWith("Error:", StringComparison.Ordinal) == true);
        Assert.Contains("model is down", error.StatusMessage);
    }

    [Fact]
    public async Task TaskRunner_MarksAnAskWhoseEveryAttemptFailed_AsFailed()
    {
        var runner = new TaskRunner(Engine());
        var settings = new RunSettings(new[] { _profile }, _profile.ProfileName, false, MutationSynthesisMode.Parallel, false);

        var outcome = await runner.RunAsync(new TaskRequest(Guid.NewGuid(), Question, settings, PromptType: PromptType.Ask));

        Assert.Equal(TaskRunStatus.Failed, outcome.Status);
        Assert.Contains("model is down", outcome.ErrorMessage);
    }

    [Fact]
    public async Task APlanDraft_WhoseEveryAttemptFails_ReportsExactlyOneError()
    {
        var progress = await RunAsync(PromptType.Plan);

        Assert.True(_client.Calls >= 1);
        Assert.Single(progress, p => p.StatusMessage?.StartsWith("Error:", StringComparison.Ordinal) == true);
    }

    private async Task<List<PromptExecutionProgress>> RunAsync(PromptType type)
    {
        var settings = new RunSettings(new[] { _profile }, _profile.ProfileName, false, MutationSynthesisMode.Parallel, false);
        var options = new PromptExecutionOptions(Question, PromptType: type, Settings: settings);
        var progress = new List<PromptExecutionProgress>();
        await foreach (var item in Engine().ExecuteStreamAsync(options)) progress.Add(item);
        return progress;
    }

    private PromptExecutionEngine Engine()
    {
        var editor = new FakeEditorPeripheral
        {
            IsConnected = true,
            GetWorkspaceSymbolMapHandler = (_, _) => Task.FromResult<WorkspaceSymbolMapPayload?>(null),
            GetActiveEditorContextHandler = _ => Task.FromResult<ActiveFileData?>(null),
            GetWorkspaceKnowledgeHandler = _ => Task.FromResult<IReadOnlyList<WorkspaceKnowledgeFile>>(Array.Empty<WorkspaceKnowledgeFile>()),
        };
        return new PromptExecutionEngine(FactoryWith(_profile.ProfileName, _client), TestPrompts.Catalog, TestSettings.NewManager(), editor, astSource: new WorkspaceSymbolContextSource(editor));
    }

    // LlmServiceFactory caches clients by profile name in a private dictionary; seeding it keeps the run off the network.
    private static LlmServiceFactory FactoryWith(string profileName, ILlmClient client)
    {
        var factory = new LlmServiceFactory(TestSettings.NewManager());
        var field = typeof(LlmServiceFactory).GetField("_clients", BindingFlags.Instance | BindingFlags.NonPublic)
            ?? throw new InvalidOperationException("LlmServiceFactory._clients was renamed; update this test seam.");
        ((ConcurrentDictionary<string, ILlmClient>)field.GetValue(factory)!)[profileName] = client;
        return factory;
    }

    private sealed class FailingClient : ILlmClient
    {
        private int _calls;
        public int Calls => Volatile.Read(ref _calls);
        public string ProviderId => "failing";
        public string DefaultModel => "failing";

        public Task<LlmResponse> GenerateAsync(LlmRequest request, CancellationToken ct = default)
        {
            Interlocked.Increment(ref _calls);
            throw new InvalidOperationException("model is down");
        }

        public async IAsyncEnumerable<string> GenerateStreamAsync(LlmRequest request, [EnumeratorCancellation] CancellationToken ct = default)
        {
            Interlocked.Increment(ref _calls);
            await Task.Yield();
            throw new InvalidOperationException("model is down");
#pragma warning disable CS0162
            yield break;
#pragma warning restore CS0162
        }
    }
}
