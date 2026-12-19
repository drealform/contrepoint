using System.Collections.Concurrent;
using System.Reflection;
using System.Runtime.CompilerServices;
using WonderBuild.Architecture;
using WonderBuild.Architecture.Runs;
using WonderBuild.Core.Configuration;
using WonderBuild.Core.Ipc;
using WonderBuild.Core.Llm;
using WonderBuild.Core.Llm.PromptCache;
using WonderBuild.Core.Orchestration.Pipelines.Stages;
using WonderBuild.Core.Orchestration.PromptCache.Sources;

namespace WonderBuild.Core.Orchestration.Tests.Architecture;

public sealed class ArchPipelineScopeAndCacheTests
{
    private static readonly ModelProviderConfig TestProfile = new()
    {
        ProfileName = "TestProfile",
        ProviderId = "openai",
        ModelName = "gpt-4o",
        ApiKey = "test-key"
    };

    [Fact]
    public void PromptLayoutComposer_KeepsT0AndL1SessionPrefixHashImmutable_AndPreservesTargetScope()
    {
        var ledger = new LedgerSnapshot(
            L0_SystemInstruction: "You are a senior engineer.",
            L1_WorkspaceKnowledge: "Project guidelines and invariants.");
        var run = new RunSegment(R0_BaseContext: "Active file: Service.cs");

        var unpinnedTail = new PhaseTail(
            UserPrompt: "Fix token timeout",
            TargetScope: "Scope: task.discovery.scope",
            OutputSpec: OrchestrationToolSpecs.RequestWorkspaceFiles(TestPrompts.Catalog),
            ArchitecturalScope: null);

        var unpinnedAgain = new PhaseTail(
            UserPrompt: "Fix token timeout",
            TargetScope: "Scope: task.discovery.scope",
            OutputSpec: OrchestrationToolSpecs.RequestWorkspaceFiles(TestPrompts.Catalog));

        var pinnedTail = unpinnedTail with
        {
            ArchitecturalScope = "=== ARCHITECTURAL SCOPE & INVARIANTS ===\n[Subsystem] Core\n  Invariant: Never mutate L1"
        };

        var composedBase = PromptLayoutComposer.Compose(ledger, run, unpinnedTail);
        var composedDefault = PromptLayoutComposer.Compose(ledger, run, unpinnedAgain);
        var composedPinned = PromptLayoutComposer.Compose(ledger, run, pinnedTail);

        // Byte-for-byte identical when unpinned (0 added tokens)
        Assert.Equal(composedBase.UserContent, composedDefault.UserContent);
        Assert.Equal(composedBase.Proof.TotalBytes, composedDefault.Proof.TotalBytes);
        Assert.Equal(composedBase.Proof.EstimatedTotalTokens, composedDefault.Proof.EstimatedTotalTokens);

        // T0 + L0 + L1 SessionPrefixHash and SessionPrefixBytes are IMMUTABLE when pinning Arch Nodes
        Assert.Equal(composedBase.Proof.SessionPrefixHash, composedPinned.Proof.SessionPrefixHash);
        Assert.Equal(composedBase.Proof.SessionPrefixBytes, composedPinned.Proof.SessionPrefixBytes);
        Assert.Equal(composedBase.Composition.Segments[0].Content, composedPinned.Composition.Segments[0].Content); // T0
        Assert.Equal(composedBase.Composition.Segments[1].Content, composedPinned.Composition.Segments[1].Content); // L0
        Assert.Equal(composedBase.Composition.Segments[2].Content, composedPinned.Composition.Segments[2].Content); // L1

        // Both TargetScope (task.discovery.scope) and ArchitecturalScope are present in T1
        Assert.Contains("Scope: task.discovery.scope", composedPinned.UserContent);
        Assert.Contains("Never mutate L1", composedPinned.UserContent);
    }

