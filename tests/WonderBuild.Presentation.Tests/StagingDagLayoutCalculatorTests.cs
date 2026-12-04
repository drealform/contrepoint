using QuikGraph;
using WonderBuild.Presentation.Staging.Common;
using WonderBuild.Presentation.Staging.ViewModels.Graph;

namespace WonderBuild.Presentation.Tests;

public sealed class StagingDagLayoutCalculatorTests
{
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
