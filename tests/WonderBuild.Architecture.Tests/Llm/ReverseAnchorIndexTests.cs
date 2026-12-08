using WonderBuild.Architecture;
using WonderBuild.Architecture.Anchors;
using WonderBuild.Core.Models;
using WonderBuild.Core.History;

namespace WonderBuild.Architecture.Tests.Llm;

public sealed class ReverseAnchorIndexTests
{
    [Fact]
    public void ReverseAnchorIndex_MatchesStagedTasksPlannedTasksAndBlastRadius()
    {
        var level1Core = new ArchLevel1Graph(
            SubsystemId: "sub:core",
            Steps: new[]
            {
                new ArchStepNode(
                    "step:validate", "sub:core", "Validate License", "Checks license", ArchStepKind.Decision,
                    new[] { new ArchAnchor("src/Core/License/PolarLicenseService.cs", "PolarLicenseService.ValidateAsync", "method", "h1") })
            },
            Edges: Array.Empty<ArchStepEdge>());

        var arch = new WorkspaceArchitectureRecord(
            WorkspaceKey: "ws-1",
            WorkspaceRoot: "C:/Dev/MyApp",
            Subsystems: new[]
            {
                new ArchSubsystemNode("sub:core", "Core", "Core domain", new[] { "src/Core/**" }, "src/Core", Level1Graph: level1Core),
                new ArchSubsystemNode("sub:ui", "UI", "Shell UI", new[] { "src/UI/**" }, "src/UI")
            },
            SubsystemEdges: new[]
            {
                new ArchSubsystemEdge("e1", "sub:ui", "sub:core", 5)
            },
            SelectedNodeIds: new[] { "sub:core" });

        var changeSet = new ChangeSet(
            ChallengeLevel: "Moderate",
            ArchitecturalNotes: "Update validation and UI banner",
            HasIncompleteContext: false,
            MissingFilesSummary: string.Empty,
            Challenges: Array.Empty<PlanChallenge>(),
            Alternatives: Array.Empty<PlanAlternative>(),
            DirectTargets: new[]
            {
                new MutationTarget("m1", "src/Core/License/PolarLicenseService.cs", "Add offline fallback", "PolarLicenseService.ValidateAsync", MutationAction.ReplaceSymbol, "anchor1"),
                new MutationTarget("m2", "src/Core/License/PolarLicenseService.cs", "Update constant", "PolarLicenseService.Timeout", MutationAction.ReplaceBlock, "anchor2"),
                // Outside pinned scope "sub:core" -> Blast Radius on "sub:ui"
                new MutationTarget("m3", "src/UI/BannerView.cs", "Show trial text", "BannerView.Render", MutationAction.ReplaceBlock, "anchor3")
            });

        var plan = new PlanRecord(
            Id: Guid.NewGuid(),
            SessionId: Guid.NewGuid(),
            Goal: "Add Billing and update License",
            CreatedAtUtc: DateTime.UtcNow,
            UpdatedAtUtc: DateTime.UtcNow,
            DefaultProfileName: null,
            DefaultReasoningLevel: null,
            LargeOutlineConfirmed: true,
            Tasks: new[]
            {
                new PlannedTask(Guid.NewGuid(), 0, "Update license", null, null, null, false,
                    ExpectedFiles: new[] { "src/Core/License/PolarLicenseService.cs" },
                    ActualFiles: null, Status: PlanTaskStatus.Pending, TaskRecordId: null),
                new PlannedTask(Guid.NewGuid(), 2, "Create billing module", null, null, null, false,
                    ExpectedFiles: new[] { "src/Core/License/PolarLicenseService.cs" },
                    ActualFiles: null, Status: PlanTaskStatus.Pending, TaskRecordId: null,
                    NewFiles: new[] { "src/Billing/BillingService.cs" })
            });

        var index = new ReverseAnchorIndex(arch);

        // Clickable Staging -> Architecture chips
        var chips = index.ResolveChipsForFile("src/Core/License/PolarLicenseService.cs", "PolarLicenseService.ValidateAsync");
        var chip = Assert.Single(chips);
        Assert.Equal("▣ Core ▸ Validate License", chip.DisplayText);

        // 1-hop neighbor pills
        var neighbors = index.ResolveNeighborSubsystems("sub:core");
        Assert.Single(neighbors, n => n.SubsystemId == "sub:ui" && n.Title == "UI");

        // Live overlays
        var overlays = index.ComputeOverlays(
            activeChangeSet: changeSet,
            activePlan: plan,
            activeEditorRelativePath: "src/Core/License/PolarLicenseService.cs");

        var coreOverlay = overlays["sub:core"];
        Assert.Equal("Staged: 2 changes · 1 file", coreOverlay.StagedBadgeText);
        Assert.Equal("Planned: #1, #3", coreOverlay.PlannedBadgeText);
        Assert.False(coreOverlay.IsBlastRadius);
        Assert.True(coreOverlay.IsActiveFile);

        var stepOverlay = overlays["step:validate"];
        Assert.Equal(2, stepOverlay.StagedChangeCount);
        Assert.False(stepOverlay.IsBlastRadius);

        var uiOverlay = overlays["sub:ui"];
        Assert.Equal("Staged: 1 change · 1 file", uiOverlay.StagedBadgeText);
        Assert.True(uiOverlay.IsBlastRadius);
    }

