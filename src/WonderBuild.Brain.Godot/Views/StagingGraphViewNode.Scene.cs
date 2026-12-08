using WonderBuild.Presentation.Architecture.Graph;
using WonderBuild.Brain.Godot.Views.Components;
using System;
using System.Collections.Generic;
using System.ComponentModel;
using Godot;
using QuikGraph;
using WonderBuild.Brain.Godot.Common;
using WonderBuild.Brain.Godot.Effects;
using WonderBuild.Brain.Godot.Themes;
using WonderBuild.Core.Configuration;
using WonderBuild.Core.Models;
using WonderBuild.Presentation.Abstractions;
using WonderBuild.Presentation.Common;
using WonderBuild.Presentation.Staging.Common;
using WonderBuild.Presentation.Staging.ViewModels.Components;
using WonderBuild.Presentation.Staging.ViewModels.Graph;

namespace WonderBuild.Brain.Godot.Views;

/// <summary>
/// Graph scene rebuild, card mounting, refresh queue and card event subscriptions.
/// </summary>
public partial class StagingGraphViewNode
{
    private void RebuildGraphScene()
    {
        if (!IsInsideTree()) return;
        _rebuildQueued = false;
        if (_staleWhileHidden && !IsVisibleInTree()) return;
        if (!_staleWhileHidden) ClearVertexCards();
        _staleWhileHidden = !IsVisibleInTree();
        if (_staleWhileHidden)
        {
            _edgeLayer.ClearEdges();
            _orbitPhysicsNode.SetGraph(null, false);
            UnsubscribeGraphEvents();
            return;
        }

        var graph = ActiveGraph;
        SubscribeGraphEvents(graph);

        if (graph == null || graph.VertexCount == 0)
        {
            _orbitPhysicsNode.SetGraph(null, false);
            _edgeLayer.ClearEdges();
            ResetCameraForEmptyGraph();
            return;
        }

        bool hasLoadingNodes = false;
        bool hasAskNode = false;
        foreach (var v in graph.Vertices)
        {
            if (v is LoadingNodeVertex) hasLoadingNodes = true;
            if (v is AskResponseVertex) hasAskNode = true;
        }

        if (hasLoadingNodes && !hasAskNode && _isGenerating)
        {
            _nodeLayer.Visible = false;
            _edgeLayer.Visible = false;
            _edgeLayer.ClearEdges();
            _orbitPhysicsNode.ConfigureViewportSize(Size.X > 0 ? Size.X : 1200f, Size.Y > 0 ? Size.Y : 760f);
            _orbitPhysicsNode.ApplyBrushes(StagingGraphBrushSet.Get(GetActivePalette().Theme));
            _orbitPhysicsNode.SetGraph(graph, true);
            return;
        }

        _orbitPhysicsNode.SetGraph(null, false);
        _nodeLayer.Visible = true;
        _edgeLayer.Visible = true;

        var mountTimer = System.Diagnostics.Stopwatch.StartNew();
        MountVertexCards(graph);
        Serilog.Log.Debug("[Graph] Rebuilt the whole graph: {Cards} cards in {Elapsed:0.0} ms.", _vertexCards.Count, mountTimer.Elapsed.TotalMilliseconds);

        if (_needsAutoFit && (hasAskNode || !hasLoadingNodes))
        {
            _needsAutoFit = false;
            _autoFitPending = true;
        }

        // A jump that switched to this view before its cards existed (see ScheduleLocate).
        ScheduleLocate();
    }

    private void ClearVertexCards()
    {
        ClearBlinks();
        ClearCardSubscriptions();
        _vertexCards.Clear();
        _draggedVertex = null;
        _activeLayoutSlots.Clear();
        _layoutSizes.Clear();
        _measuredLayoutPasses = 0;
        _resizeRelayoutPending = false;
        _edgeAnchorsDirty = false;
        foreach (Node child in _nodeLayer.GetChildren())
        {
            _nodeLayer.RemoveChild(child);
            child.QueueFree();
        }
    }

