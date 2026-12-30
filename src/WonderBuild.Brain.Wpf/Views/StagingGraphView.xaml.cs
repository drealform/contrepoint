using System.Windows.Threading;
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using GraphShape.Controls;
using WonderBuild.Presentation.Common;
using WonderBuild.Presentation.Staging.Common;
using WonderBuild.Presentation.ViewModels;
using WonderBuild.Presentation.ViewModels.Components;
using WonderBuild.Presentation.Staging.ViewModels.Components;
using WonderBuild.Presentation.Staging.ViewModels.Graph;

namespace WonderBuild.Brain.Wpf.Views;

public partial class StagingGraphView : UserControl
{
    private const double MinZoom = 0.25;
    // Fit zooms out below 25% so a large plan fits, but not below 10% (as the Architecture map and Godot): cards are
    // unreadable further out. The wheel then zooms out to where Fit went (never further), and to 25% when the graph
    // fits at that; a new graph starts again from 25%.
    private const double MinFitZoom = 0.10;
    private double _fitZoom = MinZoom;
    private double LowestZoom => Math.Min(MinZoom, _fitZoom);
    private const double MaxZoom = 3.00;
    private const double ZoomStep = 0.10;
    private const double GraphFitMargin = 48.0;
    private const double AskFitMargin = 40.0;
    private const double OrbitFitMargin = 80.0;
    private const string BackgroundMenuKey = "GraphBackgroundMenu";
    private const string SwitchOrientationTag = "SwitchOrientation";
    private static readonly TimeSpan DetailRelayoutDelay = TimeSpan.FromMilliseconds(150);
    private static readonly TimeSpan ViewportResizeDelay = TimeSpan.FromMilliseconds(150);
    private static readonly TimeSpan SettledFitMargin = TimeSpan.FromMilliseconds(100);

    private readonly StagingGraphOrbitController _orbitController;
    private readonly DispatcherTimer _detailRelayoutTimer;
    private readonly DispatcherTimer _viewportResizeTimer;
    private readonly DispatcherTimer _settledFitTimer;
    private readonly ScrollEventHandler _scrollBarScrollHandler;
    private readonly HashSet<MutationVertex> _watchedMutations = new();
    private StagingGraph? _watchedGraph;
    private Point _panOrigin;
    private double _initialHorizontalOffset;
    private double _initialVerticalOffset;
    private bool _isPanning;
    private bool _needsAutoFit = true;
    private bool _userAdjustedView;
    private PromptExecutionViewModel? _monitoredPromptExecution;

    public StagingGraphView()
    {
        InitializeComponent();
        ConfigureGraphLayout();

        _orbitController = new StagingGraphOrbitController(GraphLayoutControl, GraphScrollViewer);
        _detailRelayoutTimer = new DispatcherTimer(DispatcherPriority.ContextIdle, Dispatcher) { Interval = DetailRelayoutDelay };
        _viewportResizeTimer = new DispatcherTimer(DispatcherPriority.ContextIdle, Dispatcher) { Interval = ViewportResizeDelay };
        _settledFitTimer = new DispatcherTimer(DispatcherPriority.ContextIdle, Dispatcher);
        _scrollBarScrollHandler = OnGraphScrollBarScroll;

        Loaded += OnLoaded;
        Unloaded += OnUnloaded;
        DataContextChanged += OnDataContextChanged;
        GraphLayoutControl.VertexControlCreated += OnVertexControlCreated;
    }

    private void ConfigureGraphLayout()
    {
        // The staging-tree algorithm never overlaps cards; Automatic lets its factory skip overlap removal and edge routing.
        GraphLayoutControl.LayoutAlgorithmType = StagingLayoutAlgorithmFactory.StagingTreeAlgorithmType;
        GraphLayoutControl.OverlapRemovalConstraint = AlgorithmConstraints.Automatic;
        GraphLayoutControl.EdgeRoutingConstraint = AlgorithmConstraints.Automatic;
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        GraphLayoutControl.LayoutUpdated += OnGraphLayoutUpdated;
        GraphScrollViewer.SizeChanged += OnGraphViewportSizeChanged;
        GraphScrollViewer.AddHandler(ScrollBar.ScrollEvent, _scrollBarScrollHandler, true);
        ResetViewForNewGraph();
        SyncFitViewport();

        HookGeneratingState();
        UpdateOrbitControllerState();
        _detailRelayoutTimer.Tick += OnDetailRelayoutTick;
        _viewportResizeTimer.Tick += OnViewportResizeTick;
        _settledFitTimer.Tick += OnSettledFitTick;
        WatchGraph((DataContext as StagingAreaCoordinatorViewModel)?.StagingGraph);

        if (DataContext is StagingAreaCoordinatorViewModel vm && (vm.StagingGraph == null || vm.StagingGraph.VertexCount == 0))
        {
            ClearGraphView();
        }
    }

