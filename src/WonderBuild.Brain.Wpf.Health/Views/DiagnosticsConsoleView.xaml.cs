using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using WonderBuild.Presentation.ViewModels.Components;

namespace WonderBuild.Brain.Wpf.Health.Views;

public partial class DiagnosticsControlView : UserControl
{
    private INotifyPropertyChanged? _viewModel;
    private ScrollViewer? _entriesScroller;

    public DiagnosticsControlView()
    {
        InitializeComponent();
        DataContextChanged += OnDataContextChanged;
        Unloaded += (_, _) => Subscribe(null);
        Loaded += (_, _) => Subscribe(DataContext as INotifyPropertyChanged);
    }

    /// <summary>
    /// Auto-scrolls the diagnostics viewport to the end when new streaming log chunks arrive.
    /// </summary>
    private void DiagnosticsTextBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (sender is TextBox textBox)
        {
            textBox.CaretIndex = textBox.Text.Length;
            textBox.ScrollToEnd();
        }
    }

    private void OnDataContextChanged(object sender, DependencyPropertyChangedEventArgs e) =>
        Subscribe(e.NewValue as INotifyPropertyChanged);

    private void Subscribe(INotifyPropertyChanged? viewModel)
    {
        if (ReferenceEquals(_viewModel, viewModel)) return;
        if (_viewModel != null) _viewModel.PropertyChanged -= OnViewModelPropertyChanged;
        _viewModel = viewModel;
        if (_viewModel != null) _viewModel.PropertyChanged += OnViewModelPropertyChanged;
    }

    // The entry list follows new entries while it is scrolled to its end, and stays put while someone reads above it.
    // Each refresh sets a new list, which puts the list back at its top: where the reader was is kept from the last
    // scroll they made (read before the refresh, whichever of this handler and the binding runs first) and put back
    // once the new items are laid out.
    private double _readOffset;
    private bool _readAtEnd = true;
    private bool _refreshing;

    private void OnViewModelPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName != nameof(DiagnosticConsoleViewModel.VisibleEntries)) return;
        HookScroller();
        if (_refreshing) return; // a restore is already queued; it reads the place it saved
        _refreshing = true;
        Dispatcher.BeginInvoke(DispatcherPriority.Loaded, RestoreEntriesPlace);
    }

    private void RestoreEntriesPlace()
    {
        try
        {
            // The list's template may not be applied yet on the first update: look for its scroller again now.
            if (!HookScroller()) return;
            if (_readAtEnd) _entriesScroller!.ScrollToEnd();
            else _entriesScroller!.ScrollToVerticalOffset(_readOffset);
        }
        finally
        {
            _refreshing = false;
        }
    }

    private bool HookScroller()
    {
        if (_entriesScroller != null) return true;
        _entriesScroller = FindScroller(EntriesList);
        if (_entriesScroller == null) return false;
        _entriesScroller.ScrollChanged += OnEntriesScrollChanged;
        return true;
    }

    private void OnEntriesScrollChanged(object sender, ScrollChangedEventArgs e)
    {
        // A refresh's own reset to the top (and the restore after it) is not the reader's place.
        if (_refreshing || !ReferenceEquals(e.OriginalSource, _entriesScroller)) return; // not a scroller inside an entry
        _readOffset = e.VerticalOffset;
        _readAtEnd = e.VerticalOffset >= e.ExtentHeight - e.ViewportHeight - 8;
    }

    private static ScrollViewer? FindScroller(DependencyObject root)
    {
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);
            if (child is ScrollViewer scroller) return scroller;
            if (FindScroller(child) is { } found) return found;
        }
        return null;
    }
}

/// <summary>
/// Alias supporting the DiagnosticsConsoleView naming convention.
/// </summary>
public class DiagnosticsConsoleView : DiagnosticsControlView
{
}
