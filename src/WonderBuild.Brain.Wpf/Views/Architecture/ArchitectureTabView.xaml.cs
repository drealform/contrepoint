using System;
using System.Collections.Generic;
using System.Collections.Specialized;
using System.ComponentModel;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using GraphShape.Controls;
using WonderBuild.Presentation.Architecture;
using WonderBuild.Presentation.Architecture.Graph;
using WonderBuild.Presentation.Staging.ViewModels.Graph;

namespace WonderBuild.Brain.Wpf.Views;

/// <summary>
/// The WPF shell of the Architecture tab: binds the shell-facing view-model API (breadcrumb, level badge, caption, one
/// primary action, overflow menu, issues, inspector, pick mode, legend, empty state). This file holds the lifecycle,
/// menus, issues popup, keys and inline editing; <c>ArchitectureTabView.Canvas.cs</c> the canvas mouse, drag and zoom.
/// </summary>
public partial class ArchitectureTabView : UserControl
{
    private readonly ArchLayoutAlgorithmFactory _archLayoutFactory;
    private ArchTabViewModel? _attachedVm;
    private DateTime _issuesPopupClosedAtUtc;
    private VertexControl? _editingCard;
    // What the small editor popup edits and saves into (the tab's ArchEditRequest); null while it is closed.
    private ArchEditRequest? _editRequest;

    private static void SaveLegendCollapsed(bool collapsed) =>
        _ = WonderBuild.Core.Configuration.UserSettingsManager.Instance.UpdateIfChangedAsync(settings =>
        {
            if (settings.IsArchLegendCollapsed == collapsed) return false;
            settings.IsArchLegendCollapsed = collapsed;
            return true;
        }, notify: false); // only this view reads it

    public ArchitectureTabView()
    {
        InitializeComponent();

        // The legend opens as the user last left it, and keeps each change (saved).
        ArchLegendToggle.IsChecked = !WonderBuild.Core.Configuration.UserSettingsManager.Instance.Current.IsArchLegendCollapsed;
        ArchLegendToggle.Checked += (_, _) => SaveLegendCollapsed(false);
        ArchLegendToggle.Unchecked += (_, _) => SaveLegendCollapsed(true);

        _archLayoutFactory = new ArchLayoutAlgorithmFactory(OnInitialTopLeftComputed);
        ArchGraphLayoutControl.LayoutAlgorithmFactory = _archLayoutFactory;
        ArchGraphLayoutControl.LayoutAlgorithmType = ArchLayoutAlgorithmFactory.ArchSpatialAlgorithmType;
        ArchGraphLayoutControl.OverlapRemovalConstraint = AlgorithmConstraints.Automatic;
        ArchGraphLayoutControl.EdgeRoutingConstraint = AlgorithmConstraints.Automatic;

        Loaded += OnLoaded;
        Unloaded += OnUnloaded;
        DataContextChanged += OnDataContextChanged;
    }

    // ================================================================== Lifecycle

