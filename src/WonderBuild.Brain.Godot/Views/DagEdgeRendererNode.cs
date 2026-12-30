using System;
using System.Collections.Generic;
using Godot;
using QuikGraph;
using WonderBuild.Brain.Godot.Themes;
using WonderBuild.Brain.Godot.Views.Components;
using WonderBuild.Core.Configuration;
using WonderBuild.Presentation.Architecture;
using WonderBuild.Presentation.Common;
using WonderBuild.Presentation.Staging.Common;
using WonderBuild.Presentation.Staging.ViewModels.Graph;

namespace WonderBuild.Brain.Godot.Views;

/// <summary>
/// Zero-allocation custom 2D Bezier edge renderer. Each <see cref="StagingEdgeKind"/> has its own stroke:
/// dashed theme hairlines for structure, solid file-coloured threads, dependency arrows routed between cards by
/// <see cref="DependencyEdgeRouter"/> with a travelling pulse, and dashed plan-need arrows. Every edge is sampled
/// into a polyline when bound; hovering a dependency edge shows its reason. Hovering a card (<see cref="SetHoveredVertex"/>)
/// rings it and its direct neighbours, as the WPF graph's simple highlight does, and brightens the edges that join them.
/// </summary>
[GlobalClass]
public partial class DagEdgeRendererNode : Node2D
{
    private const float ArrowLength = 11.0f;
    private const float ArrowHalfWidth = 4.0f;
    private const float DashScale = 1.4f;

    // A parallel transition's double line: the line's width, and the canvas-coloured centre that hollows it.
    private const float ParallelEdgeWidth = 4.6f, ParallelHollowWidth = 1.6f;
    private const float HoverHitDistance = 7.0f;
    private const float HoverWidthBoost = 0.8f;
    private const int ReasonFontSize = 11;
    private const int EdgeLabelFontSize = 9;
    private const int BezierSteps = 24;
    private const float HaloOutset = 3.0f;
    private const int HaloWidth = 2;
    private const int NeighbourHaloWidth = 1;
    private const int BoltSampleCount = 9;

    private enum EdgeEnergyKind
    {
        None,
        DependencyOrb,
        LaneCurrent,
        PlanArc,
        PlanSurge
    }

    private static readonly StagingEdgeKind[] DrawOrder =
    {
        StagingEdgeKind.Structure,
        StagingEdgeKind.PlanNeed,
        StagingEdgeKind.ArchHop,
        StagingEdgeKind.FileThread,
        StagingEdgeKind.Dependency,
        StagingEdgeKind.Divergence
    };

    private readonly record struct EdgeStyle(
        Color Color,
        Color HoverColor,
        float Width,
        bool Dashed,
        bool HasArrow,
        bool HasSourceDot,
        EdgeEnergyKind Energy,
        float PulseOffset,
        int EnergySeed,
        string Reason,
        bool Hollow = false,
        bool TwoWay = false);

    /// <summary>
    /// A bound edge: <see cref="PathPoints"/> is the full sampled route (hit-test, pulse), <see cref="LinePoints"/>
    /// the same route ending at the arrowhead's base (stroke), <see cref="CumulativeLengths"/> the arc length at each point.
    /// </summary>
    private readonly record struct EdgeSegment(
        IStagingVertex Source,
        IStagingVertex Target,
        Vector2[] PathPoints,
        Vector2[] LinePoints,
        float[] CumulativeLengths,
        Vector2 ArrowDirection,
        Vector2 ReasonAnchor,
        EdgeStyle Style,
        StagingEdge? Edge = null);

    private readonly record struct EdgeLabelEntry(string Text, Vector2 Size, int FontSize);

    private readonly List<EdgeSegment> _segments = new(64);
    // Per segment: pre-truncated & measured transition label drawn on the edge ("on defeat", "planned"); empty Text for none.
    private readonly List<EdgeLabelEntry> _segmentLabels = new(64);
    private readonly Dictionary<IStagingVertex, Rect2> _vertexRects = new();
    private readonly HashSet<IStagingVertex> _hoverSources = new();
    private readonly HashSet<IStagingVertex> _hoverTargets = new();
    private readonly Dictionary<int, double> _layerFarEdges = new();
    private readonly Vector2[] _arrowPointsBuffer = new Vector2[3];
    private readonly Vector2[] _boltBuffer = new Vector2[BoltSampleCount];
    private readonly Vector2[] _secondaryBoltBuffer = new Vector2[BoltSampleCount];
    private readonly Vector2[] _sparkBranchBuffer = new Vector2[3];
    private float[] _dashPattern = { 4f, 3f };
    private Color _hoverColor = new(0.9f, 0.75f, 0.48f, 1.0f);
    private Color _glowColor = new(0.83f, 0.68f, 0.21f, 0.9f);
    private Color _reasonTextColor = new(0.83f, 0.83f, 0.83f, 1.0f);
    private StyleBoxFlat? _reasonPillStyle;
    private Font? _reasonFont;
    private float _pulsePhase;
    private float _elapsedTime;
    private int _animatedEdgeCount;
    private bool _visualEffectsEnabled = true;
    private bool _edgeEffectsEnabled = true;
    private bool _isLightTheme;
    // A monochrome theme (Aquinas) greys the edge colours other cues already separate (ArchThemeColors.ForTheme).
    private bool _isMonochromeTheme;
    private bool _positionalRouting;
    private int _hoveredIndex = -1;
    private IStagingVertex? _hoveredVertex;
    private Color _hoveredHaloColor = new(0.9f, 0.75f, 0.48f, 1.0f);
    private Color _sourceHaloColor = new(0.55f, 0.55f, 0.55f, 1.0f);
    private Color _targetHaloColor = new(0.75f, 0.75f, 0.75f, 1.0f);
    private int _haloCornerRadius = 4;
    private StyleBoxFlat? _haloStyle;

