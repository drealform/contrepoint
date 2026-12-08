using QuikGraph;
using WonderBuild.Presentation.Staging.Common;
using WonderBuild.Presentation.Staging.ViewModels.Graph;
using static WonderBuild.Presentation.Tests.LayoutGraphBuilder;

namespace WonderBuild.Presentation.Tests;

/// <summary>Layout of file threads: a file's changes form a straight column below it; Dependency edges only push down.</summary>
public sealed class StagingDagLayoutFileThreadTests
{
    [Theory]
    [InlineData(0, 76.0)]
    [InlineData(44, 94.0)]
    [InlineData(45, 112.0)]
    [InlineData(100, 130.0)]
    [InlineData(5000, 220.0)] // at most 8 description lines
    public void A_compact_change_is_320_wide_and_grows_with_its_description(int descriptionLength, double height)
    {
        var change = new MutationVertex { Description = new string('x', descriptionLength) };

        Assert.False(change.ShowsDetail);
        Assert.Equal((320.0, height), StagingDagLayoutCalculator.DefaultEstimateSize(change));
    }

    [Fact]
    public void An_expanded_or_armed_change_is_estimated_wider_than_a_compact_one()
    {
        var expanded = new MutationVertex { Description = new string('x', 100) };
        expanded.ToggleDetailCommand.Execute(null);
        var armed = new MutationVertex { State = MutationState.Active };

        Assert.Equal(390.0, StagingDagLayoutCalculator.DefaultEstimateSize(expanded).Width);
        Assert.Equal(390.0, StagingDagLayoutCalculator.DefaultEstimateSize(armed).Width);
        Assert.True(StagingDagLayoutCalculator.DefaultEstimateSize(expanded).Height > 130.0);
    }

    [Fact]
    public void A_file_group_is_estimated_300_by_96()
    {
        Assert.Equal((300.0, 96.0), StagingDagLayoutCalculator.DefaultEstimateSize(new FileGroupVertex { FilePath = "A.cs" }));
    }

    [Fact]
    public void A_custom_size_estimator_is_honoured_and_falls_back_for_empty_sizes()
    {
        var (graph, root) = RootOnly();
        var change = Change("a1");
        var file = ThreadedFile(graph, root, "A.cs", change);

        var layout = StagingDagLayoutCalculator.CalculateLayout(graph, v => v is MutationVertex ? (500.0, 50.0) : (0.0, 0.0));

        Assert.Equal(500.0, layout.Slots[change].EstimatedWidth);
        Assert.Equal(50.0, layout.Slots[change].EstimatedHeight);
        Assert.Equal((300.0, 96.0), (layout.Slots[file].EstimatedWidth, layout.Slots[file].EstimatedHeight));
        Assert.Equal(CentreX(layout.Slots[file]), CentreX(layout.Slots[change]), Tolerance);
    }

    [Fact]
    public void A_graph_of_plain_edges_still_lays_out_as_structure()
    {
        var graph = new StagingGraph();
        var root = new ChangeSetRootVertex();
        var file = new FileGroupVertex { FilePath = "A.cs" };
        var a1 = Change("a1");
        var a2 = Change("a2");
        foreach (var v in new IStagingVertex[] { root, file, a1, a2 }) graph.AddVertex(v);
        graph.AddEdge(new Edge<IStagingVertex>(root, file));
        graph.AddEdge(new Edge<IStagingVertex>(file, a1));
        graph.AddEdge(new Edge<IStagingVertex>(a1, a2));

        var layout = StagingDagLayoutCalculator.CalculateLayout(graph);

        Assert.Equal(4, layout.Slots.Count);
        Assert.True(layout.Slots[root].Layer < layout.Slots[file].Layer);
        AssertStraightColumn(layout, StagingLayoutOrientation.TopDown, file, a1, a2);
        Assert.Equal(CentreX(layout.Slots[file]), CentreX(layout.Slots[root]), Tolerance);
    }

    [Fact]
    public void CalculateLayout_AssignsHierarchicalLayersWithoutOverlap()
    {
        var graph = new StagingGraph();
        var root = new ChangeSetRootVertex { ArchitecturalNotes = "Test Architecture" };
        var fileGroup = new FileGroupVertex { FilePath = "src/Test.cs" };
        var mutation1 = new MutationVertex { Id = "m1", TargetSymbol = "Foo", Action = MutationAction.ReplaceBlock };
        var mutation2 = new MutationVertex { Id = "m2", TargetSymbol = "Bar", Action = MutationAction.InsertBefore };

        graph.AddVertex(root);
        graph.AddVertex(fileGroup);
        graph.AddVertex(mutation1);
        graph.AddVertex(mutation2);

        graph.AddEdge(new Edge<IStagingVertex>(root, fileGroup));
        graph.AddEdge(new Edge<IStagingVertex>(fileGroup, mutation1));
        graph.AddEdge(new Edge<IStagingVertex>(fileGroup, mutation2));

        var layout = StagingDagLayoutCalculator.CalculateLayout(graph);

        Assert.Equal(4, layout.Slots.Count);
        var rootSlot = layout.Slots[root];
        var fgSlot = layout.Slots[fileGroup];
        var m1Slot = layout.Slots[mutation1];
        var m2Slot = layout.Slots[mutation2];

        Assert.True(rootSlot.Layer < fgSlot.Layer);
        Assert.True(fgSlot.Layer < m1Slot.Layer);
        Assert.Equal(m1Slot.Layer, m2Slot.Layer);
        Assert.True(rootSlot.Y < fgSlot.Y);
        Assert.True(fgSlot.Y < m1Slot.Y);
        Assert.NotEqual(m1Slot.X, m2Slot.X);
    }
}
