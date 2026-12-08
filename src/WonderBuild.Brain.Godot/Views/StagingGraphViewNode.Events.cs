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
/// View model and graph event subscriptions plus theme application.
/// </summary>
public partial class StagingGraphViewNode
{
    private void OnViewModelPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(StagingAreaCoordinatorViewModel.StagingGraph))
        {
            _needsAutoFit = true;
            _cameraAdjustedByUser = false;
            _orientation = _viewModel?.PreferredGraphOrientation ?? StagingDagLayoutCalculator.ViewOrientation;
            _userPinnedPositions.Clear();
            _edgeLayer.SetHoveredVertex(null);
            RebuildGraphScene();
        }
        else if (e.PropertyName == nameof(StagingAreaCoordinatorViewModel.PreferredGraphOrientation)
            && _viewModel?.PreferredGraphOrientation is { } preferred)
        {
            _orientation = preferred;
            OnArrangePressed();
        }
    }

    private void OnThemeChanged(CelestialGraphTheme _)
    {
        using var probe = WonderBuild.Brain.Godot.Common.SaveTimingProbe.Measure($"graph view theme ({Name})"); // TEMP [SaveTiming]
        ApplyCurrentTheme();
        RebuildGraphScene();
    }

    private CelestialThemeDescriptor GetActivePalette()
    {
        var theme = _themeService?.CurrentTheme ?? UserSettingsManager.Instance.Current.GraphTheme;
        return CelestialThemePalette.Get(theme);
    }

    private void ApplyCurrentTheme()
    {
        if (!IsInsideTree()) return;
        var brushes = StagingGraphBrushSet.Get(GetActivePalette().Theme);

        _sextantHud.AddThemeStyleboxOverride(
            "panel",
            GodotStyleFactory.CreateBox(brushes.SextantHudBackground, brushes.SextantHudBorder, brushes.NodeCornerRadius, 6, 3, 1));
        _hudDivider.Color = brushes.SextantHudBorder;

        ApplySextantButtonTheme(_zoomOutButton, brushes);
        ApplySextantButtonTheme(_zoomInButton, brushes);
        ApplySextantButtonTheme(_fitViewButton, brushes);
        LineIconTextures.SetButtonIcon(_fitViewButton, LineIcons.DurerFrame);
        ApplySextantButtonTheme(_arrangeButton, brushes);

        var flat = new StyleBoxEmpty();
        _zoomResetButton.AddThemeStyleboxOverride("normal", flat);
        _zoomResetButton.AddThemeStyleboxOverride("hover", flat);
        _zoomResetButton.AddThemeStyleboxOverride("pressed", flat);
        _zoomResetButton.AddThemeStyleboxOverride("focus", flat);
        _zoomResetButton.AddThemeColorOverride("font_color", brushes.BrassBright);
        _zoomResetButton.AddThemeColorOverride("font_hover_color", brushes.Starlight);
        _zoomResetButton.AddThemeColorOverride("font_pressed_color", brushes.Starlight);
        _zoomResetButton.MouseDefaultCursorShape = CursorShape.PointingHand;

        // Set here rather than once at creation so a theme switch re-tints the Fit icon.
        if (_contextMenu != null && GodotObject.IsInstanceValid(_contextMenu))
        {
            _contextMenu.SetItemIconModulate(_contextMenu.GetItemIndex(ContextMenuFitId), WpfColors.TextPrimary);
        }

        UpdateHudAndShader();
    }

    private static void ApplySextantButtonTheme(Button button, StagingGraphBrushSet brushes)
    {
        var bg = brushes.SextantButtonBackground;
        StagingGraphStyleKit.ApplyButtonStates(
            button, brushes,
            bg, brushes.SextantHudBorder,
            bg.Lightened(0.12f), brushes.Starlight,
            bg.Darkened(0.2f), brushes.Starlight, brushes.TextBright, brushes.SextantHudBorder, 6, 2);
    }

    private void SubscribeGraphEvents(StagingGraph? graph)
    {
        UnsubscribeGraphEvents();
        if (graph == null) return;

        _subscribedGraph = graph;
        _subscribedGraph.VertexAdded += OnGraphTopologyChanged;
        _subscribedGraph.VertexRemoved += OnGraphTopologyChanged;
        _subscribedGraph.EdgeAdded += OnGraphEdgeChanged;
        _subscribedGraph.EdgeRemoved += OnGraphEdgeChanged;
        _subscribedGraph.LocateRequested += OnGraphLocateRequested;
        _subscribedGraph.RemovedByUser += OnGraphRemovedByUser;
    }

    private void UnsubscribeGraphEvents()
    {
        if (_subscribedGraph != null)
        {
            _subscribedGraph.VertexAdded -= OnGraphTopologyChanged;
            _subscribedGraph.VertexRemoved -= OnGraphTopologyChanged;
            _subscribedGraph.EdgeAdded -= OnGraphEdgeChanged;
            _subscribedGraph.EdgeRemoved -= OnGraphEdgeChanged;
            _subscribedGraph.LocateRequested -= OnGraphLocateRequested;
            _subscribedGraph.RemovedByUser -= OnGraphRemovedByUser;
            _subscribedGraph = null;
        }
    }

    private void OnGraphTopologyChanged(IStagingVertex _)
    {
        QueueRebuild();
    }

    /// <summary>
    /// The user removed these cards; they are still mounted (the removal redraws later), so each disintegrates from a copy
    /// of its pixels. Rejected changes burn away in the theme's danger colour, anything else in its accent.
    /// </summary>
    private void OnGraphRemovedByUser(IReadOnlyList<IStagingVertex> vertices)
    {
        var cards = new List<Control>(vertices.Count);
        bool rejected = false;
        foreach (var vertex in vertices)
        {
            if (!_vertexCards.TryGetValue(vertex, out var card)) continue;
            cards.Add(card);
            rejected |= vertex is MutationVertex;
        }
        Disintegration.Play(this, cards, Disintegration.EdgeColorFor(rejected));
    }

    private void OnGraphEdgeChanged(Edge<IStagingVertex> _)
    {
        QueueRebuild();
    }

    private void QueueRebuild()
    {
        if (_rebuildQueued) return;
        _rebuildQueued = true;
        Callable.From(RebuildGraphSceneDeferred).CallDeferred();
    }

    private void RebuildGraphSceneDeferred()
    {
        if (!_rebuildQueued) return;
        _rebuildQueued = false;
        RebuildGraphScene();
    }
}
