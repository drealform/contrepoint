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
/// Pointer input handling: pan, click, context menu and vertex dragging.
/// </summary>
public partial class StagingGraphViewNode
{
    public override void _GuiInput(InputEvent @event)
    {
        if (@event is InputEventMouseButton mb)
        {
            HandleMouseButton(mb);
        }
        else if (@event is InputEventMouseMotion mm)
        {
            HandleMouseMotion(mm);
        }
    }

    private void HandleMouseButton(InputEventMouseButton mb)
    {
        if (mb.ButtonIndex == MouseButton.WheelUp && mb.Pressed)
        {
            ApplyZoomDelta(ZoomStep, mb.Position);
            AcceptEvent();
            return;
        }

        if (mb.ButtonIndex == MouseButton.WheelDown && mb.Pressed)
        {
            ApplyZoomDelta(-ZoomStep, mb.Position);
            AcceptEvent();
            return;
        }

        if (mb.ButtonIndex is not (MouseButton.Middle or MouseButton.Left or MouseButton.Right))
        {
            return;
        }

        // INVARIANT: the dive into a card plays out untouched. The view model already shows the view entered, so a click,
        // double-click (up a level) or context menu now would act on it from the graph being left. Press and release both.
        if (IsDiving)
        {
            _leftClickPending = _rightClickPending = false;
            AcceptEvent();
            return;
        }

        if (mb.Pressed)
        {
            var worldPos = (mb.Position - _panOffset) / _zoom;
            if (mb.ButtonIndex == MouseButton.Left && _orbitPhysicsNode.IsRunning && _orbitPhysicsNode.TryBeginDragAt(worldPos))
            {
                AcceptEvent();
                return;
            }

            if (mb.ButtonIndex == MouseButton.Left && mb.DoubleClick && ArchCanvasDoubleClicked != null && !IsPointerOverCard())
            {
                AcceptEvent();
                ArchCanvasDoubleClicked();
                return;
            }

            _rightClickPending = mb.ButtonIndex == MouseButton.Right;
            _rightPressPos = mb.Position;
            _leftClickPending = mb.ButtonIndex == MouseButton.Left;
            _leftPressPos = mb.Position;
            // The user takes over the camera: a zoom animation still playing ends where it was going.
            CancelCameraTweens();
            _isPanning = true;
            _panStartMousePos = mb.Position;
            _panStartOffset = _panOffset;
            MouseDefaultCursorShape = CursorShape.Move;
            AcceptEvent();
        }
        else
        {
            _orbitPhysicsNode.EndDrag();
            _isPanning = false;
            MouseDefaultCursorShape = CursorShape.Arrow;

            if (mb.ButtonIndex == MouseButton.Right && _rightClickPending)
            {
                _rightClickPending = false;
                if (mb.Position.DistanceTo(_rightPressPos) < ContextClickSlop)
                {
                    if (!IsPointerOverCard() && ArchEdgeContextRequested != null &&
                        _edgeLayer.Visible && _edgeLayer.ArchEdgeIdAt((mb.Position - _panOffset) / _zoom) is { } edgeId)
                    {
                        AcceptEvent();
                        ArchEdgeContextRequested(edgeId);
                    }
                    else if (!IsPointerOverCard())
                    {
                        OpenContextMenu();
                        AcceptEvent();
                    }
                    else if (ArchNodeContextRequested != null
                             && FindTopmostCardVertexAt((mb.Position - _panOffset) / _zoom) is IArchPositionedVertex archVertex)
                    {
                        AcceptEvent();
                        ArchNodeContextRequested(archVertex.NodeId);
                    }
                }
            }
            else if (mb.ButtonIndex == MouseButton.Left && _leftClickPending)
            {
                _leftClickPending = false;
                if (ArchCanvasClicked != null && mb.Position.DistanceTo(_leftPressPos) < ContextClickSlop && !IsPointerOverCard())
                {
                    AcceptEvent();
                    // A click on an edge selects it; anywhere else on the canvas clears the selection.
                    if (ArchEdgeClicked != null && _edgeLayer.Visible &&
                        _edgeLayer.ArchEdgeIdAt((mb.Position - _panOffset) / _zoom) is { } edgeId)
                    {
                        ArchEdgeClicked(edgeId);
                    }
                    else
                    {
                        ArchCanvasClicked();
                    }
                }
            }
        }
    }

    /// <summary>
    /// Cards pass mouse events through to this view (so a drag that starts on a card still pans),
    /// so a click on empty space has to be told apart by an explicit hit test.
    /// </summary>
    private bool IsPointerOverCard()
    {
        var pointer = GetGlobalMousePosition();
        foreach (var card in _vertexCards.Values)
        {
            if (GodotObject.IsInstanceValid(card) && card.Visible && card.GetGlobalRect().HasPoint(pointer))
            {
                return true;
            }
        }

        return false;
    }