    public void ClearEdges()
    {
        _hoverPill?.HidePill();
        _segments.Clear();
        _segmentLabels.Clear();
        _vertexRects.Clear();
        _animatedEdgeCount = 0;
        _hoveredIndex = -1;
        _hoveredVertex = null;
        _hoverSources.Clear();
        _hoverTargets.Clear();
        ResetTransitions();
        QueueRedraw();
    }

    /// <summary>
    /// Highlights <paramref name="vertex"/> and its direct neighbours (null clears it). The hover survives a rebind, so
    /// it follows a card that is dragged or resized.
    /// </summary>
    public void SetHoveredVertex(IStagingVertex? vertex)
    {
        if (ReferenceEquals(vertex, _hoveredVertex)) return;
        _hoveredVertex = vertex;
        if (vertex != null) _haloStart = Now();
        RecomputeHoverNeighbours();
        QueueRedraw();
    }

    private void RecomputeHoverNeighbours()
    {
        _hoverSources.Clear();
        _hoverTargets.Clear();
        if (_hoveredVertex == null) return;

        foreach (var seg in _segments)
        {
            if (ReferenceEquals(seg.Target, _hoveredVertex) && !ReferenceEquals(seg.Source, _hoveredVertex))
            {
                _hoverSources.Add(seg.Source);
            }
            else if (ReferenceEquals(seg.Source, _hoveredVertex) && !ReferenceEquals(seg.Target, _hoveredVertex))
            {
                _hoverTargets.Add(seg.Target);
            }
        }

        // A vertex both upstream and downstream reads as upstream, as in GraphShape's simple highlight.
        _hoverTargets.ExceptWith(_hoverSources);
    }

    /// <param name="positionalRouting">
    /// Route every edge from where its two cards actually are (nearest sides, one curve) instead of by layout layer.
    /// The Architecture tab needs it: its cards sit at saved, user-dragged positions, so the layer-based dependency
    /// router (which turns past a layer's far edge) would send edges across the canvas and around in loops.
    /// </param>
    /// <param name="newScene">
    /// The graph was just mounted (a new view, level or re-map): its edges appear with the scene instead of drawing
    /// themselves on, and a re-map's new divergences flash.
    /// </param>
    public void BindGraphEdges(
        StagingGraph graph,
        IReadOnlyDictionary<IStagingVertex, VertexLayoutSlot> slots,
        CelestialThemeDescriptor palette,
        StagingLayoutOrientation orientation,
        bool positionalRouting = false,
        bool newScene = false)
    {
        _hoverPill?.HidePill();
        ArgumentNullException.ThrowIfNull(graph);
        _positionalRouting = positionalRouting;
        ArgumentNullException.ThrowIfNull(slots);
        ArgumentNullException.ThrowIfNull(palette);

        var brushes = StagingGraphBrushSet.Get(palette.Theme);
        bool useThemeColor = palette.Theme == CelestialGraphTheme.AquinasNaturalLaw;
        _isLightTheme = CelestialThemePalette.GetShellPalette(palette.Theme).IsLight;
        _isMonochromeTheme = ArchThemeColors.IsMonochrome(palette.Theme);
        _previousSegments.Clear();
        _previousSegments.AddRange(_segments);
        _segments.Clear();
        _segmentLabels.Clear();
        _vertexRects.Clear();
        _animatedEdgeCount = 0;
        _hoveredIndex = -1;
        _dashPattern = brushes.EdgeDashPattern;
        _hoverColor = brushes.Starlight;
        _hoveredHaloColor = brushes.AccentLight;
        _sourceHaloColor = brushes.TextMuted;
        _targetHaloColor = brushes.TextSecondary;
        _haloCornerRadius = brushes.NodeCornerRadius;
        _glowColor = GodotStyleFactory.WithAlpha(palette.EdgeGlowColorHex, 0.92f);
        _reasonTextColor = brushes.TextPrimary;
        _reasonFont = GodotFonts.GraphSemiBold;
        _reasonPillStyle ??= new StyleBoxFlat();
        _reasonPillStyle.BgColor = new Color(brushes.SurfaceBackground, 0.96f);
        _reasonPillStyle.SetBorderWidthAll(1);
        _reasonPillStyle.SetCornerRadiusAll(8);

        // Where each layer ends along the flow, so dependency routes turn only past its widest card.
        _layerFarEdges.Clear();
        foreach (var (vertex, slot) in slots)
        {
            _vertexRects[vertex] = new Rect2((float)slot.X, (float)slot.Y, (float)slot.EstimatedWidth, (float)slot.EstimatedHeight);
            double farEdge = orientation == StagingLayoutOrientation.LeftToRight
                ? slot.X + slot.EstimatedWidth
                : slot.Y + slot.EstimatedHeight;
            if (!_layerFarEdges.TryGetValue(slot.Layer, out double known) || farEdge > known)
            {
                _layerFarEdges[slot.Layer] = farEdge;
            }
        }

        int labelFontSize = GodotFontSizes.Size(EdgeLabelFontSize);
        foreach (var kind in DrawOrder)
        {
            foreach (var edge in graph.Edges)
            {
                // An implied or folded need keeps its segment: it is drawn only while a card it joins is hovered (_Draw).
                if (ResolveKind(edge) != kind || edge is StagingEdge { IsHidden: true, IsHoverOnlyNeed: false }) continue;
                if (!slots.TryGetValue(edge.Source, out var srcSlot) ||
                    !slots.TryGetValue(edge.Target, out var tgtSlot))
                {
                    continue;
                }

                var style = CreateStyle(edge as StagingEdge, kind, brushes, useThemeColor);
                _segments.Add(BuildSegment(edge.Source, edge.Target, ResolvePieces(kind, edge.Source, srcSlot, edge.Target, tgtSlot, orientation), style) with { Edge = edge as StagingEdge });
                if (edge is StagingEdge { Kind: StagingEdgeKind.Dependency, ConditionLabel.Length: > 0, IsLabelHidden: false } labelled)
                {
                    string raw = labelled.ConditionLabel;
                    // 34 characters (ArchLevel1Layout widens column gaps for this many).
                    string text = raw.Length > 34 ? string.Concat(raw.AsSpan(0, 33), "…") : raw;
                    var size = _reasonFont != null
                        ? _reasonFont.GetStringSize(text, HorizontalAlignment.Left, -1, labelFontSize)
                        : Vector2.Zero;
                    _segmentLabels.Add(new EdgeLabelEntry(text, size, labelFontSize));
                }
                else
                {
                    _segmentLabels.Add(new EdgeLabelEntry(string.Empty, Vector2.Zero, 0));
                }
            }
        }

        if (_hoveredVertex != null && !_vertexRects.ContainsKey(_hoveredVertex))
        {
            _hoveredVertex = null;
        }

        TrackEdgeTransitions(graph, newScene);
        RecomputeHoverNeighbours();
        QueueRedraw();
    }

