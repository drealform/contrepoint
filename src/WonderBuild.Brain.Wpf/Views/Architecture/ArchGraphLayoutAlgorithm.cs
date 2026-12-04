using System;
using System.Collections.Generic;
using System.Linq;
using GraphShape.Algorithms.Layout;
using QuikGraph;
using WonderBuild.Presentation.Staging.Common;
using WonderBuild.Presentation.Staging.ViewModels.Graph;
using Point = GraphShape.Point;
using Size = GraphShape.Size;
using WonderBuild.Presentation.Architecture.Graph;

namespace WonderBuild.Brain.Wpf.Views;

/// <summary>
/// Spatial-memory layout algorithm for the Architecture DAG canvas.
/// Reads canonical unscaled top-left <c>(SavedX, SavedY)</c> coordinates from <see cref="IArchPositionedVertex"/>
/// and converts them into GraphShape center points (<c>+ width/2, + height/2</c>) with overlap removal disabled, shifted so
/// the content's top-left is the canvas origin (<see cref="ArchLayoutAlgorithmFactory.CanvasOrigin"/>).
/// Unpositioned nodes run <see cref="StagingDagLayoutCalculator"/> once (or spawn in a clean <c>New</c> column at
/// <c>ContentBounds.Right + 64px</c> when siblings are already pinned).
/// </summary>
public sealed class ArchGraphLayoutAlgorithm : LayoutAlgorithmBase<IStagingVertex, Edge<IStagingVertex>, StagingGraph>
{
    private const double NewColumnGap = 64.0;
    private const double NewColumnRowGap = 28.0;

    private readonly IDictionary<IStagingVertex, Size> _vertexSizes;
    private readonly Action<IReadOnlyDictionary<string, (double X, double Y)>>? _initialTopLeftComputed;
    private readonly Action<Point>? _canvasOriginComputed;

    public ArchGraphLayoutAlgorithm(
        StagingGraph visitedGraph,
        IDictionary<IStagingVertex, Point>? verticesPositions,
        IDictionary<IStagingVertex, Size> vertexSizes,
        Action<IReadOnlyDictionary<string, (double X, double Y)>>? initialTopLeftComputed = null,
        Action<Point>? canvasOriginComputed = null)
        : base(visitedGraph, verticesPositions)
    {
        _vertexSizes = vertexSizes ?? throw new ArgumentNullException(nameof(vertexSizes));
        _initialTopLeftComputed = initialTopLeftComputed;
        _canvasOriginComputed = canvasOriginComputed;
    }

    protected override void InternalCompute()
    {
        if (VisitedGraph == null || VisitedGraph.VertexCount == 0) return;

        var positioned = new List<IArchPositionedVertex>();
        var unpositioned = new List<IStagingVertex>();
        foreach (var v in VisitedGraph.Vertices)
        {
            if (v is IArchPositionedVertex arch && arch.SavedX.HasValue && arch.SavedY.HasValue)
            {
                positioned.Add(arch);
            }
            else
            {
                unpositioned.Add(v);
            }
        }

        var newlyComputedTopLeft = new Dictionary<string, (double X, double Y)>(StringComparer.OrdinalIgnoreCase);

        if (positioned.Count == 0)
        {
            // Laid out from the content's top-left: saved and canvas coordinates coincide.
            _canvasOriginComputed?.Invoke(new Point(0, 0));
            var layout = StagingDagLayoutCalculator.CalculateLayout(
                VisitedGraph,
                ResolveSize,
                StagingLayoutOrientation.LeftToRight);
            var bounds = StagingDagLayoutCalculator.GetContentBounds(layout);

            foreach (var slot in layout.Slots.Values)
            {
                double topLeftX = Math.Round(slot.X - bounds.Left, 1);
                double topLeftY = Math.Round(slot.Y - bounds.Top, 1);
                VerticesPositions[slot.Vertex] = new Point(
                    topLeftX + (slot.EstimatedWidth / 2.0),
                    topLeftY + (slot.EstimatedHeight / 2.0));

                if (slot.Vertex is IArchPositionedVertex archVertex)
                {
                    archVertex.SavedX = topLeftX;
                    archVertex.SavedY = topLeftY;
                    newlyComputedTopLeft[archVertex.NodeId] = (topLeftX, topLeftY);
                }
            }
        }
        else
        {
            double maxRight = 0.0;
            double minLeft = positioned.Min(a => a.SavedX!.Value);
            double minTop = positioned.Min(a => a.SavedY!.Value);
            // INVARIANT: canvas = saved - origin. GraphShape's canvas always spans its origin (edges have no position and
            // count as sitting at 0,0), so cards saved far from it would leave an empty band above or left of them.
            var origin = new Point(minLeft, minTop);

            foreach (var arch in positioned)
            {
                var (w, h) = ResolveSize(arch);
                double topLeftX = arch.SavedX!.Value;
                double topLeftY = arch.SavedY!.Value;
                VerticesPositions[arch] = new Point(topLeftX - origin.X + (w / 2.0), topLeftY - origin.Y + (h / 2.0));
                maxRight = Math.Max(maxRight, topLeftX + w);
            }

            _canvasOriginComputed?.Invoke(origin);
            double nextX = Math.Round(maxRight + NewColumnGap, 1);
            double nextY = Math.Round(minTop, 1);

            foreach (var v in unpositioned)
            {
                var (w, h) = ResolveSize(v);
                VerticesPositions[v] = new Point(nextX - origin.X + (w / 2.0), nextY - origin.Y + (h / 2.0));
                if (v is IArchPositionedVertex archVertex)
                {
                    archVertex.SavedX = nextX;
                    archVertex.SavedY = nextY;
                    newlyComputedTopLeft[archVertex.NodeId] = (nextX, nextY);
                }
                nextY += h + NewColumnRowGap;
            }
        }

        if (newlyComputedTopLeft.Count > 0)
        {
            _initialTopLeftComputed?.Invoke(newlyComputedTopLeft);
        }
    }

