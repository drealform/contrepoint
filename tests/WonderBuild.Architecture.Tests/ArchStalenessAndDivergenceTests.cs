using WonderBuild.Architecture;
using WonderBuild.Architecture.Anchors;
using WonderBuild.Architecture.Level1;
using WonderBuild.Architecture.Staleness;
using WonderBuild.Architecture.Tests.TestSupport;
using WonderBuild.Core.Ipc;
using WonderBuild.Core.Vcs;

namespace WonderBuild.Architecture.Tests;

public sealed class ArchStalenessAndDivergenceTests
{
    [Fact]
    public async Task DisabledSetting_IsStrictNoOp_WithZeroGitCalls()
    {
        var git = new FakeWorkspaceGit { ChangedFiles = new[] { "src/App/Service.cs" } };
        var evaluator = new ArchStalenessEvaluator(git);

        var arch = WorkspaceArchitectureRecord.Empty("ws-1", "C:/Dev/Fake");
        var map = new WorkspaceSymbolMapPayload(Array.Empty<FileSymbolOutline>());

        var report = await evaluator.EvaluateAsync(enableArchitectureDag: false, arch, map);

        Assert.False(report.IsEnabled);
        Assert.Empty(report.SubsystemResults);
        Assert.Empty(report.Level0Divergences);
        Assert.Equal(0, git.ChangedFilesCalls);
    }

    [Fact]
    public async Task StalenessEvaluator_DistinguishesCleanEditedDriftedBrokenUnanchoredAndUnmappedFiles()
    {
        var validateMethod = new OutlineSymbol("ValidateAsync(string token)", "method", 10, 25);
        var serviceClass = new OutlineSymbol("AuthService", "class", 1, 40, new[] { validateMethod });
        var initialOutline = new FileSymbolOutline("src/Core/AuthService.cs", new[] { serviceClass });
        // Signatures are read from file text; without text they are not checked, so the test supplies it.
        static string AuthText(string parameters) => string.Join("\n",
            Enumerable.Range(1, 40).Select(n => n == 10 ? $"    public async Task<bool> ValidateAsync({parameters})" : n == 11 ? "    {" : string.Empty));
        string originalText = AuthText("string token");
        string originalHash = ArchSymbolUtilities.ComputeSignatureHash(initialOutline, validateMethod, originalText);

        var stepCleanOrEdited = new ArchStepNode(
            "step:auth", "sub:core", "Validate Auth", "Checks token", ArchStepKind.Step,
            new[] { new ArchAnchor("src/Core/AuthService.cs", "AuthService.ValidateAsync", "method", originalHash, 10, 25, "1111111", HashVersion: ArchSymbolUtilities.CurrentHashVersion) });
        var stepBroken = new ArchStepNode(
            "step:broken", "sub:core", "Deleted Step", "Removed method", ArchStepKind.Step,
            new[] { new ArchAnchor("src/Core/AuthService.cs", "AuthService.DeletedMethod", "method", "old", 30, 35, "1111111") });

        var level1 = new ArchLevel1Graph(
            SubsystemId: "sub:core",
            Steps: new[] { stepCleanOrEdited, stepBroken },
            Edges: Array.Empty<ArchStepEdge>(),
            MappedFiles: new[] { "src/Core/AuthService.cs" },
            SyncedCommitSha: "1111111");

        var arch = new WorkspaceArchitectureRecord(
            "ws-1", "C:/Fake",
            new[]
            {
                new ArchSubsystemNode("sub:core", "Core", "Core", new[] { "src/Core/**" }, "src/Core", Level1Graph: level1)
            },
            Array.Empty<ArchSubsystemEdge>());

        // 1. Signature changed -> Drifted; missing symbol -> Broken; extra file -> UnmappedFiles
        var changedSigMethod = new OutlineSymbol("ValidateAsync(string token, bool offline)", "method", 10, 25);
        var updatedOutlines = new[]
        {
            new FileSymbolOutline("src/Core/AuthService.cs", new[] { new OutlineSymbol("AuthService", "class", 1, 40, new[] { changedSigMethod }) }),
            new FileSymbolOutline("src/Core/BrandNewFile.cs", Array.Empty<OutlineSymbol>())
        };

        var evaluator = new ArchStalenessEvaluator(new FakeWorkspaceGit());
        var report = await evaluator.EvaluateAsync(true, arch, new WorkspaceSymbolMapPayload(updatedOutlines),
            fileTextProvider: _ => AuthText("string token, bool offline"));

        var coreRes = report.SubsystemResults["sub:core"];
        Assert.Equal(ArchNodeStaleness.Broken, coreRes.OverallStaleness);
        Assert.Equal(ArchNodeStaleness.Drifted, coreRes.StepResults["step:auth"].Staleness);
        Assert.Equal(ArchNodeStaleness.Broken, coreRes.StepResults["step:broken"].Staleness);
        Assert.Equal(new[] { "src/Core/BrandNewFile.cs" }, coreRes.UnmappedFiles);
    }

