using Godot;
using WonderBuild.Brain.Godot.Effects;
using WonderBuild.Brain.Godot.Themes;
using WonderBuild.Brain.Godot.Views.Components;
using WonderBuild.Presentation.Architecture.Graph;
using WonderBuild.Presentation.Common;
using WonderBuild.Presentation.Staging.Common;
using WonderBuild.Presentation.Staging.ViewModels.Graph;

namespace WonderBuild.Brain.Godot.Views;

/// <summary>
/// Camera pan/zoom, theme-driven HUD and shader updates, and fit-to-view logic.
/// </summary>
public partial class StagingGraphViewNode
{
    private void ApplyZoomDelta(float deltaZoom, Vector2 pivotScreenPos)
    {
        // The dive into a card plays out (the view it leaves is going); otherwise the user takes over the camera and a
        // zoom animation still playing ends where it was going.
        if (IsDiving) return;
        CancelCameraTweens();
        float oldZoom = _zoom;
        float newZoom = Math.Clamp(_zoom + deltaZoom, LowestZoom, MaxZoom);
        if (Math.Abs(newZoom - oldZoom) < 0.001f) return;

        Vector2 worldBefore = (pivotScreenPos - _panOffset) / oldZoom;
        _cameraAdjustedByUser = true;
        _zoom = newZoom;
        _panOffset = pivotScreenPos - (worldBefore * _zoom);
        ApplyTransformToWorld();
    }

    private void TweenCameraTo(Vector2 targetPan, float targetZoom, double duration = 0.28)
    {
        // Fit or Show during the dive: the view is being left, the next one fits itself.
        if (IsDiving) return;
        _zoom = Math.Clamp(targetZoom, LowestZoom, MaxZoom);
        _panOffset = targetPan;

        // One camera move at a time: a view transition or an earlier glide still playing gives way to this one (it glides
        // on from where the camera is), so they never fight over the canvas.
        bool transitionCut = IsTweenRunning(_transitionTween);
        _transitionTween?.Kill();
        _transitionTween = null;
        _cameraTween?.Kill();
        _cameraTween = null;
        if (!_visualEffectsEnabled)
        {
            _worldCanvas.Modulate = Colors.White;
            ApplyTransformToWorld();
            return;
        }

        var tween = _cameraTween = CreateTween().SetParallel(true);
        if (transitionCut) tween.TweenProperty(_worldCanvas, "modulate", Colors.White, duration);
        tween.TweenProperty(_worldCanvas, "position", _panOffset, duration)
            .SetTrans(Tween.TransitionType.Cubic)
            .SetEase(Tween.EaseType.Out);
        tween.TweenProperty(_worldCanvas, "scale", new Vector2(_zoom, _zoom), duration)
            .SetTrans(Tween.TransitionType.Cubic)
            .SetEase(Tween.EaseType.Out);

        UpdateHudAndShader();
    }

    /// <summary>
    /// The cards replace the loading orbit: the world stays out of sight until the first fit snaps the camera onto them
    /// (a frame or two, once their sizes are measured). If no fit comes, it is shown anyway after a moment.
    /// </summary>
    private void HideWorldUntilFit()
    {
        // A view transition animates the world itself: leave it to that.
        if (!_visualEffectsEnabled || _pendingViewTransition != null || IsTweenRunning(_transitionTween)) return;
        _snapFitUntilMs = Time.GetTicksMsec() + 800;
        _worldCanvas.Modulate = new Color(1f, 1f, 1f, 0f);
        GetTree().CreateTimer(0.8).Timeout += () =>
        {
            if (!GodotObject.IsInstanceValid(_worldCanvas) || _worldCanvas.Modulate.A >= 1f) return;
            _snapFitUntilMs = 0;
            _worldCanvas.Modulate = Colors.White;
        };
    }

    private void SnapCameraTo(Vector2 targetPan, float targetZoom)
    {
        if (IsDiving) return;
        _zoom = Math.Clamp(targetZoom, LowestZoom, MaxZoom);
        _panOffset = targetPan;
        _transitionTween?.Kill();
        _transitionTween = null;
        _cameraTween?.Kill();
        _cameraTween = null;
        _worldCanvas.Modulate = Colors.White;
        ApplyTransformToWorld();
    }