    [Fact]
    public void PlanDraftingPhase_BuildTail_WiresAFocusedNodeIntoArchitecturalScope_WithoutTouchingTargetScope()
    {
        var arch = new WorkspaceArchitectureRecord(
            "ws-1", "C:/Fake",
            new[]
            {
                new ArchSubsystemNode("sub:core", "Core", "Domain", new[] { "src/Core/**" }, "src/Core"),
                new ArchSubsystemNode("sub:billing", "Billing", "Stripe billing", new[] { "src/Billing/**" }, "src/Billing",
                    InvariantNote: "All charges must be idempotent")
            },
            new[]
            {
                new ArchSubsystemEdge("e1", "sub:billing", "sub:core", 1, new[] { "IUserStore" })
            });

        var runScope = ArchRunScopeBuilder.Build(
            enableArchitectureDag: true,
            architecture: arch,
            symbolMap: null,
            selectedNodeIds: Array.Empty<string>(),
            focusNodeIds: new[] { "sub:billing" });

        Assert.NotNull(runScope);
        Assert.Contains("[Subsystem] Billing (src/Billing/**)", runScope!.ArchitecturalScopeText);
        Assert.Contains("All charges must be idempotent", runScope.ArchitecturalScopeText);
        Assert.Contains("IUserStore", runScope.ArchitecturalScopeText);

        var tail = PlanDraftingPhase.BuildTail(
            TestPrompts.Catalog, "Implement billing", null, isQuickMode: false, architecturalScope: runScope.ArchitecturalScopeText);

        Assert.Null(tail.TargetScope);
        Assert.Equal(runScope.ArchitecturalScopeText, tail.ArchitecturalScope);

        // Unpinned Plan tail stays null
        var plainTail = PlanDraftingPhase.BuildTail(TestPrompts.Catalog, "Implement billing", null, isQuickMode: false);
        Assert.Null(plainTail.ArchitecturalScope);
    }

    [Fact]
    public async Task DiscoveryStage_SupportsSeeded_StrictNode_VisibleDowngrade_AndHardGateWhenDisabled()
    {
        var map = new WorkspaceSymbolMapPayload(new[]
        {
            new FileSymbolOutline("src/Core/Auth.cs", new[]
            {
                new OutlineSymbol("AuthService", "class", 1, 20, new[] { new OutlineSymbol("Validate()", "method", 5, 10) })
            }),
            new FileSymbolOutline("src/Core/Billing.cs", new[]
            {
                new OutlineSymbol("BillingService", "class", 1, 20, new[] { new OutlineSymbol("Charge()", "method", 5, 10) })
            })
        }, WorkspaceRoot: "C:/Fake");

        var peripheral = new FakePeripheral(map, new Dictionary<string, string>
        {
            ["src/Core/Auth.cs"] = "class AuthService { void Validate() {} }",
            ["src/Core/Billing.cs"] = "class BillingService { void Charge() {} }"
        });

        const string discoveryReply = """{"intent":"update","required_files":["src/Core/Billing.cs"],"usage_symbols":[]}""";

        var arch = PipelineArchitecture();

        // 1. Strict Node with valid anchors -> SKIPS Phase 0 LLM call completely (0 LLM calls) and hydrates anchored file
        var strictClient = new CountingDiscoveryClient(discoveryReply);
        var strictSelection = new ArchScopeSelection(arch, new[] { "step:auth" }, ArchNodeScopeMode.StrictNode);

        var strictRun = await ExecuteDiscoveryAsync(strictClient, peripheral, map, enableArchDag: true, strictSelection);
        Assert.Equal(0, strictClient.Calls);
        Assert.Contains("src/Core/Auth.cs", strictRun.Run.HydratedFiles);
        Assert.Contains(strictRun.Logs, l => l.Contains("Strict Node: hydrating 1 anchored file(s) with 0 1-hop contract outline(s)"));

        // 2. Strict Node with Broken/missing anchor -> VISIBLY downgrades to Seeded and runs Phase 0!
        var downgradeClient = new CountingDiscoveryClient(discoveryReply);
        var brokenSelection = new ArchScopeSelection(arch, new[] { "step:broken" }, ArchNodeScopeMode.StrictNode);

        var downgradeRun = await ExecuteDiscoveryAsync(downgradeClient, peripheral, map, enableArchDag: true, brokenSelection);
        Assert.Equal(1, downgradeClient.Calls);
        Assert.Contains(downgradeRun.Logs, l => l.Contains(ArchRunScope.OnlyTheseFallbackPrefix));
        Assert.Contains("src/Core/Billing.cs", downgradeRun.Run.HydratedFiles);

        // 3. Seeded mode -> runs Phase 0 WITH ArchitecturalScope naming the anchored file; Phase 0's pick is what loads
        var seededClient = new CountingDiscoveryClient(discoveryReply);
        var seededSelection = new ArchScopeSelection(arch, new[] { "step:auth" }, ArchNodeScopeMode.Seeded);

        var seededRun = await ExecuteDiscoveryAsync(seededClient, peripheral, map, enableArchDag: true, seededSelection);
        Assert.Equal(1, seededClient.Calls);
        Assert.Contains("src/Core/Billing.cs", seededRun.Run.HydratedFiles);
        Assert.DoesNotContain("src/Core/Auth.cs", seededRun.Run.HydratedFiles);   // a pin is a scope, not files to read
        Assert.Contains("Keep Auth pure", seededClient.LastRequestText);
        Assert.Contains("src/Core/Auth.cs", seededClient.LastRequestText);        // named for Phase 0 to pick

        // 4. Master switch OFF (EnableArchitectureDag = false) -> hard-gates off StrictNode & ArchitecturalScope!
        var disabledClient = new CountingDiscoveryClient(discoveryReply);
        var disabledRun = await ExecuteDiscoveryAsync(disabledClient, peripheral, map, enableArchDag: false, strictSelection);
        Assert.Equal(1, disabledClient.Calls); // did NOT skip Phase 0 despite StrictNode
        Assert.DoesNotContain("Keep Auth pure", disabledClient.LastRequestText);
        Assert.DoesNotContain("src/Core/Auth.cs", disabledRun.Run.HydratedFiles);
        Assert.Null(disabledRun.Run.ArchScope);
    }