    [Fact]
    public async Task Coverage_CountsOnlyAnchoredFiles_WhileOnlyNewFilesMakeTheFlowStale()
    {
        // Mapped over A, B, C; steps anchor A and B (C was left out by the model); D was added after mapping.
        var steps = new[]
        {
            new ArchStepNode("step:a", "sub:core", "A", "Does A", ArchStepKind.Step, new[] { new ArchAnchor("src/Core/A.cs", string.Empty, "file", string.Empty) }),
            new ArchStepNode("step:b", "sub:core", "B", "Does B", ArchStepKind.Step, new[] { new ArchAnchor("src\\Core\\B.cs", string.Empty, "file", string.Empty) })
        };
        var level1 = new ArchLevel1Graph("sub:core", steps, Array.Empty<ArchStepEdge>(),
            MappedFiles: new[] { "src/Core/A.cs", "src/Core/B.cs", "src/Core/C.cs" });
        var arch = new WorkspaceArchitectureRecord("ws-1", "C:/Fake",
            new[] { new ArchSubsystemNode("sub:core", "Core", "Core", new[] { "src/Core/**" }, "src/Core", Level1Graph: level1) },
            Array.Empty<ArchSubsystemEdge>());
        var map = new WorkspaceSymbolMapPayload(new[] { "A", "B", "C", "D" }
            .Select(n => new FileSymbolOutline($"src/Core/{n}.cs", Array.Empty<OutlineSymbol>()))
            .ToList());

        var result = (await new ArchStalenessEvaluator(new FakeWorkspaceGit()).EvaluateAsync(true, arch, map)).SubsystemResults["sub:core"];

        Assert.Equal(4, result.OwnedFileCount);
        Assert.Equal(2, result.CoveredFileCount);
        Assert.Equal(new[] { "src/Core/C.cs", "src/Core/D.cs" }, result.UncoveredFiles);
        Assert.Equal(new[] { "src/Core/D.cs" }, result.UnmappedFiles);
    }

    [Fact]
    public async Task NotPartOfTheFlow_StopsANewFileCountingAsUnmapped_AndLeavesStepsAndEdgesAlone()
    {
        var step = new ArchStepNode("step:a", "sub:core", "A", "Does A", ArchStepKind.Step, Array.Empty<ArchAnchor>());
        var level1 = new ArchLevel1Graph("sub:core", new[] { step }, new[] { new ArchStepEdge("e", "step:a", "step:a") },
            MappedFiles: new[] { "src/Core/A.cs" });
        var arch = new WorkspaceArchitectureRecord("ws-1", "C:/Fake",
            new[] { new ArchSubsystemNode("sub:core", "Core", "Core", new[] { "src/Core/**" }, "src/Core", Level1Graph: level1) },
            Array.Empty<ArchSubsystemEdge>());
        var map = new WorkspaceSymbolMapPayload(new[]
        {
            new FileSymbolOutline("src/Core/A.cs", Array.Empty<OutlineSymbol>()),
            new FileSymbolOutline("src/Core/Helper.cs", Array.Empty<OutlineSymbol>())
        });
        var evaluator = new ArchStalenessEvaluator(new FakeWorkspaceGit());

        var before = await evaluator.EvaluateAsync(true, arch, map);
        Assert.Equal(new[] { "src/Core/Helper.cs" }, before.SubsystemResults["sub:core"].UnmappedFiles);

        // Marked twice (and with a backslash path): added once.
        var (marked, added) = ArchMappedFiles.MarkNotInFlow(arch, "sub:core", new[] { "src/Core/Helper.cs", "src\\Core\\Helper.cs" });
        Assert.Equal(1, added);
        Assert.Equal(0, ArchMappedFiles.MarkNotInFlow(marked, "sub:core", new[] { "src/Core/Helper.cs" }).Added);

        var after = await evaluator.EvaluateAsync(true, marked, map);
        Assert.Empty(after.SubsystemResults["sub:core"].UnmappedFiles);
        var flow = marked.Subsystems[0].Level1Graph!;
        Assert.Same(level1.Steps, flow.Steps);
        Assert.Same(level1.Edges, flow.Edges);
    }

