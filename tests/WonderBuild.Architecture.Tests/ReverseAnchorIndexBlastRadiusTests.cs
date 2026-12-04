using WonderBuild.Architecture;
using WonderBuild.Architecture.Anchors;
using WonderBuild.Core.Models;

namespace WonderBuild.Architecture.Tests;

public sealed class ReverseAnchorIndexBlastRadiusTests
{
    private static WorkspaceArchitectureRecord Architecture(params string[] pinnedIds)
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

    private static ChangeSet Staged(params string[] files) => new(
        ChallengeLevel: "Moderate",
        ArchitecturalNotes: string.Empty,
        HasIncompleteContext: false,
        MissingFilesSummary: string.Empty,
        Challenges: Array.Empty<PlanChallenge>(),
        Alternatives: Array.Empty<PlanAlternative>(),
        DirectTargets: files.Select((f, i) => new MutationTarget($"m{i}", f, "Edit", string.Empty, MutationAction.ReplaceBlock, $"a{i}")).ToList());

    [Fact]
    public void PinnedStepTouched_ParentSubsystemIsNotBlastRadius_UnrelatedSubsystemIs()
    {
        var index = new ReverseAnchorIndex(Architecture("step:validate"));

        var overlays = index.ComputeOverlays(activeChangeSet: Staged("src/Core/Validator.cs", "src/UI/Banner.cs"));

        Assert.False(overlays["step:validate"].IsBlastRadius);
        Assert.False(overlays["sub:core"].IsBlastRadius);
        Assert.True(overlays["sub:ui"].IsBlastRadius);
    }

    [Fact]
    public void UnpinnedSiblingStepTouched_StepAndSubsystemAreBlastRadius()
    {
        // Only "step:validate" is pinned: a change to "step:store" lands outside it, on the step and on its subsystem.
        var index = new ReverseAnchorIndex(Architecture("step:validate"));

        var overlays = index.ComputeOverlays(activeChangeSet: Staged("src/Core/Store.cs"));

        Assert.True(overlays["step:store"].IsBlastRadius);
        Assert.True(overlays["sub:core"].IsBlastRadius);
        Assert.False(overlays.ContainsKey("step:validate"));
    }

    [Fact]
    public void PinnedSubsystem_CoversItsSteps_AndFolderScopeCoversTheFilesItMatches()
    {
        var pinnedSubsystem = new ReverseAnchorIndex(Architecture("sub:core"))
            .ComputeOverlays(activeChangeSet: Staged("src/Core/Store.cs", "src/UI/Banner.cs"));
        Assert.False(pinnedSubsystem["sub:core"].IsBlastRadius);
        Assert.False(pinnedSubsystem["step:store"].IsBlastRadius);
        Assert.True(pinnedSubsystem["sub:ui"].IsBlastRadius);

        var uiScope = new[] { new WorkspaceScopeDefinition { Name = "UI", FolderPatterns = new List<string> { "src/UI/**" } } };
        var folderScoped = new ReverseAnchorIndex(Architecture())
            .ComputeOverlays(activeChangeSet: Staged("src/Core/Store.cs", "src/UI/Banner.cs"), activeFolderScopes: uiScope);
        Assert.False(folderScoped["sub:ui"].IsBlastRadius);
        Assert.True(folderScoped["sub:core"].IsBlastRadius);
        Assert.True(folderScoped["step:store"].IsBlastRadius);
    }
}
