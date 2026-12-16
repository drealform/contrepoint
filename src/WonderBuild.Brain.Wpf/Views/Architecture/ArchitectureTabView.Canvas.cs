using System;
using System.Windows;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using GraphShape.Controls;
using WonderBuild.Presentation.Architecture;
using WonderBuild.Presentation.Architecture.Graph;
using WonderBuild.Presentation.Staging.Common;
using WonderBuild.Presentation.Staging.ViewModels.Graph;

namespace WonderBuild.Brain.Wpf.Views;

/// <summary>
/// Canvas interaction of the Architecture tab: click selects (empty canvas clears), double-click opens, right-click
/// shows the card's (or edge's) actions and on empty canvas Fit and Sort, right/middle drag pans, wheel zooms, a card drag saves its position.
/// </summary>
public partial class ArchitectureTabView
{
    private const double MinZoom = 0.25;
    private const double MaxZoom = 2.50;
    // Fit zooms out below 25% so a large map fits, but not below 10%: cards are unreadable further out, and a map too
    // wide even at that is for the user to rearrange. The wheel then zooms out to where Fit went (never further), and
    // to 25% when the map fits at that.
    private const double MinFitZoom = 0.10;
    private double _fitZoom = MinZoom;
    private double LowestZoom => Math.Min(MinZoom, _fitZoom);
    private const double ZoomStep = 0.10;
    private const double FitMargin = 48.0;

    // A press and release closer than this is a click, not a drag or pan.
    private const double ClickSlop = 4.0;

    private bool _isPanning;
    private Point _panOrigin;
    private double _initialHorizontalOffset;
    private double _initialVerticalOffset;
    private VertexControl? _draggedVertexControl;
    private Point _dragStartCenter;

    // How close (canvas units) a click must land to an edge's line to pick the edge.
    private const double EdgeHitRadius = 6.0;

    private bool _hasPendingClick;
    private string? _pendingClickNodeId;
    private string? _pendingClickEdgeId;
    private Point _leftDownPoint;

    private string? _rightDownNodeId;
    private string? _rightDownEdgeId;
    private VertexControl? _rightDownCard;
    private Point _rightDownPoint;

    private void OnArchPreviewMouseDown(object sender, MouseButtonEventArgs e)
    {
        // The mouse's back button goes one level up, like Backspace.
        if (e.ChangedButton == MouseButton.XButton1 && DataContext is ArchTabViewModel { CanGoUp: true } backVm)
        {
            backVm.GoUpCommand.Execute(null);
            e.Handled = true;
            return;
        }

        if (e.ChangedButton is MouseButton.Middle or MouseButton.Right)
        {
            _isPanning = true;
            _panOrigin = e.GetPosition(ArchScrollViewer);
            _initialHorizontalOffset = ArchScrollViewer.HorizontalOffset;
            _initialVerticalOffset = ArchScrollViewer.VerticalOffset;

            _rightDownNodeId = null;
            _rightDownEdgeId = null;
            _rightDownCard = null;
            if (e.ChangedButton == MouseButton.Right && e.OriginalSource is DependencyObject rightSource)
            {
                _rightDownPoint = _panOrigin;
                _rightDownCard = FindAncestor<VertexControl>(rightSource);
                // A lane title has no menu: selecting it would narrow the view to its flow (a left click's job).
                _rightDownNodeId = _rightDownCard?.Vertex is ArchLaneTitleVertex
                    ? null
                    : (_rightDownCard?.Vertex as IArchPositionedVertex)?.NodeId;
                if (_rightDownCard == null) _rightDownEdgeId = FindEdgeIdAt(e.GetPosition(ArchGraphLayoutControl));
            }

            ArchScrollViewer.Cursor = Cursors.SizeAll;
            ArchScrollViewer.CaptureMouse();
            e.Handled = true;
            return;
        }

        _hasPendingClick = false;
        if (e.ChangedButton != MouseButton.Left || e.OriginalSource is not DependencyObject source) return;
        // A card's own action button handles its click: no select, open or drag underneath it.
        if (FindAncestor<ScrollBar>(source) != null || FindAncestor<TextBoxBase>(source) != null ||
            FindAncestor<System.Windows.Controls.Primitives.ButtonBase>(source) != null) return;

        Focus();
        var card = FindAncestor<VertexControl>(source);
        string? nodeId = (card?.Vertex as IArchPositionedVertex)?.NodeId;

        if (e.ClickCount >= 2 && nodeId != null && DataContext is ArchTabViewModel vm)
        {
            vm.OpenNode(nodeId);
            e.Handled = true;
            return;
        }

        // Double-click on empty canvas goes one level up (double-click a card goes in).
        if (e.ClickCount >= 2 && card == null && DataContext is ArchTabViewModel { CanGoUp: true } upVm)
        {
            upVm.GoUpCommand.Execute(null);
            e.Handled = true;
            return;
        }

        _hasPendingClick = true;
        _pendingClickNodeId = nodeId;
        _pendingClickEdgeId = card == null ? FindEdgeIdAt(e.GetPosition(ArchGraphLayoutControl)) : null;
        _leftDownPoint = e.GetPosition(ArchScrollViewer);

        if (card is { Vertex: IArchPositionedVertex })
        {
            _draggedVertexControl = card;
            _dragStartCenter = new Point(GraphCanvas.GetX(card), GraphCanvas.GetY(card));
        }
    }

