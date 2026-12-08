using QuikGraph;
using System;
using System.Collections.Generic;
using WonderBuild.Presentation.Staging.ViewModels.Graph;

namespace WonderBuild.Presentation.Staging.Common;

public readonly record struct VertexLayoutSlot(
    IStagingVertex Vertex,
    int Layer,
    int OrderInLayer,
    double X,
    double Y,
    double EstimatedWidth,
    double EstimatedHeight);

public sealed class StagingDagLayoutResult
{
    public IReadOnlyDictionary<IStagingVertex, VertexLayoutSlot> Slots { get; }
    public double TotalWidth { get; }
    public double TotalHeight { get; }

    public StagingDagLayoutResult(
        IReadOnlyDictionary<IStagingVertex, VertexLayoutSlot> slots,
        double totalWidth,
        double totalHeight)
    {
        Slots = slots ?? throw new ArgumentNullException(nameof(slots));
        TotalWidth = totalWidth;
        TotalHeight = totalHeight;
    }
}

/// <summary>The direction the graph grows in: layers stacked downwards, or laid out to the right.</summary>
public enum StagingLayoutOrientation
{
    TopDown,
    LeftToRight
}

/// <summary>
/// Pure .NET hierarchical Sugiyama-style DAG layout calculator for StagingGraph.
/// Enables non-WPF frontends (such as Godot 4.7) to lay out the architectural plan DAG
/// cleanly without depending on WPF GraphShape controls.
/// </summary>
public static class StagingDagLayoutCalculator
{
    public const double DefaultHorizontalGap = 72.0;
    public const double DefaultVerticalLayerGap = 60.0;
    public const double LeftToRightLayerGap = 80.0;
    public const double LeftToRightSiblingGap = 36.0;
    public const double CanvasPaddingX = 120.0;
    public const double CanvasPaddingY = 90.0;

    /// <summary>The orientation both front ends show the staging graph in: wide screens have more room across than down.</summary>
    public const StagingLayoutOrientation ViewOrientation = StagingLayoutOrientation.LeftToRight;

