using System;
using System.Diagnostics;
using System.Linq;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using GraphShape.Controls;
using WonderBuild.Core.Configuration;
using WonderBuild.Presentation.Services;
using WonderBuild.Presentation.Staging.Common;
using WonderBuild.Presentation.Staging.Services;
using WonderBuild.Presentation.Staging.ViewModels.Components;
using WonderBuild.Presentation.Staging.ViewModels.Graph;

namespace WonderBuild.Brain.Wpf.Views;

public sealed class StagingGraphOrbitController
{
    private readonly StagingGraphLayout _graphLayout;
    private readonly ScrollViewer _scrollViewer;
    private readonly Stopwatch _stopwatch = new();
    private readonly OrbitPhysicsSimulator _simulator = new();

    private TimeSpan _lastTickTime;
    private bool _isRunning;
    private bool _hasCenteredInitialView;
    private bool _hasCenteredWithPlanRoot;

    public bool IsRunning => _isRunning;
    public OrbitPhysicsSimulator Simulator => _simulator;

    public StagingGraphOrbitController(StagingGraphLayout graphLayout, ScrollViewer scrollViewer)
    {
        _graphLayout = graphLayout ?? throw new ArgumentNullException(nameof(graphLayout));
        _scrollViewer = scrollViewer ?? throw new ArgumentNullException(nameof(scrollViewer));
    }

    public void UpdateState(StagingAreaCoordinatorViewModel? viewModel, bool isGenerating = true)
    {
        var currentGraph = viewModel?.StagingGraph;

        if (!isGenerating || currentGraph == null || currentGraph.VertexCount == 0)
        {
            if (_isRunning)
            {
                Stop();
            }

            if (currentGraph != null && currentGraph.VertexCount > 0)
            {
                _graphLayout.AnimationLength = TimeSpan.FromMilliseconds(300);
                _graphLayout.LayoutAlgorithmType = StagingLayoutAlgorithmFactory.StagingTreeAlgorithmType;
            }
            return;
        }

        bool hasLoadingNodes = false;
        foreach (var v in currentGraph.Vertices)
        {
            if (v is LoadingNodeVertex)
            {
                hasLoadingNodes = true;
                break;
            }
        }

        if (hasLoadingNodes)
        {
            if (!_isRunning)
            {
                _graphLayout.AnimationLength = TimeSpan.Zero;
                _graphLayout.LayoutAlgorithmType = string.Empty;
                Start();
            }
        }
        else
        {
            if (_isRunning)
            {
                Stop();
            }

            if (currentGraph.VertexCount > 0)
            {
                _graphLayout.AnimationLength = TimeSpan.FromMilliseconds(300);
                _graphLayout.LayoutAlgorithmType = StagingLayoutAlgorithmFactory.StagingTreeAlgorithmType;
            }
        }
    }

    public void Start()
    {
        if (_isRunning) return;

        _isRunning = true;
        _hasCenteredInitialView = false;
        _hasCenteredWithPlanRoot = false;
        _simulator.Reset();
        _lastTickTime = TimeSpan.Zero;
        _stopwatch.Restart();
        CompositionTarget.Rendering += OnRenderingTick;
    }

    public void Stop()
    {
        if (!_isRunning) return;

        _isRunning = false;
        CompositionTarget.Rendering -= OnRenderingTick;
        _stopwatch.Stop();
        _lastTickTime = TimeSpan.Zero;
        _hasCenteredWithPlanRoot = false;
        // Reset ends a drag in progress, so the mouse-up that would release the capture is no longer handled here.
        if (_simulator.IsDragging) _graphLayout.ReleaseMouseCapture();
        _simulator.Reset();
        _graphLayout.InvalidateVisual();
    }