    private static StagingEdgeKind ResolveKind(Edge<IStagingVertex> edge) =>
        edge is StagingEdge staging ? staging.Kind : StagingEdgeKind.Structure;

    /// <summary>An implied or folded need (<see cref="StagingEdge.IsHoverOnlyNeed"/>), shown while a card it joins is hovered: faint, thin and still.</summary>
    private static EdgeStyle FaintNeedStyle(Color accent, string reason, bool hasSourceDot) =>
        new(new Color(accent, 0.5f), new Color(accent.Lightened(0.2f), 0.75f), 1.2f,
            Dashed: false, HasArrow: true, HasSourceDot: hasSourceDot, EdgeEnergyKind.None, 0f, 0, reason);

    private EdgeStyle CreateStyle(StagingEdge? edge, StagingEdgeKind kind, StagingGraphBrushSet brushes, bool useThemeColor)
    {
        var accent = useThemeColor ? brushes.CelestialEdge : GodotStyleFactory.ParseHex(edge?.AccentColor);
        switch (kind)
        {
            case StagingEdgeKind.FileThread:
            {
                int seed = _animatedEdgeCount++;
                // The Manual lane's is dashed: the user walks it.
                return new EdgeStyle(new Color(accent, 0.9f), BrightenForHover(accent), 2.2f,
                    Dashed: edge is { IsManualThread: true }, HasArrow: false, HasSourceDot: false, EdgeEnergyKind.LaneCurrent, seed * 0.23f, seed, string.Empty);
            }
            case StagingEdgeKind.Dependency:
            {
                // An implied or folded need between changes (shown while a change it joins is pointed at) is faint and
                // still, as a plan task's; its reason still shows when the line is hovered.
                if (edge is { IsHoverOnlyNeed: true }) return FaintNeedStyle(accent, edge.Reason, hasSourceDot: true);
                int seed = _animatedEdgeCount++;
                bool dashed = edge is { IsErrorBranch: true };
                // A parallel transition: a wide line with a hollow centre, a double line no dashed edge looks like.
                bool hollow = edge is { IsParallel: true } && !dashed;
                // Two cards that use each other: an arrowhead at each end instead of the source dot.
                bool twoWay = edge is { IsTwoWay: true };
                return new EdgeStyle(new Color(accent, 0.95f), BrightenForHover(accent), hollow ? ParallelEdgeWidth : 2.0f,
                    Dashed: dashed, HasArrow: true, HasSourceDot: !twoWay, EdgeEnergyKind.DependencyOrb, seed * 0.17f, seed, edge?.Reason ?? string.Empty, hollow, twoWay);
            }
            case StagingEdgeKind.Divergence:
            {
                // Level 0 dependencies to avoid are a thin muted rose (a hint, ArchEdgeColors.Forbidden); other divergences amber.
                // A monochrome theme greys the amber (the dashes already mark it); the rose of a forbidden edge stays.
                var amber = GodotStyleFactory.ParseHex(ArchThemeColors.ForTheme(
                    edge is { IsForbidden: true } ? ArchEdgeColors.Forbidden : ArchEdgeColors.Divergence, lightTheme: false, _isMonochromeTheme));
                return new EdgeStyle(new Color(amber, edge is { IsForbidden: true } ? 0.85f : 1.0f), BrightenForHover(amber), edge is { IsForbidden: true } ? 1.8f : 2.3f,
                    Dashed: true, HasArrow: true, HasSourceDot: true, EdgeEnergyKind.None, 0f, 0, edge?.Reason ?? string.Empty);
            }
            case StagingEdgeKind.PlanNeed:
            {
                // Solid: a need is real, not a planned maybe. An implied or folded need (shown while a task it joins is
                // pointed at) is faint and still; a need into a settled task is dim and still.
                if (edge is { IsHoverOnlyNeed: true }) return FaintNeedStyle(accent, string.Empty, hasSourceDot: false);
                if (edge is { IsQuiet: true })
                {
                    return new EdgeStyle(new Color(accent, 0.45f), BrightenForHover(accent), 1.3f,
                        Dashed: false, HasArrow: true, HasSourceDot: false, EdgeEnergyKind.None, 0f, 0, string.Empty);
                }
                int seed = _animatedEdgeCount++;
                return new EdgeStyle(new Color(accent, 0.85f), BrightenForHover(accent), 1.4f,
                    Dashed: false, HasArrow: true, HasSourceDot: false, EdgeEnergyKind.PlanArc, seed * 0.29f, seed, string.Empty);
            }
            case StagingEdgeKind.ArchHop:
            {
                // The Architecture map's hop to another project or room: a dashed arrow (the legend's), with its arc.
                int seed = _animatedEdgeCount++;
                return new EdgeStyle(new Color(accent, 0.85f), BrightenForHover(accent), 1.6f,
                    Dashed: true, HasArrow: true, HasSourceDot: false, EdgeEnergyKind.PlanArc, seed * 0.29f, seed, string.Empty);
            }
            default:
            {
                bool isPlanLink = edge is { Source: PlanGoalVertex or PlanTaskVertex } or { Target: PlanTaskVertex };
                if (isPlanLink && edge is { IsQuiet: true })
                {
                    return new EdgeStyle(new Color(accent, 0.35f), BrightenForHover(accent), 1.1f,
                        Dashed: true, HasArrow: false, HasSourceDot: false, EdgeEnergyKind.None, 0f, 0, string.Empty);
                }
                if (isPlanLink)
                {
                    int seed = _animatedEdgeCount++;
                    return new EdgeStyle(new Color(accent, 0.62f), BrightenForHover(accent), 1.2f,
                        Dashed: true, HasArrow: false, HasSourceDot: false, EdgeEnergyKind.PlanSurge, seed * 0.31f, seed, string.Empty);
                }

                return new EdgeStyle(new Color(brushes.CelestialEdge, 0.45f), _hoverColor, 1.0f,
                    Dashed: true, HasArrow: false, HasSourceDot: false, EdgeEnergyKind.None, 0f, 0, string.Empty);
            }
        }
    }

