using WonderBuild.Architecture;
using WonderBuild.Architecture.Runs;
using WonderBuild.Core.Models;
using WonderBuild.Core.Ipc;

namespace WonderBuild.Architecture.Tests;

public sealed class ArchScopeCoverageEvaluatorTests
{
    [Fact]
    public void Level1_DetectsSplitScopeWarning_WhenAnchorsStraddleFolderScopeBoundary()
    {
        var stepSplit = new ArchStepNode(
            Id: "step:split",
            SubsystemId: "sub:core",
            Title: "Persist License",
            BehaviorSummary: "Reads license and writes cache",
            Anchors: new[]
            {
                new ArchAnchor("src/Core/License/LicenseService.cs", "LicenseService.Validate", "method", "h1"),
                new ArchAnchor("src/Persistence/LicenseStore.cs", "LicenseStore.Save", "method", "h2")
            });

        var stepFull = new ArchStepNode(
            Id: "step:full",
            SubsystemId: "sub:core",
            Title: "Parse Token",
            BehaviorSummary: "Parses JWT token",
            Anchors: new[]
            {
                new ArchAnchor("src/Core/License/TokenParser.cs", "TokenParser.Parse", "method", "h3")
            });

        var stepOutside = new ArchStepNode(
            Id: "step:outside",
            SubsystemId: "sub:core",
            Title: "Telemetry Ping",
            BehaviorSummary: "Emits metrics",
            Anchors: new[]
            {
                new ArchAnchor("src/Telemetry/Metrics.cs", "Metrics.Emit", "method", "h4")
            });

        var level1 = new ArchLevel1Graph(
            SubsystemId: "sub:core",
            Steps: new[] { stepSplit, stepFull, stepOutside },
            Edges: new[]
            {
                new ArchStepEdge("e1", "step:full", "step:split"),
                new ArchStepEdge("e2", "step:split", "step:outside")
            });

        var scope = new WorkspaceScopeDefinition
        {
            Name = "CoreOnly",
            FolderPatterns = new List<string> { "src/Core/**" }
        };

        var evaluator = new ArchScopeCoverageEvaluator();
        var allResult = evaluator.EvaluateLevel1(level1, null, new[] { scope }, ArchCanvasFilterMode.All);

        Assert.Equal(ArchScopeCoverageKind.Full, allResult.CoverageByNodeId["step:full"].CoverageKind);
        Assert.Equal("☌ CoreOnly", allResult.CoverageByNodeId["step:full"].ScopeBadgeText);
        Assert.Equal(ArchScopeCoverageEvaluator.FullOpacity, allResult.CoverageByNodeId["step:full"].CardOpacity);

        var splitCov = allResult.CoverageByNodeId["step:split"];
        Assert.Equal(ArchScopeCoverageKind.SplitScope, splitCov.CoverageKind);
        Assert.Contains("⚠ Split Scope (1/2 anchors in 'CoreOnly')", splitCov.WarningText);
        Assert.Equal(ArchScopeCoverageEvaluator.FullOpacity, splitCov.CardOpacity);

        var outCov = allResult.CoverageByNodeId["step:outside"];
        Assert.Equal(ArchScopeCoverageKind.OutOfScope, outCov.CoverageKind);
        Assert.Equal(ArchScopeCoverageEvaluator.DimmedOutOfScopeOpacity, outCov.CardOpacity);
    }

    [Fact]
    public void A_step_without_code_is_neither_dimmed_nor_hidden_by_a_folder_scope()
    {
        // Its only anchor was stripped (it named a file that does not exist): the scope cannot judge it.
        var codeless = new ArchStepNode("step:codeless", "sub:core", "Apply Proposals", "Applies them");
        var level1 = new ArchLevel1Graph("sub:core", new[] { codeless }, Array.Empty<ArchStepEdge>());
        var scope = new WorkspaceScopeDefinition { Name = "CoreOnly", FolderPatterns = new List<string> { "src/Core/**" } };
        var evaluator = new ArchScopeCoverageEvaluator();

        var all = evaluator.EvaluateLevel1(level1, null, new[] { scope }, ArchCanvasFilterMode.All);
        var scoped = evaluator.EvaluateLevel1(level1, null, new[] { scope }, ArchCanvasFilterMode.Scope);

        var cov = all.CoverageByNodeId["step:codeless"];
        Assert.Equal(ArchScopeCoverageKind.NoCode, cov.CoverageKind);
        Assert.Equal(ArchScopeCoverageEvaluator.FullOpacity, cov.CardOpacity);
        Assert.Null(cov.ScopeBadgeText);
        Assert.Contains("step:codeless", scoped.VisibleNodeIds);
    }