    private void MountVertexCards(StagingGraph graph)
    {
        var layout = CalculateViewLayout(graph, null);
        _totalGraphWidth = layout.TotalWidth;
        _totalGraphHeight = layout.TotalHeight;

        var palette = GetActivePalette();
        var brushes = StagingGraphBrushSet.Get(palette.Theme);
        Dictionary<string, (double X, double Y)>? newlyComputedArchPositions = null;
        foreach (var (vertex, slot) in layout.Slots)
        {
            var effectiveSlot = _userPinnedPositions.TryGetValue(vertex, out var pinnedPos)
                ? slot with { X = pinnedPos.X, Y = pinnedPos.Y }
                : slot;

            if (vertex is IArchPositionedVertex archVertex && (!archVertex.SavedX.HasValue || !archVertex.SavedY.HasValue))
            {
                archVertex.SavedX = effectiveSlot.X;
                archVertex.SavedY = effectiveSlot.Y;
                newlyComputedArchPositions ??= new Dictionary<string, (double X, double Y)>(StringComparer.OrdinalIgnoreCase);
                newlyComputedArchPositions[archVertex.NodeId] = (effectiveSlot.X, effectiveSlot.Y);
            }

            _activeLayoutSlots[vertex] = effectiveSlot;
            _layoutSizes[vertex] = new Vector2((float)slot.EstimatedWidth, (float)slot.EstimatedHeight);

            var card = MountVertexCard(vertex, palette, brushes, (float)effectiveSlot.EstimatedWidth, new Vector2((float)effectiveSlot.X, (float)effectiveSlot.Y));
            GodotVfxHelper.PlayPopIn(card, 0.20);
        }

        if (newlyComputedArchPositions is { Count: > 0 })
        {
            ArchInitialPositionsComputed?.Invoke(newlyComputedArchPositions);
        }

        // Bind now at the estimated sizes: the next frame's SyncEdgeAnchorsToCardSizes rebinds at the measured ones, but
        // it is skipped while the edge layer is hidden or the orbit runs, and edges of the previous graph must not linger.
        _edgeLayer.BindGraphEdges(graph, _activeLayoutSlots, palette, _orientation, positionalRouting: _externalGraph != null, newScene: true);
        _edgeAnchorsDirty = true;
    }

    /// <summary>Builds the card of <paramref name="vertex"/>, puts it on the node layer and files its teardowns under the vertex.</summary>
    private Control MountVertexCard(IStagingVertex vertex, CelestialThemeDescriptor palette, StagingGraphBrushSet brushes, float minWidth, Vector2 position)
    {
        _cardTeardowns = new List<Action>();
        try
        {
            var card = BuildVertexCard(vertex, palette, brushes, minWidth);
            card.Position = position;
            AttachVertexCardHandlers(vertex, card);
            GodotFonts.ApplyGraphFonts(card);
            _nodeLayer.AddChild(card);
            _vertexCards[vertex] = card;
            _teardownsByVertex[vertex] = _cardTeardowns;
            return card;
        }
        catch
        {
            // A build that fails part-way has already subscribed: undo that, or the subscriptions outlive the card.
            foreach (var teardown in _cardTeardowns) teardown();
            throw;
        }
        finally
        {
            _cardTeardowns = new List<Action>();
        }
    }

    // A change's own properties (state, read, bookmark, detail, code...) alter only its card, so only that card is
    // built again; the other cards, their subscriptions and their place stay. The whole graph is rebuilt when
    // vertices or edges change, and whenever a single card cannot be replaced safely.
    private void QueueCardRefresh(MutationVertex mut)
    {
        if (_rebuildQueued) return;
        _cardsToRefresh.Add(mut);
        if (_cardRefreshQueued) return;
        _cardRefreshQueued = true;
        Callable.From(RefreshQueuedCards).CallDeferred();
    }

