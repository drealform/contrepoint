using System;
using System.Windows;
using WonderBuild.Presentation.ViewModels;

namespace WonderBuild.Brain.Wpf;

public partial class SettingsWindow : Window
{
    public SettingsWindow(SettingsViewModel viewModel)
    {
        ArgumentNullException.ThrowIfNull(viewModel);

        InitializeComponent();

        DataContext = viewModel;
        // Built here with its DataContext set directly: as Footer content it is outside the tree an ancestor binding walks.
        PipelineSectionView.Footer = new Views.Settings.PromptsSettingsView { DataContext = viewModel.PromptsSection };

        viewModel.RequestClose += (dialogResult) =>
        {
            DialogResult = dialogResult;
            Close();
        };
    }
}