using System;
using System.Windows;
using WonderBuild.Presentation.ViewModels;

namespace WonderBuild.Brain.Wpf.Views;

public partial class HydrationFilesWindow : Window
{
    public HydrationFilesWindow(HydrationFilesViewModel viewModel)
    {
        ArgumentNullException.ThrowIfNull(viewModel);

        InitializeComponent();
        DataContext = viewModel;

        viewModel.RequestClose += OnRequestClose;
    }

    private void OnRequestClose()
    {
        Close();
    }

    protected override void OnClosed(EventArgs e)
    {
        if (DataContext is HydrationFilesViewModel vm)
        {
            vm.RequestClose -= OnRequestClose;
        }
        base.OnClosed(e);
    }
}