    private void ApplyTransformToWorld()
    {
        if (!IsInsideTree()) return;
        _worldCanvas.Position = _panOffset;
        _worldCanvas.Scale = new Vector2(_zoom, _zoom);
        UpdateHudAndShader();
    }

    private void UpdateHudAndShader()
    {
        if (_zoomResetButton != null)
        {
            _zoomResetButton.Text = $"{(int)Math.Round(_zoom * 100)}%";
        }

        float displayScale = IsInsideTree() ? GetWindow().ContentScaleFactor : 1f;
        if (GodotFonts.ConfigureGraphOversampling(_zoom * displayScale))
        {
            _edgeLayer?.QueueRedraw();
        }

        if (_gridShaderMaterial != null)
        {
            var palette = GetActivePalette();
            ApplyGridBackdropMode(palette);
            if (_visualEffectsEnabled)
            {
                GodotShaderLibrary.UpdateCelestialGridMaterial(
                    _gridShaderMaterial,
                    palette,
                    -_panOffset / Math.Max(_zoom, 0.15f),
                    _zoom);
            }
        }
    }

    private void ApplyGridBackdropMode(CelestialThemeDescriptor palette)
    {
        if (_visualEffectsEnabled)
        {
            _shaderBackground.Material = _gridShaderMaterial;
        }
        else
        {
            _shaderBackground.Material = null;
            _shaderBackground.Color = GodotStyleFactory.ParseHex(palette.CanvasBackgroundHex);
        }
    }

    private void OnZoomOutPressed() => ApplyZoomDelta(-ZoomStep, Size / 2.0f);

    private void OnZoomInPressed() => ApplyZoomDelta(ZoomStep, Size / 2.0f);

    private void OnZoomResetPressed()
    {
        _cameraAdjustedByUser = true;
        TweenCameraTo(new Vector2(40f, 30f), 1.0f);
    }

    private void OnArrangePressed()
    {
        if (_externalGraph != null && ArchArrangeRequested != null)
        {
            _cameraAdjustedByUser = false;
            _autoFitPending = true;
            ArchArrangeRequested();
            return;
        }

        _cameraAdjustedByUser = false;
        _userPinnedPositions.Clear();
        ResetLayoutShift();
        RebuildGraphScene();
        if (_nodeLayer.Visible && _vertexCards.Count > 0)
        {
            _autoFitPending = true;
        }
        else
        {
            AutoFitGraphToViewport();
        }
    }

    private void OnFitViewPressed() => AutoFitGraphToViewport();

    /// <summary>How long going into a node or out of it zooms (and the wind blows).</summary>
    public const double ViewTransitionSeconds = 1.0;

    /// <summary>
    /// Going in, the two halves: the dive into the opened card on the flow being left (it stays on screen), then the new
    /// flow growing in. The wind blows through both.
    /// </summary>
    public const double DiveSeconds = 0.6, ArriveSeconds = 0.6;

    // Going in: the new view starts this much smaller (seen from afar); going out: this much closer, on the card left.
    // The dive closes in this much on the opened card.
    private const float TransitionInScale = 0.3f, TransitionOutScale = 3.5f, DiveScale = 3.2f;

    private (bool Inward, IStagingVertex? Focus, double Duration, bool Wind)? _pendingViewTransition;
    private int _viewTransitionGeneration;
    private Tween? _transitionTween;
    private Tween? _cameraTween;
    private Tween? _diveTween;
    private ViewZoomWindNode? _wind;

    /// <summary>One wind at a time: a new one (going in, then quickly out) replaces the one still blowing.</summary>
    private void StartWind(ViewZoomWindNode wind)
    {
        StopWind();
        _wind = wind;
        AddChild(wind);
    }

    private void StopWind()
    {
        if (_wind != null && GodotObject.IsInstanceValid(_wind)) _wind.QueueFree();
        _wind = null;
    }

    private static bool IsTweenRunning(Tween? tween) => tween != null && GodotObject.IsInstanceValid(tween) && tween.IsValid() && tween.IsRunning();