    private void OpenContextMenu()
    {
        if (_contextMenu == null || !GodotObject.IsInstanceValid(_contextMenu)) return;

        int toggleIndex = _contextMenu.GetItemIndex(ContextMenuOrientationId);
        _contextMenu.SetItemText(toggleIndex, _orientation == StagingLayoutOrientation.LeftToRight ? "Vertical layout" : "Horizontal layout");
        _contextMenu.SetItemDisabled(toggleIndex, _viewModel == null || _vertexCards.Count == 0 || _orbitPhysicsNode.IsRunning);
        int effectsIndex = _contextMenu.GetItemIndex(ContextMenuEdgeEffectsId);
        _contextMenu.SetItemChecked(effectsIndex, !UserSettingsManager.Instance.Current.DisableEdgeEffects);
        _contextMenu.SetItemTooltip(effectsIndex, "Moving dots and electricity along the edges (saved; every graph)");
        int sunshineIndex = _contextMenu.GetItemIndex(ContextMenuCathodeRayId);
        _contextMenu.SetItemChecked(sunshineIndex, !UserSettingsManager.Instance.Current.DisableCathodeRaySunshine);
        _contextMenu.SetItemTooltip(sunshineIndex, "The burst when a task's last change is applied or the plan is done (saved)");

        _contextMenu.Position = (Vector2I)GetViewport().GetMousePosition();
        _contextMenu.Popup();
    }

    private void OnContextMenuIdPressed(long id)
    {
        switch (id)
        {
            case ContextMenuFitId:
                OnFitViewPressed();
                break;
            case ContextMenuSortId:
                OnArrangePressed();
                break;
            case ContextMenuEdgeEffectsId:
                // Saved; the settings change applies it to every graph (BrainGodotRoot), this one included.
                bool off = !UserSettingsManager.Instance.Current.DisableEdgeEffects;
                ApplyEdgeEffects(!off);
                _ = UserSettingsManager.Instance.UpdateIfChangedAsync(settings =>
                {
                    if (settings.DisableEdgeEffects == off) return false;
                    settings.DisableEdgeEffects = off;
                    return true;
                }, notify: true);
                break;
            case ContextMenuCathodeRayId:
                // Saved; CathodeRaySunshine.Play reads it each time, so nothing else needs telling.
                bool sunshineOff = !UserSettingsManager.Instance.Current.DisableCathodeRaySunshine;
                _ = UserSettingsManager.Instance.UpdateIfChangedAsync(settings =>
                {
                    if (settings.DisableCathodeRaySunshine == sunshineOff) return false;
                    settings.DisableCathodeRaySunshine = sunshineOff;
                    return true;
                }, notify: true);
                break;
            case ContextMenuOrientationId:
                _viewModel?.SetPreferredGraphOrientation(_orientation == StagingLayoutOrientation.LeftToRight
                    ? StagingLayoutOrientation.TopDown
                    : StagingLayoutOrientation.LeftToRight);
                break;
        }
    }

    private void HandleMouseMotion(InputEventMouseMotion mm)
    {
        var worldPos = (mm.Position - _panOffset) / _zoom;
        if (_orbitPhysicsNode.IsRunning && _orbitPhysicsNode.UpdateDrag(worldPos))
        {
            AcceptEvent();
            return;
        }

        if (_isPanning)
        {
            _cameraAdjustedByUser = true;
            _panOffset = _panStartOffset + (mm.Position - _panStartMousePos);
            ApplyTransformToWorld();
            AcceptEvent();
            return;
        }

        if (_edgeLayer.Visible)
        {
            _edgeLayer.UpdateHover(worldPos);
            _edgeLayer.SetHoveredVertex(FindTopmostCardVertexAt(worldPos));
        }
    }

    /// <summary>
    /// The vertex whose card is under <paramref name="worldPos"/>, topmost first. Cards pass their motion events up to
    /// this view, so hover is hit-tested here rather than through per-card enter/exit signals.
    /// </summary>
    private IStagingVertex? FindTopmostCardVertexAt(Vector2 worldPos)
    {
        IStagingVertex? hit = null;
        int hitIndex = -1;
        foreach (var (vertex, card) in _vertexCards)
        {
            if (!GodotObject.IsInstanceValid(card) || !card.Visible) continue;
            if (!new Rect2(card.Position, card.Size).HasPoint(worldPos)) continue;

            int index = card.GetIndex();
            if (index > hitIndex)
            {
                hitIndex = index;
                hit = vertex;
            }
        }

        return hit;
    }
}