    // Loading is owned by MainWindowViewModel (tab selection); the view only reports whether it is shown. WPF's
    // TabControl unloads the content of a tab that is switched away from, so Loaded/Unloaded track visibility.
    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        if (DataContext is ArchTabViewModel vm) Attach(vm);
    }

    private void OnUnloaded(object sender, RoutedEventArgs e) => Detach();

    // Hovering the graph-kind chip lights its loops' cards on the canvas.
    private void OnGraphKindMouseEnter(object sender, MouseEventArgs e) => (DataContext as ArchTabViewModel)?.HighlightGraphKindLoops(true);

    private void OnGraphKindMouseLeave(object sender, MouseEventArgs e) => (DataContext as ArchTabViewModel)?.HighlightGraphKindLoops(false);

    private void OnDataContextChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        Detach();
        _lastFittedView = null;
        if (e.NewValue is ArchTabViewModel newVm && IsLoaded) Attach(newVm);
    }

    private void Attach(ArchTabViewModel vm)
    {
        if (ReferenceEquals(_attachedVm, vm)) return;
        Detach();
        _attachedVm = vm;
        vm.PropertyChanged += OnViewModelPropertyChanged;
        vm.Issues.CollectionChanged += OnIssuesChanged;
        vm.EditRequested += OnEditRequested;
        vm.IsTabActive = true;
        WatchGraph(vm.ArchitectureGraph);
        UpdateIssuesChip();
        ScheduleHeaderLayout();
    }

    private void Detach()
    {
        var vm = _attachedVm;
        if (vm == null) return;
        _attachedVm = null;
        EndInlineEdit(commit: true);
        vm.PropertyChanged -= OnViewModelPropertyChanged;
        vm.Issues.CollectionChanged -= OnIssuesChanged;
        vm.EditRequested -= OnEditRequested;
        vm.IsTabActive = false;
        WatchGraph(null);
        CancelLocate();
    }

    // The graph whose jump requests this view follows. A ▣ jump assigns the new graph first and asks for the locate
    // after, so the request arrives as the graph's event, not with the ArchitectureGraph change.
    private StagingGraph? _watchedGraph;

    private void WatchGraph(StagingGraph? graph)
    {
        if (ReferenceEquals(_watchedGraph, graph)) return;
        if (_watchedGraph != null)
        {
            _watchedGraph.LocateRequested -= OnGraphLocateRequested;
            _watchedGraph.RemovedByUser -= OnGraphRemovedByUser;
        }
        _watchedGraph = graph;
        if (graph == null) return;
        graph.LocateRequested += OnGraphLocateRequested;
        graph.RemovedByUser += OnGraphRemovedByUser;
        // A request made before this view watched the graph (the tab was just shown) is caught up here.
        if (graph.PendingLocate is { Count: > 0 }) BeginLocate(graph);
    }

    /// <summary>The user removed these cards (a room, a flow map, a group): they fade away while the map redraws.</summary>
    private void OnGraphRemovedByUser(IReadOnlyList<IStagingVertex> vertices) =>
        WonderBuild.Brain.Wpf.Common.RemovedCardFade.Play(ArchScrollViewer,
            vertices.Select(v => ArchGraphLayoutControl.GetVertexControl(v)).OfType<FrameworkElement>().ToList());

    private void OnGraphLocateRequested(IReadOnlyList<IStagingVertex> _)
    {
        if (_watchedGraph != null) BeginLocate(_watchedGraph);
    }

    // The view the canvas was last fitted to (the tab's ArchViewIdentity: workspace, level, project, group, flow and the
    // step whose code is shown). A redraw of the same view keeps the user's zoom; the first graph and any other view fit it.
    private ArchViewIdentity? _lastFittedView;

    private void OnViewModelPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(ArchTabViewModel.ViewCaptionText)) ScheduleHeaderLayout();
        if (e.PropertyName != nameof(ArchTabViewModel.ArchitectureGraph) || sender is not ArchTabViewModel vm) return;

        // A redraw replaces the cards: an editor on a card that is gone has nothing left to save into.
        if (_editingCard != null && !_editingCard.IsLoaded) DropInlineEdit();

        // Also brings a card a jump asked for into view, once the cards are laid out (BeginLocate retries).
        WatchGraph(vm.ArchitectureGraph);
        if (vm.ArchitectureGraph is not { VertexCount: > 0 }) return;

        var view = vm.ViewTransition?.To ?? vm.ViewIdentity;
        if (_lastFittedView != view)
        {
            _lastFittedView = view;
            Dispatcher.BeginInvoke(DispatcherPriority.ContextIdle, new Action(AutoFit));
        }
    }

    private void OnInitialTopLeftComputed(IReadOnlyDictionary<string, (double X, double Y)> positions)
    {
        if (DataContext is ArchTabViewModel vm) vm.SaveInitialPositions(positions);
    }

    // ================================================================== Issues chip and popup

    private void OnIssuesChanged(object? sender, NotifyCollectionChangedEventArgs e) => UpdateIssuesChip();

    /// <summary>The Hints chip is one neutral style whatever the kinds (hints, never alarms); the popup closes when none are left.</summary>
    private void UpdateIssuesChip()
    {
        var issues = _attachedVm?.Issues;
        if (issues == null || issues.Count == 0) IssuesPopup.IsOpen = false;
    }

    private void OnIssuesChipClick(object sender, RoutedEventArgs e)
    {
        // The click that closed the popup (StaysOpen=False) must not reopen it.
        if ((DateTime.UtcNow - _issuesPopupClosedAtUtc).TotalMilliseconds < 250) return;
        // The Hints chip and the baseline chip both open it, under the one that was clicked.
        if (!IssuesPopup.IsOpen && sender is UIElement chip) IssuesPopup.PlacementTarget = chip;
        IssuesPopup.IsOpen = !IssuesPopup.IsOpen;
    }

    private void OnIssuesPopupClosed(object? sender, EventArgs e) => _issuesPopupClosedAtUtc = DateTime.UtcNow;

    private void OnIssueTextClick(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { Tag: string nodeId } && DataContext is ArchTabViewModel vm)
        {
            vm.SelectNode(nodeId);
        }
    }

    /// <summary>Any button in the popup (a text or an action) closes it; the button's own command still runs.</summary>
    private void OnIssuesPopupButtonClick(object sender, RoutedEventArgs e) => IssuesPopup.IsOpen = false;

    // ================================================================== Menus

    private void OnMoreMenuClick(object sender, RoutedEventArgs e)
    {
        if (DataContext is ArchTabViewModel vm) OpenActionMenu(vm.MenuActions, MoreButton, PlacementMode.Bottom);
    }

    private void OnFollowUpsClick(object sender, RoutedEventArgs e)
    {
        if (DataContext is ArchTabViewModel vm) OpenActionMenu(vm.FollowUpActions, FollowUpButton, PlacementMode.Bottom);
    }

    private void OnCrumbSiblingsClick(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { DataContext: ArchBreadcrumbItem { Siblings: { } siblings } } button)
        {
            OpenActionMenu(siblings, button, PlacementMode.Bottom);
        }
    }

    private void OpenNodeMenu(string nodeId, UIElement target)
    {
        if (DataContext is not ArchTabViewModel vm || vm.IsPickMode) return;
        vm.SelectNode(nodeId);
        OpenActionMenu(vm.GetNodeActions(nodeId), target, PlacementMode.MousePoint, bySection: true);
    }

    /// <summary>Right-click on an edge: select it, then show its actions at the mouse.</summary>
    private void OpenEdgeMenu(string edgeId, UIElement target)
    {
        if (DataContext is not ArchTabViewModel vm || vm.IsPickMode) return;
        vm.SelectEdge(edgeId);
        OpenActionMenu(vm.GetEdgeActions(edgeId), target, PlacementMode.MousePoint, bySection: true);
    }

    /// <param name="bySection">A card's or edge's menu: its inspector's sections, a separator between two.</param>
    private void OpenActionMenu(IReadOnlyList<ArchActionItem> actions, UIElement target, PlacementMode placement, bool bySection = false)
    {
        if (actions.Count == 0) return;
        var menu = BuildActionMenu(actions, bySection);
        menu.PlacementTarget = target;
        menu.Placement = placement;
        menu.IsOpen = true;
    }

    /// <summary>A dark context menu of <paramref name="actions"/>: destructive entries in red, paid ones with their estimate.</summary>
    private ContextMenu BuildActionMenu(IReadOnlyList<ArchActionItem> actions, bool bySection)
    {
        var menu = new ContextMenu();
        if (TryFindResource("TaskStripContextMenuStyle") is Style menuStyle) menu.Style = menuStyle;
        var itemStyle = TryFindResource("TaskStripMenuItemStyle") as Style;
        var danger = TryFindResource("ArchRedBrush") as Brush ?? Brushes.IndianRed;

        ArchActionSection? lastSection = null;
        foreach (var action in actions)
        {
            if (bySection && lastSection != null && action.EffectiveSection != lastSection) menu.Items.Add(new Separator());
            lastSection = action.EffectiveSection;
            var header = new StackPanel { Orientation = Orientation.Horizontal };
            var label = new TextBlock { Text = action.Name, VerticalAlignment = VerticalAlignment.Center };
            if (action.IsDestructive) label.Foreground = danger;
            header.Children.Add(label);
            if (action.IsPaid) header.Children.Add(CreatePaidMarker(action.CostText));

            var item = new MenuItem { Header = header, Command = action.Command };
            if (itemStyle != null) item.Style = itemStyle;
            if (!string.IsNullOrWhiteSpace(action.ToolTip))
            {
                item.ToolTip = action.ToolTip;
                ToolTipService.SetShowOnDisabled(item, true);
            }
            menu.Items.Add(item);
        }
        return menu;
    }

    /// <summary>The paid marker, showing the estimate ("~2.5k") or "LLM" without one.</summary>
    private Border CreatePaidMarker(string? cost)
    {
        var marker = new Border();
        if (TryFindResource("ArchPaidMarkerStyle") is Style markerStyle) marker.Style = markerStyle;
        var text = new TextBlock();
        if (TryFindResource("ArchPaidMarkerTextStyle") is Style textStyle) text.Style = textStyle;
        if (cost != null) text.Text = cost;
        marker.Child = text;
        return marker;
    }

    // ================================================================== Foundations / tests strip

    private void OnStripChipMouseDown(object sender, MouseButtonEventArgs e)
    {
        if (sender is not FrameworkElement { Tag: string nodeId } || DataContext is not ArchTabViewModel vm) return;
        Focus();
        if (e.ClickCount >= 2) vm.OpenNode(nodeId);
        else vm.SelectNode(nodeId);
        e.Handled = true;
    }

    private void OnStripChipRightClick(object sender, MouseButtonEventArgs e)
    {
        if (sender is not FrameworkElement { Tag: string nodeId } element) return;
        OpenNodeMenu(nodeId, element);
        e.Handled = true;
    }

    // ================================================================== Keys

    private void OnPreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (_editingCard == null || e.OriginalSource is not Visual source || !_editingCard.IsAncestorOf(source)) return;
        if (e.Key == Key.Enter)
        {
            EndInlineEdit(commit: true);
            e.Handled = true;
        }
        else if (e.Key == Key.Escape)
        {
            EndInlineEdit(commit: false);
            e.Handled = true;
        }
    }

    /// <summary>Esc: cancel the pick, else clear the selection. Backspace / Alt+Left: one level up. F2: edit the selected card.</summary>
    private void OnKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Handled || e.OriginalSource is TextBoxBase || DataContext is not ArchTabViewModel vm) return;

        var key = e.Key == Key.System ? e.SystemKey : e.Key;
        var modifiers = Keyboard.Modifiers;
        switch (key)
        {
            case Key.Escape when vm.IsPickMode:
                vm.CancelPickCommand.Execute(null);
                break;
            case Key.Escape when vm.SelectedNodeId != null || vm.SelectedEdgeId != null:
                vm.SelectNode(null);   // clears an edge selection too
                break;
            case Key.Back when modifiers == ModifierKeys.None && vm.CanGoUp:
            case Key.Left when modifiers == ModifierKeys.Alt && vm.CanGoUp:
                vm.GoUpCommand.Execute(null);
                break;
            case Key.F2 when (vm.EditRequestFor(vm.SelectedNodeId) ?? vm.EdgeLabelEditRequestFor(vm.SelectedEdgeId)) is { } edit:
                BeginEdit(edit);
                break;
            default:
                return;
        }
        e.Handled = true;
    }

    // ================================================================== Inline edit (F2 / "Rename / edit note…")

    private void OnEditRequested(ArchEditRequest request) =>
        Dispatcher.BeginInvoke(DispatcherPriority.Normal, new Action(() => BeginEdit(request)));

    /// <summary>
    /// Opens the editor a request describes: on its card when it names one that is drawn (the card's own fields save
    /// it), else in the small popup (which saves through the request).
    /// </summary>
    private void BeginEdit(ArchEditRequest request)
    {
        EndInlineEdit(commit: true);
        if (DataContext is not ArchTabViewModel vm) return;
        if (request.InlineNodeId is not { } nodeId)
        {
            OpenEditPopup(request);
            return;
        }

        if (!vm.IsGraphMode && vm.ShowGraphCommand.CanExecute(null)) vm.ShowGraphCommand.Execute(null);

        var card = FindVertexControl(vm, nodeId);
        if (card == null)
        {
            OpenEditPopup(request);
            return;
        }

        ArchCardEditing.SetIsEditing(card, true);
        _editingCard = card;
        card.IsKeyboardFocusWithinChanged += OnEditingCardFocusWithinChanged;
        Dispatcher.BeginInvoke(DispatcherPriority.Input, new Action(() =>
        {
            if (!ReferenceEquals(_editingCard, card)) return;
            var box = FindDescendants<TextBox>(card).FirstOrDefault(b => b.IsVisible && !b.IsReadOnly);
            if (box == null) return;
            box.Focus();
            box.SelectAll();
        }));
    }

    private void OnEditingCardFocusWithinChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (e.NewValue is false && ReferenceEquals(sender, _editingCard)) EndInlineEdit(commit: true);
    }

    /// <summary>Saves (or reverts) the card's editor fields and closes the editor.</summary>
    private void EndInlineEdit(bool commit)
    {
        var card = _editingCard;
        if (card == null) return;
        DropInlineEdit();

        foreach (var box in FindDescendants<TextBox>(card))
        {
            var binding = box.GetBindingExpression(TextBox.TextProperty);
            if (commit) binding?.UpdateSource();
            else binding?.UpdateTarget();
        }

        bool hadFocus = card.IsKeyboardFocusWithin;
        ArchCardEditing.SetIsEditing(card, false);
        if (hadFocus) Focus();
    }

    private void DropInlineEdit()
    {
        if (_editingCard == null) return;
        _editingCard.IsKeyboardFocusWithinChanged -= OnEditingCardFocusWithinChanged;
        _editingCard = null;
    }

    private VertexControl? FindVertexControl(ArchTabViewModel vm, string nodeId)
    {
        var vertex = vm.ArchitectureGraph?.Vertices
            .FirstOrDefault(v => v is IArchPositionedVertex arch && string.Equals(arch.NodeId, nodeId, StringComparison.OrdinalIgnoreCase));
        return vertex == null ? null : ArchGraphLayoutControl.GetVertexControl(vertex);
    }

    /// <summary>
    /// The small popup as the request's editor: a group's name and note, a transition's label, or (a long note) a
    /// project's or room's focus text in the wider multi-line box.
    /// </summary>
    private void OpenEditPopup(ArchEditRequest request)
    {
        _editRequest = request;
        bool longNote = request.LongNote && request.Note != null;
        SetFocusMode(longNote);
        string named = request.Title.ReadOnly ? " · " + request.Title.Text : string.Empty;
        RenameHeader.Text = request.Heading.ToUpperInvariant() + named;
        if (longNote)
        {
            RenameNoteCaption.Text = "Optional · Enter adds a line, Ctrl+Enter saves · empty: fully automatic";
            RenameFocusBox.Text = request.Note!.Text;
            RenameFocusBox.ToolTip = request.Note.ToolTip;
        }
        else
        {
            RenameTitleBox.Visibility = request.Title.ReadOnly ? Visibility.Collapsed : Visibility.Visible;
            RenameTitleBox.Text = request.Title.Text;
            var noteShown = request.Note != null ? Visibility.Visible : Visibility.Collapsed;
            RenameNoteCaption.Visibility = noteShown;
            RenameNoteBox.Visibility = noteShown;
            if (request.Note != null)
            {
                RenameNoteCaption.Text = request.Note.Caption;
                RenameNoteBox.Text = request.Note.Text;
            }
        }
        RenamePopup.IsOpen = true;
        Dispatcher.BeginInvoke(DispatcherPriority.Input, new Action(() =>
        {
            if (longNote)
            {
                RenameFocusBox.Focus();
                RenameFocusBox.CaretIndex = RenameFocusBox.Text.Length;
            }
            else if (!request.Title.ReadOnly)
            {
                RenameTitleBox.Focus();
                RenameTitleBox.SelectAll();
            }
            else
            {
                RenameNoteBox.Focus();
            }
        }));
    }

    private void OnRenameSaveClick(object sender, RoutedEventArgs e) => SaveRename();

    private void OnRenameCancelClick(object sender, RoutedEventArgs e) => CloseRename();

    private void OnRenamePopupKeyDown(object sender, KeyEventArgs e)
    {
        // The focus box takes several lines: Enter adds one there, Ctrl+Enter saves.
        if (e.Key == Key.Enter && RenameFocusBox.IsKeyboardFocusWithin && (Keyboard.Modifiers & ModifierKeys.Control) == 0) return;
        // Enter on a focused button (Cancel, Save) presses that button, not Save.
        if (e.Key == Key.Enter && e.OriginalSource is System.Windows.Controls.Primitives.ButtonBase) return;
        if (e.Key == Key.Enter) SaveRename();
        else if (e.Key == Key.Escape) CloseRename();
        else return;
        e.Handled = true;
    }

    /// <summary>
    /// Focus mode: the multi-line focus box in a wider popup instead of the title and note boxes; off restores the
    /// rename and label layout.
    /// </summary>
    private void SetFocusMode(bool on)
    {
        RenamePanel.Width = on ? 440 : 320;
        RenameTitleBox.Visibility = on ? Visibility.Collapsed : Visibility.Visible;
        RenameFocusBox.Visibility = on ? Visibility.Visible : Visibility.Collapsed;
        RenameNoteCaption.Visibility = on ? Visibility.Visible : RenameNoteCaption.Visibility;
        RenameNoteBox.Visibility = on ? Visibility.Collapsed : RenameNoteBox.Visibility;
        if (!on) RenameNoteCaption.Text = "Note";
    }

    private void SaveRename()
    {
        if (_editRequest is { } request)
        {
            string? title = request.Title.ReadOnly ? null : RenameTitleBox.Text;
            string? note = request.Note == null ? null : request.LongNote ? RenameFocusBox.Text : RenameNoteBox.Text;
            request.Commit(title, note);
        }
        CloseRename();
    }

    private void CloseRename()
    {
        _editRequest = null;
        RenameFocusBox.ToolTip = null;
        RenamePopup.IsOpen = false;
        Focus();
    }

    // ================================================================== Tree helpers

    private static T? FindAncestor<T>(DependencyObject element) where T : DependencyObject
    {
        DependencyObject? current = element;
        while (current != null)
        {
            if (current is T match) return match;
            current = current is Visual ? VisualTreeHelper.GetParent(current) : LogicalTreeHelper.GetParent(current);
        }
        return null;
    }

    private static IEnumerable<T> FindDescendants<T>(DependencyObject root) where T : DependencyObject
    {
        int count = VisualTreeHelper.GetChildrenCount(root);
        for (int i = 0; i < count; i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);
            if (child is T match) yield return match;
            foreach (var nested in FindDescendants<T>(child)) yield return nested;
        }
    }
}