    private (double Width, double Height) ResolveSize(IStagingVertex vertex)
    {
        if (_vertexSizes.TryGetValue(vertex, out var size) && size.Width > 0 && size.Height > 0)
        {
            return (size.Width, size.Height);
        }

        return StagingDagLayoutCalculator.DefaultEstimateSize(vertex);
    }
}

/// <summary>
/// GraphShape layout factory for <see cref="ArchitectureTabView"/>. Keeps <see cref="NeedOverlapRemoval"/> false so
/// user-dragged cards never drift from their saved coordinates.
/// </summary>
public sealed class ArchLayoutAlgorithmFactory : ILayoutAlgorithmFactory<IStagingVertex, Edge<IStagingVertex>, StagingGraph>
{
    public const string ArchSpatialAlgorithmType = "ArchSpatial";

    private readonly StandardLayoutAlgorithmFactory<IStagingVertex, Edge<IStagingVertex>, StagingGraph> _standard = new();
    private readonly Action<IReadOnlyDictionary<string, (double X, double Y)>>? _initialTopLeftComputed;
    private readonly string[] _algorithmTypes;

    public ArchLayoutAlgorithmFactory(Action<IReadOnlyDictionary<string, (double X, double Y)>>? initialTopLeftComputed = null)
    {
        _initialTopLeftComputed = initialTopLeftComputed;
        _algorithmTypes = _standard.AlgorithmTypes.Append(ArchSpatialAlgorithmType).ToArray();
    }

    public IEnumerable<string> AlgorithmTypes => _algorithmTypes;

    /// <summary>The saved top-left the last layout drew at canvas (0,0): saved = canvas position + origin.</summary>
    public Point CanvasOrigin { get; private set; }

    public ILayoutAlgorithm<IStagingVertex, Edge<IStagingVertex>, StagingGraph> CreateAlgorithm(
        string algorithmType,
        ILayoutContext<IStagingVertex, Edge<IStagingVertex>, StagingGraph> context,
        ILayoutParameters parameters)
    {
        ArgumentNullException.ThrowIfNull(context);
        if (string.Equals(algorithmType, ArchSpatialAlgorithmType, StringComparison.Ordinal))
        {
            return new ArchGraphLayoutAlgorithm(
                context.Graph,
                context.Positions,
                context.Sizes ?? new Dictionary<IStagingVertex, Size>(),
                _initialTopLeftComputed,
                origin => CanvasOrigin = origin);
        }

        return _standard.CreateAlgorithm(algorithmType, context, parameters);
    }

    public ILayoutParameters CreateParameters(string algorithmType, ILayoutParameters parameters) =>
        string.Equals(algorithmType, ArchSpatialAlgorithmType, StringComparison.Ordinal)
            ? null!
            : _standard.CreateParameters(algorithmType, parameters);

    public bool IsValidAlgorithm(string algorithmType) =>
        string.Equals(algorithmType, ArchSpatialAlgorithmType, StringComparison.Ordinal) ||
        _standard.IsValidAlgorithm(algorithmType);

    public string GetAlgorithmType(ILayoutAlgorithm<IStagingVertex, Edge<IStagingVertex>, StagingGraph> algorithm) =>
        algorithm is ArchGraphLayoutAlgorithm ? ArchSpatialAlgorithmType : _standard.GetAlgorithmType(algorithm);

    public bool NeedEdgeRouting(string algorithmType) => false;

    public bool NeedOverlapRemoval(string algorithmType) => false;
}
