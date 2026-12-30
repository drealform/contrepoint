using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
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
        if (viewModel.HistorySection is { } history) GeneralSectionView.Footer = new Views.Settings.HistorySettingsView { DataContext = history };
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

    /// <summary>
    /// Runs before SaveCommand (WPF raises Click first). Enter presses this button without moving the focus, so a box
    /// that writes its value when it loses focus would still hold back what was typed, and the old value was saved.
    /// </summary>
    private void OnSaveClick(object sender, RoutedEventArgs e) =>
        (Keyboard.FocusedElement as TextBox)?.GetBindingExpression(TextBox.TextProperty)?.UpdateSource();

    /// <summary>Opens on the tab the caller asked for (a SettingsTabNames value, e.g. Licence from the licence reminder).</summary>
    private void SelectStartTab(string? startTab)
    {
        if (string.IsNullOrEmpty(startTab)) return;
        string automationId = $"Settings.{startTab}Tab";
        foreach (var item in SettingsTabs.Items)
        {
            if (item is System.Windows.Controls.TabItem tab && System.Windows.Automation.AutomationProperties.GetAutomationId(tab) == automationId)
            {
                tab.IsSelected = true;
                return;
            }
        }
    }
}