    private static Color BrightenForHover(Color accent) => new(accent.Lightened(0.35f), 1.0f);

    private EdgeCubic[] ResolvePieces(
        StagingEdgeKind kind,
        IStagingVertex source,
        VertexLayoutSlot src,
        IStagingVertex target,
        VertexLayoutSlot tgt,
        StagingLayoutOrientation orientation)
    {
        if (_positionalRouting) return DependencyEdgeRouter.RoutePositional(ToRect(src), ToRect(tgt));

        // A plan need, hop or divergence is routed like a dependency: each joins cards that may be far apart, with other cards between.
        if (kind is StagingEdgeKind.Dependency or StagingEdgeKind.PlanNeed or StagingEdgeKind.ArchHop or StagingEdgeKind.Divergence)
        {
            return DependencyEdgeRouter.Route(
                ToRect(src),
                ToRect(tgt),
                orientation,
                Math.Abs(tgt.Layer - src.Layer) == 1,
                _layerFarEdges.TryGetValue(src.Layer, out double farEdge) ? farEdge : null);
        }

        return new[]
        {
            orientation == StagingLayoutOrientation.LeftToRight
                ? ResolveHorizontalAnchors(src, tgt)
                : ResolveVerticalAnchors(src, tgt)
        };
    }

    private static EdgeRect ToRect(VertexLayoutSlot slot) =>
        new(slot.X, slot.Y, slot.EstimatedWidth, slot.EstimatedHeight);

    private static EdgeCubic ResolveHorizontalAnchors(VertexLayoutSlot src, VertexLayoutSlot tgt)
    {
        double startX = src.X + src.EstimatedWidth;
        double startY = src.Y + (src.EstimatedHeight / 2.0);
        double endX = tgt.X;
        double endY = tgt.Y + (tgt.EstimatedHeight / 2.0);
        double midX = (startX + endX) * 0.5;
        return new EdgeCubic(startX, startY, midX, startY, midX, endY, endX, endY);
    }

    private static EdgeCubic ResolveVerticalAnchors(VertexLayoutSlot src, VertexLayoutSlot tgt)
    {
        double startX = src.X + (src.EstimatedWidth / 2.0);
        double startY = src.Y + src.EstimatedHeight;
        double endX = tgt.X + (tgt.EstimatedWidth / 2.0);
        double endY = tgt.Y;
        double midY = (startY + endY) * 0.5;
        return new EdgeCubic(startX, startY, startX, midY, endX, midY, endX, endY);
    }

    private static EdgeSegment BuildSegment(IStagingVertex source, IStagingVertex target, EdgeCubic[] pieces, EdgeStyle style)
    {
        if (pieces.Length == 0)
        {
            throw new InvalidOperationException("An edge route must have at least one piece.");
        }

        int pointCount = (pieces.Length * BezierSteps) + 1;
        var path = new Vector2[pointCount];
        var lengths = new float[pointCount];
        path[0] = ToPoints(pieces[0]).P0;
        int index = 1;
        foreach (var piece in pieces)
        {
            var (p0, p1, p2, p3) = ToPoints(piece);
            for (int s = 1; s <= BezierSteps; s++)
            {
                path[index] = EvaluateCubicBezier(p0, p1, p2, p3, s / (float)BezierSteps);
                lengths[index] = lengths[index - 1] + path[index - 1].DistanceTo(path[index]);
                index++;
            }
        }

        var arrowDirection = ResolveArrowDirection(pieces[^1]);
        var line = (Vector2[])path.Clone();
        if (style.HasArrow)
        {
            line[^1] = path[^1] - (arrowDirection * ArrowLength);
        }

        var (m0, m1, m2, m3) = ToPoints(pieces[pieces.Length / 2]);
        var reasonAnchor = EvaluateCubicBezier(m0, m1, m2, m3, 0.5f);
        return new EdgeSegment(source, target, path, line, lengths, arrowDirection, reasonAnchor, style);
    }

    private static (Vector2 P0, Vector2 P1, Vector2 P2, Vector2 P3) ToPoints(EdgeCubic piece) => (
        new Vector2((float)piece.StartX, (float)piece.StartY),
        new Vector2((float)piece.Control1X, (float)piece.Control1Y),
        new Vector2((float)piece.Control2X, (float)piece.Control2Y),
        new Vector2((float)piece.EndX, (float)piece.EndY));

    internal void ApplyVisualEffects(bool enabled)
    {
        _visualEffectsEnabled = enabled;
        if (!enabled)
        {
            _revealStarts.Clear();
            _fadingSegments.Clear();
            _flashStarts.Clear();
            _traceStart = double.NegativeInfinity;
        }
        QueueRedraw();
    }

