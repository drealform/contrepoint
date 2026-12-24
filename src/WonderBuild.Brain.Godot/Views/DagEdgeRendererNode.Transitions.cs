using System;
using System.Collections.Generic;
using Godot;
using WonderBuild.Presentation.Staging.ViewModels.Graph;

namespace WonderBuild.Brain.Godot.Views;

/// <summary>
/// Short transitions on the edge layer, each timed by the clock and drawn by <see cref="_Draw"/> (no Tween objects):
/// an edge shown again in the same scene (a busy card's hidden link, a flow's unmapped call, the "All" links) draws
/// itself from source to target, and one hidden again fades out; a divergence a re-map brought in flashes twice; a
/// newly selected edge sends a streak of light along its route; the hovered card's halos fade and grow in. All of them are
/// off with the visual effects. The edge effects switch (the endless dots and bolts) leaves them on: each plays once,
/// in answer to something the user did or a re-map.
/// </summary>
public partial class DagEdgeRendererNode
{
    private const float RevealSeconds = 0.18f;
    private const float HideFadeSeconds = 0.12f;
    private const float FlashSeconds = 0.9f;
    // The selection sweep: its travel time grows with the route (a long link is not crossed in a blink), then its wake
    // and the ring at the target fade.
    private const float TraceMinTravelSeconds = 0.45f, TraceMaxTravelSeconds = 1.1f, TracePixelsPerSecond = 1600f;
    private const float TraceFadeSeconds = 0.3f;
    private const int TraceStreakSamples = 14;
    private const float HaloFadeSeconds = 0.12f;
    private const float FlashExtraWidth = 5.0f;

    // An edge's identity across rebinds: its Architecture id when it has one (a re-map builds new edge objects), else the edge.
    private HashSet<object> _boundKeys = new();
    private HashSet<object> _nextBoundKeys = new();
    private readonly List<EdgeSegment> _previousSegments = new(64);
    private readonly Dictionary<object, double> _revealStarts = new();
    private readonly List<(EdgeSegment Segment, double Start)> _fadingSegments = new();
    private readonly Dictionary<object, double> _flashStarts = new();
    private readonly List<object> _expiredKeys = new();
    // The last scene's Architecture edge ids and divergence ids: a new scene sharing most of its edges is a re-map.
    private HashSet<string> _sceneEdgeIds = new(StringComparer.Ordinal);
    private HashSet<string> _sceneDivergenceIds = new(StringComparer.Ordinal);
    private object? _tracedKey;
    private double _traceStart = double.NegativeInfinity;
    private float _traceTravelSeconds = TraceMinTravelSeconds;
    private double _haloStart = double.NegativeInfinity;
    // Truncated routes for a drawing-on edge, one array per point count (DrawPolyline takes whole arrays).
    private readonly Dictionary<int, Vector2[]> _partialRouteBuffers = new();

    private static double Now() => Time.GetTicksMsec() / 1000.0;

    private static object? EdgeKey(EdgeSegment seg) =>
        seg.Edge is not { } edge ? null : string.IsNullOrEmpty(edge.ArchEdgeId) ? edge : edge.ArchEdgeId;

    private static float EaseOutCubic(float t)
    {
        float inv = 1.0f - t;
        return 1.0f - (inv * inv * inv);
    }

    private bool TransitionsEnabled => _visualEffectsEnabled;

    private void ResetTransitions()
    {
        _boundKeys.Clear();
        _previousSegments.Clear();
        _revealStarts.Clear();
        _fadingSegments.Clear();
        _flashStarts.Clear();
        _tracedKey = null;
        _traceStart = double.NegativeInfinity;
        _haloStart = double.NegativeInfinity;
    }