    [Fact]
    public async Task DiscoveryStage_PinnedSubsystem_SeedsItsLevel1Anchors_ResolvedAgainstTheRunsSymbolMap()
    {
        var map = PipelineMap();
        var peripheral = PipelinePeripheral(map);

        // The shell builds the selection without any symbol map; Discovery resolves it against the run's map.
        var strictClient = new CountingDiscoveryClient(BillingReply);
        var selection = new ArchScopeSelection(PipelineArchitecture(), new[] { "sub:core" }, ArchNodeScopeMode.StrictNode);

        var run = await ExecuteDiscoveryAsync(strictClient, peripheral, map, enableArchDag: true, selection);

        Assert.Equal(0, strictClient.Calls);
        Assert.Equal(new[] { "src/Core/Auth.cs" }, run.Run.ArchScope!.SeededFilePaths);
        Assert.Contains("src/Core/Auth.cs", run.Run.HydratedFiles);
        Assert.DoesNotContain("src/Core/Billing.cs", run.Run.HydratedFiles); // in the folder but not anchored
    }

    [Fact]
    public async Task DiscoveryStage_PinnedSubsystemWithoutLevel1_StrictRunsAsSeeded_WithAccurateReason()
    {
        var map = PipelineMap();
        var peripheral = PipelinePeripheral(map);

        var arch = PipelineArchitecture() with
        {
            Subsystems = new[] { new ArchSubsystemNode("sub:core", "Core", "Domain", new[] { "src/Core/**" }, "src/Core") }
        };
        var client = new CountingDiscoveryClient(BillingReply);

        var run = await ExecuteDiscoveryAsync(client, peripheral, map, enableArchDag: true,
            new ArchScopeSelection(arch, new[] { "sub:core" }, ArchNodeScopeMode.StrictNode));

        Assert.Equal(1, client.Calls);
        Assert.Contains(run.Logs, l => l.Contains("'Core' has no Level 1 map"));
        Assert.Empty(run.Run.ArchScope!.SeededFilePaths);
    }

    [Fact]
    public void ArchRunScopeBuilder_CapsSeededFiles_AndReportsTheTrimmedCount()
    {
        int total = ArchRunScopeBuilder.MaxSeededFiles + 4;
        var steps = Enumerable.Range(0, total)
            .Select(i => new ArchStepNode($"step:{i}", "sub:big", $"Step {i}", "does work",
                Anchors: new[] { new ArchAnchor($"src/Big/File{i}.cs", $"Type{i}", "class", "h") }))
            .ToList();
        var arch = new WorkspaceArchitectureRecord("ws-1", "C:/Fake",
            new[]
            {
                new ArchSubsystemNode("sub:big", "Big", "Large", new[] { "src/Big/**" }, "src/Big",
                    Level1Graph: new ArchLevel1Graph("sub:big", steps, Array.Empty<ArchStepEdge>()))
            },
            Array.Empty<ArchSubsystemEdge>());

        var scope = ArchRunScopeBuilder.Resolve(new ArchScopeSelection(arch, new[] { "sub:big" }, ArchNodeScopeMode.Seeded), symbolMap: null);

        Assert.Equal(ArchRunScopeBuilder.MaxSeededFiles, scope!.SeededFilePaths.Count);
        Assert.Equal(4, scope.TrimmedFileCount);

        // Strict Node: the trimmed anchored files become outlines (ahead of 1-hop contracts), so nothing pinned is lost.
        var strict = ArchRunScopeBuilder.Resolve(new ArchScopeSelection(arch, new[] { "sub:big" }, ArchNodeScopeMode.StrictNode), symbolMap: null)!;
        Assert.Equal(ArchNodeScopeMode.StrictNode, strict.EffectiveMode);
        Assert.Equal(4, strict.SafeContractOutlinePaths.Count);
        Assert.All(strict.SafeContractOutlinePaths, p => Assert.DoesNotContain(p, strict.SeededFilePaths));
    }

