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
/// Edge anchor syncing and measured-size layout passes.
/// </summary>
public partial class StagingGraphViewNode
{
    /// <summary>Redraws the edges at the current card positions (an edge was shown or hidden).</summary>
    public void RedrawEdges()
    {
        var graph = ActiveGraph;
        if (graph == null || !IsInsideTree()) return;
        _edgeLayer.BindGraphEdges(graph, _activeLayoutSlots, GetActivePalette(), _orientation, positionalRouting: _externalGraph != null);
    }

    private void SyncEdgeAnchorsToCardSizes()
    {
        // The Architecture tab binds its own graph (ActiveGraph); its cards keep their saved positions, so there the
        // measured re-layout is skipped and only the edge anchors follow the measured (slim) cards.
        var graph = ActiveGraph;
        if (graph == null || !_edgeLayer.Visible || !_nodeLayer.Visible || _orbitPhysicsNode.IsRunning) return;

        bool allMeasured = InspectMeasuredCardSizes(out bool sizesDrifted);
        if (_externalGraph != null)
        {
            _resizeRelayoutPending = false;
        }
        else if (sizesDrifted && _measuredLayoutPasses < MaxMeasuredLayoutPasses)
        {
            _measuredLayoutPasses++;
            _resizeRelayoutPending = false;
            ApplyMeasuredLayout(graph);
        }
        else if (_resizeRelayoutPending)
        {
            _resizeRelayoutPending = false;
            ApplyMeasuredLayout(graph);
        }
        // Every card is measured and laid out: a top edge still waiting to be kept has nothing left to keep it from.
        if (allMeasured) _keepTop = null;

        foreach (var (vertex, card) in _vertexCards)
        {
            if (!GodotObject.IsInstanceValid(card) || !_activeLayoutSlots.TryGetValue(vertex, out var slot)) continue;
            // A group card's stacked sheets reach past it, right and down: edges end at their outer edge, so an arrow
            // coming from below or from the right keeps its head instead of ending under the sheets.
            float stack = vertex is ArchGroupVertex ? ArchStackBackdropNode.Depth : 0f;
            _activeLayoutSlots[vertex] = slot with
            {
                X = card.Position.X,
                Y = card.Position.Y,
                EstimatedWidth = card.Size.X + stack,
                EstimatedHeight = card.Size.Y + stack
            };
        }

        _edgeLayer.BindGraphEdges(graph, _activeLayoutSlots, GetActivePalette(), _orientation, positionalRouting: _externalGraph != null);

        if (_autoFitPending && allMeasured)
        {
            _autoFitPending = false;
            AutoFitGraphToViewport();
        }
    }

    private bool InspectMeasuredCardSizes(out bool sizesDrifted)
    {
        bool allMeasured = true;
        sizesDrifted = false;
        foreach (var (vertex, card) in _vertexCards)
        {
            if (!GodotObject.IsInstanceValid(card)) continue;
            var size = card.Size;
            if (size.X <= 1.0f || size.Y <= 1.0f)
            {
                allMeasured = false;
                continue;
            }

            if (!_layoutSizes.TryGetValue(vertex, out var used) ||
                Math.Abs(size.X - used.X) > MeasuredSizeTolerance ||
                Math.Abs(size.Y - used.Y) > MeasuredSizeTolerance)
            {
                sizesDrifted = true;
            }
        }

        return allMeasured;
    }

    private void ApplyMeasuredLayout(StagingGraph graph)
    {
        var previousOrientation = _orientation;
        var layout = CalculateViewLayout(graph, ResolveMeasuredCardSize);
        // A flip refits, except while the first fit is still held back (it runs once the graph is complete).
        if (_orientation != previousOrientation && !_needsAutoFit)
        {
            _autoFitPending = true;
        }

        _totalGraphWidth = layout.TotalWidth;
        _totalGraphHeight = layout.TotalHeight;

        // A card whose content just changed keeps its top edge: the whole layout moves by what it would have moved.
        if (_keepTop is { } keep && layout.Slots.TryGetValue(keep.Vertex, out var keptSlot) && !_userPinnedPositions.ContainsKey(keep.Vertex))
        {
            _layoutShiftY = keep.Top - (float)keptSlot.Y;
        }
        _keepTop = null;

        foreach (var (vertex, slot) in layout.Slots)
        {
            _layoutSizes[vertex] = new Vector2((float)slot.EstimatedWidth, (float)slot.EstimatedHeight);
            if (!_vertexCards.TryGetValue(vertex, out var card) || !GodotObject.IsInstanceValid(card)) continue;

            var effectiveSlot = _userPinnedPositions.TryGetValue(vertex, out var pinnedPos)
                ? slot with { X = pinnedPos.X, Y = pinnedPos.Y }
                : Shifted(slot);
            _activeLayoutSlots[vertex] = effectiveSlot;
            card.Position = new Vector2((float)effectiveSlot.X, (float)effectiveSlot.Y);
        }
    }

    /// <summary>A layout slot moved by the shift that keeps a changed card's top edge in place (none for the Architecture tab).</summary>
    private VertexLayoutSlot Shifted(VertexLayoutSlot slot) =>
        _externalGraph != null || _layoutShiftY == 0f ? slot : slot with { Y = slot.Y + _layoutShiftY };

    private void ResetLayoutShift()
    {
        _layoutShiftY = 0f;
        _keepTop = null;
    }

    private (double Width, double Height) ResolveMeasuredCardSize(IStagingVertex vertex)
    {
        return _vertexCards.TryGetValue(vertex, out var card) && GodotObject.IsInstanceValid(card) && card.Size.X > 1.0f && card.Size.Y > 1.0f
            ? (card.Size.X, card.Size.Y)
            : (0.0, 0.0);
    }
}