    /// <summary>The moving dots and electricity along edges (the canvas menu's "Edge effects"); the lines stay either way.</summary>
    internal void ApplyEdgeEffects(bool enabled)
    {
        if (_edgeEffectsEnabled == enabled) return;
        _edgeEffectsEnabled = enabled;
        QueueRedraw();
    }

    public void AdvancePulse(float delta)
    {
        bool pulsing = _visualEffectsEnabled && _edgeEffectsEnabled && _animatedEdgeCount > 0;
        // A transition keeps the layer redrawing until it ends, with or without moving edges (ended ones are dropped here).
        bool transitioning = HasRunningTransitions(Now());
        if (!pulsing && !transitioning) return;
        if (pulsing)
        {
            _elapsedTime = (_elapsedTime + delta) % 10000.0f;
            _pulsePhase = (_pulsePhase + (delta * 0.55f)) % 1.0f;
        }
        QueueRedraw();
    }

    public void UpdateHover(Vector2 localPoint)
    {
        int hit = HitSegment(localPoint);
        if (hit != _hoveredIndex)
        {
            _hoveredIndex = hit;
            QueueRedraw();
        }
    }

    /// <summary>The Architecture id of the selectable edge drawn nearest <paramref name="localPoint"/>; null when none is close.</summary>
    public string? ArchEdgeIdAt(Vector2 localPoint)
    {
        int hit = HitSegment(localPoint, selectableOnly: true);
        return hit >= 0 ? _segments[hit].Edge?.ArchEdgeId : null;
    }

    private int HitSegment(Vector2 localPoint, bool selectableOnly = false)
    {
        int hit = -1;
        float bestDistance = HoverHitDistance;
        for (int i = 0; i < _segments.Count; i++)
        {
            if (selectableOnly && string.IsNullOrEmpty(_segments[i].Edge?.ArchEdgeId)) continue;
            if (!IsShown(_segments[i])) continue;
            var points = _segments[i].PathPoints;
            for (int p = 1; p < points.Length; p++)
            {
                float distance = DistanceToSegment(localPoint, points[p - 1], points[p]);
                if (distance <= bestDistance)
                {
                    bestDistance = distance;
                    hit = i;
                }
            }
        }
        return hit;
    }

    public void ClearHover()
    {
        _hoverPill?.HidePill();
        if (_hoveredIndex < 0) return;
        _hoveredIndex = -1;
        QueueRedraw();
    }

    private bool JoinsHoveredVertex(EdgeSegment seg) => _hoveredVertex != null &&
        (ReferenceEquals(seg.Source, _hoveredVertex) || ReferenceEquals(seg.Target, _hoveredVertex));

    /// <summary>Drawn now: always, except an implied or folded need, which shows only while a card it joins is hovered.</summary>
    private bool IsShown(EdgeSegment seg) => seg.Edge is not { IsHoverOnlyNeed: true } || JoinsHoveredVertex(seg);

    public override void _Draw()
    {
        double now = Now();
        DrawHoverHalos(now);
        NoteSelectedEdge(now);
        DrawFadingSegments(now);

        for (int i = 0; i < _segments.Count; i++)
        {
            var seg = _segments[i];
            if (!IsShown(seg)) continue;
            // The Architecture tab's selected edge stays lit like a hovered one. An implied need shows only while a
            // card it joins is hovered, and stays faint then (folded ones too).
            bool lit = i == _hoveredIndex || seg.Edge is { IsSelected: true } || (JoinsHoveredVertex(seg) && seg.Edge is not { IsHoverOnlyNeed: true });
            DrawDivergenceFlash(seg, now);
            DrawSegment(seg, lit, RevealProgress(seg, now));
            DrawSelectionTrace(seg, now);
        }

        // Transition labels stay on. The hovered edge shows its full reason pill instead, when it has one: a hand-over
        // between flows has no reason, so its label ("2 hand-overs · 1 back") stays while it is hovered.
        for (int i = 0; i < _segments.Count && i < _segmentLabels.Count; i++)
        {
            bool pillReplacesLabel = i == _hoveredIndex && _segments[i].Style.Reason.Length > 0;
            if (!pillReplacesLabel && _segmentLabels[i].Text.Length > 0) DrawEdgeLabel(_segments[i], i);
        }

        // The hovered edge's pill is drawn by the layer above the cards (EdgeHoverPillNode), so cards never hide it; it
        // follows the edge while it is hovered (a card dragged moves it).
        if (_hoveredIndex >= 0 && _hoveredIndex < _segments.Count) _hoverPill?.ShowPill(this, _segments[_hoveredIndex]);
        else _hoverPill?.HidePill();
    }

    private EdgeHoverPillNode? _hoverPill;

    /// <summary>
    /// Puts the hovered edge's pill on <paramref name="canvas"/> (the canvas holding this layer and the cards), after its
    /// children so far: above the cards, below the HUD, legend and dialogs drawn after the canvas. Once, at setup.
    /// </summary>
    internal void AttachHoverPill(Node2D canvas)
    {
        if (_hoverPill != null && GodotObject.IsInstanceValid(_hoverPill)) return;
        _hoverPill = new EdgeHoverPillNode();
        canvas.AddChild(_hoverPill);
    }

    /// <summary>
    /// The hovered edge's reason pill, on its own layer after the cards: the edge layer itself sits under the cards, so a
    /// pill it drew was hidden by any card it crossed.
    /// </summary>
    private sealed partial class EdgeHoverPillNode : Node2D
    {
        private DagEdgeRendererNode? _owner;
        private EdgeSegment _segment;
        private bool _shown;

        public void ShowPill(DagEdgeRendererNode owner, EdgeSegment segment)
        {
            _owner = owner;
            _segment = segment;
            _shown = true;
            QueueRedraw();
        }

        public void HidePill()
        {
            if (!_shown) return;
            _shown = false;
            _owner = null;
            _segment = default;
            QueueRedraw();
        }

        public override void _Draw()
        {
            if (_shown && _owner != null) _owner.DrawReasonPillOn(this, _segment);
        }
    }

