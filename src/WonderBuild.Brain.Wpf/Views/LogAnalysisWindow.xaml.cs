using System;
using System.Windows;
using WonderBuild.Presentation.ViewModels;

namespace WonderBuild.Brain.Wpf.Views;

public partial class LogAnalysisWindow : Window
{
    public LogAnalysisWindow(LogAnalysisViewModel viewModel)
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
        if (DataContext is LogAnalysisViewModel vm)
        {
            vm.RequestClose -= OnRequestClose;
        }
        base.OnClosed(e);
    }
}
