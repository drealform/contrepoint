using System;
using System.Windows;
using WonderBuild.Presentation.ViewModels.Components;

namespace WonderBuild.Brain.Wpf.Views;

public partial class CommitDialogWindow : Window
{
    private readonly CommitDialogViewModel _viewModel;

    public CommitDialogWindow(CommitDialogViewModel viewModel)
    {
        _viewModel = viewModel ?? throw new ArgumentNullException(nameof(viewModel));

        InitializeComponent();
        DataContext = viewModel;

        _viewModel.RequestClose += OnRequestClose;
        Loaded += OnLoaded;
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        MessageBox.Focus();
        MessageBox.CaretIndex = MessageBox.Text.Length;
    }

    private void OnRequestClose() => Close();

    protected override void OnClosed(EventArgs e)
    {
        _viewModel.RequestClose -= OnRequestClose;
        Loaded -= OnLoaded;
        _viewModel.NotifyClosed();
        base.OnClosed(e);
    }
}