    /// <summary>A small, quiet label centred on the edge's midpoint (smaller and dimmer than the hover pill).</summary>
    private void DrawEdgeLabel(EdgeSegment seg, int index)
    {
        if (_reasonFont == null || _reasonPillStyle == null) return;

        var entry = _segmentLabels[index];
        int fontSize = GodotFontSizes.Size(EdgeLabelFontSize);
        if (entry.FontSize != fontSize)
        {
            entry = new EdgeLabelEntry(entry.Text, _reasonFont.GetStringSize(entry.Text, HorizontalAlignment.Left, -1, fontSize), fontSize);
            _segmentLabels[index] = entry;
        }
        var pillSize = new Vector2(entry.Size.X + 10.0f, entry.Size.Y + 4.0f);
        var mid = seg.ReasonAnchor;
        var pillPos = new Vector2(mid.X - (pillSize.X * 0.5f), mid.Y - (pillSize.Y * 0.5f));

        _reasonPillStyle.BorderColor = new Color(seg.Style.Color, 0.55f);
        DrawStyleBox(_reasonPillStyle, new Rect2(pillPos, pillSize));
        var baseline = new Vector2(pillPos.X + 5.0f, pillPos.Y + 2.0f + _reasonFont.GetAscent(fontSize));
        DrawString(_reasonFont, baseline, entry.Text, HorizontalAlignment.Left, -1, fontSize, new Color(_reasonTextColor, 0.85f), oversampling: GodotFonts.GraphOversampling);
    }

    /// <summary>
    /// Rings just outside the hovered card and its neighbours: this layer sits under the cards, so only the outset shows.
    /// Colours follow the WPF vertex triggers: hovered AccentLight, sources TextMuted, targets TextSecondary.
    /// </summary>
    private void DrawHoverHalos(double now)
    {
        if (_hoveredVertex == null) return;

        // They fade in while they grow out from under the card (this layer is under the cards, so a ring starts hidden).
        float progress = HaloProgress(now);
        foreach (var source in _hoverSources)
        {
            DrawHalo(source, _sourceHaloColor, NeighbourHaloWidth, progress);
        }

        foreach (var target in _hoverTargets)
        {
            DrawHalo(target, _targetHaloColor, NeighbourHaloWidth, progress);
        }

        DrawHalo(_hoveredVertex, _hoveredHaloColor, HaloWidth, progress);
    }

    private void DrawHalo(IStagingVertex vertex, Color color, int width, float progress)
    {
        if (!_vertexRects.TryGetValue(vertex, out var rect)) return;

        float outset = HaloOutset * (0.3f + (0.7f * progress));
        _haloStyle ??= new StyleBoxFlat { DrawCenter = false, AntiAliasing = true };
        _haloStyle.BorderColor = new Color(color, color.A * progress);
        _haloStyle.SetBorderWidthAll(width);
        _haloStyle.SetCornerRadiusAll(_haloCornerRadius + (int)outset);
        DrawStyleBox(_haloStyle, rect.Grow(outset));
    }

    /// <param name="reveal">How far the edge has drawn itself on (1: whole, with its arrowhead and energy).</param>
    /// <param name="alpha">Its opacity while it fades out.</param>
    private void DrawSegment(EdgeSegment seg, bool isHovered, float reveal = 1.0f, float alpha = 1.0f)
    {
        var style = seg.Style;
        var color = isHovered ? style.HoverColor : style.Color;
        float thickness = isHovered ? style.Width + HoverWidthBoost : style.Width;
        bool whole = reveal >= 1.0f && alpha >= 1.0f;
        if (!whole)
        {
            // Drawing on: it fades in as it grows. The arrowhead, the source dot and the energy wait for the whole line.
            color = new Color(color, color.A * alpha * Math.Min(1.0f, 0.35f + reveal));
            if (reveal < 1.0f)
            {
                var partial = PartialRoute(seg, reveal);
                if (style.Dashed) DrawDashedPolyline(partial, color, thickness);
                else DrawPolyline(partial, color, thickness, true);
                return;
            }
        }

        if (style.Dashed)
        {
            DrawDashedPolyline(seg.LinePoints, color, thickness);
        }
        else
        {
            DrawPolyline(seg.LinePoints, color, thickness, true);
            if (style.Hollow) DrawPolyline(seg.LinePoints, new Color(WpfColors.CanvasBackground, alpha), ParallelHollowWidth, true);
        }

        if (style.HasSourceDot)
        {
            DrawCircle(seg.PathPoints[0], 3.0f, color.Lightened(0.25f));
        }

        if (style.HasArrow)
        {
            var tip = seg.PathPoints[^1];
            var arrowBase = seg.LinePoints[^1];
            var normal = new Vector2(-seg.ArrowDirection.Y, seg.ArrowDirection.X) * ArrowHalfWidth;
            _arrowPointsBuffer[0] = tip;
            _arrowPointsBuffer[1] = arrowBase + normal;
            _arrowPointsBuffer[2] = arrowBase - normal;
            DrawColoredPolygon(_arrowPointsBuffer, color);

            if (style.TwoWay && seg.PathPoints.Length > 1)
            {
                // The second arrowhead, at the source, pointing into it (the line runs under it).
                var start = seg.PathPoints[0];
                var into = (start - seg.PathPoints[Math.Min(3, seg.PathPoints.Length - 1)]).Normalized();
                var startBase = start - into * ArrowLength;
                var startNormal = new Vector2(-into.Y, into.X) * ArrowHalfWidth;
                _arrowPointsBuffer[0] = start;
                _arrowPointsBuffer[1] = startBase + startNormal;
                _arrowPointsBuffer[2] = startBase - startNormal;
                DrawColoredPolygon(_arrowPointsBuffer, color);
            }
        }

        if (whole && _visualEffectsEnabled && _edgeEffectsEnabled)
        {
            DrawEnergy(seg, color, isHovered);
        }
    }