    /// <summary>The dive into a card is playing: the graph shown is being left, so its cards are not dragged or opened.</summary>
    private bool IsDiving => IsTweenRunning(_diveTween);

    /// <summary>Wraps a card button handler so a press during the dive transition does nothing.</summary>
    private Action GuardedFromDive(Action handler) => () =>
    {
        if (IsDiving) return;
        handler();
    };

    /// <summary>
    /// Stops a view transition or camera glide where it was going (the canvas jumps to the camera's place, fully shown),
    /// so pan, zoom and hit-testing agree again: the user took over, or the view is unbound or reset.
    /// </summary>
    internal void CancelCameraTweens()
    {
        // INVARIANT: a dive that just ended (its tween done, the next graph not bound yet) leaves the canvas faded out and
        // zoomed in, with no tween running: that is restored too, or the next graph is fitted invisible.
        bool any = IsTweenRunning(_transitionTween) || IsTweenRunning(_cameraTween) || _pendingViewTransition != null ||
                   _diveTween != null || _worldCanvas.Modulate != Colors.White;
        _transitionTween?.Kill();
        _transitionTween = null;
        _diveTween = null;
        _cameraTween?.Kill();
        _cameraTween = null;
        _pendingViewTransition = null;
        _viewTransitionGeneration++;
        StopWind();
        if (!any) return;
        _worldCanvas.Modulate = Colors.White;
        ApplyTransformToWorld();
    }

    /// <summary>
    /// Going in, before the new graph is bound: the camera dives at <paramref name="vertex"/>'s card (the middle of the
    /// view when it has none) on the graph shown now, speeding up while that graph fades, for <see cref="DiveSeconds"/>;
    /// the wind starts here and blows on through the arrival. False (nothing plays) with visual effects off or no cards.
    /// </summary>
    public bool DiveInto(IStagingVertex? vertex)
    {
        // Not on a hidden canvas (another tab, the list view): nobody would see it, and the bind would wait for nothing.
        if (!_visualEffectsEnabled || !IsVisibleInTree() || _vertexCards.Count == 0) return false;
        var viewSize = ResolveViewSize();
        float scale = _worldCanvas.Scale.X <= 0.001f ? 1f : _worldCanvas.Scale.X;
        var at = vertex != null && _vertexCards.TryGetValue(vertex, out var card) && GodotObject.IsInstanceValid(card)
            ? card.Position + (card.Size / 2f)
            : ((viewSize / 2f) - _worldCanvas.Position) / scale;
        float zoom = scale * DiveScale;
        var pan = (viewSize / 2f) - (at * zoom);

        _transitionTween?.Kill();
        _cameraTween?.Kill();
        // Nothing of the view being left is dragged or panned on.
        _draggedVertex = null;
        _isPanning = false;
        // A click pressed before the dive does not complete on its release.
        _leftClickPending = _rightClickPending = false;
        var tween = _transitionTween = _diveTween = CreateTween().SetParallel(true);
        tween.TweenProperty(_worldCanvas, "position", pan, DiveSeconds).SetTrans(Tween.TransitionType.Cubic).SetEase(Tween.EaseType.In);
        tween.TweenProperty(_worldCanvas, "scale", new Vector2(zoom, zoom), DiveSeconds).SetTrans(Tween.TransitionType.Cubic).SetEase(Tween.EaseType.In);
        // The flow being left stays readable most of the way, then fades as the camera goes through.
        tween.TweenProperty(_worldCanvas, "modulate", new Color(1, 1, 1, 0), DiveSeconds).SetTrans(Tween.TransitionType.Quart).SetEase(Tween.EaseType.In);

        var wind = StagingGraphBrushSet.Get(GetActivePalette().Theme).AccentLight;
        StartWind(new ViewZoomWindNode(inward: true, wind, DiveSeconds + ArriveSeconds));
        return true;
    }