    /// <summary>
    /// After a bind: starts the reveal of each edge newly drawn and the fade of each edge no longer drawn, while the view
    /// stays the same. A hover or selection redraws the same scene; a re-projection of the same view (a re-map, the
    /// "All" links) mounts a new scene that keeps most of its edges, and its new divergences flash. Another view, level
    /// or group shares almost none: its edges simply appear with its cards.
    /// </summary>
    private void TrackEdgeTransitions(StagingGraph graph, bool newScene)
    {
        _nextBoundKeys.Clear();
        foreach (var seg in _segments)
        {
            if (EdgeKey(seg) is { } key) _nextBoundKeys.Add(key);
        }

        double now = Now();
        bool sameView = newScene
            ? TrackSceneDivergences(graph, now)
            // A bind of another graph without a new scene (nothing in common with what was drawn) is another view too.
            : _boundKeys.Count == 0 || _boundKeys.Overlaps(_nextBoundKeys);

        if (sameView && TransitionsEnabled)
        {
            foreach (var seg in _segments)
            {
                // An implied or folded need stays bound and shows on hover; it has no reveal of its own.
                if (seg.Edge is { IsHoverOnlyNeed: true } || EdgeKey(seg) is not { } key) continue;
                if (!_boundKeys.Contains(key)) _revealStarts[key] = now;
            }

            foreach (var prev in _previousSegments)
            {
                if (EdgeKey(prev) is not { } key || _nextBoundKeys.Contains(key)) continue;
                // Only while both its cards are still on the canvas (a new scene mounts new cards): otherwise it just goes.
                if (_vertexRects.ContainsKey(prev.Source) && _vertexRects.ContainsKey(prev.Target))
                {
                    _fadingSegments.Add((prev, now));
                }
                _revealStarts.Remove(key);
            }
        }
        else if (!sameView)
        {
            _revealStarts.Clear();
            _fadingSegments.Clear();
        }

        (_boundKeys, _nextBoundKeys) = (_nextBoundKeys, _boundKeys);
        _previousSegments.Clear();
    }

    /// <summary>Notes the new scene's Architecture edges; true when it is a re-projection of the view shown before.</summary>
    private bool TrackSceneDivergences(StagingGraph graph, double now)
    {
        var edgeIds = new HashSet<string>(StringComparer.Ordinal);
        var divergenceIds = new HashSet<string>(StringComparer.Ordinal);
        foreach (var edge in graph.Edges)
        {
            if (edge is not StagingEdge { ArchEdgeId: { Length: > 0 } id } staging) continue;
            if (staging.Kind == StagingEdgeKind.Divergence) divergenceIds.Add(id);
            else edgeIds.Add(id);
        }

        // A re-map of the same view keeps most of its edges; opening another level or group shares almost none, and
        // its divergences are not new, only not seen here before.
        int kept = 0;
        foreach (string id in _sceneEdgeIds)
        {
            if (edgeIds.Contains(id)) kept++;
        }
        bool remapOfSameView = _sceneEdgeIds.Count > 0 && kept * 2 >= _sceneEdgeIds.Count;

        _flashStarts.Clear();
        if (remapOfSameView && TransitionsEnabled)
        {
            foreach (string id in divergenceIds)
            {
                if (!_sceneDivergenceIds.Contains(id)) _flashStarts[id] = now;
            }
        }

        _sceneEdgeIds = edgeIds;
        _sceneDivergenceIds = divergenceIds;
        return remapOfSameView;
    }

    /// <summary>Any transition still running, so the layer keeps redrawing; expired ones are dropped here.</summary>
    private bool HasRunningTransitions(double now)
    {
        DropExpired(_revealStarts, now, RevealSeconds);
        DropExpired(_flashStarts, now, FlashSeconds);
        for (int i = _fadingSegments.Count - 1; i >= 0; i--)
        {
            if (now - _fadingSegments[i].Start >= HideFadeSeconds) _fadingSegments.RemoveAt(i);
        }
        bool tracing = _tracedKey != null && now - _traceStart < _traceTravelSeconds + TraceFadeSeconds;
        bool haloFading = _hoveredVertex != null && now - _haloStart < HaloFadeSeconds;
        return _revealStarts.Count > 0 || _flashStarts.Count > 0 || _fadingSegments.Count > 0 || tracing || haloFading;
    }