    private void DrawEnergy(EdgeSegment seg, Color baseColor, bool isHovered)
    {
        switch (seg.Style.Energy)
        {
            case EdgeEnergyKind.DependencyOrb:
                DrawDependencyOrb(seg);
                break;
            case EdgeEnergyKind.LaneCurrent:
                DrawElectricBolt(seg, baseColor, isHovered, 0.36f, 0.22f, 28.0f, 92.0f, 3.6f, 0.95f, dualFilament: false);
                break;
            case EdgeEnergyKind.PlanArc:
                DrawElectricBolt(seg, baseColor, isHovered, 0.44f, 0.28f, 36.0f, 110.0f, 4.5f, 1.0f, dualFilament: true);
                break;
            case EdgeEnergyKind.PlanSurge:
                DrawElectricBolt(seg, baseColor, isHovered, 0.30f, 0.20f, 24.0f, 76.0f, 2.6f, 0.72f, dualFilament: false);
                break;
        }
    }

    private void DrawDependencyOrb(EdgeSegment seg)
    {
        float pulseT = (_pulsePhase + seg.Style.PulseOffset) % 1.0f;
        var pulsePos = SampleAtDistance(seg, pulseT * seg.CumulativeLengths[^1]);
        DrawCircle(pulsePos, 4.2f, new Color(_glowColor.R, _glowColor.G, _glowColor.B, 0.28f));
        DrawCircle(pulsePos, 2.2f, _glowColor.Lightened(0.3f));
    }

    private void DrawElectricBolt(
        EdgeSegment seg,
        Color accent,
        bool isHovered,
        float speed,
        float lengthFraction,
        float minLen,
        float maxLen,
        float amplitude,
        float intensityScale,
        bool dualFilament)
    {
        float totalLen = seg.CumulativeLengths[^1];
        if (totalLen < 12.0f) return;

        float phase = ((_elapsedTime * speed) + seg.Style.PulseOffset) % 1.0f;
        float fade = ComputeEdgeFade(phase);
        if (fade <= 0.01f) return;

        // A short edge (a jump card's stub) is shorter than the bolt's minimum: the bolt takes 60% of it, never more.
        float longest = Math.Min(maxLen, totalLen * 0.6f);
        float arcLen = longest <= minLen ? longest : Math.Clamp(totalLen * lengthFraction, minLen, longest);
        float head = phase * totalLen;
        float tail = Math.Max(0.0f, head - arcLen);
        float amp = isHovered ? amplitude * 1.35f : amplitude;
        float alpha = Math.Clamp(fade * intensityScale * (isHovered ? 1.2f : 1.0f), 0.0f, 1.0f);
        int step = (int)(_elapsedTime * (dualFilament ? 13.0f : 15.0f));
        int seed = seg.Style.EnergySeed;

        PopulateBoltBuffer(_boltBuffer, seg, tail, head, amp, step, seed, polarity: 1.0f);

        Color halo = new(accent.R, accent.G, accent.B, (_isLightTheme ? 0.28f : 0.34f) * alpha);
        Color filament = new(accent.Lightened(_isLightTheme ? 0.15f : 0.45f), 0.92f * alpha);
        Color core = _isLightTheme
            ? new Color(accent.Lightened(0.45f), 0.88f * alpha)
            : new Color(1.0f, 1.0f, 1.0f, 0.85f * alpha);

        DrawPolyline(_boltBuffer, halo, isHovered ? 5.6f : 4.4f, true);
        DrawPolyline(_boltBuffer, filament, isHovered ? 2.2f : 1.6f, true);
        DrawPolyline(_boltBuffer, core, 0.95f, true);
        DrawCircle(_boltBuffer[^1], isHovered ? 2.4f : 1.9f, core);

        if (!dualFilament) return;

        PopulateBoltBuffer(_secondaryBoltBuffer, seg, tail, head, amp * 0.85f, step + 3, seed + 19, polarity: -1.0f);
        DrawPolyline(_secondaryBoltBuffer, new Color(filament, 0.72f * alpha), 1.15f, true);
        DrawSparkBranch(seg, tail, head, amp, step, seed, filament, core, alpha);
    }

    private static void PopulateBoltBuffer(
        Vector2[] buffer,
        EdgeSegment seg,
        float tail,
        float head,
        float amplitude,
        int step,
        int seed,
        float polarity)
    {
        int last = buffer.Length - 1;
        for (int i = 0; i < buffer.Length; i++)
        {
            float u = i / (float)last;
            float dist = tail + ((head - tail) * u);
            var (point, normal) = SamplePointAndNormal(seg, dist);
            float taper = (float)Math.Sin(Math.PI * u);
            float jitter = SignedCrackle(seed, step, i) * amplitude * taper * polarity;
            buffer[i] = point + (normal * jitter);
        }
    }

    private void DrawSparkBranch(
        EdgeSegment seg,
        float tail,
        float head,
        float amplitude,
        int step,
        int seed,
        Color filament,
        Color core,
        float alpha)
    {
        if (Math.Abs(SignedCrackle(seed, step, 31)) < 0.42f) return;

        float midDist = (tail + head) * 0.5f;
        var (origin, normal) = SamplePointAndNormal(seg, midDist);
        var tangent = new Vector2(normal.Y, -normal.X);
        float sign = SignedCrackle(seed + 7, step, 43) >= 0.0f ? 1.0f : -1.0f;
        float reach = amplitude * 1.9f;

        _sparkBranchBuffer[0] = _boltBuffer[_boltBuffer.Length / 2];
        _sparkBranchBuffer[1] = origin + (normal * (reach * 0.55f * sign)) + (tangent * (reach * 0.35f));
        _sparkBranchBuffer[2] = origin + (normal * (reach * sign)) + (tangent * (reach * 0.85f));
        DrawPolyline(_sparkBranchBuffer, new Color(filament, 0.75f * alpha), 1.1f, true);
        DrawCircle(_sparkBranchBuffer[^1], 1.2f, new Color(core, 0.75f * alpha));
    }

