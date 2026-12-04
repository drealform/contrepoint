using WonderBuild.Presentation.Staging.Common;
using WonderBuild.Presentation.Staging.ViewModels.Graph;

namespace WonderBuild.Presentation.Tests;

/// <summary>Shared graph builders and axis selectors for the StagingDagLayout* tests. "Across" is the axis a layer is spread over; "along" is the layer axis.</summary>
internal static class LayoutGraphBuilder
{
    public const double Tolerance = 0.11; // slots are rounded to one decimal

    public static double CentreX(VertexLayoutSlot slot) => slot.X + (slot.EstimatedWidth / 2.0);

    public static double CentreY(VertexLayoutSlot slot) => slot.Y + (slot.EstimatedHeight / 2.0);

    /// <summary>Centre on the across axis: X when top-down, Y when left-to-right.</summary>
    public static double CentreAcross(VertexLayoutSlot slot, StagingLayoutOrientation orientation) =>
        orientation == StagingLayoutOrientation.LeftToRight ? CentreY(slot) : CentreX(slot);

    public static double AcrossStart(VertexLayoutSlot slot, StagingLayoutOrientation orientation) =>
        orientation == StagingLayoutOrientation.LeftToRight ? slot.Y : slot.X;

    public static double AcrossEnd(VertexLayoutSlot slot, StagingLayoutOrientation orientation) =>
        orientation == StagingLayoutOrientation.LeftToRight ? slot.Y + slot.EstimatedHeight : slot.X + slot.EstimatedWidth;

    public static double AlongStart(VertexLayoutSlot slot, StagingLayoutOrientation orientation) =>
        orientation == StagingLayoutOrientation.LeftToRight ? slot.X : slot.Y;

    public static double AlongEnd(VertexLayoutSlot slot, StagingLayoutOrientation orientation) =>
        orientation == StagingLayoutOrientation.LeftToRight ? slot.X + slot.EstimatedWidth : slot.Y + slot.EstimatedHeight;

    public static FileGroupVertex ThreadedFile(StagingGraph graph, IStagingVertex parent, string path, params MutationVertex[] changes)
    {
        var file = new FileGroupVertex { FilePath = path };
        graph.AddVertex(file);
        graph.AddEdge(new StagingEdge(parent, file));
        IStagingVertex previous = file;
        foreach (var change in changes)
        {
            file.Mutations.Add(change);
            graph.AddVertex(change);
            graph.AddEdge(new StagingEdge(previous, change, file.ThreadColorHex) { Kind = StagingEdgeKind.FileThread });
            previous = change;
        }
        return file;
    }

    public static MutationVertex Change(string id) =>
        new() { Id = id, TargetSymbol = id, Action = MutationAction.ReplaceBlock, Description = $"Change {id}" };

    public static (StagingGraph Graph, ChangeSetRootVertex Root) RootOnly()
    {
        var graph = new StagingGraph();
        var root = new ChangeSetRootVertex();
        graph.AddVertex(root);
        return (graph, root);
    }

    /// <summary>A file's changes share its across-axis centre and each lies on a later layer and further along than the one before.</summary>
    public static void AssertStraightColumn(StagingDagLayoutResult layout, StagingLayoutOrientation orientation, FileGroupVertex file, params MutationVertex[] changes)
    {
        double fileCentre = CentreAcross(layout.Slots[file], orientation);
        int previousLayer = layout.Slots[file].Layer;
        double previousAlong = AlongStart(layout.Slots[file], orientation);
        foreach (var change in changes)
        {
            var slot = layout.Slots[change];
            Assert.Equal(fileCentre, CentreAcross(slot, orientation), Tolerance);
            Assert.True(slot.Layer > previousLayer, $"{change.Id} is not on a later layer than the change before it.");
            Assert.True(AlongStart(slot, orientation) > previousAlong, $"{change.Id} is not further along than the card before it.");
            previousLayer = slot.Layer;
            previousAlong = AlongStart(slot, orientation);
        }
    }
}