    /// <summary>
    /// The graph about to be bound is a level in (<paramref name="inward"/>: a project, a group, a room opened) or out
    /// (<paramref name="focus"/>: the card of what was left, on the new graph, when it is there). Its first fit plays a
    /// <see cref="ViewTransitionSeconds"/> zoom with wind instead of a plain fit; the graph stays hidden until then, so
    /// it never flashes at the old camera. Nothing with visual effects off.
    /// </summary>
    /// <param name="duration">The zoom's length (<see cref="ArriveSeconds"/> after a dive).</param>
    /// <param name="wind">False after a dive: its wind is still blowing.</param>
    public void PlayViewTransition(bool inward, IStagingVertex? focus, double duration = ViewTransitionSeconds, bool wind = true)
    {
        // Off the tree there is no timer to show the graph again: no transition (it is fitted plainly).
        if (!_visualEffectsEnabled || !IsInsideTree()) return;
        _transitionTween?.Kill();
        _pendingViewTransition = (inward, focus, duration, wind);
        _worldCanvas.Modulate = new Color(1, 1, 1, 0);
        // A graph that is never fitted (nothing to show) must not stay hidden.
        int generation = ++_viewTransitionGeneration;
        GetTree().CreateTimer(1.5).Timeout += () =>
        {
            if (!GodotObject.IsInstanceValid(this) || generation != _viewTransitionGeneration || _pendingViewTransition == null) return;
            _pendingViewTransition = null;
            _worldCanvas.Modulate = Colors.White;
        };
    }

    private void PlayZoomTransition(Vector2 pan, float zoom, bool inward, IStagingVertex? focus, double duration, bool withWind)
    {
        _zoom = Math.Clamp(zoom, LowestZoom, MaxZoom);
        _panOffset = pan;
        var viewSize = ResolveViewSize();
        float startZoom;
        Vector2 startPan;
        if (inward)
        {
            // From afar into the middle of the new view: the content grows around a point that stays put.
            var middle = ((viewSize / 2f) - pan) / _zoom;
            startZoom = _zoom * TransitionInScale;
            startPan = (viewSize / 2f) - (middle * startZoom);
        }
        else
        {
            // Close on the card just left, pulling back to the whole view.
            var at = focus != null && _vertexCards.TryGetValue(focus, out var card) && GodotObject.IsInstanceValid(card)
                ? card.Position + (card.Size / 2f)
                : ((viewSize / 2f) - pan) / _zoom;
            startZoom = _zoom * TransitionOutScale;
            startPan = (viewSize / 2f) - (at * startZoom);
        }
        _worldCanvas.Position = startPan;
        _worldCanvas.Scale = new Vector2(startZoom, startZoom);
        _worldCanvas.Modulate = new Color(1, 1, 1, inward ? 0f : 0.3f);

        _transitionTween?.Kill();
        _cameraTween?.Kill();
        var tween = _transitionTween = CreateTween().SetParallel(true);
        tween.TweenProperty(_worldCanvas, "position", _panOffset, duration)
            .SetTrans(Tween.TransitionType.Cubic).SetEase(Tween.EaseType.Out);
        tween.TweenProperty(_worldCanvas, "scale", new Vector2(_zoom, _zoom), duration)
            .SetTrans(Tween.TransitionType.Cubic).SetEase(Tween.EaseType.Out);
        tween.TweenProperty(_worldCanvas, "modulate", Colors.White, duration * 0.6);
        UpdateHudAndShader();

        if (!withWind) return;
        var wind = StagingGraphBrushSet.Get(GetActivePalette().Theme).AccentLight;
        StartWind(new ViewZoomWindNode(inward, wind, duration));
    }