    private void OnRenderingTick(object? sender, EventArgs e)
    {
        if (!_isRunning) return;

        var currentTime = _stopwatch.Elapsed;
        if (_lastTickTime == TimeSpan.Zero)
        {
            _lastTickTime = currentTime;
            return;
        }

        double deltaSeconds = (currentTime - _lastTickTime).TotalSeconds;
        _lastTickTime = currentTime;

        var graph = _graphLayout.Graph;
        if (graph == null) return;

        double viewW = _scrollViewer.ActualWidth > 0 ? _scrollViewer.ActualWidth : 800.0;
        double viewH = _scrollViewer.ActualHeight > 0 ? _scrollViewer.ActualHeight : 600.0;

        // Read per tick so toggling the setting applies to a running orbit.
        _simulator.IsMotionFrozen = UserSettingsManager.Instance.Current.DisableVisualEffects;
        _simulator.Tick(graph, deltaSeconds, viewW, viewH);

        if (_simulator.ActiveNodes.Count == 0 && _simulator.SubOrbiters.Count == 0)
        {
            Stop();
            return;
        }

        // Center on Sun once the scroll viewer layout has properly measured its extent
        if (!_hasCenteredInitialView && _scrollViewer.ExtentHeight > _scrollViewer.ViewportHeight)
        {
            CenterOnSun();
            _hasCenteredInitialView = true;
        }

        // Apply calculated coordinates to GraphLayout and Canvas
        foreach (var node in _simulator.ActiveNodes)
        {
            ApplyCoordinates(node);
        }

        foreach (var subNode in _simulator.SubOrbiters)
        {
            ApplyCoordinates(subNode);
        }

        LoadingNodeVertex? coreNode = null;
        ChangeSetRootVertex? planRoot = null;
        foreach (var v in graph.Vertices)
        {
            if (coreNode == null && v is LoadingNodeVertex { IsCenterCore: true } core) coreNode = core;
            else if (planRoot == null && v is ChangeSetRootVertex root) planRoot = root;
            if (coreNode != null && planRoot != null) break;
        }

        if (coreNode != null) ApplyCoordinates(coreNode);

        if (planRoot != null)
        {
            ApplyPlanRootCoordinates(planRoot);

            if (!_hasCenteredWithPlanRoot && _scrollViewer.ExtentHeight > _scrollViewer.ViewportHeight)
            {
                CenterOnSun();
                _hasCenteredWithPlanRoot = true;
            }
        }

        _graphLayout.InvalidateVisual();
    }

    private void ApplyPlanRootCoordinates(ChangeSetRootVertex root)
    {
        var vc = _graphLayout.GetVertexControl(root);
        if (vc == null) return;

        var (coreCenterX, coreCenterY) = SolarOrbitGeometryHelper.ResolveCoreCenter(_simulator.CoreCenter);
        var (planX, planY) = SolarOrbitGeometryHelper.CalculatePlanRootPosition(coreCenterX, coreCenterY);

        GraphLayout.SetX(vc, planX);
        GraphLayout.SetY(vc, planY);
        Canvas.SetLeft(vc, planX);
        Canvas.SetTop(vc, planY);
    }

    public void CenterOnSun()
    {
        double scale = 1.0;
        if (_graphLayout.LayoutTransform is ScaleTransform st && st.ScaleX > 0)
        {
            scale = st.ScaleX;
        }

        double viewW = _scrollViewer.ViewportWidth > 0 ? _scrollViewer.ViewportWidth : _scrollViewer.ActualWidth;
        double viewH = _scrollViewer.ViewportHeight > 0 ? _scrollViewer.ViewportHeight : _scrollViewer.ActualHeight;

        if (viewW <= 0) viewW = 800;
        if (viewH <= 0) viewH = 600;

        var (coreCenterX, coreCenterY) = SolarOrbitGeometryHelper.ResolveCoreCenter(_simulator.CoreCenter);
        bool hasPlanRoot = _graphLayout.Graph?.Vertices.OfType<ChangeSetRootVertex>().Any() == true;
        var (focalX, focalY) = SolarOrbitGeometryHelper.CalculateSolarFocalPoint(coreCenterX, coreCenterY, hasPlanRoot);

        double targetX = (focalX * scale) - (viewW / 2.0);
        double targetY = (focalY * scale) - (viewH / 2.0);

        _scrollViewer.ScrollToHorizontalOffset(Math.Max(0, targetX));
        _scrollViewer.ScrollToVerticalOffset(Math.Max(0, targetY));
    }

    private void ApplyCoordinates(LoadingNodeVertex node)
    {
        var vc = _graphLayout.GetVertexControl(node);
        if (vc == null) return;

        GraphLayout.SetX(vc, node.X);
        GraphLayout.SetY(vc, node.Y);
        Canvas.SetLeft(vc, node.X);
        Canvas.SetTop(vc, node.Y);
    }

    public bool HandleMouseDown(object? sender, IStagingVertex? vertex)
    {
        if (!_isRunning || vertex is not LoadingNodeVertex node) return false;

        _simulator.StartDrag(node);
        _graphLayout.CaptureMouse();
        return true;
    }

    public bool HandleMouseMove(MouseEventArgs e)
    {
        if (!_simulator.IsDragging) return false;

        var mousePos = e.GetPosition(_graphLayout);
        _simulator.UpdateDrag(mousePos.X, mousePos.Y);
        e.Handled = true;
        return true;
    }

    /// <summary>The layout lost the mouse without a mouse-up (Alt+Tab, a dialog): the drag ends there.</summary>
    public void HandleLostMouseCapture(object? source)
    {
        if (_simulator.IsDragging && ReferenceEquals(source, _graphLayout)) _simulator.EndDrag();
    }

    public bool HandleMouseUp(MouseButtonEventArgs e)
    {
        if (_simulator.IsDragging)
        {
            _simulator.EndDrag();
            _graphLayout.ReleaseMouseCapture();
            e.Handled = true;
            return true;
        }

        return false;
    }
}