    [Fact]
    public void ArchRunScopeBuilder_StrictNode_RunsAsSeeded_WhenPinnedFilesExceedFullAndOutlineCaps()
    {
        int total = ArchRunScopeBuilder.MaxSeededFiles + ArchRunScopeBuilder.MaxContractOutlineFiles + 1;
        var steps = Enumerable.Range(0, total)
            .Select(i => new ArchStepNode($"step:{i}", "sub:big", $"Step {i}", "does work",
                Anchors: new[] { new ArchAnchor($"src/Big/File{i}.cs", $"Type{i}", "class", "h") }))
            .ToList();
        var arch = new WorkspaceArchitectureRecord("ws-1", "C:/Fake",
            new[]
            {
                new ArchSubsystemNode("sub:big", "Big", "Large", new[] { "src/Big/**" }, "src/Big",
                    Level1Graph: new ArchLevel1Graph("sub:big", steps, Array.Empty<ArchStepEdge>()))
            },
            Array.Empty<ArchSubsystemEdge>());

        var strict = ArchRunScopeBuilder.Resolve(new ArchScopeSelection(arch, new[] { "sub:big" }, ArchNodeScopeMode.StrictNode), symbolMap: null)!;

        Assert.True(strict.WasDowngradedFromStrict);
        Assert.Contains($"The pinned steps have {total} files; Only these reads at most {ArchRunScopeBuilder.MaxSeededFiles + ArchRunScopeBuilder.MaxContractOutlineFiles}", strict.StrictNodeDowngradeReason);
    }

    [Fact]
    public async Task DiscoveryStage_StrictStepPin_LoadsAnchorInFull_AndOnlyTheOutlineOfTheOneHopNeighbor()
    {
        var map = ContractMap();
        var peripheral = ContractPeripheral(map);
        var client = new CountingDiscoveryClient(BillingReply);

        var run = await ExecuteDiscoveryAsync(client, peripheral, map, enableArchDag: true,
            new ArchScopeSelection(ContractArchitecture(), new[] { "step:auth" }, ArchNodeScopeMode.StrictNode));

        Assert.Equal(0, client.Calls);
        Assert.Equal(new[] { "src/Gateway/TokenClient.cs" }, run.Run.ArchScope!.ContractOutlinePaths);
        Assert.Contains(run.Logs, l => l.Contains("Strict Node: hydrating 1 anchored file(s) with 1 1-hop contract outline(s)"));

        string r0 = run.Run.RunSegment.R0_BaseContext;
        Assert.Contains(AuthText, r0);                          // anchored file: full text
        Assert.Contains("TokenClient", r0);                     // neighbor: outline
        Assert.Contains("FetchToken", r0);
        Assert.DoesNotContain("NEIGHBOR_BODY", r0);             // neighbor: no body
        Assert.DoesNotContain("src/Gateway/TokenClient.cs", run.Run.HydratedFiles);
    }

    [Fact]
    public async Task DiscoveryStage_StrictSubsystemPin_OutlinesTheFilesDeclaringItsEdgeContracts_SkippingAmbiguousNames()
    {
        var map = ContractMap();
        var peripheral = ContractPeripheral(map);
        var client = new CountingDiscoveryClient(BillingReply);

        var run = await ExecuteDiscoveryAsync(client, peripheral, map, enableArchDag: true,
            new ArchScopeSelection(ContractArchitecture(), new[] { "sub:core" }, ArchNodeScopeMode.StrictNode));

        Assert.Equal(0, client.Calls);
        // ITokenStore: one declaring file. Shared: declared twice, skipped. The portal targets step:issue's anchor.
        Assert.Equal(new[] { "src/Store/ITokenStore.cs", "src/Gateway/Issuer.cs" }, run.Run.ArchScope!.ContractOutlinePaths);

        string r0 = run.Run.RunSegment.R0_BaseContext;
        Assert.Contains("ITokenStore", r0);
        Assert.Contains("LoadToken", r0);
        Assert.DoesNotContain("STORE_BODY", r0);
        Assert.DoesNotContain("src/Store/ITokenStore.cs", run.Run.HydratedFiles);
    }

    [Fact]
    public async Task DiscoveryStage_SeededStepPin_IgnoresContractOutlines()
    {
        var map = ContractMap();
        var peripheral = ContractPeripheral(map);
        var client = new CountingDiscoveryClient(BillingReply);

        var run = await ExecuteDiscoveryAsync(client, peripheral, map, enableArchDag: true,
            new ArchScopeSelection(ContractArchitecture(), new[] { "step:auth" }, ArchNodeScopeMode.Seeded));

        Assert.Equal(1, client.Calls);
        Assert.DoesNotContain("src/Core/Auth.cs", run.Run.HydratedFiles);
        Assert.Contains("src/Core/Billing.cs", run.Run.HydratedFiles);
        Assert.DoesNotContain("FetchToken", run.Run.RunSegment.R0_BaseContext);
        Assert.DoesNotContain(run.Logs, l => l.Contains("1-hop contract outline"));
    }

