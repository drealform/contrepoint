using System.Collections.Concurrent;
using System.Reflection;
using WonderBuild.Architecture;
using WonderBuild.Architecture.Runs;
using WonderBuild.Core.Configuration;
using WonderBuild.Core.Ipc;
using WonderBuild.Core.Llm;
using WonderBuild.Core.Llm.PromptCache;
using WonderBuild.Core.Orchestration.Pipelines.Stages;
using WonderBuild.Core.Orchestration.PromptCache.Sources;

namespace WonderBuild.Core.Orchestration.Tests.Pipelines;

/// <summary>Files loaded after Phase 0 are reported with everything loaded before (the consumers keep the latest list).</summary>
public sealed class ExpansionHydrationReportTests
{
    private const string Root = "C:/Workspace";
    private const string Alpha = Root + "/Src/AlphaService.cs";
    private const string Beta = Root + "/Src/BetaRepository.cs";

    [Fact]
    public async Task Phase2_LoadingTheEditedFile_ReportsDiscoverysFilesAndTheNewOne()
    {
        var peripheral = new FakeEditorPeripheral
        {
            IsConnected = true,
            ReadFilesBatchHandler = (paths, _) => Task.FromResult<IReadOnlyList<(string FilePath, string Content)>>(
                paths.Select(p => (p, $"// {Path.GetFileName(p)}")).ToList()),
        };
        var profile = new ModelProviderConfig { ProfileName = $"Expansion-{Guid.NewGuid():N}", ProviderId = "scripted", ModelName = "m" };
        var astSource = new WorkspaceSymbolContextSource(peripheral);
        var stage = new SynthesisStage(
            new MutationSynthesisPhase(OrchestrationJsonContext.Default.Options, TestPrompts.Catalog),
            new RunContextExpander(peripheral, new WorkspaceHydrationPhase(peripheral), astSource, promptLedger: null),
            FactoryWith(profile, new UnusedClient()),
            profile);
        var run = Run(profile);

        PromptExecutionProgress? report = null;
        await foreach (var progress in stage.RunAsync(run, CancellationToken.None))
        {
            if (progress.HydrationFiles == null) continue;
            report = progress;
            break; // before the generator is called
        }

        Assert.NotNull(report);
        Assert.Equal(new[] { Alpha, Beta }, report!.HydrationFiles);
    }

    [Fact]
    public async Task PartialRead_OnlyReportsFilesReturnedByTheEditor()
    {
        var peripheral = new FakeEditorPeripheral
        {
            IsConnected = true,
            ReadFilesBatchHandler = (_, _) => Task.FromResult<IReadOnlyList<(string, string)>>(
                new[] { (Beta, "beta source") })
        };
        var run = Run(new ModelProviderConfig { ProfileName = "Expansion", ProviderId = "scripted", ModelName = "m" });
        run.HydratedFiles.Clear();
        var expander = new RunContextExpander(peripheral, new WorkspaceHydrationPhase(peripheral),
            new WorkspaceSymbolContextSource(peripheral), promptLedger: null);

        Assert.True(await expander.ExpandAsync(run, new[] { Alpha, Beta }, CancellationToken.None));
        var report = RunContextExpander.HydrationReport(run);
        Assert.Equal(new[] { Beta }, report.HydrationFiles);
        Assert.Contains("could not be read", report.LogMessage);
        Assert.Contains(Alpha, report.LogMessage);
        Assert.Null(RunContextExpander.HydrationReport(run).LogMessage); // said once
        Assert.Contains("beta source", run.HydratedContent);
        Assert.Matches("AlphaService.cs could not be read", run.HydratedContent);
    }

