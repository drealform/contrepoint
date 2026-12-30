using System.Collections.Concurrent;
using System.Reflection;
using System.Runtime.CompilerServices;
using WonderBuild.Core.Configuration;
using WonderBuild.Core.Ipc;
using WonderBuild.Core.Llm;
using WonderBuild.Core.Llm.PromptCache;
using WonderBuild.Core.Orchestration.Pipelines;
using WonderBuild.Core.Orchestration.Pipelines.Stages;
using WonderBuild.Core.Orchestration.PromptCache.Sources;

namespace WonderBuild.Core.Orchestration.Tests.Pipelines;

/// <summary>
/// A Manual change between two code changes (code, by hand, code) goes through synthesis like them: its steps are kept as
/// written, it gets no anchor and no code warning, and it is not a file the run changed.
/// </summary>
public sealed class ManualChangeSynthesisTests
{
    private const string Steps = "1. Open combat.tscn.\n2. Add a Panel named PlayerPanel.\n3. Check: the scene tree shows it.";

    private static readonly TargetChangeItem[] Planned =
    {
        new("c1", "Src/Hud.cs", "Export the panel", "Hud.cs", MutationAction.CreateFile, "", Provides: new[] { "Hud.PlayerPanel" }),
        new("h1", null!, "Add the panel", "combat.tscn", MutationAction.Manual, "leftover", DependsOn: new[] { "c1" },
            Provides: new[] { "PlayerPanelNode" }, Consumes: new[] { "Nowhere.Known" }),
        new("c2", "Src/HudUser.cs", "Use the panel", "HudUser.cs", MutationAction.CreateFile, "", DependsOn: new[] { "h1" })
    };

    [Theory]
    [InlineData(MutationSynthesisMode.Parallel)]
    [InlineData(MutationSynthesisMode.Batch)]
    public async Task Its_steps_arrive_in_order_without_an_anchor(MutationSynthesisMode mode)
    {
        var client = new ScriptedClient(mode == MutationSynthesisMode.Batch
            ? _ => $$"""{"mutations":[{{Answer("c1")}},{{Answer("h1")}},{{Answer("c2")}}]}"""
            : prompt => Answer(Planned.Select(t => t.Id).First(id => prompt.Contains($"--- Target {id} ---"))));
        var (stage, run) = Setup(client, mode);

        var results = new List<MutationCodeResult>();
        await foreach (var progress in stage.RunAsync(run, CancellationToken.None))
        {
            if (progress.StructuredPayload is MutationCodeResult result) results.Add(result);
        }

        Assert.Equal(new[] { "c1", "h1", "c2" }, run.Phase1!.AllTargets.Select(t => t.Id));
        var steps = results.Last(r => r.TargetId == "h1" && !string.IsNullOrEmpty(r.ReplacementCode));
        Assert.Equal(Steps, steps.ReplacementCode);
        Assert.Equal(string.Empty, steps.SearchAnchor);
        Assert.Contains(client.Prompts, p => p.Contains(TestPrompts.Catalog.Get(WonderBuild.Core.Prompts.PromptIds.TaskActionManual)));
    }

    [Fact]
    public void It_gets_no_code_warning()
    {
        var targets = Targets();
        var code = new Dictionary<string, string> { ["c1"] = "public class Hud { public object PlayerPanel; }", ["h1"] = Steps, ["c2"] = "public class HudUser { }" };

        var warnings = ChangeSetSoftValidator.Evaluate(targets, new Dictionary<string, string>(), new HashSet<string>(), code);

        Assert.DoesNotContain("h1", warnings.Keys);
        Assert.False(ChangeSetSoftValidator.IsConsumesCheckable(targets.Single(t => t.Id == "h1")));
    }

    private static IReadOnlyList<TargetChangeItem> Targets() =>
        DesignPhase.ResolveAllTargets(new TaskOutlineSchema(ChallengeLevel.Low, "Notes", null, null, Planned));

    private static string Answer(string id) => System.Text.Json.JsonSerializer.Serialize(new
    {
        target_id = id,
        code = id == "h1" ? Steps : $"public class {id} {{ }}",
        anchor = id == "h1" ? "Root/HUD" : "",
        succeeded = true
    });

    private static (SynthesisStage Stage, PipelineRun Run) Setup(ScriptedClient client, MutationSynthesisMode mode)
    {
        var peripheral = new FakeEditorPeripheral { IsConnected = true };
        var profile = new ModelProviderConfig
        {
            ProfileName = $"Manual-{Guid.NewGuid():N}", ProviderId = "scripted", ModelName = "m",
            SupportsForcedToolChoice = false, MaxErrorRetriesBeforeFallback = 1, MaxConcurrentRequests = 1,
        };
        var factory = new LlmServiceFactory(TestSettings.NewManager());
        var clients = typeof(LlmServiceFactory).GetField("_clients", BindingFlags.Instance | BindingFlags.NonPublic)
            ?? throw new InvalidOperationException("LlmServiceFactory._clients was renamed; update this test seam.");
        ((ConcurrentDictionary<string, ILlmClient>)clients.GetValue(factory)!)[profile.ProfileName] = client;

        var stage = new SynthesisStage(
            new MutationSynthesisPhase(OrchestrationJsonContext.Default.Options, TestPrompts.Catalog),
            new RunContextExpander(peripheral, new WorkspaceHydrationPhase(peripheral), new WorkspaceSymbolContextSource(peripheral), promptLedger: null),
            factory,
            profile);
        var run = new PipelineRun(
            new LedgerSnapshot(L0_SystemInstruction: "sys", L1_WorkspaceKnowledge: string.Empty),
            new RunSegment(R0_BaseContext: "base"),
            "Show the health", attachments: null, AttachmentPhases.Default, reasoningEffort: null, scopePatterns: null,
            isQuickMode: false, precomputedPhase0Ast: null, new RunSettings(new[] { profile }, profile.ProfileName, mode, false))
        {
            Phase1 = new Phase1Result(
                new TaskOutlineSchema(ChallengeLevel.Low, "Notes", null, null, Planned), Targets(), client, profile, IsFallback: false, TimeSpan.Zero)
        };
        return (stage, run);
    }

    private sealed class ScriptedClient(Func<string, string> answer) : ILlmClient
    {
        public ConcurrentQueue<string> Prompts { get; } = new();
        public string ProviderId => "scripted";
        public string DefaultModel => "scripted";

        public Task<LlmResponse> GenerateAsync(LlmRequest request, CancellationToken ct = default) =>
            throw new NotSupportedException("The phases stream.");

        public IAsyncEnumerable<string> GenerateStreamAsync(LlmRequest request, CancellationToken ct = default) =>
            throw new NotSupportedException("Read through GenerateStreamWithUsageAsync.");

        public async IAsyncEnumerable<LlmStreamChunk> GenerateStreamWithUsageAsync(LlmRequest request, [EnumeratorCancellation] CancellationToken ct = default)
        {
            string prompt = string.Join("\n", request.Messages.Select(m => m.Content));
            Prompts.Enqueue(prompt);
            await Task.Yield();
            yield return new LlmStreamChunk(answer(prompt));
        }
    }
}