    [Fact]
    public void ArchRunScopeBuilder_ContractOutlines_SkipSeededAndUnknownFiles_AndCapWithTheTrimmedCount()
    {
        int neighborCount = ArchRunScopeBuilder.MaxContractOutlineFiles + 3;
        var outlines = new List<FileSymbolOutline> { new("src/Hub/Hub.cs", new[] { new OutlineSymbol("Hub", "class", 1, 5) }) };
        var steps = new List<ArchStepNode>
        {
            new("step:hub", "sub:hub", "Hub", "routes",
                Anchors: new[] { new ArchAnchor("src/Hub/Hub.cs", "Hub", "class", "h") }),
            // Anchored to the seeded file: never also an outline.
            new("step:same", "sub:hub", "Same", "same file",
                Anchors: new[] { new ArchAnchor("src/Hub/Hub.cs", "Hub", "class", "h") }),
            // Anchored to a file the symbol map does not hold: not an outline.
            new("step:gone", "sub:hub", "Gone", "deleted",
                Anchors: new[] { new ArchAnchor("src/Hub/Deleted.cs", "Gone", "class", "h") }),
        };
        for (int i = 0; i < neighborCount; i++)
        {
            outlines.Add(new FileSymbolOutline($"src/Spoke/Spoke{i:D2}.cs", new[] { new OutlineSymbol($"Spoke{i:D2}", "class", 1, 5) }));
            steps.Add(new ArchStepNode($"step:spoke{i:D2}", "sub:hub", $"Spoke {i}", "works",
                Anchors: new[] { new ArchAnchor($"src/Spoke/Spoke{i:D2}.cs", $"Spoke{i:D2}", "class", "h") }));
        }

        var edges = steps.Skip(1).Select(s => new ArchStepEdge($"e:{s.Id}", "step:hub", s.Id)).ToList();
        var arch = new WorkspaceArchitectureRecord("ws-1", "C:/Fake",
            new[]
            {
                new ArchSubsystemNode("sub:hub", "Hub", "Routing", new[] { "src/**" }, "src",
                    Level1Graph: new ArchLevel1Graph("sub:hub", steps, edges))
            },
            Array.Empty<ArchSubsystemEdge>());
        var map = new WorkspaceSymbolMapPayload(outlines, WorkspaceRoot: "C:/Fake");

        var scope = ArchRunScopeBuilder.Resolve(new ArchScopeSelection(arch, new[] { "step:hub" }, ArchNodeScopeMode.StrictNode), map)!;

        Assert.Equal(new[] { "src/Hub/Hub.cs" }, scope.SeededFilePaths);
        Assert.Equal(ArchRunScopeBuilder.MaxContractOutlineFiles, scope.SafeContractOutlinePaths.Count);
        Assert.Equal(3, scope.TrimmedContractOutlineCount);
        Assert.Equal("src/Spoke/Spoke00.cs", scope.SafeContractOutlinePaths[0]);
        Assert.DoesNotContain("src/Hub/Hub.cs", scope.SafeContractOutlinePaths);
        Assert.DoesNotContain("src/Hub/Deleted.cs", scope.SafeContractOutlinePaths);

        // No symbol map: nothing can be verified, so no contract outlines.
        var unverified = ArchRunScopeBuilder.Resolve(new ArchScopeSelection(arch, new[] { "step:hub" }, ArchNodeScopeMode.StrictNode), symbolMap: null)!;
        Assert.Empty(unverified.SafeContractOutlinePaths);
    }

    private const string AuthText = "class AuthService { void Validate() { var secret = 42; } }";