    private void AutoFitGraphToViewport()
    {
        _cameraAdjustedByUser = false;
        var viewSize = ResolveViewSize();
        var transition = _pendingViewTransition;
        _pendingViewTransition = null;

        if (_orbitPhysicsNode.IsRunning)
        {
            _worldCanvas.Modulate = Colors.White;
            var (coreX, coreY) = SolarOrbitGeometryHelper.ResolveCoreCenter(_orbitPhysicsNode.Simulator.CoreCenter);
            var targetPan = (viewSize / 2.0f) - new Vector2((float)coreX, (float)coreY);
            TweenCameraTo(targetPan, 1.0f);
            return;
        }

        var bounds = ResolveContentBounds();
        // The content goes above the zoom bar, which sits over the bottom of the canvas and covered cards there.
        var fitArea = new Vector2(viewSize.X, viewSize.Y - ResolveHudReserve(viewSize));
        float fitZoom = (float)ViewportGeometryHelper.CalculateFitScale(
            fitArea.X,
            fitArea.Y,
            bounds.Size.X,
            bounds.Size.Y,
            padding: ResolveFitMargin(ActiveGraph),
            minZoom: MinFitZoom,
            maxZoom: 1.0);
        _fitZoom = fitZoom;

        var centeredPan = (fitArea / 2.0f) - (bounds.GetCenter() * fitZoom);
        if (Time.GetTicksMsec() < _snapFitUntilMs && transition == null)
        {
            // The cards just replaced the loading orbit: put the camera on them at once and show them, rather than
            // sliding the new graph in from where the orbit left the camera.
            _snapFitUntilMs = 0;
            SnapCameraTo(centeredPan, fitZoom);
            return;
        }
        if (transition is { } t)
        {
            PlayZoomTransition(centeredPan, fitZoom, t.Inward, t.Focus, t.Duration, t.Wind);
            return;
        }
        TweenCameraTo(centeredPan, fitZoom);
    }

    /// <summary>
    /// A jump between tabs ("Show in Staging Area", a staging card's ▣ chip opening the map): once this view is shown and
    /// the cards have their size, the camera glides to the picked cards (all of them in view, zoomed in to at least 80%
    /// when they fit). The request is taken off the graph at once and kept here
    /// (<see cref="TakeLocate"/>). INVARIANT: Architecture cards are found by node id in whichever graph is shown at each
    /// try, so a redraw that replaces the graph (and its vertex objects) between the request and the layout does not lose
    /// it, as in WPF; other vertices (the Staging Area's) are kept as they are.
    /// </summary>
    private void OnGraphLocateRequested(IReadOnlyList<IStagingVertex> _) => TakeLocate(_subscribedGraph ?? ActiveGraph);

    // A jump not located yet: Architecture cards by node id, other vertices by reference, whether they blink, and until
    // when it is tried (0: not tried while shown yet; the clock starts once this view is shown).
    private HashSet<string>? _locateIds;
    private List<IStagingVertex>? _locateVertices;
    private bool _locateBlink;
    private ulong _locateUntilMs;
    private bool _locateTryQueued;

    /// <summary>How long a shown view retries a locate while its cards are drawn (redraws right after a jump included).</summary>
    private const ulong LocateTimeoutMs = 3000;

    private void TakeLocate(StagingGraph? graph)
    {
        if (graph?.PendingLocate is not { Count: > 0 } pending) return;
        _locateIds = pending.OfType<IArchPositionedVertex>().Select(v => v.NodeId).ToHashSet(StringComparer.OrdinalIgnoreCase);
        _locateVertices = pending.Where(v => v is not IArchPositionedVertex).ToList();
        _locateBlink = graph.PendingLocateBlinks;
        _locateUntilMs = 0;
        graph.TakePendingLocate();
        ScheduleLocate();
    }

    /// <summary>Tries the pending locate soon (after a rebuild, a request, or the view being shown); one try queued at a time.</summary>
    private void ScheduleLocate()
    {
        // A request left on the graph shown now (made before this view watched it) is taken first.
        if (ActiveGraph?.PendingLocate is { Count: > 0 }) { TakeLocate(ActiveGraph); return; }
        if (_locateIds == null || _locateTryQueued) return;
        _locateTryQueued = true;
        Callable.From(() =>
        {
            if (!GodotObject.IsInstanceValid(this) || !IsInsideTree()) { _locateTryQueued = false; return; }
            GetTree().CreateTimer(0.08).Timeout += TryLocate;
        }).CallDeferred();
    }