    private void RefreshQueuedCards()
    {
        _cardRefreshQueued = false;
        if (_cardsToRefresh.Count == 0) return;
        var changed = new List<MutationVertex>(_cardsToRefresh);
        _cardsToRefresh.Clear();
        if (_rebuildQueued) return; // the rebuild on its way builds these cards too

        var graph = _viewModel?.StagingGraph;
        bool canReplace = IsInsideTree() && IsVisibleInTree() && !_staleWhileHidden && _nodeLayer.Visible && graph != null
                          && changed.TrueForAll(mut => _vertexCards.TryGetValue(mut, out var shown) && GodotObject.IsInstanceValid(shown)
                                                       && _activeLayoutSlots.ContainsKey(mut) && graph.ContainsVertex(mut));
        if (!canReplace)
        {
            QueueRebuild();
            return;
        }

        var timer = System.Diagnostics.Stopwatch.StartNew();
        var palette = GetActivePalette();
        var brushes = StagingGraphBrushSet.Get(palette.Theme);
        foreach (var mut in changed)
        {
            ReplaceMutationCard(mut, palette, brushes);
        }

        // The new cards may have another size: measure again and let the layout move the cards around them.
        _measuredLayoutPasses = 0;
        _resizeRelayoutPending = true;
        _edgeAnchorsDirty = true;
        Serilog.Log.Debug("[Graph] Replaced {Changed} of {Cards} cards in {Elapsed:0.0} ms.", changed.Count, _vertexCards.Count, timer.Elapsed.TotalMilliseconds);
    }

    private void ReplaceMutationCard(MutationVertex mut, CelestialThemeDescriptor palette, StagingGraphBrushSet brushes)
    {
        var old = _vertexCards[mut];
        var position = old.Position;
        var oldSize = old.Size;
        int index = old.GetIndex();
        if (ReferenceEquals(_draggedVertex, mut)) _draggedVertex = null;

        RunTeardowns(mut);
        _nodeLayer.RemoveChild(old);
        old.QueueFree();

        // The width a rebuild of the whole graph would give this card, which depends on what it shows now.
        var (estimatedWidth, estimatedHeight) = StagingDagLayoutCalculator.DefaultEstimateSize(mut);
        _layoutSizes[mut] = new Vector2((float)estimatedWidth, (float)estimatedHeight);
        var card = MountVertexCard(mut, palette, brushes, (float)estimatedWidth, position);
        _nodeLayer.MoveChild(card, Math.Min(index, _nodeLayer.GetChildCount() - 1));

        if (_pendingStateEffects.Remove(mut, out var state))
        {
            if (state == MutationState.Applied)
            {
                GodotVfxHelper.SpawnParticleBurst(
                    card,
                    oldSize / 2.0f,
                    GodotStyleFactory.ParseHex("#4EC9B0"),
                    GodotStyleFactory.ParseHex("#D4AF37"),
                    34,
                    0.85f);
            }
            else
            {
                GodotVfxHelper.PlayCardShake(card, 7.0f);
            }
        }
    }

    /// <summary>
    /// The task's root turned done. Right after an apply (the engine sets the state, then the completion, in one go) that
    /// apply was its last change: Cathode Ray Sunshine plays from the root card. A task done by rejecting its last changes,
    /// or found done when loaded, plays nothing.
    /// </summary>
    private void OnTaskDone(ChangeSetRootVertex root)
    {
        if (_lastAppliedMs == 0 || Time.GetTicksMsec() - _lastAppliedMs > 1500) return;
        _lastAppliedMs = 0;

        var viewportCenter = GetViewport().GetVisibleRect().GetCenter();
        var origin = _vertexCards.TryGetValue(root, out var card) && GodotObject.IsInstanceValid(card) && card.IsVisibleInTree()
            ? card.GetGlobalTransformWithCanvas() * (card.Size / 2f)
            : viewportCenter;
        CathodeRaySunshine.Play(this, origin);
    }

