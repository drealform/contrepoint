using WonderBuild.Architecture;
using WonderBuild.Architecture.Level0;
using WonderBuild.Architecture.Staleness;
using WonderBuild.Core.Ipc;

namespace WonderBuild.Architecture.Tests;

public sealed class DeterministicLevel0BuilderTests
{
    private static OutlineSymbol Method(string name, int start = 10, int end = 20) =>
        new(name, "method", start, end);

    private static OutlineSymbol Prop(string name, int line = 5) =>
        new(name, "property", line, line);

    private static OutlineSymbol StatefulClass(string name, params string[] methodSignatures) =>
        new(name, "class", 1, 80, methodSignatures.Select((m, i) => Method(m, 10 + i * 10, 18 + i * 10)).ToList());

    private static OutlineSymbol ContractInterface(string name, params string[] methods) =>
        new(name, "interface", 1, 30, methods.Select((m, i) => Method(m, 5 + i * 3, 6 + i * 3)).ToList());

    private static OutlineSymbol DtoRecord(string name, params string[] props) =>
        new(name, "record", 1, 15, props.Select((p, i) => Prop(p, 2 + i)).ToList());

    [Fact]
    public void SixteenProjectWonderBuildTopology_ClassifiesFoundationsCoreAndTestsCorrectly()
    {
        // Mirrors Contrepoint.slnx's 16 projects:
        // Contracts (~0.92 contract ratio, high fan-in, 0 fan-out) -> SharedFoundation
        // BuildTasks & SourceGenerators -> SharedFoundation
        // Core (high fan-in, 1 fan-out to Contracts, <0.45 contract ratio) -> Primary
        // Core.Tests & Core.Orchestration.Tests -> TestSuite
        var outlines = new List<FileSymbolOutline>
        {
            // 1. WonderBuild.Contracts (11 contracts/records/enums + 1 stateful helper = 0.917 ratio)
            new("src/WonderBuild.Contracts/IpcModels.cs", new OutlineSymbol[]
            {
                DtoRecord("LocateMutationPayload", "string FilePath"),
                DtoRecord("WorkspaceInfoPayload", "string RootPath"),
                DtoRecord("ReferenceExcerptsRequest", "string Symbol"),
                new("MutationAction", "enum", 1, 10),
                new("MutationState", "enum", 11, 20),
                ContractInterface("IWireContract", "GetVersion()"),
                DtoRecord("ActiveFileData", "string FilePath"),
                DtoRecord("DiagnosticsPayload", "string Message"),
                DtoRecord("ProblemsPayload", "int ErrorCount"),
                DtoRecord("DirtyFilesPayload", "string Files"),
                DtoRecord("HostInfoPayload", "string HostName"),
                StatefulClass("ScopePatterns", "Matcher(string raw)")
            }),

            // 2. WonderBuild.Core (2 contracts + 6 stateful domain services = 0.25 ratio, depends only on Contracts)
            new("src/WonderBuild.Core/DomainServices.cs", new OutlineSymbol[]
            {
                ContractInterface("IEditorPeripheral", "LocateMutationAsync(LocateMutationPayload p)"),
                ContractInterface("ISessionRepository", "SaveAsync()"),
                StatefulClass("HandsBridgeClient", "Locate(LocateMutationPayload p)"),
                StatefulClass("SessionHistoryService", "Record(WorkspaceInfoPayload info)"),
                StatefulClass("GitCliWorkspace", "CommitAllAsync()"),
                StatefulClass("MutationWorkflowEngine", "ArmAsync(MutationAction a)"),
                StatefulClass("UserSettingsManager", "LoadAsync()"),
                StatefulClass("PromptCatalogService", "Resolve()")
            }),

            // 3. WonderBuild.Core.Audio.Windows
            new("src/WonderBuild.Core.Audio.Windows/AudioService.cs", new OutlineSymbol[]
            {
                StatefulClass("WhisperTranscriber", "Transcribe(UserSettingsManager cfg)")
            }),

            // 4. WonderBuild.Core.Llm
            new("src/WonderBuild.Core.Llm/LlmClients.cs", new OutlineSymbol[]
            {
                StatefulClass("GeminiClient", "GenerateAsync(UserSettingsManager cfg, LocateMutationPayload p)"),
                StatefulClass("ClaudeClient", "StreamAsync(HostInfoPayload info)")
            }),

            // 5. WonderBuild.Core.Orchestration
            new("src/WonderBuild.Core.Orchestration/Orchestrator.cs", new OutlineSymbol[]
            {
                StatefulClass("SovereignPipelineOrchestrator", "RunAsync(IEditorPeripheral p, GeminiClient llm, LocateMutationPayload req)"),
                StatefulClass("DiscoveryStage", "ExecuteAsync(WorkspaceInfoPayload info)")
            }),

            // 6. WonderBuild.Persistence.LiteDb
            new("src/WonderBuild.Persistence.LiteDb/LiteDbRepo.cs", new OutlineSymbol[]
            {
                StatefulClass("LiteDbSessionRepository", "Open(ISessionRepository r, WorkspaceInfoPayload info)")
            }),

            // 7. WonderBuild.Presentation.Common
            new("src/WonderBuild.Presentation.Common/ViewModelBase.cs", new OutlineSymbol[]
            {
                StatefulClass("ViewModelBase", "RaiseChanged(MutationState s)"),
                StatefulClass("RelayCommand", "Execute(UserSettingsManager cfg)")
            }),

            // 8. WonderBuild.Presentation.Staging
            new("src/WonderBuild.Presentation.Staging/StagingGraphBuilder.cs", new OutlineSymbol[]
            {
                StatefulClass("StagingGraphBuilder", "Build(MutationWorkflowEngine e, LocateMutationPayload p, ViewModelBase vm)")
            }),

            // 9. WonderBuild.Presentation
            new("src/WonderBuild.Presentation/MainWindowViewModel.cs", new OutlineSymbol[]
            {
                StatefulClass("MainWindowViewModel", "Init(SovereignPipelineOrchestrator o, StagingGraphBuilder b, LiteDbSessionRepository db, LocateMutationPayload p)")
            }),

            // 10. WonderBuild.Brain.Wpf
            new("src/WonderBuild.Brain.Wpf/MainWindow.cs", new OutlineSymbol[]
            {
                StatefulClass("MainWindow", "Bind(MainWindowViewModel vm, WorkspaceInfoPayload info)")
            }),

            // 11. WonderBuild.Brain.Wpf.Health
            new("src/WonderBuild.Brain.Wpf.Health/HealthWindow.cs", new OutlineSymbol[]
            {
                StatefulClass("HealthWindow", "Show(HandsBridgeClient client, HostInfoPayload info)")
            }),

            // 12. WonderBuild.Brain.Godot
            new("src/WonderBuild.Brain.Godot/BrainGodotRoot.cs", new OutlineSymbol[]
            {
                StatefulClass("BrainGodotRoot", "Ready(MainWindowViewModel vm, LocateMutationPayload p)")
            }),

            // 13. WonderBuild.SourceGenerators (build/analyzer -> SharedFoundation)
            new("src/WonderBuild.SourceGenerators/BsonMapperGenerator.cs", new OutlineSymbol[]
            {
                StatefulClass("BsonMapperGenerator", "Initialize()")
            }),

            // 14. WonderBuild.BuildTasks (build/analyzer -> SharedFoundation)
            new("src/WonderBuild.BuildTasks/GenerateTsTask.cs", new OutlineSymbol[]
            {
                StatefulClass("GenerateTsTask", "Execute()")
            }),

            // 15. WonderBuild.Core.Tests (TestSuite)
            new("tests/WonderBuild.Core.Tests/CoreTests.cs", new OutlineSymbol[]
            {
                StatefulClass("CoreTests", "Test(HandsBridgeClient c)")
            }),

            // 16. WonderBuild.Core.Orchestration.Tests (TestSuite)
            new("tests/WonderBuild.Core.Orchestration.Tests/OrchestrationTests.cs", new OutlineSymbol[]
            {
                StatefulClass("OrchestrationTests", "Test(SovereignPipelineOrchestrator o)")
            })
        };

        var builder = new DeterministicLevel0Builder();
        var record = builder.Build("ws-wonderbuild", new WorkspaceSymbolMapPayload(outlines, "C:/Dev/MyApp"));

        Assert.Equal(16, record.Subsystems.Count);

        var byTitle = record.Subsystems.ToDictionary(s => s.Title, StringComparer.OrdinalIgnoreCase);

        // Shared Foundations
        Assert.Equal(ArchSubsystemTier.SharedFoundation, byTitle["WonderBuild.Contracts"].Tier);
        Assert.True(byTitle["WonderBuild.Contracts"].ContractSymbolRatio >= 0.75);
        Assert.Equal(ArchSubsystemTier.SharedFoundation, byTitle["WonderBuild.BuildTasks"].Tier);
        Assert.Equal(ArchSubsystemTier.SharedFoundation, byTitle["WonderBuild.SourceGenerators"].Tier);

        // Core domain stays Primary despite high fan-in and low fan-out (stateful services, ratio < 0.45)
        Assert.Equal(ArchSubsystemTier.Primary, byTitle["WonderBuild.Core"].Tier);
        Assert.True(byTitle["WonderBuild.Core"].ContractSymbolRatio < 0.45);
        Assert.Equal(ArchSubsystemTier.Primary, byTitle["WonderBuild.Core.Orchestration"].Tier);
        Assert.Equal(ArchSubsystemTier.Primary, byTitle["WonderBuild.Presentation"].Tier);
        Assert.Equal(ArchSubsystemTier.Primary, byTitle["WonderBuild.Brain.Wpf"].Tier);
        Assert.Equal(ArchSubsystemTier.Primary, byTitle["WonderBuild.Brain.Godot"].Tier);

        // Tests collapsed into TestSuite tier
        Assert.Equal(ArchSubsystemTier.TestSuite, byTitle["WonderBuild.Core.Tests"].Tier);
        Assert.Equal(ArchSubsystemTier.TestSuite, byTitle["WonderBuild.Core.Orchestration.Tests"].Tier);

        // Cross-subsystem reference edges carry contract names
        var orchToLlm = record.SubsystemEdges.SingleOrDefault(e =>
            e.SourceId == byTitle["WonderBuild.Core.Orchestration"].Id &&
            e.TargetId == byTitle["WonderBuild.Core.Llm"].Id);
        Assert.NotNull(orchToLlm);
        Assert.Contains("GeminiClient", orchToLlm!.ReferencedContracts!);
    }