    [Fact]
    public async Task ReflexionDivergence_DetectsL0L1LiteAndL1Exact_AndIgnoresEnumsRecordsDtosAndFoundations()
    {
        var outlines = new[]
        {
            // SharedFoundation target (should NOT trigger L0 divergence)
            new FileSymbolOutline("src/Contracts/SharedEnum.cs", new[] { new OutlineSymbol("SharedStatus", "enum", 1, 5) }),

            // Subsystem A references Subsystem B (unmapped -> L0 divergence) and Contracts (ignored)
            new FileSymbolOutline("src/SubA/EntryStep.cs", new[]
            {
                new OutlineSymbol("EntryService", "class", 1, 30, new[]
                {
                    new OutlineSymbol("Execute(SharedStatus s, SecretCacheService cache, SharedDto dto, BillingEngine engine)", "method", 5, 25)
                })
            }),
            new FileSymbolOutline("src/SubA/CacheStep.cs", new[]
            {
                new OutlineSymbol("SecretCacheService", "class", 1, 20, new[]
                {
                    new OutlineSymbol("Clear()", "method", 5, 10)
                }),
                new OutlineSymbol("SharedDto", "record", 22, 25, new[] { new OutlineSymbol("Id", "property", 23, 23) })
            }),

            // Subsystem B
            new FileSymbolOutline("src/SubB/BillingEngine.cs", new[]
            {
                new OutlineSymbol("BillingEngine", "class", 1, 30, new[] { new OutlineSymbol("Bill()", "method", 5, 20) })
            })
        };

        var level1A = new ArchLevel1Graph(
            SubsystemId: "sub:a",
            Steps: new[]
            {
                new ArchStepNode("step:entry", "sub:a", "Entry", "Entry flow", ArchStepKind.Step,
                    new[] { new ArchAnchor("src/SubA/EntryStep.cs", "EntryService.Execute", "method", "") }),
                new ArchStepNode("step:cache", "sub:a", "Local Cache", "Manages cache", ArchStepKind.Step,
                    new[] { new ArchAnchor("src/SubA/CacheStep.cs", "SecretCacheService.Clear", "method", "") }),
                new ArchStepNode("step:helper", "sub:a", "Helper", "Intra-file step", ArchStepKind.Step,
                    new[] { new ArchAnchor("src/SubA/EntryStep.cs", "EntryService.Helper", "method", "") })
            },
            Edges: Array.Empty<ArchStepEdge>());

        var arch = new WorkspaceArchitectureRecord(
            "ws-div", null,
            new[]
            {
                new ArchSubsystemNode("sub:contracts", "Contracts", "Shared", new[] { "src/Contracts/**" }, "src/Contracts", ArchSubsystemTier.SharedFoundation),
                new ArchSubsystemNode("sub:a", "SubA", "Primary A", new[] { "src/SubA/**" }, "src/SubA", ArchSubsystemTier.Primary, Level1Graph: level1A),
                new ArchSubsystemNode("sub:b", "SubB", "Primary B", new[] { "src/SubB/**" }, "src/SubB", ArchSubsystemTier.Primary)
            },
            SubsystemEdges: Array.Empty<ArchSubsystemEdge>(),
            ForbiddenLevel0Edges: new[] { "sub:a->sub:b" });

        var exactCalls = new Dictionary<string, IReadOnlyList<ArchSymbolCallEdge>>
        {
            ["sub:a"] = new[]
            {
                new ArchSymbolCallEdge("src/SubA/EntryStep.cs", "EntryService.Execute", "src/SubA/EntryStep.cs", "EntryService.Helper", 14)
            }
        };

        var evaluator = new ArchStalenessEvaluator();
        var report = await evaluator.EvaluateAsync(true, arch, new WorkspaceSymbolMapPayload(outlines), exactCallEdgesBySubsystem: exactCalls);

        // L0: only the ruled SubA -> SubB is a hint; SubA -> Contracts is allowed like every unruled dependency
        var l0Div = Assert.Single(report.Level0Divergences);
        Assert.Equal("sub:a", l0Div.SourceNodeId);
        Assert.Equal("sub:b", l0Div.TargetNodeId);
        Assert.Equal("L0", l0Div.Level);
        Assert.True(l0Div.IsForbidden);

        // L1: L1-Exact caught intra-class Execute -> Helper, and L1-Lite caught Entry -> Cache (stateful class)
        var l1Divs = report.SubsystemResults["sub:a"].Level1Divergences;
        Assert.Contains(l1Divs, d => d.Level == "L1-Exact" && d.SourceNodeId == "step:entry" && d.TargetNodeId == "step:helper" && d.Line == 14);
        Assert.Contains(l1Divs, d => d.Level == "L1-Lite" && d.SourceNodeId == "step:entry" && d.TargetNodeId == "step:cache");
    }

