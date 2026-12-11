using System;
using System.Windows.Controls;
using System.Windows.Input;
using WonderBuild.Presentation.ViewModels;

namespace WonderBuild.Brain.Wpf.Views;

public partial class PromptActionBarView : UserControl
{
    public PromptActionBarView()
    {
        InitializeComponent();
    }

    // The pinned Context window card replaces the hover card and takes the keyboard for its shortcuts.
    private void OnContextWindowPopupOpened(object? sender, EventArgs e)
    {
        ToolTipService.SetIsEnabled(ContextWindowToggle, false);
        ContextWindowPinnedCard.Focus();
    }

    private void OnContextWindowPopupClosed(object? sender, EventArgs e)
    {
        ToolTipService.SetIsEnabled(ContextWindowToggle, true);
    }

    private const int ContextWindowReopenGuardMs = 250;
    private long _contextWindowUncheckedAt = -ContextWindowReopenGuardMs;

    private void OnContextWindowToggleUnchecked(object sender, System.Windows.RoutedEventArgs e) =>
        _contextWindowUncheckedAt = Environment.TickCount64;

    // INVARIANT: a press on the ring while the card is pinned closes it and never becomes a click. The popup closes
    // on a press outside it (StaysOpen=False), before or after the ring sees that press; a click would pin it again.
    private void OnContextWindowTogglePreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (ContextWindowToggle.IsChecked == true)
        {
            ContextWindowToggle.IsChecked = false;
        }
        else if (Environment.TickCount64 - _contextWindowUncheckedAt >= ContextWindowReopenGuardMs)
        {
            return;
        }

        e.Handled = true;
    }

    private void OnContextWindowCardKeyDown(object sender, KeyEventArgs e)
    {
        if (DataContext is not MainWindowViewModel viewModel) return;

        ICommand? command = e.Key switch
        {
            Key.Left => viewModel.ContextWindow.ShowPreviousCommand,
            Key.Right => viewModel.ContextWindow.ShowNextCommand,
            Key.End => viewModel.ContextWindow.ShowLatestCommand,
            _ => null
        };

        if (command != null)
        {
            if (command.CanExecute(null)) command.Execute(null);
        }
        else if (e.Key == Key.Escape)
        {
            ContextWindowToggle.IsChecked = false;
        }
        else
        {
            return;
        }

        e.Handled = true;
    }
}