    /// <summary>
    /// Top-down: layers are rows and siblings sit side by side. Left-to-right is the same placement with the axes
    /// swapped: layers are columns and siblings are stacked.
    /// </summary>
    public static StagingDagLayoutResult CalculateLayout(
        StagingGraph? graph,
        Func<IStagingVertex, (double Width, double Height)>? sizeEstimator = null,
        StagingLayoutOrientation orientation = StagingLayoutOrientation.TopDown)
    {
        bool leftToRight = orientation == StagingLayoutOrientation.LeftToRight;
        double siblingGap = leftToRight ? LeftToRightSiblingGap : DefaultHorizontalGap;
        double layerGap = leftToRight ? LeftToRightLayerGap : DefaultVerticalLayerGap;
        double breadthPadding = leftToRight ? CanvasPaddingY : CanvasPaddingX;
        double depthPadding = leftToRight ? CanvasPaddingX : CanvasPaddingY;
        double minBreadth = leftToRight ? 900.0 : 1400.0;
        double minDepth = leftToRight ? 1400.0 : 900.0;

        var slots = new Dictionary<IStagingVertex, VertexLayoutSlot>();
        if (graph == null || graph.VertexCount == 0)
        {
            return new StagingDagLayoutResult(slots, 1200.0, 800.0);
        }

        var vertices = new List<IStagingVertex>(graph.VertexCount);
        foreach (var v in graph.Vertices)
        {
            if (v is not LoadingNodeVertex)
            {
                vertices.Add(v);
            }
        }

        if (vertices.Count == 0)
        {
            return new StagingDagLayoutResult(
                slots,
                SolarOrbitGeometryHelper.SolarCanvasWidth,
                SolarOrbitGeometryHelper.SolarCanvasHeight);
        }

        if (vertices.Count == 1 && vertices[0] is AskResponseVertex askVertex)
        {
            var (w, h) = EstimateVertexSize(askVertex, sizeEstimator);
            var singleSlot = new VertexLayoutSlot(
                askVertex,
                Layer: 0,
                OrderInLayer: 0,
                X: SolarOrbitGeometryHelper.SingleConsultationInitialX,
                Y: SolarOrbitGeometryHelper.SingleConsultationInitialY,
                EstimatedWidth: w,
                EstimatedHeight: h);
            slots[askVertex] = singleSlot;
            return new StagingDagLayoutResult(slots, Math.Max(1200.0, singleSlot.X + w + CanvasPaddingX), Math.Max(800.0, singleSlot.Y + h + CanvasPaddingY));
        }

        var layerMap = AssignLayers(graph, vertices);
        var forest = BuildForest(graph, vertices, layerMap);

        // Width = the extent across siblings, Height = the extent along the layers (swapped when left to right).
        var sizes = new Dictionary<IStagingVertex, (double Width, double Height)>(vertices.Count);
        foreach (var v in vertices)
        {
            var (w, h) = EstimateVertexSize(v, sizeEstimator);
            sizes[v] = leftToRight ? (h, w) : (w, h);
        }

        var rowOf = CompactLayers(vertices, layerMap, out int rowCount);
        var rowHeights = new double[rowCount];
        foreach (var v in vertices)
        {
            int row = rowOf[v];
            if (sizes[v].Height > rowHeights[row]) rowHeights[row] = sizes[v].Height;
        }

        var rowY = new double[rowCount];
        double currentY = depthPadding;
        for (int r = 0; r < rowCount; r++)
        {
            rowY[r] = currentY;
            currentY += rowHeights[r] + (r < rowCount - 1 ? layerGap : 0.0);
        }

        var subtreeWidths = new Dictionary<IStagingVertex, double>(vertices.Count);
        double forestWidth = 0.0;
        for (int i = 0; i < forest.Roots.Count; i++)
        {
            if (i > 0) forestWidth += siblingGap;
            forestWidth += MeasureSubtree(forest.Roots[i], forest.Children, sizes, subtreeWidths, siblingGap);
        }

        double totalWidth = Math.Max(minBreadth, forestWidth + (breadthPadding * 2.0));
        var xs = new Dictionary<IStagingVertex, double>(vertices.Count);
        double left = Math.Max(breadthPadding, (totalWidth - forestWidth) / 2.0);
        foreach (var root in forest.Roots)
        {
            PlaceSubtree(root, left, forest.Children, sizes, subtreeWidths, xs, siblingGap);
            left += subtreeWidths[root] + siblingGap;
        }

        var byRow = new List<IStagingVertex>[rowCount];
        for (int r = 0; r < rowCount; r++) byRow[r] = new List<IStagingVertex>();
        foreach (var v in vertices) byRow[rowOf[v]].Add(v);

        for (int r = 0; r < rowCount; r++)
        {
            var row = byRow[r];
            row.Sort((a, b) => xs[a].CompareTo(xs[b]));
            for (int i = 0; i < row.Count; i++)
            {
                var vertex = row[i];
                var (breadth, depth) = sizes[vertex];
                double across = Math.Round(xs[vertex], 1);
                double along = Math.Round(rowY[r], 1);
                slots[vertex] = new VertexLayoutSlot(
                    Vertex: vertex,
                    Layer: r,
                    OrderInLayer: i,
                    X: leftToRight ? along : across,
                    Y: leftToRight ? across : along,
                    EstimatedWidth: leftToRight ? depth : breadth,
                    EstimatedHeight: leftToRight ? breadth : depth);
            }
        }

        double totalHeight = Math.Max(minDepth, currentY + depthPadding);
        return leftToRight
            ? new StagingDagLayoutResult(slots, totalHeight, totalWidth)
            : new StagingDagLayoutResult(slots, totalWidth, totalHeight);
    }

    /// <summary>How much better the other orientation must fit before the layout switches to it, so it does not flip back and forth.</summary>
    public const double OrientationSwitchAdvantage = 1.2;