    [Fact]
    public async Task L1Exact_QueriesPeripheralWhenEnabled_FallsBackToL1LiteOnFailure_AndMakesZeroCallsWhenDisabled()
    {
        var outlines = new[]
        {
            new FileSymbolOutline("src/Core/OrderService.cs", new[]
            {
                new OutlineSymbol("OrderService", "class", 1, 50, new[]
                {
                    new OutlineSymbol("ValidateAsync(SecretCacheService cache)", "method", 5, 20),
                    new OutlineSymbol("ApplyDiscount()", "method", 25, 40)
                })
            }),
            new FileSymbolOutline("src/Core/SecretCacheService.cs", new[]
            {
                new OutlineSymbol("SecretCacheService", "class", 1, 20, new[]
                {
                    new OutlineSymbol("Clear()", "method", 5, 10)
                })
            })
        };

        var level1 = new ArchLevel1Graph(
            SubsystemId: "sub:core",
            Steps: new[]
            {
                new ArchStepNode("step:validate", "sub:core", "Validate", "Validates", ArchStepKind.Step,
                    new[] { new ArchAnchor("src/Core/OrderService.cs", "OrderService.ValidateAsync", "method", "") }),
                new ArchStepNode("step:discount", "sub:core", "Discount", "Discounts", ArchStepKind.Step,
                    new[] { new ArchAnchor("src/Core/OrderService.cs", "OrderService.ApplyDiscount", "method", "") }),
                new ArchStepNode("step:cache", "sub:core", "Cache", "Caches", ArchStepKind.Step,
                    new[] { new ArchAnchor("src/Core/SecretCacheService.cs", "SecretCacheService.Clear", "method", "") })
            },
            Edges: Array.Empty<ArchStepEdge>());

        var arch = new WorkspaceArchitectureRecord(
            "ws-1", null,
            new[] { new ArchSubsystemNode("sub:core", "Core", "Core", new[] { "src/Core/**" }, "src/Core", Level1Graph: level1) },
            Array.Empty<ArchSubsystemEdge>());
        var map = new WorkspaceSymbolMapPayload(outlines);

        // 1. Disabled -> zero IPC calls
        var peripheral = new FakeArchPeripheral(isConnected: true)
        {
            CallEdgesHandler = _ => new ArchCallEdgesPayload(
                new[] { new ArchCallEdge("src/Core/OrderService.cs", "OrderService.ValidateAsync", "src/Core/OrderService.cs", "OrderService.ApplyDiscount", 12) },
                Array.Empty<string>())
        };
        var evaluator = new ArchStalenessEvaluator(git: null, peripheral: peripheral);

        var disabled = await evaluator.EvaluateAsync(false, arch, map);
        Assert.False(disabled.IsEnabled);
        Assert.Equal(0, peripheral.CallEdgeRequests);

        // 2. Enabled + warm LSP -> L1-Exact catches intra-class call + L1-Lite catches stateful ref
        var warmReport = await evaluator.EvaluateAsync(true, arch, map);
        Assert.Equal(1, peripheral.CallEdgeRequests);
        var warmDivs = warmReport.SubsystemResults["sub:core"].Level1Divergences;
        Assert.Contains(warmDivs, d => d.Level == "L1-Exact" && d.SourceNodeId == "step:validate" && d.TargetNodeId == "step:discount" && d.Line == 12);
        Assert.Contains(warmDivs, d => d.Level == "L1-Lite" && d.SourceNodeId == "step:validate" && d.TargetNodeId == "step:cache");

        // 3. Cold/failing peripheral -> graceful fallback to L1-Lite without throwing
        peripheral.CallEdgesHandler = _ => throw new InvalidOperationException("LSP cold");
        var fallbackReport = await evaluator.EvaluateAsync(true, arch, map);
        var fallbackDivs = fallbackReport.SubsystemResults["sub:core"].Level1Divergences;
        Assert.DoesNotContain(fallbackDivs, d => d.Level == "L1-Exact");
        Assert.Contains(fallbackDivs, d => d.Level == "L1-Lite" && d.SourceNodeId == "step:validate" && d.TargetNodeId == "step:cache");
    }