    private void OnUnloaded(object sender, RoutedEventArgs e)
    {
        GraphLayoutControl.LayoutUpdated -= OnGraphLayoutUpdated;
        GraphScrollViewer.SizeChanged -= OnGraphViewportSizeChanged;
        GraphScrollViewer.RemoveHandler(ScrollBar.ScrollEvent, _scrollBarScrollHandler);
        UnhookGeneratingState();
        _orbitController.Stop();
        UnwatchGraph();
        _detailRelayoutTimer.Stop();
        _detailRelayoutTimer.Tick -= OnDetailRelayoutTick;
        _viewportResizeTimer.Stop();
        _viewportResizeTimer.Tick -= OnViewportResizeTick;
        _settledFitTimer.Stop();
        _settledFitTimer.Tick -= OnSettledFitTick;
        StopHoldingCardTop();
    }

    private void OnDataContextChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (e.OldValue is StagingAreaCoordinatorViewModel oldVm)
        {
            oldVm.PropertyChanged -= OnViewModelPropertyChanged;
        }

        if (e.NewValue is StagingAreaCoordinatorViewModel newVm)
        {
            newVm.PropertyChanged += OnViewModelPropertyChanged;
            if (newVm.StagingGraph == null || newVm.StagingGraph.VertexCount == 0)
            {
                ClearGraphView();
            }
        }