    private void RunTeardowns(IStagingVertex vertex)
    {
        if (!_teardownsByVertex.Remove(vertex, out var teardowns)) return;
        for (int i = 0; i < teardowns.Count; i++)
        {
            teardowns[i].Invoke();
        }
    }

    private void ResetCameraForEmptyGraph()
    {
        CancelCameraTweens();
        _needsAutoFit = true;
        _autoFitPending = false;
        _cameraAdjustedByUser = false;
        _zoom = 1.0f;
        _panOffset = Vector2.Zero;
        ApplyTransformToWorld();
    }

    private void AttachVertexCardHandlers(IStagingVertex vertex, Control card)
    {
        void OnCardResized() => _edgeAnchorsDirty = true;

        // INVARIANT: cards sit on a free layer, where a Control grows to its minimum size but never shrinks. A graph
        // built on a hidden tab measures its wrapped labels at zero width (one word per line), so shrink back here.
        void OnCardMinimumSizeChanged() => card.ResetSize();

        void OnCardGuiInput(InputEvent @event)
        {
            // During the dive the graph shown is being left: its cards are neither dragged (a position saved mid-dive
            // would be bogus) nor opened.
            if (IsDiving && @event is InputEventMouseButton { ButtonIndex: MouseButton.Left })
            {
                _draggedVertex = null;
                card.AcceptEvent();
                return;
            }
            if (@event is InputEventMouseButton mb && mb.ButtonIndex == MouseButton.Left)
            {
                if (mb.DoubleClick && mb.Pressed)
                {
                    _draggedVertex = null;
                    card.AcceptEvent();
                    if (vertex is IArchPositionedVertex openedVertex && ArchNodeOpened != null) ArchNodeOpened(openedVertex.NodeId);
                    else _viewModel?.ActivateVertex(vertex);
                    return;
                }

                if (mb.Pressed)
                {
                    _draggedVertex = vertex;
                    _vertexDragMoved = false;
                    _vertexPressPos = mb.GlobalPosition;
                    var worldMouse = (GetLocalMousePosition() - _panOffset) / _zoom;
                    _vertexDragGrabOffset = worldMouse - card.Position;
                    card.MoveToFront();
                    card.AcceptEvent();
                }
                else if (ReferenceEquals(_draggedVertex, vertex))
                {
                    _draggedVertex = null;
                    card.AcceptEvent();
                    if (!_vertexDragMoved)
                    {
                        // A click, not a drag: nothing moved, so no position is pinned.
                        if (vertex is IArchPositionedVertex clickedVertex) ArchNodeClicked?.Invoke(clickedVertex.NodeId);
                    }
                    else if (vertex is IArchPositionedVertex archVertex)
                    {
                        archVertex.SavedX = card.Position.X;
                        archVertex.SavedY = card.Position.Y;
                        ArchNodePositionPinned?.Invoke(archVertex.NodeId, card.Position.X, card.Position.Y);
                    }
                }
            }
            else if (@event is InputEventMouseMotion motion && ReferenceEquals(_draggedVertex, vertex))
            {
                if (!_vertexDragMoved)
                {
                    if (motion.GlobalPosition.DistanceTo(_vertexPressPos) < ContextClickSlop)
                    {
                        card.AcceptEvent();
                        return;
                    }
                    _vertexDragMoved = true;
                }

                var worldMouse = (GetLocalMousePosition() - _panOffset) / _zoom;
                var newPos = worldMouse - _vertexDragGrabOffset;
                card.Position = newPos;
                _userPinnedPositions[vertex] = newPos;
                _edgeAnchorsDirty = true;
                card.AcceptEvent();
            }
        }

        // Hover on an Architecture card (its hidden links show while it is hovered). Godot reports leaving the card when
        // the mouse moves onto a child that takes the mouse (a button), so a leave counts only once outside the card.
        string? hoverId = (vertex as IArchPositionedVertex)?.NodeId;
        void OnCardMouseEntered()
        {
            if (hoverId == null) return;
            _hoveredArchNodeId = hoverId;
            ArchNodeHovered?.Invoke(hoverId);
        }
        void OnCardMouseExited()
        {
            if (hoverId == null) return;
            Callable.From(() =>
            {
                // Moving straight onto another card enters it before this deferred leave runs: only the card still
                // hovered may clear the hover.
                if (!string.Equals(_hoveredArchNodeId, hoverId, StringComparison.Ordinal)) return;
                if (!GodotObject.IsInstanceValid(card) || !card.IsVisibleInTree() ||
                    !new Rect2(Vector2.Zero, card.Size).HasPoint(card.GetLocalMousePosition()))
                {
                    _hoveredArchNodeId = null;
                    ArchNodeHovered?.Invoke(null);
                }
            }).CallDeferred();
        }

        card.GuiInput += OnCardGuiInput;
        card.Resized += OnCardResized;
        card.MinimumSizeChanged += OnCardMinimumSizeChanged;
        card.MouseEntered += OnCardMouseEntered;
        card.MouseExited += OnCardMouseExited;
        _cardTeardowns.Add(() =>
        {
            if (GodotObject.IsInstanceValid(card))
            {
                card.GuiInput -= OnCardGuiInput;
                card.Resized -= OnCardResized;
                card.MinimumSizeChanged -= OnCardMinimumSizeChanged;
                card.MouseEntered -= OnCardMouseEntered;
                card.MouseExited -= OnCardMouseExited;
            }
        });
    }

