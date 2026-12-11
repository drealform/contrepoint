using System;
using System.Windows;
using WonderBuild.Presentation.ViewModels.Settings;

namespace WonderBuild.Brain.Wpf.Views;

/// <summary>Quick add: a model's name and its API key. Closing it any other way than Add leaves no choice.</summary>
public partial class QuickAddModelWindow : Window
{
    private readonly QuickAddModelViewModel _viewModel;

    public QuickAddModelWindow(QuickAddModelViewModel viewModel)
    {
        _viewModel = viewModel ?? throw new ArgumentNullException(nameof(viewModel));

        InitializeComponent();
        DataContext = viewModel;

        _viewModel.RequestClose += OnRequestClose;
        Loaded += OnLoaded;
    }

    private void OnLoaded(object sender, RoutedEventArgs e) => ApiKeyBox.Focus();

    private void OnRequestClose(bool added) => Close();

    protected override void OnClosed(EventArgs e)
    {
        _viewModel.RequestClose -= OnRequestClose;
        Loaded -= OnLoaded;
        base.OnClosed(e);
    }
}