    [Fact]
    public void A_change_to_one_symbol_maps_to_its_own_step_and_an_unmapped_subsystem_says_so()
    {
        const string file = "src/Core/Engine.cs";
        var flow = new ArchLevel1Graph("sub:core", new[]
        {
            new ArchStepNode("step:start", "sub:core", "Start", "b", Anchors: new[] { new ArchAnchor(file, "Engine.Start", "method", "h") }),
            new ArchStepNode("step:stop", "sub:core", "Stop", "b", Anchors: new[] { new ArchAnchor(file, "Engine.Stop", "method", "h") })
        }, Array.Empty<ArchStepEdge>());
        var arch = new WorkspaceArchitectureRecord("ws", null, new[]
        {
            new ArchSubsystemNode("sub:core", "Core", "s", new[] { "src/Core/**" }, "src/Core", Level1Graph: flow),
            new ArchSubsystemNode("sub:ui", "UI", "s", new[] { "src/UI/**" }, "src/UI")
        }, Array.Empty<ArchSubsystemEdge>());
        var index = new ReverseAnchorIndex(arch);

        Assert.Equal("▣ Core ▸ Stop", Assert.Single(index.ResolveChipsForFile(file, "Engine.Stop(int code)")).DisplayText);
        Assert.Equal(2, index.ResolveChipsForFile(file, "Engine.Reset").Count);      // no step anchors it: every step of the file
        Assert.Equal(2, index.ResolveChipsForFile(file).Count);

        var ui = Assert.Single(index.ResolveChipsForFile("src/UI/Main.cs"));
        Assert.False(ui.IsMapped);
        Assert.Equal("▣ UI · not mapped", ui.DisplayText);
        Assert.True(Assert.Single(index.ResolveChipsForFile("src/Core/Other.cs")).IsMapped);

        // Precision is marked: an exact hit is not file-level; a step found only through its file is.
        Assert.False(Assert.Single(index.ResolveChipsForFile(file, "Engine.Stop")).IsFileLevel);
        Assert.All(index.ResolveChipsForFile(file, "Engine.Reset"), c => Assert.True(c.IsFileLevel));
    }

    [Fact]
    public void A_file_changed_in_several_symbols_maps_to_every_step_anchoring_one_of_them()
    {
        const string file = "src/Core/Engine.cs";
        var flow = new ArchLevel1Graph("sub:core", new[]
        {
            new ArchStepNode("step:start", "sub:core", "Start", "b", Anchors: new[] { new ArchAnchor(file, "Engine.Start", "method", "h") }),
            new ArchStepNode("step:stop", "sub:core", "Stop", "b", Anchors: new[] { new ArchAnchor(file, "Engine.Stop", "method", "h") }),
            new ArchStepNode("step:log", "sub:core", "Log", "b", Anchors: new[] { new ArchAnchor(file, "Engine.Log", "method", "h") })
        }, Array.Empty<ArchStepEdge>());
        var arch = new WorkspaceArchitectureRecord("ws", null, new[]
        {
            new ArchSubsystemNode("sub:core", "Core", "s", new[] { "src/Core/**" }, "src/Core", Level1Graph: flow)
        }, Array.Empty<ArchSubsystemEdge>());
        var index = new ReverseAnchorIndex(arch);

        // The first change is to a new helper no step anchors; the second is to Stop: Stop is found, exactly.
        var chips = index.ResolveChipsForFile(file, new[] { "Engine.NewHelper", "Engine.Stop(int code)", null });

        var stop = Assert.Single(chips);
        Assert.Equal("step:stop", stop.StepId);
        Assert.False(stop.IsFileLevel);
        Assert.Equal(new[] { "step:start", "step:stop" }, index.ResolveChipsForFile(file, new[] { "Engine.Start", "Engine.Stop" }).Select(c => c.StepId));
    }