    /// <summary>
    /// Lays the graph out in <paramref name="current"/> orientation, unless the other one fits the viewport clearly
    /// better (a tall stack of single-change files reads better top-down, chains and dependencies left to right).
    /// A graph that already fits at full size keeps its orientation.
    /// </summary>
    public static (StagingDagLayoutResult Layout, StagingLayoutOrientation Orientation) CalculateAdaptiveLayout(
        StagingGraph? graph,
        Func<IStagingVertex, (double Width, double Height)>? sizeEstimator,
        double viewportWidth,
        double viewportHeight,
        StagingLayoutOrientation current)
    {
        var currentLayout = CalculateLayout(graph, sizeEstimator, current);
        if (viewportWidth <= 0.0 || viewportHeight <= 0.0 || currentLayout.Slots.Count < 2)
        {
            return (currentLayout, current);
        }

        double currentFit = CalculateFit(currentLayout, viewportWidth, viewportHeight);
        if (currentFit >= 1.0)
        {
            return (currentLayout, current);
        }

        var other = current == StagingLayoutOrientation.LeftToRight
            ? StagingLayoutOrientation.TopDown
            : StagingLayoutOrientation.LeftToRight;
        var otherLayout = CalculateLayout(graph, sizeEstimator, other);
        double otherFit = CalculateFit(otherLayout, viewportWidth, viewportHeight);

        return otherFit > currentFit * OrientationSwitchAdvantage ? (otherLayout, other) : (currentLayout, current);
    }

    /// <summary>The box around the placed cards (no canvas padding); empty when nothing is placed.</summary>
    public static (double Left, double Top, double Width, double Height) GetContentBounds(StagingDagLayoutResult layout)
    {
        ArgumentNullException.ThrowIfNull(layout);

        double left = double.MaxValue, top = double.MaxValue, right = double.MinValue, bottom = double.MinValue;
        foreach (var slot in layout.Slots.Values)
        {
            left = Math.Min(left, slot.X);
            top = Math.Min(top, slot.Y);
            right = Math.Max(right, slot.X + slot.EstimatedWidth);
            bottom = Math.Max(bottom, slot.Y + slot.EstimatedHeight);
        }

        return layout.Slots.Count == 0 ? (0.0, 0.0, 0.0, 0.0) : (left, top, right - left, bottom - top);
    }

    private static double CalculateFit(StagingDagLayoutResult layout, double viewportWidth, double viewportHeight)
    {
        var bounds = GetContentBounds(layout);
        if (bounds.Width <= 0.0 || bounds.Height <= 0.0) return 1.0;
        return Math.Min(1.0, Math.Min(viewportWidth / bounds.Width, viewportHeight / bounds.Height));
    }

    private const int MutationDescriptionCharsPerLine = 44;
    private const int MutationDescriptionMaxLines = 8;
    private const double MutationDescriptionLineHeight = 18.0;

    public static (double Width, double Height) DefaultEstimateSize(IStagingVertex vertex)
    {
        return vertex switch
        {
            AskResponseVertex => (680.0, 420.0),
            PlanGoalVertex => (460.0, 330.0),
            PlanTaskVertex => (340.0, 260.0),
            ChangeSetRootVertex => (500.0, 260.0),
            ChallengesHubVertex => (320.0, 140.0),
            ChallengeVertex => (320.0, 180.0),
            AlternativesHubVertex => (340.0, 150.0),
            AlternativeVertex => (360.0, 230.0),
            FileGroupVertex => (300.0, 96.0),
            MutationVertex m => EstimateMutationSize(m),
            IStagingLayoutHints hints => hints.DefaultLayoutSize,
            _ => (320.0, 160.0)
        };
    }

    private static (double Width, double Height) EstimateMutationSize(MutationVertex mutation)
    {
        int length = string.IsNullOrWhiteSpace(mutation.Description) ? 0 : mutation.Description.Length;
        int lines = Math.Min(MutationDescriptionMaxLines, (int)Math.Ceiling(length / (double)MutationDescriptionCharsPerLine));
        double descriptionHeight = MutationDescriptionLineHeight * lines;

        return mutation.ShowsDetail
            ? (390.0, (mutation.HasDisplayCode ? 330.0 : 210.0) + descriptionHeight)
            : (320.0, 76.0 + descriptionHeight);
    }

    private static (double Width, double Height) EstimateVertexSize(
        IStagingVertex vertex,
        Func<IStagingVertex, (double Width, double Height)>? customEstimator)
    {
        if (customEstimator != null)
        {
            var custom = customEstimator(vertex);
            if (custom.Width > 0 && custom.Height > 0)
            {
                return custom;
            }
        }

        return DefaultEstimateSize(vertex);
    }

