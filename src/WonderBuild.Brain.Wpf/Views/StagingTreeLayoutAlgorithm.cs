using System;
using System.Collections.Generic;
using System.Diagnostics;
using GraphShape.Algorithms.Layout;
using QuikGraph;
using WonderBuild.Presentation.Staging.Common;
using WonderBuild.Presentation.Staging.ViewModels.Graph;
using Point = GraphShape.Point;
using Size = GraphShape.Size;

namespace WonderBuild.Brain.Wpf.Views;

/// <summary>
/// Plain values a staging-tree layout runs with, read from <see cref="StagingLayoutAlgorithmFactory"/> on the UI thread.
/// </summary>
public readonly record struct StagingTreeLayoutOptions(
    StagingLayoutOrientation CurrentOrientation,
    bool AllowOrientationChange,
    double FitViewportWidth,
    double FitViewportHeight);

/// <summary>
/// Runs the shared <see cref="StagingDagLayoutCalculator"/> (also used by the Godot front end) inside GraphShape,
/// sized by the measured vertex controls. The calculator returns top-left corners; GraphShape positions are vertex
/// centres. The placed cards are shifted so their bounding box starts at (0,0): GraphShape's canvas always includes
/// its origin, so any offset would stay on screen as blank space. Loading (orbit) vertices are not placed by the
/// calculator and keep their current position.
/// </summary>
public sealed class StagingTreeLayoutAlgorithm : LayoutAlgorithmBase<IStagingVertex, Edge<IStagingVertex>, StagingGraph>
{
    private readonly IDictionary<IStagingVertex, Size> _vertexSizes;
    private readonly StagingTreeLayoutOptions _options;
    private readonly Action<StagingLayoutOrientation> _orientationChosen;
    private readonly Action<IReadOnlyDictionary<IStagingVertex, double>> _layerFarEdgesComputed;

    public StagingTreeLayoutAlgorithm(
        StagingGraph visitedGraph,
        IDictionary<IStagingVertex, Point>? verticesPositions,
        IDictionary<IStagingVertex, Size> vertexSizes,
        StagingTreeLayoutOptions options,
        Action<StagingLayoutOrientation> orientationChosen,
        Action<IReadOnlyDictionary<IStagingVertex, double>> layerFarEdgesComputed)
        : base(visitedGraph, verticesPositions)
    {
        _vertexSizes = vertexSizes ?? throw new ArgumentNullException(nameof(vertexSizes));
        _orientationChosen = orientationChosen ?? throw new ArgumentNullException(nameof(orientationChosen));
        _layerFarEdgesComputed = layerFarEdgesComputed ?? throw new ArgumentNullException(nameof(layerFarEdgesComputed));
        _options = options;
    }

    protected override void InternalCompute()
    {
        var (layout, orientation) = _options.AllowOrientationChange
            ? StagingDagLayoutCalculator.CalculateAdaptiveLayout(
                VisitedGraph,
                ResolveSize,
                _options.FitViewportWidth,
                _options.FitViewportHeight,
                _options.CurrentOrientation)
            : (StagingDagLayoutCalculator.CalculateLayout(VisitedGraph, ResolveSize, _options.CurrentOrientation), _options.CurrentOrientation);

        var bounds = StagingDagLayoutCalculator.GetContentBounds(layout);
        foreach (var slot in layout.Slots.Values)
        {
            VerticesPositions[slot.Vertex] = new Point(
                slot.X - bounds.Left + (slot.EstimatedWidth / 2.0),
                slot.Y - bounds.Top + (slot.EstimatedHeight / 2.0));
        }

        foreach (var vertex in VisitedGraph.Vertices)
        {
            if (VerticesPositions.ContainsKey(vertex))
            {
                continue;
            }

            if (vertex is not LoadingNodeVertex loadingNode)
            {
                throw new InvalidOperationException(
                    $"{nameof(StagingDagLayoutCalculator)} left vertex '{vertex.DisplayTitle}' ({vertex.GetType().Name}) without a position.");
            }

            VerticesPositions[vertex] = new Point(loadingNode.X, loadingNode.Y);
        }

        _orientationChosen(orientation);
        _layerFarEdgesComputed(ResolveLayerFarEdges(layout, orientation, bounds.Left, bounds.Top));
    }

    /// <summary>
    /// For each placed vertex, where its layer ends along the flow (the right edge of its column left to right, the
    /// bottom of its row top-down), in the shifted coordinates published above. Dependency edges turn only past it.
    /// </summary>
    private static Dictionary<IStagingVertex, double> ResolveLayerFarEdges(
        StagingDagLayoutResult layout,
        StagingLayoutOrientation orientation,
        double shiftX,
        double shiftY)
    {
        bool leftToRight = orientation == StagingLayoutOrientation.LeftToRight;
        var farEdgeOfLayer = new Dictionary<int, double>();
        foreach (var slot in layout.Slots.Values)
        {
            double farEdge = leftToRight ? slot.X - shiftX + slot.EstimatedWidth : slot.Y - shiftY + slot.EstimatedHeight;
            if (!farEdgeOfLayer.TryGetValue(slot.Layer, out double known) || farEdge > known)
            {
                farEdgeOfLayer[slot.Layer] = farEdge;
            }
        }

        var farEdges = new Dictionary<IStagingVertex, double>(layout.Slots.Count);
        foreach (var slot in layout.Slots.Values)
        {
            farEdges[slot.Vertex] = farEdgeOfLayer[slot.Layer];
        }

        return farEdges;
    }

    private (double Width, double Height) ResolveSize(IStagingVertex vertex)
    {
        if (_vertexSizes.TryGetValue(vertex, out var size))
        {
            return (size.Width, size.Height);
        }

        Trace.TraceWarning(
            $"{nameof(StagingTreeLayoutAlgorithm)}: no measured size for vertex '{vertex.DisplayTitle}'; using the calculator's estimate.");
        return StagingDagLayoutCalculator.DefaultEstimateSize(vertex);
    }
}
