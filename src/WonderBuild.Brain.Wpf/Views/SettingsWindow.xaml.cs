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
        SelectStartTab(viewModel.StartTab);

        bool closed = false;
        Closed += (_, _) => closed = true;
        viewModel.RequestClose += (dialogResult) =>
        {
            // A save still running when the user closed the window ends here; DialogResult throws on a closed window.
            if (closed) return;
            DialogResult = dialogResult;
            Close();
        };
    }

    /// <summary>Opens on the tab the caller asked for (its header, e.g. Licence from the licence reminder).</summary>
    private void SelectStartTab(string? startTab)
    {
        if (string.IsNullOrEmpty(startTab)) return;
        foreach (var item in SettingsTabs.Items)
        {
            if (item is System.Windows.Controls.TabItem tab && tab.Header as string == startTab)
            {
                tab.IsSelected = true;
                return;
            }
        }
    }
}