    [Fact]
    public async Task BodyHash_IsolatesPerSymbolEdits_AndIgnoresLineShiftsAboveSymbol()
    {
        const string initialText =
            "class Processor\n" +
            "{\n" +
            "    void StepA()\n" +
            "    {\n" +
            "        DoA();\n" +
            "    }\n" +
            "    void StepB()\n" +
            "    {\n" +
            "        DoB();\n" +
            "    }\n" +
            "}\n";

        var symA = new OutlineSymbol("StepA", "method", 3, 6, Signature: "void StepA()");
        var symB = new OutlineSymbol("StepB", "method", 7, 10, Signature: "void StepB()");
        var initialOutline = new FileSymbolOutline("src/Core/Processor.cs", new[] { new OutlineSymbol("Processor", "class", 1, 11, new[] { symA, symB }) });

        var anchorA = new ArchAnchor("src/Core/Processor.cs", "Processor.StepA", "method",
            ArchSymbolUtilities.ComputeSignatureHash(initialOutline, symA, initialText), 3, 6, "1111111",
            ArchSymbolUtilities.ComputeSymbolBodyHash(initialText, 3, 6), ArchSymbolUtilities.CurrentHashVersion);
        var anchorB = new ArchAnchor("src/Core/Processor.cs", "Processor.StepB", "method",
            ArchSymbolUtilities.ComputeSignatureHash(initialOutline, symB, initialText), 7, 10, "1111111",
            ArchSymbolUtilities.ComputeSymbolBodyHash(initialText, 7, 10), ArchSymbolUtilities.CurrentHashVersion);

        var level1 = new ArchLevel1Graph(
            "sub:core",
            new[]
            {
                new ArchStepNode("step:a", "sub:core", "Step A", "Runs A", ArchStepKind.Step, new[] { anchorA }),
                new ArchStepNode("step:b", "sub:core", "Step B", "Runs B", ArchStepKind.Step, new[] { anchorB })
            },
            Array.Empty<ArchStepEdge>(),
            MappedFiles: new[] { "src/Core/Processor.cs" },
            SyncedCommitSha: "1111111");

        var arch = new WorkspaceArchitectureRecord(
            "ws-1", "C:/Fake",
            new[] { new ArchSubsystemNode("sub:core", "Core", "Core", new[] { "src/Core/**" }, "src/Core", Level1Graph: level1) },
            Array.Empty<ArchSubsystemEdge>());

        // Edit StepA's body (+2 lines) which shifts StepB down from lines 7..10 to 9..12 without changing StepB's body!
        const string editedText =
            "class Processor\n" +
            "{\n" +
            "    void StepA()\n" +
            "    {\n" +
            "        Log();\n" +
            "        DoA();\n" +
            "        Done();\n" +
            "    }\n" +
            "    void StepB()\n" +
            "    {\n" +
            "        DoB();\n" +
            "    }\n" +
            "}\n";

        var shiftedA = new OutlineSymbol("StepA", "method", 3, 8, Signature: "void StepA()");
        var shiftedB = new OutlineSymbol("StepB", "method", 9, 12, Signature: "void StepB()");
        var updatedOutline = new FileSymbolOutline("src/Core/Processor.cs", new[] { new OutlineSymbol("Processor", "class", 1, 13, new[] { shiftedA, shiftedB }) });

        var git = new FakeWorkspaceGit { ChangedFiles = new[] { "src/Core/Processor.cs" } };
        var evaluator = new ArchStalenessEvaluator(git);

        var report = await evaluator.EvaluateAsync(
            true,
            arch,
            new WorkspaceSymbolMapPayload(new[] { updatedOutline }),
            fileTextProvider: _ => editedText);

        // StepA body changed -> Edited; StepB merely shifted down -> stays Clean!
        Assert.Equal(ArchNodeStaleness.Edited, report.SubsystemResults["sub:core"].StepResults["step:a"].Staleness);
        Assert.Equal(ArchNodeStaleness.Clean, report.SubsystemResults["sub:core"].StepResults["step:b"].Staleness);

        // Bare-name language (TS/Python/Go): a declaration change in the file text triggers Drifted even when Name stays
        // bare "StepB" (the host's Signature field is not hashed).
        string sigChangedText = editedText.Replace("void StepB()", "void StepB(int retries)");
        var sigChangedB = new OutlineSymbol("StepB", "method", 9, 12, Signature: "void StepB()");
        var sigOutline = new FileSymbolOutline("src/Core/Processor.cs", new[] { new OutlineSymbol("Processor", "class", 1, 13, new[] { shiftedA, sigChangedB }) });
        var sigReport = await evaluator.EvaluateAsync(true, arch, new WorkspaceSymbolMapPayload(new[] { sigOutline }), fileTextProvider: _ => sigChangedText);
        Assert.Equal(ArchNodeStaleness.Drifted, sigReport.SubsystemResults["sub:core"].StepResults["step:b"].Staleness);
    }