    [Fact]
    public void Rebuild_PreservesUserPinnedMetadataSavedCoordinates_AndSpawnsNewRootsInNewColumn()
    {
        var builder = new DeterministicLevel0Builder();
        var initialOutlines = new[]
        {
            new FileSymbolOutline("src/Alpha/AlphaService.cs", new[] { StatefulClass("AlphaService", "Run()") }),
            new FileSymbolOutline("src/Beta/BetaService.cs", new[] { StatefulClass("BetaService", "Run(AlphaService a)") })
        };

        var initial = builder.Build("ws-1", new WorkspaceSymbolMapPayload(initialOutlines));
        var alpha = initial.Subsystems.Single(s => s.Title == "Alpha");
        var beta = initial.Subsystems.Single(s => s.Title == "Beta");

        var customized = initial with
        {
            Subsystems = new[]
            {
                alpha with
                {
                    Title = "Auth Core",
                    Summary = "Pinned summary",
                    InvariantNote = "Never leak tokens",
                    Tier = ArchSubsystemTier.SharedFoundation,
                    IsUserPinned = true,
                    SavedX = 100.0,
                    SavedY = 120.0
                },
                beta with { SavedX = 500.0, SavedY = 120.0 }
            }
        };

        var updatedOutlines = initialOutlines.Append(
            new FileSymbolOutline("src/Gamma/GammaWorker.cs", new[] { StatefulClass("GammaWorker", "Tick()") })).ToList();

        var refreshed = builder.Build("ws-1", new WorkspaceSymbolMapPayload(updatedOutlines), customized);

        var refreshedAlpha = refreshed.Subsystems.Single(s => s.Id == alpha.Id);
        Assert.Equal("Auth Core", refreshedAlpha.Title);
        Assert.Equal("Pinned summary", refreshedAlpha.Summary);
        Assert.Equal("Never leak tokens", refreshedAlpha.InvariantNote);
        Assert.Equal(ArchSubsystemTier.SharedFoundation, refreshedAlpha.Tier);
        Assert.Equal(100.0, refreshedAlpha.SavedX);
        Assert.Equal(120.0, refreshedAlpha.SavedY);

        // Brand-new Gamma spawns cleanly to the right of ContentBounds.Right + 64px (500 + 340 + 64 = 904)
        var gamma = refreshed.Subsystems.Single(s => s.Title == "Gamma");
        Assert.Equal(904.0, gamma.SavedX);
        Assert.Equal(120.0, gamma.SavedY);
    }