    private static WorkspaceArchitectureRecord BlastArchitecture(params string[] pinnedIds)
    {
        var coreGraph = new ArchLevel1Graph(
            SubsystemId: "sub:core",
            Steps: new[]
            {
                new ArchStepNode("step:validate", "sub:core", "Validate", "Validates", ArchStepKind.Decision,
                    new[] { new ArchAnchor("src/Core/Validator.cs", "Validator.Validate", "method", "h1") }),
                new ArchStepNode("step:store", "sub:core", "Store", "Stores", ArchStepKind.Step,
                    new[] { new ArchAnchor("src/Core/Store.cs", "Store.Save", "method", "h2") })
            },
            Edges: Array.Empty<ArchStepEdge>());

        return new WorkspaceArchitectureRecord(
            WorkspaceKey: "ws-blast",
            WorkspaceRoot: null,
            Subsystems: new[]
            {
                new ArchSubsystemNode("sub:core", "Core", "Core", new[] { "src/Core/**" }, "src/Core", Level1Graph: coreGraph),
                new ArchSubsystemNode("sub:ui", "UI", "UI", new[] { "src/UI/**" }, "src/UI")
            },
            SubsystemEdges: Array.Empty<ArchSubsystemEdge>(),
            SelectedNodeIds: pinnedIds);
    }

    private static ChangeSet StagedFiles(params string[] files) => new(
        ChallengeLevel: "Moderate",
        ArchitecturalNotes: string.Empty,
        HasIncompleteContext: false,
        MissingFilesSummary: string.Empty,
        Challenges: Array.Empty<PlanChallenge>(),
        Alternatives: Array.Empty<PlanAlternative>(),
        DirectTargets: files.Select((f, i) => new MutationTarget($"m{i}", f, "Edit", string.Empty, MutationAction.ReplaceBlock, $"a{i}")).ToList());

    [Fact]
    public void BlastRadius_RespectsPinnedStepsSubsystemsAndFolderScopes()
    {
        // Pinned step touched -> parent subsystem is not blast radius; unrelated subsystem is.
        var pinnedStep = new ReverseAnchorIndex(BlastArchitecture("step:validate"))
            .ComputeOverlays(activeChangeSet: StagedFiles("src/Core/Validator.cs", "src/UI/Banner.cs"));
        Assert.False(pinnedStep["step:validate"].IsBlastRadius);
        Assert.False(pinnedStep["sub:core"].IsBlastRadius);
        Assert.True(pinnedStep["sub:ui"].IsBlastRadius);

        // Unpinned sibling step touched -> both step and subsystem are blast radius.
        var unpinnedSibling = new ReverseAnchorIndex(BlastArchitecture("step:validate"))
            .ComputeOverlays(activeChangeSet: StagedFiles("src/Core/Store.cs"));
        Assert.True(unpinnedSibling["step:store"].IsBlastRadius);
        Assert.True(unpinnedSibling["sub:core"].IsBlastRadius);
        Assert.False(unpinnedSibling.ContainsKey("step:validate"));

        // Pinned subsystem covers its steps.
        var pinnedSubsystem = new ReverseAnchorIndex(BlastArchitecture("sub:core"))
            .ComputeOverlays(activeChangeSet: StagedFiles("src/Core/Store.cs", "src/UI/Banner.cs"));
        Assert.False(pinnedSubsystem["sub:core"].IsBlastRadius);
        Assert.False(pinnedSubsystem["step:store"].IsBlastRadius);
        Assert.True(pinnedSubsystem["sub:ui"].IsBlastRadius);

        // Folder scope covers matching files.
        var uiScope = new[] { new WorkspaceScopeDefinition { Name = "UI", FolderPatterns = new List<string> { "src/UI/**" } } };
        var folderScoped = new ReverseAnchorIndex(BlastArchitecture())
            .ComputeOverlays(activeChangeSet: StagedFiles("src/Core/Store.cs", "src/UI/Banner.cs"), activeFolderScopes: uiScope);
        Assert.False(folderScoped["sub:ui"].IsBlastRadius);
        Assert.True(folderScoped["sub:core"].IsBlastRadius);
        Assert.True(folderScoped["step:store"].IsBlastRadius);
    }
}