    /// <summary>
    /// sub:core (step:auth -> step:fetch, anchored in another folder and never referenced by Auth.cs), an edge to
    /// sub:store with contracts ITokenStore (one file) and Shared (two files), and a portal to sub:gateway's step:issue.
    /// </summary>
    private static WorkspaceArchitectureRecord ContractArchitecture()
    {
        var coreSteps = new[]
        {
            new ArchStepNode("step:auth", "sub:core", "Authenticate", "Validates the token",
                Anchors: new[] { new ArchAnchor("src/Core/Auth.cs", "AuthService", "class", "h") }),
            new ArchStepNode("step:fetch", "sub:core", "Fetch token", "Calls the gateway",
                Anchors: new[] { new ArchAnchor("src/Gateway/TokenClient.cs", "TokenClient", "class", "h") })
        };
        var gatewaySteps = new[]
        {
            new ArchStepNode("step:issue", "sub:gateway", "Issue", "Issues tokens",
                Anchors: new[] { new ArchAnchor("src/Gateway/Issuer.cs", "Issuer", "class", "h") })
        };
        return new WorkspaceArchitectureRecord("ws-1", "C:/Fake",
            new[]
            {
                new ArchSubsystemNode("sub:core", "Core", "Domain", new[] { "src/Core/**" }, "src/Core",
                    Level1Graph: new ArchLevel1Graph("sub:core", coreSteps,
                        new[] { new ArchStepEdge("e:auth-fetch", "step:auth", "step:fetch") },
                        Portals: new[] { new ArchExternalPortal("p:issue", "sub:gateway", "step:issue", "Issue") })),
                new ArchSubsystemNode("sub:gateway", "Gateway", "Remote", new[] { "src/Gateway/**" }, "src/Gateway",
                    Level1Graph: new ArchLevel1Graph("sub:gateway", gatewaySteps, Array.Empty<ArchStepEdge>())),
                new ArchSubsystemNode("sub:store", "Store", "Persistence", new[] { "src/Store/**" }, "src/Store")
            },
            new[] { new ArchSubsystemEdge("e:core-store", "sub:core", "sub:store", 3, new[] { "ITokenStore", "Shared" }) });
    }

    private static WorkspaceSymbolMapPayload ContractMap() => new(new[]
    {
        new FileSymbolOutline("src/Core/Auth.cs", new[]
        {
            new OutlineSymbol("AuthService", "class", 1, 20, new[] { new OutlineSymbol("Validate()", "method", 5, 10) })
        }),
        new FileSymbolOutline("src/Core/Billing.cs", new[]
        {
            new OutlineSymbol("BillingService", "class", 1, 20, new[] { new OutlineSymbol("Charge()", "method", 5, 10) })
        }),
        new FileSymbolOutline("src/Gateway/TokenClient.cs", new[]
        {
            new OutlineSymbol("TokenClient", "class", 1, 20, new[] { new OutlineSymbol("FetchToken()", "method", 5, 10) })
        }),
        new FileSymbolOutline("src/Gateway/Issuer.cs", new[]
        {
            new OutlineSymbol("Issuer", "class", 1, 20, new[] { new OutlineSymbol("IssueToken()", "method", 5, 10) })
        }),
        new FileSymbolOutline("src/Store/ITokenStore.cs", new[]
        {
            new OutlineSymbol("Store", "namespace", 1, 30, new[]
            {
                new OutlineSymbol("ITokenStore", "interface", 2, 10, new[] { new OutlineSymbol("LoadToken()", "method", 3, 3) })
            })
        }),
        new FileSymbolOutline("src/Store/A/Shared.cs", new[] { new OutlineSymbol("Shared", "class", 1, 5) }),
        new FileSymbolOutline("src/Store/B/Shared.cs", new[] { new OutlineSymbol("Shared", "class", 1, 5) })
    }, WorkspaceRoot: "C:/Fake");

    private static FakePeripheral ContractPeripheral(WorkspaceSymbolMapPayload map) => new(map, new Dictionary<string, string>
    {
        ["src/Core/Auth.cs"] = AuthText,
        ["src/Core/Billing.cs"] = "class BillingService { void Charge() {} }",
        ["src/Gateway/TokenClient.cs"] = "class TokenClient { string FetchToken() { return \"NEIGHBOR_BODY\"; } }",
        ["src/Gateway/Issuer.cs"] = "class Issuer { string IssueToken() { return \"ISSUER_BODY\"; } }",
        ["src/Store/ITokenStore.cs"] = "interface ITokenStore { string LoadToken() => \"STORE_BODY\"; }",
        ["src/Store/A/Shared.cs"] = "class Shared {}",
        ["src/Store/B/Shared.cs"] = "class Shared {}"
    });

    [Fact]
    public void ArchRunScope_CodeGenText_HoldsOnlyInvariantsAndTargetFolders()
    {
        var arch = PipelineArchitecture();
        arch = arch with
        {
            Subsystems = arch.Subsystems
                .Select(s => s.Id == "sub:core" ? s with { InvariantNote = "No I/O in Core" } : s)
                .ToList()
        };

        var scope = ArchRunScopeBuilder.Resolve(new ArchScopeSelection(arch, new[] { "step:auth" }, ArchNodeScopeMode.Seeded), symbolMap: null)!;

        Assert.Contains("Core ▸ Authenticate: Keep Auth pure", scope.CodeGenScopeText);
        Assert.Contains("- Core: No I/O in Core", scope.CodeGenScopeText);
        Assert.DoesNotContain("Validates the token", scope.CodeGenScopeText); // behaviour stays in discovery/planning text
        Assert.Contains("Validates the token", scope.ArchitecturalScopeText);

        var bare = ArchRunScopeBuilder.Resolve(new ArchScopeSelection(arch, new[] { "step:broken" }, ArchNodeScopeMode.Seeded), symbolMap: null)!;
        Assert.Null(bare.CodeGenScopeText);
    }

