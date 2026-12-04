using System.Diagnostics;
using WonderBuild.Core.Configuration;
using WonderBuild.Core.Ipc;
using WonderBuild.Core.Llm;
using WonderBuild.Core.Llm.PromptCache;
using WonderBuild.Core.Orchestration.Pipelines.Stages;
using WonderBuild.Core.Orchestration.PromptCache.Sources;

namespace WonderBuild.Core.Orchestration.Tests.Pipelines;

/// <summary>
/// A run keeps the first text it read of each file, and its finished change set carries a change baseline for every
/// target file it read (direct and alternative targets), never for other files.
/// </summary>
public sealed class ChangeBaselineCaptureTests
{
    private const string Root = "C:/Workspace";
    private const string Alpha = Root + "/Src/AlphaService.cs";
    private const string Beta = Root + "/Src/BetaRepository.cs";
    private const string Gamma = Root + "/Src/GammaHandler.cs";

    [Fact]
    public void Recorder_FirstReadWins_EvenWhenTheSamePathIsSpelledDifferently()
    {
        var recorder = new FileTextRecorder();
        recorder.Record(Beta, "first");
        recorder.Record(Beta.Replace('/', '\\').ToLowerInvariant(), "second");

        var baseline = Assert.Single(recorder.BaselinesFor(new[] { "Src/BetaRepository.cs" }, symbolMap: null));
        Assert.Equal(new FileBaseline(Beta, "first"), baseline);
    }

    [Fact]
    public async Task Completion_GivesEveryReadTargetFileItsFirstText_AndNoOtherFile()
    {
        var peripheral = PeripheralAnswering(version: "v2");
        var run = Run(new RunSegment("base"));
        run.FileTexts.Record(Alpha, "// AlphaService.cs v1"); // loaded by discovery, not a target
        run.FileTexts.Record(Beta, "// BetaRepository.cs v1"); // loaded before the user edited it again
        run.Phase1 = Plan(
            direct: new[] { Target("m1", "Src/BetaRepository.cs", MutationAction.InsertBefore, anchor: "}") },
            alternative: new[] { Target("a1", "Src/GammaHandler.cs", MutationAction.ReplaceSymbol, anchor: string.Empty) });
        run.Synthesis = new SynthesisOutcome(new SynthesisModel(Profile, new UnusedClient(), null, false), run.RunSegment, Stopwatch.StartNew());

        var baselines = await CompletionBaselinesAsync(peripheral, run);

        Assert.Equal(
            new[] { new FileBaseline(Beta, "// BetaRepository.cs v1"), new FileBaseline(Gamma, "// GammaHandler.cs v2") },
            baselines.OrderBy(b => b.FilePath, StringComparer.Ordinal));
    }

    [Fact]
    public async Task Expansion_RecordsTheFilesItLoads_WithoutReplacingAnEarlierRead()
    {
        var peripheral = PeripheralAnswering(version: "v2");
        var run = Run(new RunSegment("base"));
        run.FileTexts.Record(Beta, "beta v1");
        var expander = new RunContextExpander(peripheral, new WorkspaceHydrationPhase(peripheral), new WorkspaceSymbolContextSource(peripheral), promptLedger: null);

        Assert.True(await expander.ExpandAsync(run, new[] { Alpha, Beta }, CancellationToken.None));

        var baselines = run.FileTexts.BaselinesFor(new[] { Alpha, Beta }, run.SymbolMap);
        Assert.Equal(new[] { "// AlphaService.cs v2", "beta v1" }, baselines.Select(b => b.Text));
    }

    private static readonly ModelProviderConfig Profile = new() { ProfileName = $"Baselines-{Guid.NewGuid():N}", ProviderId = "scripted", ModelName = "m" };

    private static async Task<IReadOnlyList<FileBaseline>> CompletionBaselinesAsync(IEditorPeripheral peripheral, PipelineRun run)
    {
        var stage = new CompletionStage(peripheral, new ChangeSetAssemblyService(), Profile);
        IReadOnlyList<FileBaseline>? baselines = null;
        await foreach (var progress in stage.RunAsync(run, CancellationToken.None))
        {
            if (progress.FileBaselines != null) baselines = progress.FileBaselines;
        }
        return baselines ?? throw new InvalidOperationException("Completion reported no baselines.");
    }

    private static FakeEditorPeripheral PeripheralAnswering(string version) => new()
    {
        IsConnected = true,
        ReadFilesBatchHandler = (paths, _) => Task.FromResult<IReadOnlyList<(string FilePath, string Content)>>(
            paths.Select(p => (p, $"// {Path.GetFileName(p)} {version}")).ToList()),
    };

    private static TargetChangeItem Target(string id, string path, MutationAction action, string anchor) =>
        new(id, path, "Change it", Path.GetFileNameWithoutExtension(path), action, anchor);

    private static Phase1Result Plan(IReadOnlyList<TargetChangeItem> direct, IReadOnlyList<TargetChangeItem> alternative) =>
        new(
            new TaskOutlineSchema(ChallengeLevel.Low, "Notes", null,
                new[] { new AlternativeOption("alt", "Other way", "Other", false, alternative) }, direct),
            direct,
            new UnusedClient(),
            Profile,
            IsFallback: false,
            TimeSpan.Zero);

    private static PipelineRun Run(RunSegment segment)
    {
        var settings = new RunSettings(new[] { Profile }, Profile.ProfileName, false, MutationSynthesisMode.Parallel, false);
        var run = new PipelineRun(
            new LedgerSnapshot(L0_SystemInstruction: "sys", L1_WorkspaceKnowledge: string.Empty),
            segment,
            "Change BetaRepository",
            attachments: null,
            AttachmentPhases.Default,
            reasoningEffort: null,
            scopePatterns: null,
            isQuickMode: false,
            precomputedPhase0Ast: null,
            settings);
        run.SymbolMap = new WorkspaceSymbolMapPayload(
            new[] { Alpha, Beta, Gamma }.Select(p => new FileSymbolOutline(p, new List<OutlineSymbol> { new(Path.GetFileNameWithoutExtension(p), "Class", 1, 3) })).ToList(),
            Root);
        return run;
    }

    private sealed class UnusedClient : ILlmClient
    {
        public string ProviderId => "scripted";
        public string DefaultModel => "scripted";
        public Task<LlmResponse> GenerateAsync(LlmRequest request, CancellationToken ct = default) => throw new InvalidOperationException("Not called.");
        public IAsyncEnumerable<string> GenerateStreamAsync(LlmRequest request, CancellationToken ct = default) => throw new InvalidOperationException("Not called.");
    }
}