    private void OnArchMouseLeave(object sender, MouseEventArgs e) => (DataContext as ArchTabViewModel)?.HoverNode(null);

    private void OnArchPreviewMouseMove(object sender, MouseEventArgs e)
    {
        // The card under the mouse: a busy card's hidden links show while it is hovered (not while panning or dragging).
        if (!_isPanning && _draggedVertexControl == null && e.OriginalSource is DependencyObject hovered &&
            DataContext is ArchTabViewModel hoverVm)
        {
            hoverVm.HoverNode((FindAncestor<VertexControl>(hovered)?.Vertex as IArchPositionedVertex)?.NodeId);
        }

        if (!_isPanning) return;
        if (e.RightButton == MouseButtonState.Released && e.MiddleButton == MouseButtonState.Released)
        {
            _isPanning = false;
            _rightDownNodeId = null;
            _rightDownCard = null;
            ArchScrollViewer.Cursor = Cursors.Arrow;
            ArchScrollViewer.ReleaseMouseCapture();
            return;
        }
        var current = e.GetPosition(ArchScrollViewer);
        var delta = _panOrigin - current;
        ArchScrollViewer.ScrollToHorizontalOffset(_initialHorizontalOffset + delta.X);
        ArchScrollViewer.ScrollToVerticalOffset(_initialVerticalOffset + delta.Y);
        e.Handled = true;
    }

    private void OnArchPreviewMouseUp(object sender, MouseButtonEventArgs e)
    {
        if (_isPanning && e.ChangedButton is MouseButton.Middle or MouseButton.Right)
        {
            _isPanning = false;
            ArchScrollViewer.Cursor = Cursors.Arrow;
            ArchScrollViewer.ReleaseMouseCapture();
            e.Handled = true;

            // A right click that did not pan opens the card's (or the edge's) actions.
            bool rightClick = e.ChangedButton == MouseButton.Right && IsClick(_rightDownPoint, e.GetPosition(ArchScrollViewer));
            if (rightClick && _rightDownNodeId is { } menuNodeId && _rightDownCard != null)
            {
                OpenNodeMenu(menuNodeId, _rightDownCard);
            }
            else if (rightClick && _rightDownEdgeId is { } menuEdgeId)
            {
                OpenEdgeMenu(menuEdgeId, ArchScrollViewer);
            }
            else if (rightClick && _rightDownCard == null)
            {
                OpenCanvasMenu();
            }
            _rightDownNodeId = null;
            _rightDownEdgeId = null;
            _rightDownCard = null;
            return;
        }

        if (e.ChangedButton != MouseButton.Left) return;

        bool dragged = false;
        if (_draggedVertexControl != null)
        {
            dragged = SaveDraggedCardPosition(_draggedVertexControl);
            _draggedVertexControl = null;
        }

        if (!_hasPendingClick) return;
        _hasPendingClick = false;
        if (dragged || !IsClick(_leftDownPoint, e.GetPosition(ArchScrollViewer))) return;

        // A click on a card selects it (or completes a pending Connect / Forbid); on an edge it selects the edge; on
        // empty canvas it clears the selection.
        if (DataContext is not ArchTabViewModel vm) return;
        if (_pendingClickNodeId == null && _pendingClickEdgeId is { } edgeId && !vm.IsPickMode) vm.SelectEdge(edgeId);
        else vm.SelectNode(_pendingClickNodeId);
    }