    [Fact]
    public void BuildStructuralView_ProducesZeroTokenClassesFilesAndIntraSubsystemEdges()
    {
        var outlines = new[]
        {
            new FileSymbolOutline("src/Billing/Invoice.cs", new[] { DtoRecord("Invoice", "decimal Total") }),
            new FileSymbolOutline("src/Billing/BillingService.cs", new[] { StatefulClass("BillingService", "Charge(Invoice inv)") }),
            new FileSymbolOutline("src/Other/OtherService.cs", new[] { StatefulClass("OtherService", "Ping()") })
        };

        var builder = new DeterministicLevel0Builder();
        var map = new WorkspaceSymbolMapPayload(outlines);
        var record = builder.Build("ws-1", map);
        var billing = record.Subsystems.Single(s => s.Title == "Billing");

        var structural = builder.BuildStructuralView(billing, map, ArchSubsystemMembership.For(record, map));

        Assert.Equal(2, structural.Files.Count);
        Assert.Single(structural.FileEdges);
        Assert.Equal("src/Billing/BillingService.cs", structural.FileEdges[0].SourceFile);
        Assert.Equal("src/Billing/Invoice.cs", structural.FileEdges[0].TargetFile);
        Assert.Contains("Invoice", structural.FileEdges[0].ReferencedTypes);
    }