    private const string BillingReply ="""{"intent":"update","required_files":["src/Core/Billing.cs"],"usage_symbols":[]}""";

    private static WorkspaceArchitectureRecord PipelineArchitecture()
    {
        var steps = new[]
        {
            new ArchStepNode("step:auth", "sub:core", "Authenticate", "Validates the token",
                Anchors: new[] { new ArchAnchor("src/Core/Auth.cs", "AuthService", "class", "h") },
                InvariantNote: "Keep Auth pure")
        };
        var legacySteps = new[]
        {
            new ArchStepNode("step:broken", "sub:legacy", "Legacy", "Removed code",
                Anchors: new[] { new ArchAnchor("src/Legacy/DeletedFile.cs", "Gone", "class", "h") })
        };
        return new WorkspaceArchitectureRecord("ws-1", "C:/Fake",
            new[]
            {
                new ArchSubsystemNode("sub:core", "Core", "Domain", new[] { "src/Core/**" }, "src/Core",
                    Level1Graph: new ArchLevel1Graph("sub:core", steps, Array.Empty<ArchStepEdge>())),
                new ArchSubsystemNode("sub:legacy", "Legacy", "Old", new[] { "src/Legacy/**" }, "src/Legacy",
                    Level1Graph: new ArchLevel1Graph("sub:legacy", legacySteps, Array.Empty<ArchStepEdge>()))
            },
            Array.Empty<ArchSubsystemEdge>());
    }

    private static WorkspaceSymbolMapPayload PipelineMap() => new(new[]
    {
        new FileSymbolOutline("src/Core/Auth.cs", new[]
        {
            new OutlineSymbol("AuthService", "class", 1, 20, new[] { new OutlineSymbol("Validate()", "method", 5, 10) })
        }),
        new FileSymbolOutline("src/Core/Billing.cs", new[]
        {
            new OutlineSymbol("BillingService", "class", 1, 20, new[] { new OutlineSymbol("Charge()", "method", 5, 10) })
        })
    }, WorkspaceRoot: "C:/Fake");

    private static FakePeripheral PipelinePeripheral(WorkspaceSymbolMapPayload map) => new(map, new Dictionary<string, string>
    {
        ["src/Core/Auth.cs"] = "class AuthService { void Validate() {} }",
        ["src/Core/Billing.cs"] = "class BillingService { void Charge() {} }"
    });

    private static async Task<(PipelineRun Run, List<string> Logs)> ExecuteDiscoveryAsync(
        CountingDiscoveryClient client,
        IEditorPeripheral peripheral,
        WorkspaceSymbolMapPayload map,
        bool enableArchDag,
        ArchScopeSelection? archSelection)
    {
        var factory = FactoryWith(TestProfile, client);
        var astSource = new WorkspaceSymbolContextSource(peripheral);
        var hydration = new WorkspaceHydrationPhase(peripheral);
        var context = new RunContextExpander(peripheral, hydration, astSource, null);
        var discovery = new WorkspaceDiscoveryPhase(factory, TestPrompts.Catalog, OrchestrationJsonContext.Default.Options);
        var stage = new DiscoveryStage(peripheral, astSource, discovery, hydration, new ReferenceExcerptPhase(peripheral), context, TestProfile);

        var settings = new RunSettings(
            AgentProfiles: new[] { TestProfile },
            ActiveProfileName: TestProfile.ProfileName,
            NarrowPhase2Outline: true,
            MutationSynthesisMode: MutationSynthesisMode.Batch,
            LimitFileInventoryToScope: true,
            EnableArchitectureDag: enableArchDag);

        var run = new PipelineRun(
            new LedgerSnapshot("sys", "knowledge"),
            new RunSegment(string.Empty),
            "Update logic",
            attachments: null,
            AttachmentPhases.Default,
            reasoningEffort: null,
            scopePatterns: null,
            isQuickMode: false,
            precomputedPhase0Ast: "=== OUTLINE ===",
            settings: settings)
        {
            PrecomputedSymbolMap = map,
            ArchSelection = archSelection
        };

        var logs = new List<string>();
        await foreach (var p in stage.RunAsync(run, CancellationToken.None))
        {
            if (!string.IsNullOrEmpty(p.LogMessage)) logs.Add(p.LogMessage);
        }

        return (run, logs);
    }

    private static LlmServiceFactory FactoryWith(ModelProviderConfig profile, ILlmClient client)
    {
        var factory = new LlmServiceFactory(TestSettings.NewManager());
        var field = typeof(LlmServiceFactory).GetField("_clients", BindingFlags.Instance | BindingFlags.NonPublic)!;
        ((ConcurrentDictionary<string, ILlmClient>)field.GetValue(factory)!)[profile.ProfileName] = client;
        return factory;
    }

