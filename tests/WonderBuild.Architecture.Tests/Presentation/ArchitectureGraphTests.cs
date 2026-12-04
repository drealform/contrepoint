using WonderBuild.Architecture;
using WonderBuild.Presentation.Common;
using WonderBuild.Presentation.Staging.Common;
using WonderBuild.Presentation.Staging.ViewModels.Graph;
using WonderBuild.Presentation.Architecture;
using WonderBuild.Presentation.Architecture.Graph;

namespace WonderBuild.Architecture.Tests.Presentation;

public sealed class ArchitectureGraphTests
{
    [Fact]
    public void A_project_card_never_shares_its_colour_with_a_room_a_step_kind_or_a_status()
    {
        // Not merely a different hex: far enough from each that a glance tells them apart.
        static (int R, int G, int B) Rgb(string hex) => (Convert.ToInt32(hex.Substring(1, 2), 16), Convert.ToInt32(hex.Substring(3, 2), 16), Convert.ToInt32(hex.Substring(5, 2), 16));
        var hop = Rgb(ArchPortalVertex.HopColorHex);
        var others = ArchFlowDeclutter.Palette
            .Concat(new[] { ArchStatusColors.InProgress, ArchStepKindColors.Decision, ArchStepKindColors.Boundary, ArchStepKindColors.ErrorHandler });
        foreach (var other in others)
        {
            var o = Rgb(other);
            double distance = Math.Sqrt(Math.Pow(hop.R - o.R, 2) + Math.Pow(hop.G - o.G, 2) + Math.Pow(hop.B - o.B, 2));
            Assert.True(distance > 60, $"{ArchPortalVertex.HopColorHex} is too close to {other} ({distance:0})");
        }
    }

    [Fact]
    public void StagingDagLayoutCalculator_PlacesArchSubsystemsPortalsAndDivergenceEdgesCleanly()
    {
        var graph = new StagingGraph();
        var incoming = new ArchPortalVertex
        {
            NodeId = "portal:in",
            TargetSubsystemId = "sub:ext",
            Label = "External ▸ Trigger",
            IsIncoming = true
        };
        var subA = new ArchSubsystemVertex
        {
            NodeId = "sub:a",
            Title = "Core",
            Summary = "Domain core",
            FolderPatternSummary = "src/Core/**",
            FileCount = 12
        };
        var subB = new ArchSubsystemVertex
        {
            NodeId = "sub:b",
            Title = "Orchestration",
            Summary = "Pipelines",
            FolderPatternSummary = "src/Orchestration/**",
            FileCount = 18
        };
        var outgoing = new ArchPortalVertex
        {
            NodeId = "portal:out",
            TargetSubsystemId = "sub:db",
            Label = "Persistence · Outside Scope",
            IsIncoming = false,
            IsOutOfScope = true
        };

        graph.AddVertex(incoming);
        graph.AddVertex(subA);
        graph.AddVertex(subB);
        graph.AddVertex(outgoing);

        graph.AddEdge(new StagingEdge(incoming, subA) { Kind = StagingEdgeKind.PlanNeed });
        graph.AddEdge(new StagingEdge(subA, subB) { Kind = StagingEdgeKind.Dependency, ConditionLabel = "8 refs" });
        graph.AddEdge(new StagingEdge(subB, subA, "#F59E0B") { Kind = StagingEdgeKind.Divergence, Reason = "Unmapped back-ref" });
        graph.AddEdge(new StagingEdge(subB, outgoing) { Kind = StagingEdgeKind.PlanNeed });

        var layout = StagingDagLayoutCalculator.CalculateLayout(graph, orientation: StagingLayoutOrientation.LeftToRight);

        Assert.Equal(4, layout.Slots.Count);
        Assert.True(layout.Slots[incoming].Layer < layout.Slots[subA].Layer);
        Assert.True(layout.Slots[subA].Layer < layout.Slots[subB].Layer);
        Assert.True(layout.Slots[subB].Layer < layout.Slots[outgoing].Layer);
    }

    [Fact]
    public void ArchStepVertex_AndStagingContextChips_ExposeExpectedBadgesAndToggleState()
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

        bool navigated = false;
        var fileGroup = new FileGroupVertex { FilePath = "src/Core/Auth.cs" };
        Assert.False(fileGroup.HasArchContextChips);
        fileGroup.SetArchContextChips(new[]
        {
            new ArchContextChipViewModel("step:validate", "sub:core", "▣ Core ▸ Validate Token", new RelayCommand(() => navigated = true))
        });

        Assert.True(fileGroup.HasArchContextChips);
        fileGroup.ArchContextChips[0].NavigateCommand!.Execute(null);
        Assert.True(navigated);
    }
}