    /// <summary>
    /// The selectable edge whose line passes within <see cref="EdgeHitRadius"/> of <paramref name="pointOnLayout"/>
    /// (edge strokes are thin, so a disc is tested rather than the exact point); null when none does.
    /// </summary>
    private string? FindEdgeIdAt(Point pointOnLayout)
    {
        string? found = null;
        VisualTreeHelper.HitTest(
            ArchGraphLayoutControl,
            null,
            result =>
            {
                if (result.VisualHit is DependencyObject hit &&
                    FindAncestor<EdgeControl>(hit) is { Edge: StagingEdge { ArchEdgeId: { Length: > 0 } id } })
                {
                    found = id;
                    return HitTestResultBehavior.Stop;
                }
                return HitTestResultBehavior.Continue;
            },
            new GeometryHitTestParameters(new EllipseGeometry(pointOnLayout, EdgeHitRadius, EdgeHitRadius)));
        return found;
    }

    /// <summary>Persists canonical unscaled top-left coordinates when a card drag completes; true when the card moved.</summary>
    private bool SaveDraggedCardPosition(VertexControl card)
    {
        double centerX = GraphCanvas.GetX(card);
        double centerY = GraphCanvas.GetY(card);
        if (double.IsNaN(centerX) || double.IsNaN(centerY) ||
            (Math.Abs(centerX - _dragStartCenter.X) <= 1.0 && Math.Abs(centerY - _dragStartCenter.Y) <= 1.0) ||
            card.Vertex is not IArchPositionedVertex archVertex ||
            DataContext is not ArchTabViewModel vm)
        {
            return false;
        }

        // The canvas draws saved positions shifted so the content starts at its top-left (ArchGraphLayoutAlgorithm).
        var origin = _archLayoutFactory.CanvasOrigin;
        double topLeftX = centerX - (card.ActualWidth / 2.0) + origin.X;
        double topLeftY = centerY - (card.ActualHeight / 2.0) + origin.Y;
        archVertex.SavedX = topLeftX;
        archVertex.SavedY = topLeftY;
        vm.SaveNodePosition(archVertex.NodeId, topLeftX, topLeftY);
        return true;
    }

    private static bool IsClick(Point down, Point up) =>
        Math.Abs(up.X - down.X) < ClickSlop && Math.Abs(up.Y - down.Y) < ClickSlop;

    private void OnArchPreviewMouseWheel(object sender, MouseWheelEventArgs e)
    {
        e.Handled = true;
        var mousePos = e.GetPosition(ArchGraphLayoutControl);
        double oldScale = ArchScaleTransform.ScaleX;
        double delta = e.Delta > 0 ? ZoomStep : -ZoomStep;
        double newScale = Math.Clamp(oldScale + delta, LowestZoom, MaxZoom);
        if (Math.Abs(newScale - oldScale) < 0.001) return;

        ApplyZoom(newScale);
        var (targetX, targetY) = ViewportGeometryHelper.CalculateZoomAnchor(
            mousePos.X,
            mousePos.Y,
            ArchScrollViewer.HorizontalOffset,
            ArchScrollViewer.VerticalOffset,
            oldScale,
            newScale);
        ArchScrollViewer.ScrollToHorizontalOffset(targetX);
        ArchScrollViewer.ScrollToVerticalOffset(targetY);
    }

    private void OnFitClick(object sender, RoutedEventArgs e) => AutoFit();

    private void OnSortClick(object sender, RoutedEventArgs e) => SortLayout();

    /// <summary>Sort: lays the view out again and saves it (the ⋯ menu's Sort); the redraw is fitted to the window.</summary>
    private void SortLayout()
    {
        if (DataContext is not ArchTabViewModel vm || vm.IsPickMode) return;
        _lastFittedView = null;
        vm.ResetLayout();
    }