    private static Dictionary<IStagingVertex, int> AssignLayers(
        StagingGraph graph,
        List<IStagingVertex> vertices)
    {
        var layers = new Dictionary<IStagingVertex, int>(vertices.Count);
        foreach (var v in vertices)
        {
            layers[v] = GetMinimumIntrinsicLayer(v);
        }

        int maxIterations = Math.Max(8, vertices.Count + 2);
        for (int iter = 0; iter < maxIterations; iter++)
        {
            bool changed = false;
            foreach (var edge in graph.Edges)
            {
                if (edge.Source is LoadingNodeVertex || edge.Target is LoadingNodeVertex ||
                    edge is StagingEdge { Kind: StagingEdgeKind.Divergence })
                {
                    continue;
                }

                if (!layers.TryGetValue(edge.Source, out int srcLayer) ||
                    !layers.TryGetValue(edge.Target, out int tgtLayer))
                {
                    continue;
                }

                int required = srcLayer + 1;
                if (required > tgtLayer && required <= vertices.Count + 4)
                {
                    layers[edge.Target] = required;
                    changed = true;
                }
            }

            if (!changed)
            {
                break;
            }
        }

        return layers;
    }

    private static int GetMinimumIntrinsicLayer(IStagingVertex vertex)
    {
        return vertex switch
        {
            PlanGoalVertex => 0,
            PlanTaskVertex => 1,
            ChangeSetRootVertex => 0,
            AskResponseVertex => 0,
            ChallengesHubVertex => 1,
            AlternativesHubVertex => 1,
            ChallengeVertex => 2,
            AlternativeVertex => 2,
            FileGroupVertex => 1,
            MutationVertex => 2,
            IStagingLayoutHints hints => hints.MinimumIntrinsicLayer,
            _ => 0
        };
    }

    /// <summary>The primary-parent forest: children in sibling order, and the roots side by side.</summary>
    private sealed record Forest(List<IStagingVertex> Roots, Dictionary<IStagingVertex, List<IStagingVertex>> Children);

    /// <summary>
    /// Each vertex's primary parent is the source of one in-edge, by kind (thread, structure, plan need, dependency),
    /// then by the source's insertion order. Among plan needs the nearest one (the source in the deepest layer) comes
    /// first, so a task sits right after the last task it waits for and a chain runs straight. Only edges going down
    /// a layer count, so the result is always a forest.
    /// </summary>
    private static Forest BuildForest(
        StagingGraph graph,
        List<IStagingVertex> vertices,
        Dictionary<IStagingVertex, int> layerMap)
    {
        var insertionOrder = new Dictionary<IStagingVertex, int>(vertices.Count);
        for (int i = 0; i < vertices.Count; i++) insertionOrder[vertices[i]] = i;

        var parents = new Dictionary<IStagingVertex, (IStagingVertex Source, int Priority, int Nearness, int Order)>(vertices.Count);
        foreach (var edge in graph.Edges)
        {
            if (!insertionOrder.TryGetValue(edge.Source, out int sourceOrder) || !insertionOrder.ContainsKey(edge.Target)) continue;
            if (layerMap[edge.Source] >= layerMap[edge.Target]) continue;

            int priority = GetParentEdgePriority(edge);

            // Lower is nearer. Only plan needs and Architecture hops are ranked by it; every other kind keeps the insertion order alone.
            int nearness = priority == PlanNeedParentPriority ? -layerMap[edge.Source] : 0;
            var candidate = (priority, nearness, sourceOrder);
            if (parents.TryGetValue(edge.Target, out var current) &&
                (current.Priority, current.Nearness, current.Order).CompareTo(candidate) <= 0)
            {
                continue;
            }

            parents[edge.Target] = (edge.Source, priority, nearness, sourceOrder);
        }

        var roots = new List<IStagingVertex>();
        var children = new Dictionary<IStagingVertex, List<IStagingVertex>>(vertices.Count);
        foreach (var v in vertices)
        {
            if (!parents.TryGetValue(v, out var parent))
            {
                roots.Add(v);
                continue;
            }

            if (!children.TryGetValue(parent.Source, out var list))
            {
                list = new List<IStagingVertex>();
                children[parent.Source] = list;
            }
            list.Add(v);
        }

        int SiblingOrder(IStagingVertex a, IStagingVertex b)
        {
            int priorityCmp = GetDomainTypePriority(a).CompareTo(GetDomainTypePriority(b));
            return priorityCmp != 0 ? priorityCmp : insertionOrder[a].CompareTo(insertionOrder[b]);
        }

        roots.Sort(SiblingOrder);
        foreach (var list in children.Values) list.Sort(SiblingOrder);

        return new Forest(roots, children);
    }

