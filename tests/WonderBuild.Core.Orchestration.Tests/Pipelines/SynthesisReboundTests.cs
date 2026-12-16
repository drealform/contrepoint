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

/// <summary>
/// Phase 2 asked for files its own run creates (a new file, a type a change provides) and the run stopped with
/// "[Pipeline Fail-Fast] ... missing file(s)". Those requests are skipped; a file nobody plans leaves a review warning
/// on the changes that asked for it, and the run goes on.
/// </summary>
public sealed class SynthesisReboundTests
{
    private const string Root = "C:/Workspace";
    private const string Beta = Root + "/Src/BetaRepository.cs";

    [Fact]
    public async Task Requests_for_files_the_run_creates_or_declares_do_not_stop_the_run()
    {
        var (stage, run, client) = Setup("""["Src/NewFilter.cs", "Src/NewReason.cs"]""");

        var logs = new List<string>();
        await foreach (var progress in stage.RunAsync(run, CancellationToken.None))
        {
            if (progress.LogMessage != null) logs.Add(progress.LogMessage);
        }

        Assert.Equal(2, client.Calls); // each change once; nothing to load, so nothing is generated again
        Assert.Contains(logs, l => l.Contains("Skipped 2 requested file(s) that this run creates"));
    }

    // This once stopped the whole run ("[Pipeline Fail-Fast] ..."), which threw away the code of every other change.
    [Fact]
    public async Task A_request_for_a_file_nobody_plans_keeps_the_code_and_warns_on_the_changes_that_asked()
    {
        var (stage, run, client) = Setup("""["Src/NewFilter.cs", "Src/Nowhere.cs"]""");

        var logs = new List<string>();
        await foreach (var progress in stage.RunAsync(run, CancellationToken.None))
        {
            if (progress.LogMessage != null) logs.Add(progress.LogMessage);
        }

        Assert.Equal(2, client.Calls); // nothing to load, so nothing is generated again
        var synthesis = run.Synthesis!;
        Assert.Equal(new[] { "c1", "m1" }, synthesis.Code.Keys.OrderBy(k => k));
        Assert.Equal(new[] { "c1", "m1" }, synthesis.MissingFileWarnings.Keys.OrderBy(k => k));
        Assert.All(synthesis.MissingFileWarnings.Values, w =>
        {
            Assert.Contains("Src/Nowhere.cs", w);
            Assert.DoesNotContain("Src/NewFilter.cs", w); // the run creates that one: no warning for it
        });
        Assert.Contains(logs, l => l.Contains("[Src/Nowhere.cs]") && l.Contains("review warning"));
    }

    private static (SynthesisStage Stage, PipelineRun Run, ScriptedClient Client) Setup(string missingFilesJson)
    {
        var peripheral = new FakeEditorPeripheral
        {
            IsConnected = true,
            ReadFilesBatchHandler = (paths, _) => Task.FromResult<IReadOnlyList<(string FilePath, string Content)>>(
                paths.Select(p => (p, $"// {Path.GetFileName(p)}")).ToList()),
        };
        var profile = new ModelProviderConfig
        {
            ProfileName = $"Rebound-{Guid.NewGuid():N}", ProviderId = "scripted", ModelName = "m",
            SupportsForcedToolChoice = false, MaxErrorRetriesBeforeFallback = 1, MaxConcurrentRequests = 1,
        };
        var client = new ScriptedClient(request =>
        {
            string prompt = string.Join("\n", request.Messages.Select(m => m.Content));
            string id = prompt.Contains("--- Target c1 ---") ? "c1" : "m1";
            return $$"""{"target_id":"{{id}}","code":"public class X { }","missing_files":{{missingFilesJson}}}""";
        });
        var stage = new SynthesisStage(
            new MutationSynthesisPhase(OrchestrationJsonContext.Default.Options, TestPrompts.Catalog),
            new RunContextExpander(peripheral, new WorkspaceHydrationPhase(peripheral), new WorkspaceSymbolContextSource(peripheral), promptLedger: null),
            FactoryWith(profile, client),
            profile);

        var settings = new RunSettings(new[] { profile }, profile.ProfileName, false, MutationSynthesisMode.Parallel, false);
        var run = new PipelineRun(
            new LedgerSnapshot(L0_SystemInstruction: "sys", L1_WorkspaceKnowledge: string.Empty),
            new RunSegment(R0_BaseContext: "base"),
            "Add a filter", attachments: null, AttachmentPhases.Default, reasoningEffort: null, scopePatterns: null,
            isQuickMode: false, precomputedPhase0Ast: null, settings);
        run.SymbolMap = new WorkspaceSymbolMapPayload(
            new List<FileSymbolOutline> { new(Beta, new List<OutlineSymbol> { new("BetaRepository", "Class", 1, 3) }) }, Root);
        run.HydratedFiles.Add(Beta);
        run.Phase1 = new Phase1Result(
            new TaskOutlineSchema(ChallengeLevel.Low, "Notes", null, null, null),
            new[]
            {
                new TargetChangeItem("c1", "Src/NewFilter.cs", "Create the filter", "NewFilter.cs", MutationAction.CreateFile, "",
                    Provides: new[] { "App.NewFilter", "App.NewReason" }),
                new TargetChangeItem("m1", Beta, "Use the filter", "BetaRepository", MutationAction.InsertBefore, "}"),
            },
            client, profile, IsFallback: false, TimeSpan.Zero);
        return (stage, run, client);
    }

    private static LlmServiceFactory FactoryWith(ModelProviderConfig profile, ILlmClient client)
    {
        var factory = new LlmServiceFactory(TestSettings.NewManager());
        var field = typeof(LlmServiceFactory).GetField("_clients", BindingFlags.Instance | BindingFlags.NonPublic)
            ?? throw new InvalidOperationException("LlmServiceFactory._clients was renamed; update this test seam.");
        ((ConcurrentDictionary<string, ILlmClient>)field.GetValue(factory)!)[profile.ProfileName] = client;
        return factory;
    }

    private sealed class ScriptedClient(Func<LlmRequest, string> answer) : ILlmClient
    {
        private int _calls;
        public int Calls => _calls;
        public string ProviderId => "scripted";
        public string DefaultModel => "scripted";

        public Task<LlmResponse> GenerateAsync(LlmRequest request, CancellationToken ct = default) =>
            throw new NotSupportedException("The phases stream.");

        public IAsyncEnumerable<string> GenerateStreamAsync(LlmRequest request, CancellationToken ct = default) =>
            throw new NotSupportedException("Read through GenerateStreamWithUsageAsync.");

        public async IAsyncEnumerable<LlmStreamChunk> GenerateStreamWithUsageAsync(LlmRequest request, [EnumeratorCancellation] CancellationToken ct = default)
        {
            Interlocked.Increment(ref _calls);
            await Task.Yield();
            yield return new LlmStreamChunk(answer(request));
        }
    }
}
