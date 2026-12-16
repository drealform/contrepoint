using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using GraphShape.Controls;
using System.Windows.Threading;
using QuikGraph;
using WonderBuild.Presentation.Architecture.Graph;
using WonderBuild.Presentation.Staging.Common;
using WonderBuild.Presentation.Staging.ViewModels.Graph;

namespace WonderBuild.Brain.Wpf.Views;

public sealed class StagingGraphLayout : GraphLayout<IStagingVertex, Edge<IStagingVertex>, StagingGraph>
{
    public const double SolarCanvasWidth = SolarOrbitGeometryHelper.SolarCanvasWidth;
    public const double SolarCanvasHeight = SolarOrbitGeometryHelper.SolarCanvasHeight;

    private static readonly DoubleCollection OrbitDashPattern = new() { 4.0, 5.0 };
    private static readonly DoubleCollection MoonDashPattern = new() { 2.0, 3.0 };
    private static readonly DoubleCollection RayDashPattern = new() { 5.0, 4.0 };
    private static readonly Dictionary<string, Pen> PenCache = new(StringComparer.OrdinalIgnoreCase);
    private static readonly Dictionary<string, Pen> MoonPenCache = new(StringComparer.OrdinalIgnoreCase);
    private static readonly Dictionary<string, Pen> RayPenCache = new(StringComparer.OrdinalIgnoreCase);
    private static readonly Dictionary<string, Pen> RayHaloPenCache = new(StringComparer.OrdinalIgnoreCase);
    private static readonly Dictionary<string, Pen> MoonEdgePenCache = new(StringComparer.OrdinalIgnoreCase);
    private static readonly Dictionary<string, Brush> PipBrushCache = new(StringComparer.OrdinalIgnoreCase);

    // Rebuilt on every render from Graph.Vertices (UI thread), so a vertex added or removed mid-orbit is never missed.
    private readonly Dictionary<string, LoadingNodeVertex> _loadingNodesById = new(StringComparer.Ordinal);
    private readonly HashSet<string> _drawnMoonParents = new(StringComparer.Ordinal);
    private readonly List<SolarRayTarget> _rayBuffer = new();

    // IsLoadingGraph is strictly true only when the planetary spinner nodes are active and no consultation node is mounted
    private bool IsLoadingGraph
    {
        get
        {
            if (Graph == null) return false;
            bool hasLoadingNode = false;
            foreach (var v in Graph.Vertices)
            {
                if (v is AskResponseVertex) return false;
                if (v is LoadingNodeVertex) hasLoadingNode = true;
            }
            return hasLoadingNode;
        }
    }

    public StagingGraphLayout()
    {
        // Set before XAML applies LayoutAlgorithmType, so the custom type is resolved by this factory.
        StagingLayoutFactory = new StagingLayoutAlgorithmFactory(OnLayoutOrientationChanged, OnLayerFarEdgesChanged);
        LayoutAlgorithmFactory = StagingLayoutFactory;
    }

    public static readonly DependencyProperty LayoutOrientationProperty = DependencyProperty.Register(
        nameof(LayoutOrientation),
        typeof(StagingLayoutOrientation),
        typeof(StagingGraphLayout),
        new PropertyMetadata(StagingDagLayoutCalculator.ViewOrientation));

    /// <summary>The orientation the graph is laid out in; the edge geometry binds to it.</summary>
    public StagingLayoutOrientation LayoutOrientation
    {
        get => (StagingLayoutOrientation)GetValue(LayoutOrientationProperty);
        private set => SetValue(LayoutOrientationProperty, value);
    }

    public static readonly DependencyProperty LayerFarEdgesProperty = DependencyProperty.Register(
        nameof(LayerFarEdges),
        typeof(IReadOnlyDictionary<IStagingVertex, double>),
        typeof(StagingGraphLayout),
        new PropertyMetadata(null));

    /// <summary>Where each vertex's layer ends along the flow, from the last layout; dependency edges bind to it.</summary>
    public IReadOnlyDictionary<IStagingVertex, double>? LayerFarEdges
    {
        get => (IReadOnlyDictionary<IStagingVertex, double>?)GetValue(LayerFarEdgesProperty);
        private set => SetValue(LayerFarEdgesProperty, value);
    }