    private static (Vector2 Point, Vector2 Normal) SamplePointAndNormal(EdgeSegment seg, float distance)
    {
        var points = seg.PathPoints;
        var lengths = seg.CumulativeLengths;
        for (int p = 1; p < points.Length; p++)
        {
            if (lengths[p] < distance) continue;
            float span = lengths[p] - lengths[p - 1];
            float t = span < 0.0001f ? 0.0f : (distance - lengths[p - 1]) / span;
            var point = points[p - 1].Lerp(points[p], t);
            var delta = points[p] - points[p - 1];
            var normal = delta.LengthSquared() < 0.0001f
                ? new Vector2(0.0f, 1.0f)
                : new Vector2(-delta.Y, delta.X).Normalized();
            return (point, normal);
        }

        return (points[^1], new Vector2(-seg.ArrowDirection.Y, seg.ArrowDirection.X));
    }

    private static float SignedCrackle(int seed, int step, int index)
    {
        uint h = unchecked((uint)((seed * 73856093) ^ (step * 19349663) ^ (index * 83492791)));
        h ^= h >> 16;
        h *= 0x7FEB352Du;
        h ^= h >> 15;
        h *= 0x846CA68Bu;
        h ^= h >> 16;
        return ((h & 0xFFFFu) / 32767.5f) - 1.0f;
    }

    private static float ComputeEdgeFade(float phase)
    {
        float fadeIn = Math.Clamp(phase / 0.14f, 0.0f, 1.0f);
        float fadeOut = Math.Clamp((1.0f - phase) / 0.16f, 0.0f, 1.0f);
        return Math.Min(fadeIn, fadeOut);
    }

    private static Vector2 SampleAtDistance(EdgeSegment seg, float distance)
    {
        var points = seg.PathPoints;
        var lengths = seg.CumulativeLengths;
        for (int p = 1; p < points.Length; p++)
        {
            if (lengths[p] < distance) continue;
            float span = lengths[p] - lengths[p - 1];
            float t = span < 0.0001f ? 0.0f : (distance - lengths[p - 1]) / span;
            return points[p - 1].Lerp(points[p], t);
        }

        return points[^1];
    }

    /// <summary>The hovered edge's reason pill, drawn on <paramref name="canvas"/> (the pill layer above the cards).</summary>
    private void DrawReasonPillOn(CanvasItem canvas, EdgeSegment seg)
    {
        var reason = seg.Style.Reason;
        if (string.IsNullOrEmpty(reason) || _reasonFont == null || _reasonPillStyle == null) return;

        int fontSize = GodotFontSizes.Size(ReasonFontSize);
        // Multi-line: a two-way edge lists each direction on its own line.
        var textSize = _reasonFont.GetMultilineStringSize(reason, HorizontalAlignment.Left, -1, fontSize);
        var pillSize = new Vector2(textSize.X + 16.0f, textSize.Y + 8.0f);
        var mid = seg.ReasonAnchor;
        var pillPos = new Vector2(mid.X - (pillSize.X * 0.5f), mid.Y - pillSize.Y - 8.0f);

        _reasonPillStyle.BorderColor = seg.Style.Color;
        canvas.DrawStyleBox(_reasonPillStyle, new Rect2(pillPos, pillSize));
        var baseline = new Vector2(pillPos.X + 8.0f, pillPos.Y + 4.0f + _reasonFont.GetAscent(fontSize));
        canvas.DrawMultilineString(_reasonFont, baseline, reason, HorizontalAlignment.Left, -1, fontSize, -1, _reasonTextColor, oversampling: GodotFonts.GraphOversampling);
    }

    private void DrawDashedPolyline(Vector2[] points, Color color, float thickness)
    {
        int patternIndex = 0;
        float remaining = _dashPattern[0] * DashScale;
        bool isOn = true;

        for (int p = 1; p < points.Length; p++)
        {
            var a = points[p - 1];
            var b = points[p];
            float length = a.DistanceTo(b);
            if (length < 0.0001f) continue;

            var dir = (b - a) / length;
            while (length > 0.0f)
            {
                float step = Math.Min(remaining, length);
                var next = a + (dir * step);
                if (isOn)
                {
                    DrawLine(a, next, color, thickness, true);
                }

                a = next;
                length -= step;
                remaining -= step;
                if (remaining <= 0.0001f)
                {
                    patternIndex = (patternIndex + 1) % _dashPattern.Length;
                    remaining = _dashPattern[patternIndex] * DashScale;
                    isOn = (patternIndex % 2) == 0;
                }
            }
        }
    }

    private static Vector2 ResolveArrowDirection(EdgeCubic lastPiece)
    {
        var (start, _, control2, end) = ToPoints(lastPiece);
        var tangent = end - control2;
        if (tangent.LengthSquared() < 0.001f)
        {
            tangent = end - start;
        }

        var dir = tangent.Normalized();
        return dir.LengthSquared() < 0.001f ? new Vector2(0, 1) : dir;
    }

    private static float DistanceToSegment(Vector2 point, Vector2 a, Vector2 b)
    {
        var ab = b - a;
        float lengthSquared = ab.LengthSquared();
        if (lengthSquared < 0.0001f) return point.DistanceTo(a);
        float t = Math.Clamp((point - a).Dot(ab) / lengthSquared, 0.0f, 1.0f);
        return point.DistanceTo(a + (ab * t));
    }

    private static Vector2 EvaluateCubicBezier(Vector2 p0, Vector2 p1, Vector2 p2, Vector2 p3, float t)
    {
        float u = 1.0f - t;
        float tt = t * t;
        float uu = u * u;
        float uuu = uu * u;
        float ttt = tt * t;

        return (uuu * p0)
             + (3.0f * uu * t * p1)
             + (3.0f * u * tt * p2)
             + (ttt * p3);
    }
}