    [Fact]
    public void Files_read_outside_the_folder_scope_are_logged_once()
    {
        var run = Run(new ModelProviderConfig { ProfileName = "Expansion", ProviderId = "scripted", ModelName = "m" }, scope: new[] { "Src/Alpha*" });
        run.HydratedFiles.Add(Beta);

        var first = RunContextExpander.HydrationReport(run);
        Assert.Contains("[SCOPE] Read 1 file(s) outside the scope as read-only context: Src/BetaRepository.cs", first.LogMessage);
        Assert.Null(RunContextExpander.HydrationReport(run).LogMessage); // named once

        var unscoped = Run(new ModelProviderConfig { ProfileName = "Expansion", ProviderId = "scripted", ModelName = "m" });
        unscoped.HydratedFiles.Add(Beta);
        Assert.Null(RunContextExpander.HydrationReport(unscoped).LogMessage);
    }

    [Fact]
    public void Files_of_a_pinned_subsystem_are_not_logged_as_outside_the_scope()
    {
        var record = new WorkspaceArchitectureRecord("ws", null, new[]
        {
            new ArchSubsystemNode("sub:beta", "Beta", "Data", new[] { "Src/Beta*" }, "Src")
        }, Array.Empty<ArchSubsystemEdge>());
        var pinned = new ArchScopeSelection(record, new[] { "sub:beta" }, ArchNodeScopeMode.Seeded);
        var run = Run(new ModelProviderConfig { ProfileName = "Expansion", ProviderId = "scripted", ModelName = "m" }, scope: new[] { "Src/Alpha*" }, archSelection: pinned);
        run.HydratedFiles.Add(Beta);

        Assert.Null(RunContextExpander.HydrationReport(run).LogMessage); // pinned on purpose, as in the staging marks
    }

    private static PipelineRun Run(ModelProviderConfig profile, IReadOnlyList<string>? scope = null, ArchScopeSelection? archSelection = null)
    {
        var settings = new RunSettings(new[] { profile }, profile.ProfileName, false, MutationSynthesisMode.Parallel, false);
        var run = new PipelineRun(
            new LedgerSnapshot(L0_SystemInstruction: "sys", L1_WorkspaceKnowledge: string.Empty),
            new RunSegment(R0_BaseContext: "base"),
            "Change BetaRepository",
            attachments: null,
            AttachmentPhases.Default,
            reasoningEffort: null,
            scopePatterns: scope,
            isQuickMode: false,
            precomputedPhase0Ast: null,
            settings)
        {
            ArchSelection = archSelection
        };
        run.SymbolMap = new WorkspaceSymbolMapPayload(
            new[] { Alpha, Beta }.Select(p => new FileSymbolOutline(p, new List<OutlineSymbol> { new(Path.GetFileNameWithoutExtension(p), "Class", 1, 3) })).ToList(),
            Root);
        run.HydratedFiles.Add(Alpha);
        run.Phase1 = new Phase1Result(
            new TaskOutlineSchema(ChallengeLevel.Low, "Notes", null, null, null),
            new[] { new TargetChangeItem("m1", Beta, "Add a method", "BetaRepository", MutationAction.InsertBefore, "}") },
            new UnusedClient(),
            profile,
            IsFallback: false,
            TimeSpan.Zero);
        return run;
    }

    private static LlmServiceFactory FactoryWith(ModelProviderConfig profile, ILlmClient client)
    {
        var factory = new LlmServiceFactory(TestSettings.NewManager());
        var field = typeof(LlmServiceFactory).GetField("_clients", BindingFlags.Instance | BindingFlags.NonPublic)
            ?? throw new InvalidOperationException("LlmServiceFactory._clients was renamed; update this test seam.");
        ((ConcurrentDictionary<string, ILlmClient>)field.GetValue(factory)!)[profile.ProfileName] = client;
        return factory;
    }

    private sealed class UnusedClient : ILlmClient
    {
        public string ProviderId => "scripted";
        public string DefaultModel => "scripted";
        public Task<LlmResponse> GenerateAsync(LlmRequest request, CancellationToken ct = default) => throw new InvalidOperationException("Not called.");
        public IAsyncEnumerable<string> GenerateStreamAsync(LlmRequest request, CancellationToken ct = default) => throw new InvalidOperationException("Not called.");
    }
}