    [Fact]
    public void ScopeFilter_RetainsAlertedOutOfScopeNodes_AndEmitsOneHopExternalPortalStubs()
    {
        var arch = new WorkspaceArchitectureRecord(
            WorkspaceKey: "ws-1",
            WorkspaceRoot: null,
            Subsystems: new[]
            {
                new ArchSubsystemNode("sub:in", "Core", "In scope", new[] { "src/Core/**" }, "src/Core"),
                new ArchSubsystemNode("sub:out-quiet", "Reporting", "Quiet neighbor", new[] { "src/Reporting/**" }, "src/Reporting"),
                new ArchSubsystemNode("sub:out-blast", "Billing", "Touched outside scope", new[] { "src/Billing/**" }, "src/Billing"),
                new ArchSubsystemNode("sub:out-div", "Legacy", "Divergence target", new[] { "src/Legacy/**" }, "src/Legacy")
            },
            SubsystemEdges: new[]
            {
                new ArchSubsystemEdge("e1", "sub:in", "sub:out-quiet", 2),
                new ArchSubsystemEdge("e2", "sub:in", "sub:out-blast", 1)
            });

        var symbolMap = new WorkspaceSymbolMapPayload(new[]
        {
            new FileSymbolOutline("src/Core/A.cs", Array.Empty<OutlineSymbol>()),
            new FileSymbolOutline("src/Reporting/B.cs", Array.Empty<OutlineSymbol>()),
            new FileSymbolOutline("src/Billing/C.cs", Array.Empty<OutlineSymbol>()),
            new FileSymbolOutline("src/Legacy/D.cs", Array.Empty<OutlineSymbol>())
        });

        var scope = new WorkspaceScopeDefinition
        {
            Name = "Core",
            FolderPatterns = new List<string> { "src/Core/**" }
        };

        var alerts = new Dictionary<string, ArchNodeAlertState>
        {
            ["sub:out-blast"] = new(HasStaged: true, HasBlastRadius: true)
        };
        var divergences = new[]
        {
            new ArchDivergenceEdge("sub:in", "sub:out-div", "L0", "Unmapped leak")
        };

        var evaluator = new ArchScopeCoverageEvaluator();
        var scopeResult = evaluator.EvaluateLevel0(
            arch,
            symbolMap,
            new[] { scope },
            ArchCanvasFilterMode.Scope,
            alertsByNodeId: alerts,
            divergences: divergences);

        // In-scope + alerted out-of-scope (BlastRadius & Divergence) stay visible at 100% opacity
        Assert.Contains("sub:in", scopeResult.VisibleNodeIds);
        Assert.Contains("sub:out-blast", scopeResult.VisibleNodeIds);
        Assert.Contains("sub:out-div", scopeResult.VisibleNodeIds);
        Assert.Equal(ArchScopeCoverageEvaluator.FullOpacity, scopeResult.CoverageByNodeId["sub:out-blast"].CardOpacity);
        Assert.Equal(ArchScopeCoverageEvaluator.FullOpacity, scopeResult.CoverageByNodeId["sub:out-div"].CardOpacity);

        // Quiet out-of-scope neighbor is hidden from canvas and exposed as a 1-hop Portal stub with + Add to Scope
        Assert.DoesNotContain("sub:out-quiet", scopeResult.VisibleNodeIds);
        var portal = Assert.Single(scopeResult.ExternalPortals);
        Assert.Equal("sub:out-quiet", portal.TargetNodeId);
        Assert.True(portal.CanAddToScope);
        Assert.Contains("Outside Scope", portal.Label);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Level0_AProjectWithOnlyAPinnedStepOrRoom_IsPartialAndShownInScope(bool pinRoom)
    {
        var level1 = new ArchLevel1Graph(
            "sub:core",
            new[]
            {
                new ArchStepNode("step:main", "sub:core", "Main", "m",
                    Anchors: new[] { new ArchAnchor("src/Core/Main.cs", "Main.Run", "method", "h1") }, FlowId: "f:main"),
                new ArchStepNode("step:retry", "sub:core", "Retry", "r",
                    Anchors: new[] { new ArchAnchor("src/Core/Retry.cs", "Retry.Run", "method", "h2") }, FlowId: "f:room")
            },
            new[] { new ArchStepEdge("e1", "step:main", "step:retry") },
            Flows: new[] { new ArchLevel1Flow("f:main", "Main", IsMain: true), new ArchLevel1Flow("f:room", "Retry") });
        string pin = pinRoom ? Level1.ArchRoomPins.IdFor("sub:core", "f:room") : "step:retry";
        var arch = new WorkspaceArchitectureRecord(
            WorkspaceKey: "ws-1",
            WorkspaceRoot: null,
            Subsystems: new[]
            {
                new ArchSubsystemNode("sub:core", "Core", "Domain", new[] { "src/Core/**" }, "src/Core", Level1Graph: level1),
                new ArchSubsystemNode("sub:ui", "Ui", "Screens", new[] { "src/Ui/**" }, "src/Ui")
            },
            SubsystemEdges: new[] { new ArchSubsystemEdge("e0", "sub:ui", "sub:core", 1) },
            SelectedNodeIds: new[] { pin });
        var symbolMap = new WorkspaceSymbolMapPayload(new[]
        {
            new FileSymbolOutline("src/Core/Main.cs", Array.Empty<OutlineSymbol>()),
            new FileSymbolOutline("src/Core/Retry.cs", Array.Empty<OutlineSymbol>()),
            new FileSymbolOutline("src/Core/Other.cs", Array.Empty<OutlineSymbol>()),
            new FileSymbolOutline("src/Ui/Screen.cs", Array.Empty<OutlineSymbol>())
        });
        var evaluator = new ArchScopeCoverageEvaluator();

        var all = evaluator.EvaluateLevel0(arch, symbolMap, null, ArchCanvasFilterMode.All);
        var scoped = evaluator.EvaluateLevel0(arch, symbolMap, null, ArchCanvasFilterMode.Scope);

        var core = all.CoverageByNodeId["sub:core"];
        Assert.Equal(ArchScopeCoverageKind.Partial, core.CoverageKind);
        Assert.Equal(ArchScopeCoverageEvaluator.FullOpacity, core.CardOpacity);
        Assert.Equal("Partial 1/3 files", core.ScopeBadgeText);
        Assert.False(core.IsPinnedInScope);
        Assert.Contains("sub:core", scoped.VisibleNodeIds);

        // The project owning no pinned step stays out of scope.
        Assert.Equal(ArchScopeCoverageKind.OutOfScope, all.CoverageByNodeId["sub:ui"].CoverageKind);
        Assert.DoesNotContain("sub:ui", scoped.VisibleNodeIds);
    }

    [Fact]
    public void Level0_ComputesPartialFileCoverageBadge_WhenFolderGlobCoversSubset()
    {
        var arch = new WorkspaceArchitectureRecord(
            WorkspaceKey: "ws-1",
            WorkspaceRoot: null,
            Subsystems: new[]
            {
                new ArchSubsystemNode("sub:core", "Core", "Domain", new[] { "src/Core/**" }, "src/Core")
            },
            SubsystemEdges: Array.Empty<ArchSubsystemEdge>());

        var symbolMap = new WorkspaceSymbolMapPayload(new[]
        {
            new FileSymbolOutline("src/Core/Auth/AuthService.cs", Array.Empty<OutlineSymbol>()),
            new FileSymbolOutline("src/Core/Auth/Token.cs", Array.Empty<OutlineSymbol>()),
            new FileSymbolOutline("src/Core/Orders/OrderService.cs", Array.Empty<OutlineSymbol>())
        });

        var scope = new WorkspaceScopeDefinition
        {
            Name = "Auth",
            FolderPatterns = new List<string> { "src/Core/Auth/**" }
        };

        var evaluator = new ArchScopeCoverageEvaluator();
        var result = evaluator.EvaluateLevel0(arch, symbolMap, new[] { scope }, ArchCanvasFilterMode.All);

        var cov = result.CoverageByNodeId["sub:core"];
        Assert.Equal(ArchScopeCoverageKind.Partial, cov.CoverageKind);
        Assert.Equal("Partial 2/3 files", cov.ScopeBadgeText);
    }

    [Fact]
    public void Level0_keeps_the_project_of_a_pinned_step_in_scope()
    {
        var flow = new ArchLevel1Graph(
            "sub:core",
            new[]
            {
                new ArchStepNode("step:sub:core:run", "sub:core", "Run", "Runs."),
                new ArchStepNode("step:sub:core:stop", "sub:core", "Stop", "Stops.")
            },
            Array.Empty<ArchStepEdge>());
        var arch = new WorkspaceArchitectureRecord(
            WorkspaceKey: "ws-1",
            WorkspaceRoot: null,
            Subsystems: new[]
            {
                new ArchSubsystemNode("sub:core", "Core", "Domain", new[] { "src/Core/**" }, "src/Core") { Level1Graph = flow },
                new ArchSubsystemNode("sub:ui", "Ui", "Screens", new[] { "src/Ui/**" }, "src/Ui")
            },
            SubsystemEdges: Array.Empty<ArchSubsystemEdge>()) { SelectedNodeIds = new[] { "step:sub:core:run" } };
        var symbolMap = new WorkspaceSymbolMapPayload(new[]
        {
            new FileSymbolOutline("src/Core/Engine.cs", Array.Empty<OutlineSymbol>()),
            new FileSymbolOutline("src/Ui/Screen.cs", Array.Empty<OutlineSymbol>())
        });

        var result = new ArchScopeCoverageEvaluator().EvaluateLevel0(arch, symbolMap, null, ArchCanvasFilterMode.Scope);

        var cov = result.CoverageByNodeId["sub:core"];
        Assert.Equal(ArchScopeCoverageKind.Partial, cov.CoverageKind);
        Assert.Equal("Partial 1/2 steps", cov.ScopeBadgeText);
        Assert.Equal(ArchScopeCoverageEvaluator.FullOpacity, cov.CardOpacity);
        Assert.False(cov.IsPinnedInScope);
        Assert.Contains("sub:core", result.VisibleNodeIds);
        // A project with no pin of its own stays outside.
        Assert.Equal(ArchScopeCoverageKind.OutOfScope, result.CoverageByNodeId["sub:ui"].CoverageKind);
        Assert.DoesNotContain("sub:ui", result.VisibleNodeIds);
    }
}
