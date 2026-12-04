using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using WonderBuild.Presentation.ViewModels.Components;

namespace WonderBuild.Brain.Wpf.Views;

public partial class SessionManagerWindow : Window
{
    private readonly SessionManagerViewModel _viewModel;

    public SessionManagerWindow(SessionManagerViewModel viewModel)
    {
        _viewModel = viewModel ?? throw new ArgumentNullException(nameof(viewModel));

        InitializeComponent();
        DataContext = viewModel;

        _viewModel.RequestClose += OnRequestClose;
    }

    private void OnRequestClose() => Close();

    protected override void OnClosed(EventArgs e)
    {
        _viewModel.RequestClose -= OnRequestClose;
        _viewModel.NotifyClosed();
        base.OnClosed(e);
    }

    private void OnRenameBoxVisibleChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (sender is not TextBox { IsVisible: true } box) return;

        // Focus after layout, once the box can take it.
        Dispatcher.BeginInvoke(DispatcherPriority.Input, () =>
        {
            box.Focus();
            box.SelectAll();
        });
    }

    // Handled here, before the Close button's IsCancel turns Esc into closing the window.
    private void OnRenameBoxKeyDown(object sender, KeyEventArgs e)
    {
        if (sender is not FrameworkElement { DataContext: SessionManagerItemViewModel item }) return;

        if (e.Key == Key.Enter)
        {
            e.Handled = true;
            _viewModel.CommitRenameCommand.Execute(item);
        }
        else if (e.Key == Key.Escape)
        {
            e.Handled = true;
            _viewModel.CancelRenameCommand.Execute(item);
        }
    }

    private void OnRenameBoxLostFocus(object sender, KeyboardFocusChangedEventArgs e)
    {
        if (sender is FrameworkElement { DataContext: SessionManagerItemViewModel { IsRenaming: true } item })
        {
            _viewModel.CommitRenameCommand.Execute(item);
        }
    }
}