    private void DropExpired(Dictionary<object, double> starts, double now, float seconds)
    {
        if (starts.Count == 0) return;
        _expiredKeys.Clear();
        foreach (var (key, start) in starts)
        {
            if (now - start >= seconds) _expiredKeys.Add(key);
        }
        foreach (var key in _expiredKeys) starts.Remove(key);
    }

    /// <summary>How far <paramref name="seg"/> has drawn itself on: 1 when it is not revealing.</summary>
    private float RevealProgress(EdgeSegment seg, double now)
    {
        if (_revealStarts.Count == 0 || EdgeKey(seg) is not { } key || !_revealStarts.TryGetValue(key, out double start)) return 1.0f;
        float t = (float)((now - start) / RevealSeconds);
        return t >= 1.0f ? 1.0f : EaseOutCubic(Math.Max(t, 0.0f));
    }

    /// <summary>The edges hidden again, fading out where they were.</summary>
    private void DrawFadingSegments(double now)
    {
        foreach (var (seg, start) in _fadingSegments)
        {
            float alpha = 1.0f - (float)((now - start) / HideFadeSeconds);
            if (alpha > 0.0f) DrawSegment(seg, isHovered: false, reveal: 1.0f, alpha: alpha);
        }
    }

    /// <summary>A new divergence's two pulses: a wide glow under its line that swells twice and dies away.</summary>
    private void DrawDivergenceFlash(EdgeSegment seg, double now)
    {
        if (_flashStarts.Count == 0 || EdgeKey(seg) is not { } key || !_flashStarts.TryGetValue(key, out double start)) return;
        float t = (float)((now - start) / FlashSeconds);
        if (t >= 1.0f) return;
        float pulse = 0.5f * (1.0f - Mathf.Cos(t * Mathf.Tau * 2.0f)) * (1.0f - t);
        var glow = seg.Style.HoverColor;
        DrawPolyline(seg.PathPoints, new Color(glow, 0.55f * pulse), seg.Style.Width + FlashExtraWidth, true);
    }

    /// <summary>Starts the sweep when the selected edge changes (a re-map keeps the same id, so no replay).</summary>
    private void NoteSelectedEdge(double now)
    {
        EdgeSegment? selectedSeg = null;
        foreach (var seg in _segments)
        {
            if (seg.Edge is { IsSelected: true } && IsShown(seg))
            {
                selectedSeg = seg;
                break;
            }
        }

        object? selected = selectedSeg is { } found ? EdgeKey(found) : null;
        if (Equals(selected, _tracedKey)) return;
        _tracedKey = selected;
        _traceStart = selected != null && TransitionsEnabled ? now : double.NegativeInfinity;
        if (selectedSeg is { } sweep)
        {
            _traceTravelSeconds = Math.Clamp(sweep.CumulativeLengths[^1] / TracePixelsPerSecond, TraceMinTravelSeconds, TraceMaxTravelSeconds);
        }
    }