    private sealed class CountingDiscoveryClient : ILlmClient
    {
        private readonly string _reply;
        public int Calls { get; private set; }
        public string LastRequestText { get; private set; } = string.Empty;

        public CountingDiscoveryClient(string reply) => _reply = reply;
        public string ProviderId => "scripted";
        public string DefaultModel => "scripted";

        public Task<LlmResponse> GenerateAsync(LlmRequest request, CancellationToken ct = default) =>
            throw new NotSupportedException();

        public async IAsyncEnumerable<string> GenerateStreamAsync(LlmRequest request, [EnumeratorCancellation] CancellationToken ct = default)
        {
            Calls++;
            LastRequestText = string.Join("\n", request.Messages.Select(m => m.Content));
            await Task.Yield();
            yield return _reply;
        }
    }

    private sealed class FakePeripheral : IEditorPeripheral
    {
        private readonly WorkspaceSymbolMapPayload _map;
        private readonly Dictionary<string, string> _files;

        public FakePeripheral(WorkspaceSymbolMapPayload map, Dictionary<string, string> files)
        {
            _map = map;
            _files = new Dictionary<string, string>(files, StringComparer.OrdinalIgnoreCase);
        }

        public bool IsConnected => true;
        public event Action<string, bool>? ConnectionStatusChanged { add { } remove { } }
        public event Action<string, int>? ActiveFileChanged { add { } remove { } }
        public event Action<MutationStatusEventPayload>? MutationStatusChanged { add { } remove { } }
        public event Action<MutationDisarmedEventPayload>? MutationDisarmed { add { } remove { } }
        public event Action? FocusRequested { add { } remove { } }
        public event Action? CloseRequested { add { } remove { } }

        public Task<WorkspaceSymbolMapPayload?> GetWorkspaceSymbolMapAsync(int maxFiles = WorkspaceOutlineLimits.MaxFiles, IReadOnlyList<string>? customExcludes = null, IReadOnlyList<string>? activeReferenceRuleIds = null, IReadOnlyList<string>? scopePatterns = null, int? maxListedFilesPerFolder = null, CancellationToken ct = default) =>
            Task.FromResult<WorkspaceSymbolMapPayload?>(_map);

        public Task<IReadOnlyList<(string FilePath, string Content)>> ReadFilesBatchAsync(IEnumerable<string> filePaths, CancellationToken ct = default)
        {
            var result = new List<(string, string)>();
            foreach (var p in filePaths)
            {
                if (_files.TryGetValue(p, out var text)) result.Add((p, text));
            }
            return Task.FromResult<IReadOnlyList<(string, string)>>(result);
        }

        public Task<ActiveFileData?> GetActiveEditorContextAsync(CancellationToken ct = default) => Task.FromResult<ActiveFileData?>(null);
        public Task<WorkspaceInfoPayload?> GetWorkspaceInfoAsync(CancellationToken ct = default) => Task.FromResult<WorkspaceInfoPayload?>(new WorkspaceInfoPayload(true, "C:/Fake", "Fake"));
        public Task<IReadOnlyList<WorkspaceKnowledgeFile>> GetWorkspaceKnowledgeAsync(CancellationToken ct = default) => Task.FromResult<IReadOnlyList<WorkspaceKnowledgeFile>>(Array.Empty<WorkspaceKnowledgeFile>());
        public Task<ReferenceExcerptsPayload> GetReferenceExcerptsAsync(ReferenceExcerptsRequest request, CancellationToken ct = default) => Task.FromResult(new ReferenceExcerptsPayload(Array.Empty<ReferenceExcerpt>(), Array.Empty<string>()));
        public Task<bool> LocateMutationAsync(LocateMutationPayload payload, CancellationToken ct = default) => Task.FromResult(false);
        public Task<ApplyMutationResultPayload> ApplyMutationAsync(LocateMutationPayload payload, CancellationToken ct = default) => Task.FromResult(new ApplyMutationResultPayload(false));
        public Task<bool> DisarmMutationAsync(DisarmMutationPayload payload, CancellationToken ct = default) => Task.FromResult(false);
        public Task<bool> NavigateAndSelectAsync(string filePath, string searchAnchor, string? targetSymbol = null, bool isFullSymbol = false, string? action = "ReplaceBlock", CancellationToken ct = default) => Task.FromResult(false);
        public Task<bool> ReplaceSelectionAsync(string text, CancellationToken ct = default) => Task.FromResult(false);
        public IpcHealthSnapshot GetHealthSnapshot() => new(true, "fake", 0, 0, 0, 0, 0, null);
    }
}