        ResetViewForNewGraph();
        UpdateOrbitControllerState();
        if (IsLoaded)
        {
            WatchGraph((e.NewValue as StagingAreaCoordinatorViewModel)?.StagingGraph);
        }
    }

    private void HookGeneratingState()
    {
        UnhookGeneratingState();

        if (Window.GetWindow(this)?.DataContext is MainWindowViewModel mainVm)
        {
            _monitoredPromptExecution = mainVm.PromptExecution;
            if (_monitoredPromptExecution != null)
            {
                _monitoredPromptExecution.PropertyChanged += OnPromptExecutionPropertyChanged;
            }
        }
    }

    private void UnhookGeneratingState()
    {
        if (_monitoredPromptExecution != null)
        {
            _monitoredPromptExecution.PropertyChanged -= OnPromptExecutionPropertyChanged;
            _monitoredPromptExecution = null;
        }
    }

    private void OnPromptExecutionPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(PromptExecutionViewModel.IsGenerating))
        {
            UpdateOrbitControllerState();
            if (sender is PromptExecutionViewModel { IsGenerating: false })
            {
                _generationEndedAt = DateTime.UtcNow;
                ScheduleArrangeAfterCodeLoaded();
            }
        }
    }

    /// <summary>
    /// Phase 2 fills the mutation nodes with code, so they grow and overlap the layout computed for the empty plan.
    /// The arrange waits until WPF has measured the grown nodes, then reruns the layout with their real sizes.
    /// </summary>
    private void ScheduleArrangeAfterCodeLoaded()
    {
        Dispatcher.BeginInvoke(DispatcherPriority.ContextIdle, new Action(() =>
        {
            if (DataContext is StagingAreaCoordinatorViewModel vm &&
                vm.StagingGraph?.Vertices.OfType<MutationVertex>().Any() == true)
            {
                ArrangeGraph();
            }
        }));
    }

    private void UpdateOrbitControllerState()
    {
        bool isGenerating = false;
        if (Window.GetWindow(this)?.DataContext is MainWindowViewModel mainVm)
        {
            isGenerating = mainVm.PromptExecution.IsGenerating;
        }

        _orbitController.UpdateState(DataContext as StagingAreaCoordinatorViewModel, isGenerating);
    }

    private void OnViewModelPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(StagingAreaCoordinatorViewModel.StagingGraph))
        {
            ResetViewForNewGraph();
            UpdateOrbitControllerState();
            if (IsLoaded)
            {
                WatchGraph((DataContext as StagingAreaCoordinatorViewModel)?.StagingGraph);
            }

            if (DataContext is StagingAreaCoordinatorViewModel vm && (vm.StagingGraph == null || vm.StagingGraph.VertexCount == 0))
            {
                ClearGraphView();
            }
        }
        else if (e.PropertyName == nameof(StagingAreaCoordinatorViewModel.PreferredGraphOrientation))
        {
            ApplyPreferredOrientation();
        }
    }

    /// <summary>The orientation the user picked for the shown task; null while the view chooses what fits.</summary>
    private StagingLayoutOrientation? PreferredOrientation =>
        (DataContext as StagingAreaCoordinatorViewModel)?.PreferredGraphOrientation;

    /// <summary>The user picked an orientation: the graph is laid out again in it and fitted.</summary>
    private void ApplyPreferredOrientation()
    {
        if (PreferredOrientation is not { } preferred)
        {
            SetUserAdjustedView(_userAdjustedView);
            return;
        }

        GraphLayoutControl.StagingLayoutFactory.SetOrientation(preferred);
        if (CanArrangeChangeSet())
        {
            ArrangeGraph();
        }
    }

    /// <summary>Whether a laid-out graph is on screen (not empty, not the loading orbit).</summary>
    private bool CanArrangeChangeSet() =>
        IsLoaded && !_orbitController.IsRunning &&
        GraphLayoutControl.Graph is { VertexCount: > 0 } graph &&
        !graph.Vertices.OfType<LoadingNodeVertex>().Any();

    /// <summary>
    /// A mutation card changes size when it shows or hides its detail; GraphShape does not re-run the layout on a
    /// size change, so the view watches every mutation of the current graph and re-lays it out once per burst.
    /// </summary>
    private void WatchGraph(StagingGraph? graph)
    {
        if (ReferenceEquals(graph, _watchedGraph))
        {
            return;
        }

        UnwatchGraph();
        if (graph == null)
        {
            return;
        }

        _watchedGraph = graph;
        _watchedGraph.VertexAdded += OnGraphVertexAdded;
        _watchedGraph.VertexRemoved += OnGraphVertexRemoved;
        _watchedGraph.LocateRequested += OnGraphLocateRequested;
        _watchedGraph.RemovedByUser += OnGraphRemovedByUser;
        foreach (var mutation in graph.Vertices.OfType<MutationVertex>())
        {
            WatchMutation(mutation);
        }

        // "Show in Staging Area" switches to this tab first, so the view may only now be loaded: catch up on the pick.
        if (graph.PendingLocate is { Count: > 0 } pending) OnGraphLocateRequested(pending);
    }

    private void OnGraphLocateRequested(IReadOnlyList<IStagingVertex> vertices) => ScrollToCards(vertices, attemptsLeft: 10);

    /// <summary>The user removed these cards (a rejected change, a removed plan task): they fade away while they leave.</summary>
    private void OnGraphRemovedByUser(IReadOnlyList<IStagingVertex> vertices) =>
        WonderBuild.Brain.Wpf.Common.RemovedCardFade.Play(GraphScrollViewer,
            vertices.Select(v => GraphLayoutControl.GetVertexControl(v)).OfType<FrameworkElement>().ToList());

    /// <summary>
    /// Architecture's "Show in Staging Area": once the cards are laid out, scrolls (and zooms in to at least 80% when they
    /// fit) so the picked cards sit in the middle of the view; the auto-fit then leaves the view alone.
    /// </summary>
    private void ScrollToCards(IReadOnlyList<IStagingVertex> vertices, int attemptsLeft)
    {
        Dispatcher.BeginInvoke(DispatcherPriority.ContextIdle, new Action(() =>
        {
            if (!IsLoaded || GraphScrollViewer.ViewportWidth <= 0) { Retry(); return; }

            var controls = vertices
                .Select(v => GraphLayoutControl.GetVertexControl(v))
                .Where(c => c != null && c.ActualWidth > 0)
                .ToList();
            if (controls.Count == 0) { Retry(); return; }

            StopHoldingCardTop();
            _watchedGraph?.TakePendingLocate();
            _needsAutoFit = false;
            SetUserAdjustedView(true);

            Rect Bounds() => controls
                .Select(c => new Rect(c!.TranslatePoint(new Point(0, 0), GraphLayoutControl), new Size(c.ActualWidth, c.ActualHeight)))
                .Aggregate(Rect.Union);
            var bounds = Bounds();
            double fit = ViewportGeometryHelper.CalculateFitScale(
                GraphScrollViewer.ViewportWidth, GraphScrollViewer.ViewportHeight, bounds.Width, bounds.Height,
                padding: GraphFitMargin, minZoom: MinZoom, maxZoom: 1.0);
            ApplyZoom(Math.Min(Math.Max(GraphScaleTransform.ScaleX, 0.8), fit));
            GraphScrollViewer.UpdateLayout();

            double scale = GraphScaleTransform.ScaleX;
            bounds = Bounds();
            GraphScrollViewer.ScrollToHorizontalOffset(bounds.X * scale + (bounds.Width * scale - GraphScrollViewer.ViewportWidth) / 2);
            GraphScrollViewer.ScrollToVerticalOffset(bounds.Y * scale + (bounds.Height * scale - GraphScrollViewer.ViewportHeight) / 2);
        }));

        void Retry()
        {
            if (attemptsLeft > 0) ScrollToCards(vertices, attemptsLeft - 1);
        }
    }

    private void UnwatchGraph()
    {
        if (_watchedGraph != null)
        {
            _watchedGraph.VertexAdded -= OnGraphVertexAdded;
            _watchedGraph.VertexRemoved -= OnGraphVertexRemoved;
            _watchedGraph.LocateRequested -= OnGraphLocateRequested;
            _watchedGraph.RemovedByUser -= OnGraphRemovedByUser;
            _watchedGraph = null;
        }

        foreach (var mutation in _watchedMutations)
        {
            mutation.PropertyChanged -= OnMutationPropertyChanged;
        }
        _watchedMutations.Clear();
    }

    private void WatchMutation(MutationVertex mutation)
    {
        if (_watchedMutations.Add(mutation))
        {
            mutation.PropertyChanged += OnMutationPropertyChanged;
        }
    }

    private void OnGraphVertexAdded(IStagingVertex vertex)
    {
        if (vertex is MutationVertex mutation)
        {
            WatchMutation(mutation);
        }
    }

    private void OnGraphVertexRemoved(IStagingVertex vertex)
    {
        if (vertex is MutationVertex mutation && _watchedMutations.Remove(mutation))
        {
            mutation.PropertyChanged -= OnMutationPropertyChanged;
        }
    }

    private void OnMutationPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (sender is not MutationVertex mutation)
        {
            return;
        }

        Action? handle = e.PropertyName switch
        {
            nameof(MutationVertex.ShowsDetail) => () => OnDetailChanged(mutation),
            nameof(MutationVertex.ReplacementCode) => () => OnCodeLoaded(mutation),
            nameof(MutationVertex.ResumeStep) => () => OnDetailChanged(mutation), // its chip can wrap the header
            _ => null,
        };
        if (handle == null)
        {
            return;
        }

        if (Dispatcher.CheckAccess())
        {
            handle();
        }
        else
        {
            Dispatcher.BeginInvoke(handle);
        }
    }

    /// <summary>
    /// Steps have no scrolling box of a limited height, as code has: when they arrive on an open card it outgrows its
    /// place and would cover the card below, so the graph is laid out again.
    /// </summary>
    private void OnCodeLoaded(MutationVertex mutation)
    {
        FlashLoadedCode(mutation);
        if (mutation.IsManual) OnDetailChanged(mutation);
    }

    private void OnDetailChanged(MutationVertex mutation)
    {
        NoteDetailChange(mutation);
        RestartDetailRelayoutTimer();
    }

    private void RestartDetailRelayoutTimer()
    {
        _detailRelayoutTimer.Stop();
        _detailRelayoutTimer.Start();
    }

    private void OnDetailRelayoutTick(object? sender, EventArgs e)
    {
        _detailRelayoutTimer.Stop();
        if (!IsLoaded || _orbitController.IsRunning || _watchedGraph == null ||
            _watchedGraph.Vertices.OfType<LoadingNodeVertex>().Any())
        {
            _lastDetailChange = null;
            return;
        }

        var factory = GraphLayoutControl.StagingLayoutFactory;
        var orientationBefore = factory.Orientation;
        CaptureHeldCardTop();
        SyncFitViewport();
        GraphLayoutControl.Relayout();

        // The changed card keeps its top edge on screen, unless the orientation switched (everything moves then).
        if (factory.Orientation == orientationBefore)
        {
            StartHoldingCardTop();
        }
        else
        {
            StopHoldingCardTop();
        }

        // Zoom and pan stay as the user left them; only a switched orientation (allowed while the view is untouched) refits.
        if (!_userAdjustedView && factory.Orientation != orientationBefore)
        {
            ScheduleSettledFit();
        }
    }

    /// <summary>
    /// A new graph opens fitted in the orientation saved for its task (the default one when none was picked), with
    /// the view counted as untouched by the user.
    /// </summary>
    private void ResetViewForNewGraph()
    {
        StopHoldingCardTop();
        _fitZoom = MinZoom;
        _lastDetailChange = null;
        _needsAutoFit = true;
        _settledFitTimer.Stop();
        _viewportResizeTimer.Stop();
        if (PreferredOrientation is { } preferred)
        {
            GraphLayoutControl.StagingLayoutFactory.SetOrientation(preferred);
        }
        else
        {
            GraphLayoutControl.StagingLayoutFactory.ResetOrientation();
        }

        SetUserAdjustedView(false);
    }

    /// <summary>
    /// Set by the user's own zoom, pan and scroll; cleared by an automatic or button fit, Arrange and a new graph.
    /// While set, resizing does not refit and no re-layout switches orientation. An orientation the user picked is
    /// never switched automatically.
    /// </summary>
    private void SetUserAdjustedView(bool adjusted)
    {
        _userAdjustedView = adjusted;
        GraphLayoutControl.StagingLayoutFactory.AllowOrientationChange = !adjusted && PreferredOrientation == null;
    }

    private void SyncFitViewport()
    {
        GraphLayoutControl.StagingLayoutFactory.SetFitViewport(
            GraphScrollViewer.ActualWidth - GraphFitMargin,
            GraphScrollViewer.ActualHeight - GraphFitMargin);
    }

    /// <summary>
    /// Re-runs the layout and fits once its move animation has finished: GraphShape animates every card from its old
    /// position and measures the canvas from the animated positions, so a fit right after Relayout sees the old arrangement.
    /// </summary>
    private void RelayoutAndFit()
    {
        StopHoldingCardTop();
        SyncFitViewport();
        GraphLayoutControl.Relayout();
        ScheduleSettledFit();
    }

    private void ScheduleSettledFit()
    {
        _settledFitTimer.Stop();
        _settledFitTimer.Interval = GraphLayoutControl.AnimationLength + SettledFitMargin;
        _settledFitTimer.Start();
    }

    private void OnSettledFitTick(object? sender, EventArgs e)
    {
        _settledFitTimer.Stop();
        if (!IsLoaded || _orbitController.IsRunning || _userAdjustedView)
        {
            return;
        }

        AutoFitGraphToViewport();
    }

    private void OnGraphViewportSizeChanged(object sender, SizeChangedEventArgs e)
    {
        SyncFitViewport();
        if (_userAdjustedView || _orbitController.IsRunning || GraphLayoutControl.Graph is not { VertexCount: > 0 })
        {
            return;
        }

        _viewportResizeTimer.Stop();
        _viewportResizeTimer.Start();
    }

    /// <summary>
    /// One pass per burst of size changes: re-lays out (the orientation may switch to suit the new viewport), then fits.
    /// </summary>
    private void OnViewportResizeTick(object? sender, EventArgs e)
    {
        _viewportResizeTimer.Stop();
        var graph = GraphLayoutControl.Graph;
        if (!IsLoaded || _needsAutoFit || _userAdjustedView || _orbitController.IsRunning || graph is not { VertexCount: > 0 })
        {
            return;
        }

        if (graph.Vertices.OfType<LoadingNodeVertex>().Any())
        {
            if (graph.Vertices.OfType<AskResponseVertex>().Any())
            {
                AutoFitGraphToViewport();
            }
            return;
        }

        RelayoutAndFit();
    }

    private void OnGraphScrollBarScroll(object sender, ScrollEventArgs e)
    {
        // Only the graph viewer's own scroll bars; a code box inside a card raises the same event.
        if (e.OriginalSource is ScrollBar scrollBar && ReferenceEquals(scrollBar.TemplatedParent, GraphScrollViewer))
        {
            StopHoldingCardTop();
            SetUserAdjustedView(true);
        }
    }

    private void ClearGraphView()
    {
        GraphLayoutControl.Children.Clear();
        GraphScaleTransform.ScaleX = 1.0;
        GraphScaleTransform.ScaleY = 1.0;
        ZoomPercentLabel.Text = "100%";
        GraphScrollViewer.ScrollToHorizontalOffset(0);
        GraphScrollViewer.ScrollToVerticalOffset(0);
    }

    private void OnGraphLayoutUpdated(object? sender, EventArgs e)
    {
        if (_needsAutoFit && !_orbitController.IsRunning && GraphLayoutControl.ActualWidth > 0 && GraphLayoutControl.ActualHeight > 0)
        {
            if (DataContext is StagingAreaCoordinatorViewModel vm && 
                vm.StagingGraph != null && 
                vm.StagingGraph.Vertices.Any())
            {
                bool hasAskNode = vm.StagingGraph.Vertices.OfType<AskResponseVertex>().Any();
                bool hasPlanarNodes = !vm.StagingGraph.Vertices.OfType<LoadingNodeVertex>().Any();

                // Trigger auto-fit when either a standard plan graph or a consultation response is mounted
                if (hasAskNode || hasPlanarNodes)
                {
                    _needsAutoFit = false;
                    if (hasPlanarNodes)
                    {
                        RelayoutAndFit();
                    }
                    else
                    {
                        AutoFitGraphToViewport();
                    }
                }
            }
        }
    }

    public void AutoFitGraphToViewport()
    {
        if (GraphLayoutControl.ActualWidth <= 0 || GraphLayoutControl.ActualHeight <= 0 ||
            GraphScrollViewer.ActualWidth <= 0 || GraphScrollViewer.ActualHeight <= 0)
        {
            return;
        }

        // A fit places the whole graph: a card's held top no longer applies.
        StopHoldingCardTop();

        bool isAsk = GraphLayoutControl.Graph?.Vertices.OfType<AskResponseVertex>().Any() == true;
        bool isSolar = !isAsk && GraphLayoutControl.Graph?.Vertices.OfType<LoadingNodeVertex>().Any() == true;

        double targetScale = ViewportGeometryHelper.CalculateFitScale(
            GraphScrollViewer.ActualWidth,
            GraphScrollViewer.ActualHeight,
            GraphLayoutControl.ActualWidth,
            GraphLayoutControl.ActualHeight,
            padding: isAsk ? AskFitMargin : isSolar ? OrbitFitMargin : GraphFitMargin,
            minZoom: MinFitZoom,
            maxZoom: isSolar ? 0.85 : 1.0);

        _fitZoom = targetScale;
        ApplyZoom(targetScale);

        GraphScrollViewer.UpdateLayout();

        double centerOffsetX = ViewportGeometryHelper.CalculateCenterOffset(
            GraphScrollViewer.ExtentWidth,
            GraphScrollViewer.ViewportWidth);

        double centerOffsetY = isSolar
            ? ViewportGeometryHelper.CalculateCenterOffset(GraphScrollViewer.ExtentHeight, GraphScrollViewer.ViewportHeight)
            : 0;

        GraphScrollViewer.ScrollToHorizontalOffset(centerOffsetX);
        GraphScrollViewer.ScrollToVerticalOffset(centerOffsetY);
        SetUserAdjustedView(false);
    }

    private void OnGraphPreviewMouseDown(object sender, MouseButtonEventArgs e)
    {
        var vertex = e.OriginalSource is DependencyObject depObj ? FindAncestorVertex(depObj) : null;

        if (_orbitController.HandleMouseDown(e, vertex))
        {
            e.Handled = true;
            return;
        }

        if (e.ChangedButton == MouseButton.Right)
        {
            return;
        }        

        if (e.ClickCount == 2 && e.LeftButton == MouseButtonState.Pressed && vertex != null)
        {
            if (e.OriginalSource is DependencyObject source && IsInteractiveInputControl(source))
            {
                return;
            }

            if (DataContext is StagingAreaCoordinatorViewModel coordinator)
            {
                coordinator.ActivateVertex(vertex);
                e.Handled = true;
                return;
            }
        }
        
        if (e.MiddleButton == MouseButtonState.Pressed || e.RightButton == MouseButtonState.Pressed)
        {
            StopHoldingCardTop();
            _isPanning = true;
            _panOrigin = e.GetPosition(GraphScrollViewer);
            _initialHorizontalOffset = GraphScrollViewer.HorizontalOffset;
            _initialVerticalOffset = GraphScrollViewer.VerticalOffset;
            GraphScrollViewer.Cursor = Cursors.SizeAll;
            GraphScrollViewer.CaptureMouse();
            e.Handled = true;
        }
    }

    private void OnGraphPreviewMouseMove(object sender, MouseEventArgs e)
    {
        if (_orbitController.HandleMouseMove(e))
        {
            e.Handled = true;
            return;
        }

        if (!_isPanning) return;

        var currentPos = e.GetPosition(GraphScrollViewer);
        var delta = _panOrigin - currentPos;
        if (!_userAdjustedView && (delta.X != 0 || delta.Y != 0))
        {
            SetUserAdjustedView(true);
        }

        GraphScrollViewer.ScrollToHorizontalOffset(_initialHorizontalOffset + delta.X);
        GraphScrollViewer.ScrollToVerticalOffset(_initialVerticalOffset + delta.Y);
        e.Handled = true;
    }

    private void OnGraphPreviewMouseUp(object sender, MouseButtonEventArgs e)
    {
        if (_orbitController.HandleMouseUp(e))
        {
            e.Handled = true;
            return;
        }

        if (_isPanning && (e.MiddleButton == MouseButtonState.Released || e.RightButton == MouseButtonState.Released))
        {
            _isPanning = false;
            GraphScrollViewer.Cursor = Cursors.Arrow;
            GraphScrollViewer.ReleaseMouseCapture();
            e.Handled = true;
        }
    }

    // Capture can go without a mouse-up (Alt+Tab, a dialog, another window): the pan and the orbit drag end then too,
    // or the view went on panning with no button held. Only the element that took the capture counts: a scrollbar
    // thumb releasing its own capture is not the end of a pan.
    private void OnGraphLostMouseCapture(object sender, MouseEventArgs e)
    {
        _orbitController.HandleLostMouseCapture(e.OriginalSource);
        if (!_isPanning || !ReferenceEquals(e.OriginalSource, GraphScrollViewer)) return;

        _isPanning = false;
        GraphScrollViewer.Cursor = Cursors.Arrow;
    }

    private void OnGraphPreviewMouseWheel(object sender, MouseWheelEventArgs e)
    {
        if (!Keyboard.Modifiers.HasFlag(ModifierKeys.Control) &&
            e.OriginalSource is DependencyObject source &&
            IsInsideScrollableTextBox(source))
        {
            return;
        }

        e.Handled = true;
        var mousePos = e.GetPosition(GraphLayoutControl);
        double delta = e.Delta > 0 ? ZoomStep : -ZoomStep;
        double oldScale = GraphScaleTransform.ScaleX;
        double newScale = Math.Clamp(oldScale + delta, LowestZoom, MaxZoom);

        if (Math.Abs(newScale - oldScale) < 0.001) return;

        StopHoldingCardTop();
        ApplyZoom(newScale);
        SetUserAdjustedView(true);

        var (targetX, targetY) = ViewportGeometryHelper.CalculateZoomAnchor(
            mousePos.X,
            mousePos.Y,
            GraphScrollViewer.HorizontalOffset,
            GraphScrollViewer.VerticalOffset,
            oldScale,
            newScale);

        GraphScrollViewer.ScrollToHorizontalOffset(targetX);
        GraphScrollViewer.ScrollToVerticalOffset(targetY);
    }

    /// <summary>A right-click on empty graph space (not on a card, not on a scroll bar) opens the graph's own menu.</summary>
    private void OnGraphMouseRightButtonUp(object sender, MouseButtonEventArgs e)
    {
        if (_isPanning || e.OriginalSource is not DependencyObject source ||
            FindAncestorVertex(source) != null || IsInsideScrollBar(source))
        {
            return;
        }

        var menu = (ContextMenu)Resources[BackgroundMenuKey];
        foreach (var item in menu.Items.OfType<MenuItem>())
        {
            if (!Equals(item.Tag, SwitchOrientationTag))
            {
                continue;
            }

            bool toVertical = GraphLayoutControl.StagingLayoutFactory.Orientation == StagingLayoutOrientation.LeftToRight;
            item.Header = toVertical ? "Vertical layout" : "Horizontal layout";
            item.Icon = toVertical ? "⇅" : "⇄";
            item.IsEnabled = CanArrangeChangeSet();
        }

        menu.PlacementTarget = GraphScrollViewer;
        menu.Placement = PlacementMode.MousePoint;
        menu.IsOpen = true;
        e.Handled = true;
    }

    private void OnSwitchOrientationClicked(object sender, RoutedEventArgs e)
    {
        if (DataContext is not StagingAreaCoordinatorViewModel vm || !CanArrangeChangeSet())
        {
            return;
        }

        // The view model keeps the pick for the task and announces it; ApplyPreferredOrientation then re-lays out.
        vm.SetPreferredGraphOrientation(
            GraphLayoutControl.StagingLayoutFactory.Orientation == StagingLayoutOrientation.LeftToRight
                ? StagingLayoutOrientation.TopDown
                : StagingLayoutOrientation.LeftToRight);
    }

    private static bool IsInsideScrollBar(DependencyObject? element)
    {
        DependencyObject? current = element;
        while (current != null)
        {
            if (current is ScrollBar) return true;
            current = GetVisualOrLogicalParent(current);
        }
        return false;
    }

    private static IStagingVertex? FindAncestorVertex(DependencyObject? element)
    {
        DependencyObject? current = element;
        while (current != null)
        {
            if (current is FrameworkElement { DataContext: IStagingVertex stagingVertex })
            {
                return stagingVertex;
            }

            current = GetVisualOrLogicalParent(current);
        }
        return null;
    }

    private static bool IsInteractiveInputControl(DependencyObject? element)
    {
        DependencyObject? current = element;
        while (current != null)
        {
            if (current is Button or TextBox or RichTextBox) return true;
            current = GetVisualOrLogicalParent(current);
        }
        return false;
    }

    private static bool IsInsideScrollableTextBox(DependencyObject? element)
    {
        DependencyObject? current = element;
        while (current != null)
        {
            if (current is TextBox textBox)
            {
                return textBox.VerticalScrollBarVisibility != ScrollBarVisibility.Disabled;
            }

            if (current is RichTextBox richTextBox)
            {
                return richTextBox.VerticalScrollBarVisibility != ScrollBarVisibility.Disabled;
            }

            current = GetVisualOrLogicalParent(current);
        }
        return false;
    }

    private static DependencyObject? GetVisualOrLogicalParent(DependencyObject element)
    {
        // 1. Standard Visual or Visual3D nodes
        if (element is System.Windows.Media.Visual or System.Windows.Media.Media3D.Visual3D)
        {
            return VisualTreeHelper.GetParent(element);
        }

        // 2. FlowDocument/TextElement content nodes (Paragraph, Run, Inlines, Blocks)
        if (element is FrameworkContentElement fce)
        {
            return fce.Parent;
        }

        if (element is ContentElement ce)
        {
            return ContentOperations.GetParent(ce);
        }

        // 3. Fallback to LogicalTreeHelper
        return LogicalTreeHelper.GetParent(element);
    }    

    private void OnZoomInClicked(object sender, RoutedEventArgs e) => ApplyUserZoom(GraphScaleTransform.ScaleX + ZoomStep);

    private void OnZoomOutClicked(object sender, RoutedEventArgs e) => ApplyUserZoom(GraphScaleTransform.ScaleX - ZoomStep);

    private void OnResetZoomClicked(object sender, MouseButtonEventArgs e) => ApplyUserZoom(1.0);

    private void OnAutoFitClicked(object sender, RoutedEventArgs e) => AutoFitGraphToViewport();

    private void OnArrangeClicked(object sender, RoutedEventArgs e) => ArrangeGraph();

    /// <summary>
    /// Reruns the staging-tree layout (free to pick the orientation that fits the viewport) and fits once the cards
    /// have settled in their new positions.
    /// </summary>
    private void ArrangeGraph()
    {
        SetUserAdjustedView(false);
        RelayoutAndFit();
    }

    private void ApplyUserZoom(double newScale)
    {
        ApplyZoom(newScale);
        SetUserAdjustedView(true);
    }

    private void ApplyZoom(double newScale)
    {
        double clamped = Math.Clamp(newScale, LowestZoom, MaxZoom);
        GraphScaleTransform.ScaleX = clamped;
        GraphScaleTransform.ScaleY = clamped;
        ZoomPercentLabel.Text = $"{Math.Round(clamped * 100)}%";
    }
}