    private void OnLayerFarEdgesChanged(IReadOnlyDictionary<IStagingVertex, double> farEdges)
    {
        if (Dispatcher.CheckAccess())
        {
            LayerFarEdges = farEdges;
        }
        else
        {
            Dispatcher.BeginInvoke(() => LayerFarEdges = farEdges);
        }
    }

    private void OnLayoutOrientationChanged(StagingLayoutOrientation orientation)
    {
        if (Dispatcher.CheckAccess())
        {
            LayoutOrientation = orientation;
        }
        else
        {
            Dispatcher.BeginInvoke(() => LayoutOrientation = orientation);
        }
    }

    // ---- A redraw of the same Architecture cards (ArchCardKey): no fades, no moves.
    // GraphShape keys its card controls by vertex, and every map redraw (a model, effort or scope change among others)
    // brings new vertices for the same cards: each card faded out and in again (its default Fade transitions), so the
    // whole map flickered. When the new graph has the same cards, this swap runs without transitions or move animation;
    // they are back for the next change.
    private (ITransition? Creation, ITransition? Destruction, bool Animate)? _animationsBeforeQuietSwap;

    protected override void OnPropertyChanged(DependencyPropertyChangedEventArgs e)
    {
        // Before the base call: that is where GraphShape's Graph callback drops the old cards and makes the new ones.
        if (e.Property == GraphProperty && e.OldValue is StagingGraph shown && e.NewValue is StagingGraph next &&
            ArchCardKey.SameCards(shown.Vertices, next.Vertices))
        {
            BeginQuietSwap();
        }
        base.OnPropertyChanged(e);
    }

    private void BeginQuietSwap()
    {
        _animationsBeforeQuietSwap ??= (CreationTransition, DestructionTransition, IsAnimationEnabled);
        CreationTransition = InstantTransition.Instance;
        DestructionTransition = InstantTransition.Instance;
        IsAnimationEnabled = false;
        // After the new cards are laid out and drawn (a later quiet swap just keeps them off until then).
        Dispatcher.BeginInvoke(DispatcherPriority.ContextIdle, new Action(EndQuietSwap));
    }

    private void EndQuietSwap()
    {
        if (_animationsBeforeQuietSwap is not { } before) return;
        _animationsBeforeQuietSwap = null;
        CreationTransition = before.Creation;
        DestructionTransition = before.Destruction;
        IsAnimationEnabled = before.Animate;
    }

    /// <summary>A card shown or removed at once.</summary>
    private sealed class InstantTransition : ITransition
    {
        public static readonly InstantTransition Instance = new();

        public void Run(IAnimationContext context, Control control, TimeSpan duration, Action<Control>? endMethod) =>
            endMethod?.Invoke(control);
    }

    /// <summary>The factory this layout resolves algorithms with; it carries the staging-tree orientation state.</summary>
    public StagingLayoutAlgorithmFactory StagingLayoutFactory { get; }

    /// <summary>
    /// A card was made for a vertex, before it is first drawn: the view starts its arrival effect here, so the card
    /// never shows at full opacity first.
    /// </summary>
    public event Action<IStagingVertex, VertexControl>? VertexControlCreated;

    // INVARIANT: GraphShape queues the graph's edge and vertex changes and replays them after a short delay (OnMutation),
    // removals first. It queues a removal each time the graph raises one while the control exists, and every addition,
    // so an element removed, re-added and removed again before the replay is removed twice, and one added and removed
    // meanwhile is still created. The overrides below make the replay idempotent: a control already gone is not removed
    // again (that threw KeyNotFoundException and crashed the Brain), and none is made for an edge the graph no longer
    // holds or one that already has its control (which would leave an orphan edge drawn).

    protected override void RemoveEdgeControl(Edge<IStagingVertex> edge)
    {
        if (edge == null || !EdgesControls.ContainsKey(edge)) return;
        base.RemoveEdgeControl(edge);
    }

