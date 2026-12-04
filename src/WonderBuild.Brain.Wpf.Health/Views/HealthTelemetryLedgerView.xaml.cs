using System.Windows;
using System.Windows.Controls;

namespace WonderBuild.Brain.Wpf.Health.Views;

public partial class HealthTelemetryLedgerView : UserControl
{
    public HealthTelemetryLedgerView()
    {
        InitializeComponent();
    }

    private void OnTaskContextMenuOpening(object sender, ContextMenuEventArgs e)
    {
        if (sender is not DataGrid grid) return;
        if (e.OriginalSource is DependencyObject source &&
            ItemsControl.ContainerFromElement(grid, source) is DataGridRow row)
        {
            grid.SelectedItem = row.Item;
        }
        e.Handled = grid.SelectedItem == null;
    }
}
