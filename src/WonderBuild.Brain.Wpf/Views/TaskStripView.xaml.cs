using System;
using System.Collections.Specialized;
using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using WonderBuild.Presentation.ViewModels.Components;

namespace WonderBuild.Brain.Wpf.Views;

public partial class TaskStripView : UserControl
{
    private SessionHistoryViewModel? _boundViewModel;
    private DispatcherOperation? _scrollOperation;
    private TaskTabViewModel? _scrollTarget;

    public TaskStripView()
    {
        InitializeComponent();

        Loaded += OnLoaded;
        Unloaded += OnUnloaded;
        DataContextChanged += OnDataContextChanged;
    }

    private void OnLoaded(object sender, RoutedEventArgs e) => BindViewModel(DataContext as SessionHistoryViewModel);

    private void OnUnloaded(object sender, RoutedEventArgs e)
    {
        UnbindViewModel();
    }

    private void OnDataContextChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (IsLoaded) BindViewModel(e.NewValue as SessionHistoryViewModel);
    }

    private void BindViewModel(SessionHistoryViewModel? viewModel)
    {
        UnbindViewModel();
        if (viewModel == null) return;

        _boundViewModel = viewModel;
        Timeline.ItemsSource = new CompositeCollection
        {
            viewModel,
            new CollectionContainer { Collection = viewModel.TaskTabs }
        };
        Timeline.GetBindingExpression(Selector.SelectedItemProperty)?.UpdateTarget();
        viewModel.PropertyChanged += OnViewModelPropertyChanged;
        viewModel.TaskTabs.CollectionChanged += OnTaskTabsCollectionChanged;
        EnsureInitialScroll();
    }

    private void UnbindViewModel()
    {
        _scrollOperation?.Abort();
        _scrollOperation = null;
        _scrollTarget = null;
        if (_boundViewModel != null)
        {
            _boundViewModel.PropertyChanged -= OnViewModelPropertyChanged;
            _boundViewModel.TaskTabs.CollectionChanged -= OnTaskTabsCollectionChanged;
            _boundViewModel = null;
        }
        Timeline.ItemsSource = null;
    }

    private void OnTaskTabsCollectionChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        if (_boundViewModel == null) return;

        if (e.Action == NotifyCollectionChangedAction.Add)
        {
            ScrollToEnd();
            return;
        }

        if (_boundViewModel.IsViewingHistoricalTask && _boundViewModel.SelectedTaskTab != null)
        {
            EnsureTabVisible(_boundViewModel.SelectedTaskTab);
        }
        else
        {
            ScrollToEnd();
        }
    }

    private void OnViewModelPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (_boundViewModel == null) return;

        if (e.PropertyName is nameof(SessionHistoryViewModel.SelectedTaskTab) or 
            nameof(SessionHistoryViewModel.IsViewingHistoricalTask))
        {
            var selected = _boundViewModel.SelectedTaskTab;
            if (selected == null) return;

            bool isEarlierTask = _boundViewModel.IsViewingHistoricalTask ||
                                 (_boundViewModel.TaskTabs.Count > 0 && selected != _boundViewModel.TaskTabs[^1]);

            if (isEarlierTask)
            {
                EnsureTabVisible(selected);
            }
            else
            {
                ScrollToEnd();
            }
        }
        else if (e.PropertyName is nameof(SessionHistoryViewModel.IsTimelineCollapsed))
        {
            var selected = _boundViewModel.SelectedTaskTab;
            if (selected != null)
            {
                EnsureTabVisible(selected);
            }
        }
    }

    /// <summary>Finds the commit marker button hit inside a task item, if any (belongs to the marker, not the task).</summary>
    private static Button? FindCommitMarkerButton(object? source)
    {
        for (var node = source as DependencyObject; node != null && node is not ListBoxItem; node = GetParent(node))
        {
            if (node is Button { DataContext: CommitMarkerViewModel } button) return button;
        }

        return null;
    }

    private static DependencyObject? GetParent(DependencyObject node) =>
        node is Visual or System.Windows.Media.Media3D.Visual3D
            ? VisualTreeHelper.GetParent(node)
            : LogicalTreeHelper.GetParent(node);

    private void OnTaskTabItemPreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (FindCommitMarkerButton(e.OriginalSource) != null) return;

        if (sender is ListBoxItem item &&
            item.DataContext is TaskTabViewModel tab &&
            DataContext is SessionHistoryViewModel vm)
        {
            e.Handled = true;

            if (e.OriginalSource is FrameworkElement { Name: "PlanLinkGlyph" })
            {
                if (vm.OpenPlanOfTabCommand.CanExecute(tab)) vm.OpenPlanOfTabCommand.Execute(tab);
                return;
            }

            if (vm.SelectedTaskTab?.Id == tab.Id)
            {
                return;
            }

            if (vm.SelectTaskTabCommand.CanExecute(tab))
            {
                vm.SelectTaskTabCommand.Execute(tab);
            }

            bool isEarlierTask = vm.TaskTabs.Count > 0 && tab != vm.TaskTabs[^1];
            if (isEarlierTask)
            {
                EnsureTabVisible(tab);
            }
            else
            {
                ScrollToEnd();
            }
        }
    }

    private void OnTaskTabItemPreviewMouseRightButtonDown(object sender, MouseButtonEventArgs e)
    {
        e.Handled = true;

        if (FindCommitMarkerButton(e.OriginalSource) is { } markerButton)
        {
            OpenContextMenu(markerButton);
            return;
        }

        if (sender is ListBoxItem item && FindVisualChild<Grid>(item) is { } grid)
        {
            OpenContextMenu(grid);
        }
    }

    private static void OpenContextMenu(FrameworkElement target)
    {
        if (target.ContextMenu == null) return;
        target.ContextMenu.PlacementTarget = target;
        target.ContextMenu.Placement = System.Windows.Controls.Primitives.PlacementMode.MousePoint;
        target.ContextMenu.IsOpen = true;
    }

    private void EnsureInitialScroll()
    {
        if (_boundViewModel == null) return;

        if (_boundViewModel.IsViewingHistoricalTask && _boundViewModel.SelectedTaskTab != null)
        {
            EnsureTabVisible(_boundViewModel.SelectedTaskTab);
        }
        else
        {
            ScrollToEnd();
        }
    }

    private void ScrollToEnd() => QueueScroll(null);

    private void EnsureTabVisible(TaskTabViewModel tab) => QueueScroll(tab);

    private void QueueScroll(TaskTabViewModel? tab)
    {
        _scrollTarget = tab;
        _scrollOperation ??= Dispatcher.BeginInvoke(DispatcherPriority.Loaded, ApplyScroll);
    }

    private void ApplyScroll()
    {
        _scrollOperation = null;
        var target = _scrollTarget;
        _scrollTarget = null;
        if (_boundViewModel is not { } viewModel) return;

        var last = viewModel.TaskTabs.Count > 0 ? viewModel.TaskTabs[^1] : null;
        if (target != null && target != last)
        {
            Timeline.ScrollIntoView(target);
            return;
        }

        if (last != null) Timeline.ScrollIntoView(last);
        if (Timeline.Template.FindName("PART_ScrollViewer", Timeline) is ScrollViewer viewer)
        {
            viewer.ScrollToRightEnd();
        }
    }

    private static T? FindVisualChild<T>(DependencyObject? parent) where T : DependencyObject
    {
        if (parent == null) return null;

        int count = VisualTreeHelper.GetChildrenCount(parent);
        for (int i = 0; i < count; i++)
        {
            var child = VisualTreeHelper.GetChild(parent, i);
            if (child is T typedChild)
            {
                return typedChild;
            }

            var nested = FindVisualChild<T>(child);
            if (nested != null)
            {
                return nested;
            }
        }

        return null;
    }

}

public sealed class TaskStripContainerStyleSelector : StyleSelector
{
    public required Style TaskStyle { get; init; }
    public required Style LeadingCommitsStyle { get; init; }

    public override Style SelectStyle(object item, DependencyObject container) =>
        item is TaskTabViewModel ? TaskStyle : LeadingCommitsStyle;
}