    protected override void RemoveVertexControl(IStagingVertex vertex)
    {
        if (vertex == null || !VerticesControls.ContainsKey(vertex)) return;
        base.RemoveVertexControl(vertex);
    }

    protected override VertexControl CreateVertexControl(IStagingVertex vertex)
    {
        ArgumentNullException.ThrowIfNull(vertex);

        // Added twice in one burst (added, removed, added): the second addition gets the card the first one made.
        if (VerticesControls.TryGetValue(vertex, out var existing)) return existing;

        var created = base.CreateVertexControl(vertex);
        VertexControlCreated?.Invoke(vertex, created);
        if (Graph != null && !Graph.ContainsVertex(vertex))
        {
            // Removed before the replay reached it. The replay positions every card it adds (a missing one throws), so
            // the card is made and removed once the replay is done, unless the vertex is back in the graph by then.
            Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Background, () =>
            {
                if (Graph?.ContainsVertex(vertex) != true) RemoveVertexControl(vertex);
            });
        }

        return created;
    }

    protected override EdgeControl CreateEdgeControl(Edge<IStagingVertex> edge)
    {
        ArgumentNullException.ThrowIfNull(edge);

        if (EdgesControls.TryGetValue(edge, out var existing)) return existing;
        if (Graph != null && !Graph.ContainsEdge(edge))
        {
            // Removed before the replay reached it: nothing to draw, and nothing is registered for it.
            return new EdgeControl { Edge = edge, Visibility = Visibility.Collapsed };
        }

        VertexControl? sourceControl = null;
        VertexControl? targetControl = null;

        try
        {
            sourceControl = GetVertexControl(edge.Source);
        }
        catch (KeyNotFoundException) { }

        try
        {
            targetControl = GetVertexControl(edge.Target);
        }
        catch (KeyNotFoundException) { }

        if (sourceControl == null || targetControl == null)
        {
            var ghost = new EdgeControl
            {
                Edge = edge,
                Visibility = Visibility.Collapsed
            };
            if (sourceControl != null) ghost.SetValue(EdgeControl.SourceProperty, sourceControl);
            if (targetControl != null) ghost.SetValue(EdgeControl.TargetProperty, targetControl);
            return ghost;
        }

        return base.CreateEdgeControl(edge);
    }

    protected override Size MeasureOverride(Size constraint)
    {
        if (IsLoadingGraph)
        {
            foreach (UIElement child in InternalChildren)
            {
                if (child is EdgeControl ec)
                {
                    ec.Visibility = Visibility.Collapsed;
                }
                else
                {
                    child.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
                }
            }

            return new Size(SolarCanvasWidth, SolarCanvasHeight);
        }

        // Edges were collapsed with a local value while the graph loaded. Clearing it hands visibility back to the edge
        // style, whose IsHidden trigger hides the edges the view hides (Architecture divergences until their node is
        // selected); a local Visible would outrank that trigger for good. Edges still missing an endpoint stay collapsed.
        foreach (UIElement child in InternalChildren)
        {
            if (child is EdgeControl { Source: not null, Target: not null } ec &&
                ec.ReadLocalValue(VisibilityProperty) != DependencyProperty.UnsetValue)
            {
                ec.ClearValue(VisibilityProperty);
            }
        }

        return base.MeasureOverride(constraint);
    }

    protected override Size ArrangeOverride(Size arrangeSize)
    {
        if (IsLoadingGraph)
        {
            var finalSize = new Size(SolarCanvasWidth, SolarCanvasHeight);

            foreach (UIElement child in InternalChildren)
            {
                if (child is VertexControl vc)
                {
                    double x = GraphLayout.GetX(vc);
                    double y = GraphLayout.GetY(vc);
                    if (double.IsNaN(x)) x = Canvas.GetLeft(vc);
                    if (double.IsNaN(y)) y = Canvas.GetTop(vc);
                    if (double.IsNaN(x)) x = 0;
                    if (double.IsNaN(y)) y = 0;

                    vc.Arrange(new Rect(new Point(x, y), vc.DesiredSize));
                }
                else if (child is EdgeControl ec)
                {
                    ec.Visibility = Visibility.Collapsed;
                    ec.Arrange(new Rect(0, 0, 0, 0));
                }
                else
                {
                    child.Arrange(new Rect(new Point(0, 0), finalSize));
                }
            }

            return finalSize;
        }

        // Single Consultation Node Positioning Guard
        if (Graph != null && Graph.VertexCount == 1 && Graph.Vertices.OfType<AskResponseVertex>().FirstOrDefault() is { } askVertex)
        {
            try
            {
                var askControl = GetVertexControl(askVertex);
                if (askControl != null)
                {
                    double currentX = GraphLayout.GetX(askControl);
                    double currentY = GraphLayout.GetY(askControl);

                    // If coordinates are uninitialized or zero, anchor at default focal center (X: 400, Y: 100)
                    if (double.IsNaN(currentX) || double.IsNaN(currentY) || (currentX == 0 && currentY == 0))
                    {
                        const double initialX = SolarOrbitGeometryHelper.SingleConsultationInitialX;
                        const double initialY = SolarOrbitGeometryHelper.SingleConsultationInitialY;

                        GraphLayout.SetX(askControl, initialX);
                        GraphLayout.SetY(askControl, initialY);
                        Canvas.SetLeft(askControl, initialX);
                        Canvas.SetTop(askControl, initialY);
                    }
                }
            }
            catch (KeyNotFoundException) { }
        }

        return base.ArrangeOverride(arrangeSize);
    }

    protected override void OnRender(DrawingContext dc)
    {
        base.OnRender(dc);

        if (Graph == null || !IsLoadingGraph) return;

        // INVARIANT: OnRender runs every frame while the orbit animates: no LINQ or new collections below (AGENTS.md hot paths).
        LoadingNodeVertex? core = null;
        _loadingNodesById.Clear();
        foreach (var v in Graph.Vertices)
        {
            if (v is not LoadingNodeVertex node) continue;
            if (core == null && node.IsCenterCore) core = node;
            _loadingNodesById.TryAdd(node.Id, node);
        }

        if (core == null) return;

        double coreCenterX = core.X + (core.NodeSize / 2.0);
        double coreCenterY = core.Y + (core.NodeSize / 2.0);
        var centerPoint = new Point(coreCenterX, coreCenterY);

        // 1. Concentric planetary orbits around the Sun
        foreach (var v in Graph.Vertices)
        {
            if (v is LoadingNodeVertex { IsCenterCore: false, IsSubOrbiter: false } planet && planet.OrbitRadius > 0)
            {
                var pen = GetOrbitPen(planet.AccentColor);
                dc.DrawEllipse(null, pen, centerPoint, planet.OrbitRadius, planet.OrbitRadius * SolarOrbitGeometryHelper.OrbitVerticalScale);
            }
        }

        // 2. Satellite mini-orbits around host planets
        _drawnMoonParents.Clear();
        foreach (var v in Graph.Vertices)
        {
            if (v is LoadingNodeVertex { IsSubOrbiter: true } moon && !string.IsNullOrEmpty(moon.ParentSatelliteId))
            {
                if (_drawnMoonParents.Add(moon.ParentSatelliteId))
                {
                    if (_loadingNodesById.TryGetValue(moon.ParentSatelliteId, out var parent))
                    {
                        double planetCenterX = parent.X + (parent.NodeSize / 2.0);
                        double planetCenterY = parent.Y + (parent.NodeSize / 2.0);
                        var moonPen = GetMoonOrbitPen(parent.AccentColor);
                        dc.DrawEllipse(null, moonPen, new Point(planetCenterX, planetCenterY), moon.OrbitRadius, moon.OrbitRadius * SolarOrbitGeometryHelper.OrbitVerticalScale);
                    }
                }
            }
        }

        // 3. Radial gravitational tethers connecting host planets to their orbiting moons
        foreach (var v in Graph.Vertices)
        {
            if (v is LoadingNodeVertex { IsSubOrbiter: true } moon && !string.IsNullOrEmpty(moon.ParentSatelliteId))
            {
                if (!_loadingNodesById.TryGetValue(moon.ParentSatelliteId, out var parent)) continue;

                double parentCenterX = parent.X + (parent.NodeSize / 2.0);
                double parentCenterY = parent.Y + (parent.NodeSize / 2.0);
                double moonCenterX = moon.X + (moon.NodeSize / 2.0);
                double moonCenterY = moon.Y + (moon.NodeSize / 2.0);

                if (SolarOrbitGeometryHelper.TryCalculatePerimeterTether(
                        parentCenterX,
                        parentCenterY,
                        parent.NodeSize / 2.0,
                        moonCenterX,
                        moonCenterY,
                        moon.NodeSize / 2.0,
                        out var seg))
                {
                    var pStart = new Point(seg.StartX, seg.StartY);
                    var pEnd = new Point(seg.EndX, seg.EndY);

                    var tetherPen = GetMoonEdgePen(moon.AccentColor);
                    dc.DrawLine(tetherPen, pStart, pEnd);

                    var moonPipBrush = GetPipBrush(moon.AccentColor);
                    dc.DrawEllipse(moonPipBrush, null, pEnd, 1.5, 1.5);
                }
            }
        }

        // 4. Dynamic solar rays connecting the Sun to targeted planets
        if (Graph.ActiveRays is { Count: > 0 })
        {
            _rayBuffer.Clear();
            lock (Graph.ActiveRays)
            {
                _rayBuffer.AddRange(Graph.ActiveRays);
            }

            foreach (var ray in _rayBuffer)
            {
                if (ray.PlanetId == null || !_loadingNodesById.TryGetValue(ray.PlanetId, out var targetPlanet)) continue;

                double targetCenterX = targetPlanet.X + (targetPlanet.NodeSize / 2.0);
                double targetCenterY = targetPlanet.Y + (targetPlanet.NodeSize / 2.0);

                if (SolarOrbitGeometryHelper.TryCalculatePerimeterTether(
                        coreCenterX,
                        coreCenterY,
                        core.NodeSize / 2.0,
                        targetCenterX,
                        targetCenterY,
                        targetPlanet.NodeSize / 2.0,
                        out var seg))
                {
                    var startPoint = new Point(seg.StartX, seg.StartY);
                    var endPoint = new Point(seg.EndX, seg.EndY);

                    string colorHex = ray.RayColor ?? "#4EC9B0";

                    var haloPen = GetRayHaloPen(colorHex);
                    dc.DrawLine(haloPen, startPoint, endPoint);

                    var rayPen = GetRayPen(colorHex);
                    dc.DrawLine(rayPen, startPoint, endPoint);

                    var pipBrush = GetPipBrush(colorHex);
                    dc.DrawEllipse(pipBrush, null, startPoint, 2.0, 2.0);
                    dc.DrawEllipse(pipBrush, null, endPoint, 2.5, 2.5);
                }
            }
        }
    }

    private static Pen GetOrbitPen(string accentColorHex)
    {
        if (PenCache.TryGetValue(accentColorHex, out var cachedPen)) return cachedPen;

        Color color = Color.FromArgb(0x35, 0x4E, 0xC9, 0xB0);
        if (!string.IsNullOrWhiteSpace(accentColorHex) && accentColorHex.StartsWith('#'))
        {
            try
            {
                var parsed = (Color)ColorConverter.ConvertFromString(accentColorHex);
                color = Color.FromArgb(0x38, parsed.R, parsed.G, parsed.B);
            }
            catch { }
        }

        var brush = new SolidColorBrush(color);
        brush.Freeze();
        var pen = new Pen(brush, 1.2) { DashStyle = new DashStyle(OrbitDashPattern, 0) };
        pen.Freeze();
        PenCache[accentColorHex] = pen;
        return pen;
    }

    private static Pen GetMoonOrbitPen(string accentColorHex)
    {
        if (MoonPenCache.TryGetValue(accentColorHex, out var cachedPen)) return cachedPen;

        Color color = Color.FromArgb(0x28, 0x94, 0xA3, 0xB8);
        if (!string.IsNullOrWhiteSpace(accentColorHex) && accentColorHex.StartsWith('#'))
        {
            try
            {
                var parsed = (Color)ColorConverter.ConvertFromString(accentColorHex);
                color = Color.FromArgb(0x25, parsed.R, parsed.G, parsed.B);
            }
            catch { }
        }

        var brush = new SolidColorBrush(color);
        brush.Freeze();
        var pen = new Pen(brush, 0.9) { DashStyle = new DashStyle(MoonDashPattern, 0) };
        pen.Freeze();
        MoonPenCache[accentColorHex] = pen;
        return pen;
    }

    private static Pen GetRayPen(string rayColorHex)
    {
        if (RayPenCache.TryGetValue(rayColorHex, out var cachedPen)) return cachedPen;

        Color color = Color.FromArgb(0xC0, 0x4E, 0xC9, 0xB0);
        if (!string.IsNullOrWhiteSpace(rayColorHex) && rayColorHex.StartsWith('#'))
        {
            try
            {
                var parsed = (Color)ColorConverter.ConvertFromString(rayColorHex);
                color = Color.FromArgb(0xD0, parsed.R, parsed.G, parsed.B);
            }
            catch { }
        }

        var brush = new SolidColorBrush(color);
        brush.Freeze();
        var pen = new Pen(brush, 1.3) { DashStyle = new DashStyle(RayDashPattern, 0) };
        pen.Freeze();
        RayPenCache[rayColorHex] = pen;
        return pen;
    }

    private static Pen GetRayHaloPen(string rayColorHex)
    {
        if (RayHaloPenCache.TryGetValue(rayColorHex, out var cachedPen)) return cachedPen;

        Color color = Color.FromArgb(0x22, 0x4E, 0xC9, 0xB0);
        if (!string.IsNullOrWhiteSpace(rayColorHex) && rayColorHex.StartsWith('#'))
        {
            try
            {
                var parsed = (Color)ColorConverter.ConvertFromString(rayColorHex);
                color = Color.FromArgb(0x28, parsed.R, parsed.G, parsed.B);
            }
            catch { }
        }

        var brush = new SolidColorBrush(color);
        brush.Freeze();
        var pen = new Pen(brush, 3.2);
        pen.Freeze();
        RayHaloPenCache[rayColorHex] = pen;
        return pen;
    }

    private static Pen GetMoonEdgePen(string accentColorHex)
    {
        if (MoonEdgePenCache.TryGetValue(accentColorHex, out var cachedPen)) return cachedPen;

        Color color = Color.FromArgb(0x55, 0x4E, 0xC9, 0xB0);
        if (!string.IsNullOrWhiteSpace(accentColorHex) && accentColorHex.StartsWith('#'))
        {
            try
            {
                var parsed = (Color)ColorConverter.ConvertFromString(accentColorHex);
                color = Color.FromArgb(0x60, parsed.R, parsed.G, parsed.B);
            }
            catch { }
        }

        var brush = new SolidColorBrush(color);
        brush.Freeze();
        var pen = new Pen(brush, 0.9) { DashStyle = new DashStyle(MoonDashPattern, 0) };
        pen.Freeze();
        MoonEdgePenCache[accentColorHex] = pen;
        return pen;
    }

    private static Brush GetPipBrush(string colorHex)
    {
        if (PipBrushCache.TryGetValue(colorHex, out var cachedBrush)) return cachedBrush;

        Color color = Color.FromArgb(0xD0, 0x4E, 0xC9, 0xB0);
        if (!string.IsNullOrWhiteSpace(colorHex) && colorHex.StartsWith('#'))
        {
            try
            {
                var parsed = (Color)ColorConverter.ConvertFromString(colorHex);
                color = Color.FromArgb(0xE0, parsed.R, parsed.G, parsed.B);
            }
            catch { }
        }

        var brush = new SolidColorBrush(color);
        brush.Freeze();
        PipBrushCache[colorHex] = brush;
        return brush;
    }
}