    [Fact]
    public void L1Lite_FlagsOnlyTheAnchoredSymbolUsingAType_AndIgnoresReverseOrPathConnectedPairs()
    {
        var outlines = new Dictionary<string, FileSymbolOutline>(StringComparer.OrdinalIgnoreCase)
        {
            ["src/Map/MapGraph.cs"] = new("src/Map/MapGraph.cs", new[]
            {
                new OutlineSymbol("MapGraph", "class", 1, 40, new[] { new OutlineSymbol("Weave()", "method", 3, 20) })
            }),
            ["src/Run/RunManager.cs"] = new("src/Run/RunManager.cs", new[]
            {
                new OutlineSymbol("RunManager", "class", 1, 60, new[]
                {
                    new OutlineSymbol("Start()", "method", 3, 10),
                    new OutlineSymbol("Rebuild(MapGraph graph)", "method", 12, 30)
                })
            })
        };
        static ArchStepNode Step(string id, string file, string symbol) =>
            new(id, "sub:core", id, "b", ArchStepKind.Step, new[] { new ArchAnchor(file, symbol, "method", "sig") });
        IReadOnlyList<ArchDivergenceEdge> Evaluate(params ArchStepEdge[] edges) =>
            ArchStalenessEvaluator.EvaluateLevel1Divergences(
                new ArchLevel1Graph("sub:core", new[]
                {
                    Step("weave", "src/Map/MapGraph.cs", "MapGraph.Weave"),
                    Step("start", "src/Run/RunManager.cs", "RunManager.Start"),
                    Step("rebuild", "src/Run/RunManager.cs", "RunManager.Rebuild")
                }, edges),
                outlines);

        var divergence = Assert.Single(Evaluate());
        Assert.Equal(("rebuild", "weave"), (divergence.SourceNodeId, divergence.TargetNodeId));
        Assert.Equal("L1-Lite", divergence.Level);

        Assert.Empty(Evaluate(new ArchStepEdge("e1", "weave", "rebuild")));
        Assert.Empty(Evaluate(new ArchStepEdge("e1", "rebuild", "start"), new ArchStepEdge("e2", "start", "weave")));
        Assert.Single(Evaluate(new ArchStepEdge("e1", "start", "weave")));
    }
}