    private void SubscribeVertexRefresh(StagingVertexBase vertex)
    {
        void OnChanged(object? sender, PropertyChangedEventArgs e)
        {
            // Hover fading is applied in place on the card (FollowArchDimming); rebuilding the graph would flicker.
            // So is the "Show in Staging Area" outline (FollowArchLocated).
            if (e.PropertyName is nameof(PlanTaskVertex.IsArchDimmed) or nameof(FileGroupVertex.IsArchLocated)) return;
            if (vertex is ChangeSetRootVertex { IsDone: true } root && e.PropertyName == nameof(ChangeSetRootVertex.IsDone)) OnTaskDone(root);
            QueueRebuild();
        }

        vertex.PropertyChanged += OnChanged;
        _cardTeardowns.Add(() => vertex.PropertyChanged -= OnChanged);
    }

    private void SubscribeMutationVertexEvents(MutationVertex mut)
    {
        void OnChanged(object? sender, PropertyChangedEventArgs e)
        {
            if (e.PropertyName is nameof(MutationVertex.IsHoldingApply) or nameof(MutationVertex.HoldApplyProgress) or nameof(MutationVertex.DirectApplyButtonText))
            {
                return;
            }

            // The burst and the shake play on the card that replaces this one: this one is freed by the refresh.
            if (e.PropertyName == nameof(MutationVertex.State))
            {
                if (mut.State is MutationState.Applied or MutationState.Conflict or MutationState.Error)
                {
                    _pendingStateEffects[mut] = mut.State;
                }
                else
                {
                    _pendingStateEffects.Remove(mut);
                }
                _lastAppliedMs = mut.State == MutationState.Applied ? Time.GetTicksMsec() : 0;
            }

            // A rejection finishing the task is no apply.
            if (e.PropertyName == nameof(MutationVertex.IsRejected)) _lastAppliedMs = 0;

            QueueCardRefresh(mut);
        }

        mut.PropertyChanged += OnChanged;
        _cardTeardowns.Add(() => mut.PropertyChanged -= OnChanged);
    }

    private void ClearCardSubscriptions()
    {
        foreach (var vertex in new List<IStagingVertex>(_teardownsByVertex.Keys))
        {
            RunTeardowns(vertex);
        }

        // Teardowns registered outside a card's build.
        for (int i = 0; i < _cardTeardowns.Count; i++)
        {
            _cardTeardowns[i].Invoke();
        }
        _cardTeardowns.Clear();
        _cardsToRefresh.Clear();
        _pendingStateEffects.Clear();
    }
}
