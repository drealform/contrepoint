using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using WonderBuild.Presentation.ViewModels;
using WonderBuild.Presentation.ViewModels.Components;

namespace WonderBuild.Brain.Wpf.Views;

public partial class PromptModeHeaderView : UserControl
{
    public PromptModeHeaderView()
    {
        InitializeComponent();
    }

    /// <summary>
    /// The scope list shows <see cref="AgentConfigViewModel.VisibleScopeRows"/> rows, then scrolls. A row's height
    /// follows the font size setting, so it is measured each time the dropdown opens (once its rows are laid out).
    /// The outline size on its last line is fetched in the background when missing or stale.
    /// </summary>
    private void OnScopePopupOpened(object? sender, EventArgs e)
    {
        (DataContext as MainWindowViewModel)?.AgentConfig.OnScopePickerOpened();
        Dispatcher.BeginInvoke(DispatcherPriority.Loaded, new Action(() =>
        {
            if (ScopeList.Items.Count == 0 || ScopeList.ItemContainerGenerator.ContainerFromIndex(0) is not FrameworkElement row) return;
            double rowHeight = row.ActualHeight;
            if (rowHeight <= 0) return;
            ScopeListScroll.MaxHeight = Math.Ceiling(rowHeight * AgentConfigViewModel.VisibleScopeRows);
        }));
    }
}
