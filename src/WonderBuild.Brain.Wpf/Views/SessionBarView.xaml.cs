using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using WonderBuild.Presentation.ViewModels.Components;

namespace WonderBuild.Brain.Wpf.Views;

public partial class SessionBarView : UserControl
{
    private SessionHistoryViewModel? _boundViewModel;

    public SessionBarView()
    {
        InitializeComponent();
        DataContextChanged += OnDataContextChanged;
        Unloaded += OnUnloaded;
    }

    private void OnDataContextChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        UnbindViewModel();

        if (e.NewValue is SessionHistoryViewModel vm)
        {
            _boundViewModel = vm;
            _boundViewModel.PropertyChanged += OnViewModelPropertyChanged;
        }
    }

    private void OnUnloaded(object sender, RoutedEventArgs e)
    {
        UnbindViewModel();
    }

    private void UnbindViewModel()
    {
        if (_boundViewModel != null)
        {
            _boundViewModel.PropertyChanged -= OnViewModelPropertyChanged;
            _boundViewModel = null;
        }
    }

    private void OnSessionMenuActionClick(object sender, RoutedEventArgs e)
    {
        SessionMoreActionsToggle.IsChecked = false;
    }

    private void OnViewModelPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(SessionHistoryViewModel.IsRenamingSession) &&
            _boundViewModel?.IsRenamingSession == true)
        {
            SessionMoreActionsToggle.IsChecked = false;
            Dispatcher.BeginInvoke(DispatcherPriority.Input, () =>
            {
                RenameSessionTextBox.Focus();
                RenameSessionTextBox.SelectAll();
            });
        }
    }
}