    private const int PlanNeedParentPriority = 2;

    private static int GetParentEdgePriority(Edge<IStagingVertex> edge) => edge is StagingEdge staging
        ? staging.Kind switch
        {
            StagingEdgeKind.FileThread => 0,
            StagingEdgeKind.Structure => 1,
            // An Architecture hop places its card as a plan need did before it had a kind of its own.
            StagingEdgeKind.PlanNeed or StagingEdgeKind.ArchHop => PlanNeedParentPriority,
            StagingEdgeKind.Divergence => 4,
            _ => 3
        }
        : 1;

    /// <summary>Maps the (possibly sparse) layers to consecutive rows.</summary>
    private static Dictionary<IStagingVertex, int> CompactLayers(
        List<IStagingVertex> vertices,
        Dictionary<IStagingVertex, int> layerMap,
        out int rowCount)
    {
        var distinct = new SortedSet<int>();
        foreach (var v in vertices) distinct.Add(layerMap[v]);

        var rowOfLayer = new Dictionary<int, int>(distinct.Count);
        foreach (int layer in distinct) rowOfLayer[layer] = rowOfLayer.Count;

        var rows = new Dictionary<IStagingVertex, int>(vertices.Count);
        foreach (var v in vertices) rows[v] = rowOfLayer[layerMap[v]];
        rowCount = distinct.Count;
        return rows;
    }

    private static double MeasureSubtree(
        IStagingVertex vertex,
        Dictionary<IStagingVertex, List<IStagingVertex>> children,
        Dictionary<IStagingVertex, (double Width, double Height)> sizes,
        Dictionary<IStagingVertex, double> subtreeWidths,
        double siblingGap)
    {
        double childrenWidth = 0.0;
        if (children.TryGetValue(vertex, out var list))
        {
            for (int i = 0; i < list.Count; i++)
            {
                if (i > 0) childrenWidth += siblingGap;
                childrenWidth += MeasureSubtree(list[i], children, sizes, subtreeWidths, siblingGap);
            }
        }

        double width = Math.Max(sizes[vertex].Width, childrenWidth);
        subtreeWidths[vertex] = width;
        return width;
    }

    /// <summary>Lays the children left to right in the subtree's interval and centres the vertex over them.</summary>
    private static void PlaceSubtree(
        IStagingVertex vertex,
        double left,
        Dictionary<IStagingVertex, List<IStagingVertex>> children,
        Dictionary<IStagingVertex, (double Width, double Height)> sizes,
        Dictionary<IStagingVertex, double> subtreeWidths,
        Dictionary<IStagingVertex, double> xs,
        double siblingGap)
    {
        double width = subtreeWidths[vertex];
        double ownWidth = sizes[vertex].Width;

        if (!children.TryGetValue(vertex, out var list) || list.Count == 0)
        {
            xs[vertex] = left + ((width - ownWidth) / 2.0);
            return;
        }

        double span = -siblingGap;
        foreach (var child in list) span += subtreeWidths[child] + siblingGap;

        double childLeft = left + ((width - span) / 2.0);
        double spanStart = childLeft;
        foreach (var child in list)
        {
            PlaceSubtree(child, childLeft, children, sizes, subtreeWidths, xs, siblingGap);
            childLeft += subtreeWidths[child] + siblingGap;
        }

        xs[vertex] = spanStart + (span / 2.0) - (ownWidth / 2.0);
    }

    private static int GetDomainTypePriority(IStagingVertex vertex)
    {
        return vertex switch
        {
            ChallengesHubVertex => 0,
            ChallengeVertex => 1,
            PlanGoalVertex => 2,
            ChangeSetRootVertex => 2,
            PlanTaskVertex => 3,
            FileGroupVertex => 3,
            MutationVertex => 4,
            AlternativesHubVertex => 5,
            AlternativeVertex => 6,
            IStagingLayoutHints hints => hints.DomainTypePriority,
            _ => 7
        };
    }
}