    /// <summary>One try: once the cards are mounted the camera goes to them; else again in 100 ms while time is left.</summary>
    private void TryLocate()
    {
        if (!GodotObject.IsInstanceValid(this)) return;
        _locateTryQueued = false;
        if (_locateIds is not { } ids || !IsInsideTree()) return;
        // Hidden: kept until the view is shown again (OnVisibilityChanged tries then), without spending its time.
        if (!IsVisibleInTree()) return;
        ulong now = Time.GetTicksMsec();
        if (_locateUntilMs == 0) _locateUntilMs = now + LocateTimeoutMs;

        var others = _locateVertices;
        var targets = _vertexCards.Keys
            .Where(v => v is IArchPositionedVertex arch ? ids.Contains(arch.NodeId) : others?.Contains(v) == true)
            .ToList();
        if (targets.Count == 0)
        {
            if (now < _locateUntilMs)
            {
                _locateTryQueued = true;
                GetTree().CreateTimer(0.1).Timeout += TryLocate;
            }
            else
            {
                CancelLocate();
            }
            return;
        }

        // With visual effects off the cards are not blinked: the camera still comes to them.
        bool blink = _locateBlink && _visualEffectsEnabled;
        CancelLocate();
        FocusCameraOn(targets);
        if (blink) BlinkCards(targets);
    }

    /// <summary>Drops a pending locate (done, timed out, or the view unbound): it never moves the camera of another graph.</summary>
    private void CancelLocate()
    {
        _locateIds = null;
        _locateVertices = null;
        _locateUntilMs = 0;
    }

    private void FocusCameraOn(IReadOnlyList<IStagingVertex> vertices)
    {
        Rect2? bounds = null;
        foreach (var vertex in vertices)
        {
            if (!_vertexCards.TryGetValue(vertex, out var card) || !GodotObject.IsInstanceValid(card)) continue;
            var rect = new Rect2(card.Position, card.Size);
            bounds = bounds is { } b ? b.Merge(rect) : rect;
        }
        if (bounds is not { } target) return;

        var viewSize = ResolveViewSize();
        float fitZoom = (float)ViewportGeometryHelper.CalculateFitScale(
            viewSize.X, viewSize.Y, target.Size.X, target.Size.Y,
            padding: ContentFitMargin, minZoom: MinZoom, maxZoom: 1.0);
        float zoom = Math.Min(Math.Max(_zoom, 0.8f), fitZoom);
        _cameraAdjustedByUser = true;
        _needsAutoFit = false;
        _autoFitPending = false;
        TweenCameraTo((viewSize / 2.0f) - (target.GetCenter() * zoom), zoom, 0.45);
    }

    // A located card blinks this many times (fades nearly out and back), once the camera has arrived.
    private const int LocateBlinkCount = 3;
    private const double LocateBlinkHalf = 0.2, LocateBlinkDelay = 0.45;
    private readonly Dictionary<Control, (Tween Tween, Color? Shown)> _blinks = new();

    /// <summary>
    /// Blinks the cards (a jump's Show), so the eye finds them; each ends at its own opacity, read when the blink starts
    /// (after <see cref="LocateBlinkDelay"/>): a card just built is still fading in when Show is handled.
    /// </summary>
    private void BlinkCards(IReadOnlyList<IStagingVertex> vertices)
    {
        foreach (var vertex in vertices)
        {
            if (!_vertexCards.TryGetValue(vertex, out var card) || !GodotObject.IsInstanceValid(card)) continue;
            // Show again while it blinks: start over from the card's own opacity, not from mid-fade.
            Color? shown = null;
            if (_blinks.TryGetValue(card, out var running))
            {
                if (GodotObject.IsInstanceValid(running.Tween)) running.Tween.Kill();
                shown = running.Shown;
                if (shown is { } restore) card.Modulate = restore;
            }
            var tween = card.CreateTween();
            _blinks[card] = (tween, shown);
            tween.Finished += () => _blinks.Remove(card);
            tween.TweenInterval(LocateBlinkDelay);
            tween.TweenCallback(Callable.From(() =>
            {
                shown ??= card.Modulate;
                _blinks[card] = (tween, shown);
            }));
            for (int i = 0; i < LocateBlinkCount; i++)
            {
                tween.TweenMethod(Callable.From<float>(f => card.Modulate = new Color(shown!.Value, shown.Value.A * f)), 1f, 0.15f, LocateBlinkHalf);
                tween.TweenMethod(Callable.From<float>(f => card.Modulate = new Color(shown!.Value, shown.Value.A * f)), 0.15f, 1f, LocateBlinkHalf);
            }
        }
    }

