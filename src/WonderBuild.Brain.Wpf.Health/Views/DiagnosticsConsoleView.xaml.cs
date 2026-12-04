using System.Windows.Controls;

namespace WonderBuild.Brain.Wpf.Health.Views;

public partial class DiagnosticsControlView : UserControl
{
    public DiagnosticsControlView()
    {
        InitializeComponent();
    }

    /// <summary>
    /// Auto-scrolls the diagnostics viewport to the end when new streaming log chunks arrive.
    /// </summary>
    private void DiagnosticsTextBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (sender is TextBox textBox)
        {
            textBox.CaretIndex = textBox.Text.Length;
            textBox.ScrollToEnd();
        }
    }
}

/// <summary>
/// Alias supporting the DiagnosticsConsoleView naming convention.
/// </summary>
public class DiagnosticsConsoleView : DiagnosticsControlView
{
}