    [Fact]
    public async Task Rebuild_DrawsNewCrossSubsystemRefsFromTheCode_WithoutHints_AndPrunesOrphanPins()
    {
        var builder = new DeterministicLevel0Builder();
        var initialOutlines = new[]
        {
            new FileSymbolOutline("src/Alpha/AlphaService.cs", new[] { StatefulClass("AlphaService", "Run()") }),
            new FileSymbolOutline("src/Beta/BetaService.cs", new[] { StatefulClass("BetaService", "Execute()") }),
            new FileSymbolOutline("src/Gamma/GammaService.cs", new[] { StatefulClass("GammaService", "Work()") })
        };

        var baseline = builder.Build("ws-1", new WorkspaceSymbolMapPayload(initialOutlines), syncedBranch: "main");
        var alphaId = baseline.Subsystems.Single(s => s.Title == "Alpha").Id;
        var betaId = baseline.Subsystems.Single(s => s.Title == "Beta").Id;
        var gammaId = baseline.Subsystems.Single(s => s.Title == "Gamma").Id;

        // Pin Alpha + Gamma (Gamma will be removed next -> must be pruned from SelectedNodeIds)
        baseline = baseline with { SelectedNodeIds = new[] { alphaId, gammaId, "step:deleted" } };

        // Alpha now introduces a cross-subsystem reference to Beta, and Gamma is deleted
        var mutatedOutlines = new[]
        {
            new FileSymbolOutline("src/Alpha/AlphaService.cs", new[] { StatefulClass("AlphaService", "Run(BetaService beta)") }),
            new FileSymbolOutline("src/Beta/BetaService.cs", new[] { StatefulClass("BetaService", "Execute()") })
        };
        var mutatedMap = new WorkspaceSymbolMapPayload(mutatedOutlines);

        var refreshed = builder.Build("ws-1", mutatedMap, existing: baseline);

        // Orphan pins pruned
        Assert.Equal(new[] { alphaId }, refreshed.SelectedNodeIds);
        Assert.Equal("main", refreshed.SyncedBranch);

        // The new Alpha -> Beta dependency is drawn from the code at once: allowed by default, so no hint.
        Assert.Contains(refreshed.SubsystemEdges, e => e.SourceId == alphaId && e.TargetId == betaId);
        var evaluator = new ArchStalenessEvaluator();
        var report = await evaluator.EvaluateAsync(true, refreshed, mutatedMap);
        Assert.Empty(report.Level0Divergences);

        // Marked to avoid, it leaves the drawn edges and becomes the one hint.
        var ruled = builder.Build("ws-1", mutatedMap, existing: ArchForbiddenEdges.Forbid(refreshed, alphaId, betaId));
        Assert.DoesNotContain(ruled.SubsystemEdges, e => e.SourceId == alphaId && e.TargetId == betaId);
        var div = Assert.Single((await evaluator.EvaluateAsync(true, ruled, mutatedMap)).Level0Divergences);
        Assert.Equal((alphaId, betaId, true), (div.SourceNodeId, div.TargetNodeId, div.IsForbidden));
    }
    [Fact]
    public void A_subsystem_with_a_mapped_flow_is_kept_when_the_symbol_map_has_none_of_its_files()
    {
        var builder = new DeterministicLevel0Builder();
        var full = new WorkspaceSymbolMapPayload(new[]
        {
            new FileSymbolOutline("src/Core/Engine.cs", new[] { new OutlineSymbol("Engine", "class", 1, 10) }),
            new FileSymbolOutline("src/Map/MapGraph.cs", new[] { new OutlineSymbol("MapGraph", "class", 1, 10) })
        });
        var record = builder.Build("ws", full);
        var map = record.Subsystems.Single(s => s.RootPath == "src/Map");
        var unmapped = record.Subsystems.Single(s => s.RootPath == "src/Core");
        var flow = new ArchLevel1Graph(map.Id, new[] { new ArchStepNode("step:weave", map.Id, "Weave", "b") }, Array.Empty<ArchStepEdge>());
        record = record with { Subsystems = record.Subsystems.Select(s => s.Id == map.Id ? s with { Level1Graph = flow } : s).ToList() };

        // The editor's list lacks src/Map (still indexing) and src/Core.
        var partial = new WorkspaceSymbolMapPayload(new[] { new FileSymbolOutline("src/Ui/Main.cs", new[] { new OutlineSymbol("Main", "class", 1, 10) }) });
        var rebuilt = builder.Build("ws", partial, record);

        var kept = Assert.Single(rebuilt.Subsystems, s => s.Id == map.Id);
        Assert.Same(flow, kept.Level1Graph);
        Assert.DoesNotContain(rebuilt.Subsystems, s => s.Id == unmapped.Id); // nothing paid for: follows the files
    }
}