    /// <summary>The cards are rebuilt or the view unbound: blinks still playing end with their cards.</summary>
    private void ClearBlinks()
    {
        foreach (var (tween, _) in _blinks.Values)
        {
            if (GodotObject.IsInstanceValid(tween)) tween.Kill();
        }
        _blinks.Clear();
    }

    private Vector2 ResolveViewSize()
    {
        var viewSize = Size;
        return viewSize.X <= 10 || viewSize.Y <= 10 ? new Vector2(1024, 680) : viewSize;
    }

    /// <summary>The strip at the bottom of the canvas the zoom bar covers (with a gap), which Fit leaves free.</summary>
    private float ResolveHudReserve(Vector2 viewSize)
    {
        if (!GodotObject.IsInstanceValid(_sextantHud) || !_sextantHud.Visible || _sextantHud.Size.Y <= 0) return 0f;
        float strip = viewSize.Y - _sextantHud.Position.Y + HudFitGap;
        return Math.Clamp(strip, 0f, viewSize.Y / 3f); // never more than a third: a short canvas keeps room to fit
    }

    private static double ResolveFitMargin(StagingGraph? graph) =>
        GraphContainsAskNode(graph) ? AskFitMargin : ContentFitMargin;

    private StagingDagLayoutResult CalculateViewLayout(StagingGraph graph, Func<IStagingVertex, (double Width, double Height)>? sizeEstimator)
    {
        if (_viewModel?.PreferredGraphOrientation is { } preferred)
        {
            _orientation = preferred;
            return StagingDagLayoutCalculator.CalculateLayout(graph, sizeEstimator, preferred);
        }

        if (_cameraAdjustedByUser || _userPinnedPositions.Count > 0)
        {
            return StagingDagLayoutCalculator.CalculateLayout(graph, sizeEstimator, _orientation);
        }

        var viewSize = ResolveViewSize();
        double margin = ResolveFitMargin(graph);
        var (layout, orientation) = StagingDagLayoutCalculator.CalculateAdaptiveLayout(
            graph, sizeEstimator, viewSize.X - margin, viewSize.Y - margin, _orientation);
        _orientation = orientation;
        return layout;
    }

    private Rect2 ResolveContentBounds()
    {
        bool hasAny = false;
        float minX = 0f, minY = 0f, maxX = 0f, maxY = 0f;
        foreach (var (vertex, card) in _vertexCards)
        {
            if (!GodotObject.IsInstanceValid(card)) continue;

            Vector2 size = card.Size;
            if ((size.X <= 1.0f || size.Y <= 1.0f) && _activeLayoutSlots.TryGetValue(vertex, out var slot))
            {
                size = new Vector2((float)slot.EstimatedWidth, (float)slot.EstimatedHeight);
            }

            var pos = card.Position;
            if (!hasAny)
            {
                minX = pos.X;
                minY = pos.Y;
                maxX = pos.X + size.X;
                maxY = pos.Y + size.Y;
                hasAny = true;
                continue;
            }

            minX = Math.Min(minX, pos.X);
            minY = Math.Min(minY, pos.Y);
            maxX = Math.Max(maxX, pos.X + size.X);
            maxY = Math.Max(maxY, pos.Y + size.Y);
        }

        return hasAny
            ? new Rect2(minX, minY, maxX - minX, maxY - minY)
            : new Rect2(0f, 0f, (float)_totalGraphWidth, (float)_totalGraphHeight);
    }

    private void QueueRefitAfterResize()
    {
        if (_cameraAdjustedByUser || _needsAutoFit || _vertexCards.Count == 0) return;
        if (_nodeLayer == null || !_nodeLayer.Visible || _orbitPhysicsNode == null || _orbitPhysicsNode.IsRunning) return;

        _autoFitPending = true;
        _resizeRelayoutPending = _userPinnedPositions.Count == 0;
        _edgeAnchorsDirty = true;
    }

    private static bool GraphContainsAskNode(StagingGraph? graph)
    {
        if (graph == null) return false;
        foreach (var v in graph.Vertices)
        {
            if (v is AskResponseVertex) return true;
        }

        return false;
    }
}