    /// <summary>
    /// The selected edge lights up from source to target: a streak of light, longer on a longer route, runs along the
    /// line itself (not a dot, so it is never mistaken for the edge effects' moving dots), the part it crossed glows
    /// behind it, and a ring opens at the target as it arrives; then the glow fades.
    /// </summary>
    private void DrawSelectionTrace(EdgeSegment seg, double now)
    {
        if (_tracedKey == null || !Equals(EdgeKey(seg), _tracedKey)) return;
        float elapsed = (float)(now - _traceStart);
        float total = _traceTravelSeconds + TraceFadeSeconds;
        if (elapsed < 0.0f || elapsed >= total) return;

        float length = seg.CumulativeLengths[^1];
        float travel = Math.Min(1.0f, elapsed / _traceTravelSeconds);
        float fade = elapsed <= _traceTravelSeconds ? 1.0f : 1.0f - ((elapsed - _traceTravelSeconds) / TraceFadeSeconds);
        float head = Mathf.SmoothStep(0.0f, 1.0f, travel) * length;
        var light = SweepColor();
        float width = seg.Style.Width;

        // The wake: the crossed part of the route glows, dimming over the whole sweep.
        if (head > 1.0f)
        {
            float wake = 0.32f * fade * (1.0f - (0.5f * travel));
            DrawPolyline(PartialRoute(seg, head / length), new Color(light, wake), width + 2.5f, true);
        }

        // The streak: from its tail (transparent) to its head (bright), a wide soft glow under a thin bright core.
        float streak = Math.Clamp(length * 0.3f, 36.0f, 260.0f);
        float tail = Math.Max(0.0f, head - streak);
        if (head - tail > 1.0f)
        {
            var previous = SampleAtDistance(seg, tail);
            for (int k = 1; k <= TraceStreakSamples; k++)
            {
                float f = k / (float)TraceStreakSamples;
                var point = SampleAtDistance(seg, tail + ((head - tail) * f));
                DrawLine(previous, point, new Color(light, 0.2f * f * fade), width + 7.0f, true);
                DrawLine(previous, point, new Color(light, 0.95f * f * f * fade), width + 1.5f, true);
                previous = point;
            }
        }

        // The arrival: a ring opening at the target while the glow fades.
        if (elapsed > _traceTravelSeconds)
        {
            float ring = (elapsed - _traceTravelSeconds) / TraceFadeSeconds;
            DrawArc(seg.PathPoints[^1], 4.0f + (12.0f * ring), 0.0f, Mathf.Tau, 32, new Color(light, 0.8f * (1.0f - ring)), 2.0f, true);
        }
    }

    // The sweep's two lights: warm gold or ice blue, deeper on a light theme, where a pale light would wash out.
    private static readonly Color SweepGold = new("#FFCF4A"), SweepGoldOnLight = new("#C98A00");
    private static readonly Color SweepIce = new("#7FD8FF"), SweepIceOnLight = new("#1E7FD0");

    /// <summary>
    /// The sweep's light: gold or ice blue, whichever hue lies farther from the theme's edge glow (the colour of the edge
    /// effects' moving dots), so the two never look alike. Never the glow's opposite hue: on teal or green themes that
    /// is pink or purple, which reads as an error rather than a light. A grey glow takes the ice blue.
    /// </summary>
    private Color SweepColor()
    {
        bool gold = _glowColor.S >= 0.15f && HueDistance(_glowColor.H, SweepGold.H) > HueDistance(_glowColor.H, SweepIce.H);
        return gold
            ? (_isLightTheme ? SweepGoldOnLight : SweepGold)
            : (_isLightTheme ? SweepIceOnLight : SweepIce);
    }

    private static float HueDistance(float a, float b)
    {
        float d = Math.Abs(a - b) % 1.0f;
        return Math.Min(d, 1.0f - d);
    }

    /// <summary>The first <paramref name="fraction"/> of <paramref name="seg"/>'s route, in a reused array.</summary>
    private Vector2[] PartialRoute(EdgeSegment seg, float fraction)
    {
        var points = seg.PathPoints;
        var lengths = seg.CumulativeLengths;
        float target = fraction * lengths[^1];
        int end = 1;
        while (end < points.Length - 1 && lengths[end] < target) end++;

        int count = end + 1;
        if (!_partialRouteBuffers.TryGetValue(count, out var buffer))
        {
            buffer = new Vector2[count];
            _partialRouteBuffers[count] = buffer;
        }

        Array.Copy(points, buffer, end);
        float span = lengths[end] - lengths[end - 1];
        float t = span < 0.0001f ? 1.0f : Math.Clamp((target - lengths[end - 1]) / span, 0.0f, 1.0f);
        buffer[end] = points[end - 1].Lerp(points[end], t);
        return buffer;
    }

    /// <summary>How far the hovered card's halos have faded and grown in: 1 when settled.</summary>
    private float HaloProgress(double now)
    {
        if (!TransitionsEnabled) return 1.0f;
        float t = (float)((now - _haloStart) / HaloFadeSeconds);
        return t >= 1.0f ? 1.0f : EaseOutCubic(Math.Max(t, 0.0f));
    }
}