    /// <summary>Right-click on empty canvas: Fit and Sort at the mouse (cards and edges have their own menus).</summary>
    private void OpenCanvasMenu()
    {
        if (DataContext is not ArchTabViewModel { IsPickMode: false } vm || vm.ArchitectureGraph is not { VertexCount: > 0 }) return;
        OpenActionMenu(
            new[]
            {
                new ArchActionItem("Fit", new WonderBuild.Presentation.Common.RelayCommand(AutoFit), "Fits the map to the window."),
                new ArchActionItem("Sort", new WonderBuild.Presentation.Common.RelayCommand(SortLayout), ArchHeaderToolTips.Sort)
            },
            ArchScrollViewer,
            PlacementMode.MousePoint);
    }

    private const double InspectorMinWidth = 220;
    private const double CanvasMinWidth = 240;

    /// <summary>Dragging the inspector's left edge: left widens it, right narrows it; the canvas keeps at least <see cref="CanvasMinWidth"/>.</summary>
    private void OnInspectorResizeDrag(object sender, DragDeltaEventArgs e)
    {
        double body = ((FrameworkElement)ArchInspectorHost.Parent).ActualWidth;
        double max = Math.Max(InspectorMinWidth, body - CanvasMinWidth);
        ArchInspectorHost.Width = Math.Clamp(ArchInspectorHost.ActualWidth - e.HorizontalChange, InspectorMinWidth, max);
    }

    private void OnResetZoomClick(object sender, MouseButtonEventArgs e) => ApplyZoom(1.0);

    private void AutoFit()
    {
        if (ArchGraphLayoutControl.ActualWidth <= 0 || ArchGraphLayoutControl.ActualHeight <= 0 ||
            ArchScrollViewer.ActualWidth <= 0 || ArchScrollViewer.ActualHeight <= 0)
        {
            return;
        }

        double scale = ViewportGeometryHelper.CalculateFitScale(
            ArchScrollViewer.ActualWidth,
            ArchScrollViewer.ActualHeight,
            ArchGraphLayoutControl.ActualWidth,
            ArchGraphLayoutControl.ActualHeight,
            padding: FitMargin,
            minZoom: MinFitZoom,
            maxZoom: 1.0);
        _fitZoom = scale;
        ApplyZoom(scale);
    }

    // A locate a jump asked for that is not done yet: the cards' node ids (not the vertex objects, which a redraw
    // replaces), whether they blink, and until when it is tried.
    private IReadOnlyCollection<string>? _locateIds;
    private bool _locateBlink;
    private DateTime _locateUntilUtc;
    private DispatcherTimer? _locateRetry;

    /// <summary>How long a locate is retried while the cards are drawn (redraws right after a tab switch included).</summary>
    private static readonly TimeSpan LocateTimeout = TimeSpan.FromSeconds(3);

    /// <summary>
    /// Takes <paramref name="graph"/>'s pending locate and tries it until the cards are laid out. INVARIANT: the cards are
    /// found by node id in whichever graph is shown at each try, so a redraw between the request and the layout does not
    /// lose it (it used to: the request stayed on the replaced graph and was dropped after ~1 s).
    /// </summary>
    private void BeginLocate(StagingGraph graph)
    {
        if (graph.PendingLocate is not { Count: > 0 } pending) return;
        var ids = pending.OfType<IArchPositionedVertex>().Select(v => v.NodeId).ToHashSet(StringComparer.OrdinalIgnoreCase);
        _locateBlink = graph.PendingLocateBlinks;
        graph.TakePendingLocate();
        if (ids.Count == 0) return;
        _locateIds = ids;
        _locateUntilUtc = DateTime.UtcNow + LocateTimeout;
        Dispatcher.BeginInvoke(DispatcherPriority.ContextIdle, new Action(TryLocate));
    }

