using WonderBuild.Architecture;
using WonderBuild.Presentation.Architecture;
using WonderBuild.Presentation.Architecture.Graph;

namespace WonderBuild.Architecture.Tests.Presentation;

public sealed class ArchStatusBadgePriorityTests
{
    private static (string? Text, ArchStatusBadgeKind Kind) Pick(
        int broken = 0, int drifted = 0, int edited = 0, int staged = 0, IReadOnlyList<int>? planned = null,
        bool blast = false, bool isStep = false, int unsaved = 0, int uncommitted = 0) =>
        ArchGraphProjector.PickStatusBadge(broken, drifted, edited, unmappedFiles: 0, staged, planned, blast, splitScope: false,
            isStep, unsaved, uncommitted);

    [Fact]
    public void Step_ShowsWhereTheChangeIs()
    {
        Assert.Equal(("● Unsaved", ArchStatusBadgeKind.Unsaved), Pick(edited: 1, isStep: true, unsaved: 1));
        Assert.Equal(("Uncommitted", ArchStatusBadgeKind.Uncommitted), Pick(edited: 1, isStep: true, uncommitted: 1));
        Assert.Equal(("Edited", ArchStatusBadgeKind.Edited), Pick(edited: 1, isStep: true));
    }

    [Fact]
    public void Project_CountsWorkInProgress_AMixCountsAsUncommitted()
    {
        Assert.Equal(("● 2 unsaved", ArchStatusBadgeKind.Unsaved), Pick(edited: 5, unsaved: 2));
        Assert.Equal(("3 uncommitted", ArchStatusBadgeKind.Uncommitted), Pick(edited: 5, unsaved: 1, uncommitted: 2));
        Assert.Equal(("5 edited", ArchStatusBadgeKind.Edited), Pick(edited: 5));
    }

    [Fact]
    public void CommittedEdits_AreQuietAndLast_WorkInProgressOutranksOverlays_StalenessOutranksEverything()
    {
        Assert.Equal(ArchStatusBadgeKind.Staged, Pick(edited: 4, staged: 1).Kind);
        Assert.Equal(ArchStatusBadgeKind.Planned, Pick(edited: 4, planned: new[] { 2 }).Kind);
        Assert.Equal(ArchStatusBadgeKind.BlastRadius, Pick(edited: 4, blast: true).Kind);

        Assert.Equal(ArchStatusBadgeKind.Uncommitted, Pick(edited: 1, staged: 3, uncommitted: 1).Kind);

        Assert.Equal(ArchStatusBadgeKind.Drifted, Pick(drifted: 1, edited: 1, uncommitted: 1).Kind);
        Assert.Equal(ArchStatusBadgeKind.Broken, Pick(broken: 1, edited: 1, unsaved: 1).Kind);
    }

    [Fact]
    public void ArchStepVertex_ExposesKindStalenessAnchorSummaryAndToggleState()
    {
        var step = new ArchStepVertex
        {
            NodeId = "step:validate",
            SubsystemId = "sub:core",
            Title = "Validate Token",
            BehaviorSummary = "Checks signature and expiry",
            Kind = ArchStepKind.Decision,
            Staleness = ArchNodeStaleness.Drifted,
            SplitScopeWarningText = "⚠ Split Scope (1/2 anchors in 'Core')"
        };
        step.Anchors.Add(new ArchAnchorChipViewModel("src/Core/Auth.cs", "Auth.Validate"));
        step.Anchors.Add(new ArchAnchorChipViewModel("src/Core/Clock.cs", "Clock.UtcNow"));

        Assert.Equal("Decision ◇", step.KindBadgeText);
        Assert.Equal("Drifted", step.StalenessBadgeText);
        Assert.True(step.CanUpdateStep);
        Assert.True(step.HasSplitScopeWarning);
        Assert.Equal("Auth.cs : Auth.Validate +1", step.PrimaryAnchorText);
        Assert.False(step.IsAnchorsExpanded);
        step.ToggleAnchorsCommand.Execute(null);
        Assert.True(step.IsAnchorsExpanded);
    }
}