    /// <summary>One try of the pending locate; again in 100 ms while the cards are not laid out and time is left.</summary>
    private void TryLocate()
    {
        _locateRetry?.Stop();
        if (_locateIds is not { } ids) return;
        var controls = IsLoaded && ArchScrollViewer.ViewportWidth > 0 && _watchedGraph is { } shown
            ? shown.Vertices.OfType<IArchPositionedVertex>()
                .Where(v => ids.Contains(v.NodeId))
                .Select(v => ArchGraphLayoutControl.GetVertexControl((IStagingVertex)v))
                .OfType<GraphShape.Controls.VertexControl>()
                .Where(c => c.ActualWidth > 0)
                .ToList()
            : new List<GraphShape.Controls.VertexControl>();
        if (controls.Count == 0)
        {
            if (DateTime.UtcNow < _locateUntilUtc)
            {
                _locateRetry ??= new DispatcherTimer(DispatcherPriority.ContextIdle, Dispatcher) { Interval = TimeSpan.FromMilliseconds(100) };
                _locateRetry.Tick -= OnLocateRetryTick;
                _locateRetry.Tick += OnLocateRetryTick;
                _locateRetry.Start();
            }
            else
            {
                Serilog.Log.Debug("[Architecture] Jump: {Ids} not laid out within {Seconds} s; not located.", string.Join(", ", ids), LocateTimeout.TotalSeconds);
                CancelLocate();
            }
            return;
        }

        CancelLocate();
        bool blink = _locateBlink;
        Serilog.Log.Debug("[Architecture] Jump: located {Count} card(s), blink={Blink}.", controls.Count, blink);
        ScrollToLocated(controls, blink);
    }

    private void OnLocateRetryTick(object? sender, EventArgs e) => TryLocate();

    /// <summary>
    /// Drops a pending locate and its retry timer (done, timed out, or the view detached): a detached view's timer must
    /// not keep it alive nor locate old ids on the next graph it shows.
    /// </summary>
    private void CancelLocate()
    {
        _locateIds = null;
        if (_locateRetry == null) return;
        _locateRetry.Stop();
        _locateRetry.Tick -= OnLocateRetryTick;
        _locateRetry = null;
    }

    /// <summary>
    /// A jump from the Staging Area opened this view on a card: zooms in to at least 80% (when it fits), scrolls so the
    /// card sits in the middle of the view and, when asked, blinks it.
    /// </summary>
    private void ScrollToLocated(List<GraphShape.Controls.VertexControl> controls, bool blink)
    {
        // With visual effects off the card is not blinked: the view still comes to it, and a jump selects it.
        if (blink && !WonderBuild.Core.Configuration.UserSettingsManager.Instance.Current.DisableVisualEffects) BlinkCards(controls);
        Rect Bounds() => controls
            .Select(c => new Rect(c.TranslatePoint(new Point(0, 0), ArchGraphLayoutControl), new Size(c.ActualWidth, c.ActualHeight)))
            .Aggregate(Rect.Union);
        var bounds = Bounds();
        double fit = ViewportGeometryHelper.CalculateFitScale(
            ArchScrollViewer.ViewportWidth, ArchScrollViewer.ViewportHeight, bounds.Width, bounds.Height,
            padding: FitMargin, minZoom: MinZoom, maxZoom: 1.0);
        ApplyZoom(Math.Min(Math.Max(ArchScaleTransform.ScaleX, 0.8), fit));
        ArchScrollViewer.UpdateLayout();

        double scale = ArchScaleTransform.ScaleX;
        bounds = Bounds();
        ArchScrollViewer.ScrollToHorizontalOffset(bounds.X * scale + (bounds.Width * scale - ArchScrollViewer.ViewportWidth) / 2);
        ArchScrollViewer.ScrollToVerticalOffset(bounds.Y * scale + (bounds.Height * scale - ArchScrollViewer.ViewportHeight) / 2);
    }

    /// <summary>A jump's Show: the card blinks three times (fades nearly out and back), so the eye finds it.</summary>
    private static void BlinkCards(IEnumerable<GraphShape.Controls.VertexControl> controls)
    {
        foreach (var control in controls)
        {
            var blink = new System.Windows.Media.Animation.DoubleAnimation(1.0, 0.15, TimeSpan.FromSeconds(0.2))
            {
                AutoReverse = true,
                RepeatBehavior = new System.Windows.Media.Animation.RepeatBehavior(3),
                BeginTime = TimeSpan.FromSeconds(0.15),
                FillBehavior = System.Windows.Media.Animation.FillBehavior.Stop
            };
            control.BeginAnimation(UIElement.OpacityProperty, blink);
        }
    }

    private void ApplyZoom(double scale)
    {
        double clamped = Math.Clamp(scale, LowestZoom, MaxZoom);
        ArchScaleTransform.ScaleX = clamped;
        ArchScaleTransform.ScaleY = clamped;
        ArchZoomPercentLabel.Text = $"{Math.Round(clamped * 100)}%";
    }
}
