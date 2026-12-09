using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using WonderBuild.Presentation.ViewModels.Components;

namespace WonderBuild.Brain.Wpf.Views;

/// <summary>
/// The Quick Ask window (docs/quick-ask.md): Ctrl+Enter sends, Ctrl+T cycles its effort, Esc stops a streaming answer or closes the window, and
/// the thread follows the answer down while it grows (unless the user scrolled up).
/// </summary>
public partial class QuickAskWindow : Window
{
    public QuickAskWindow(QuickAskViewModel quickAsk)
    {
        InitializeComponent();
        DataContext = quickAsk;
        Loaded += (_, _) => FocusQuestion();
    }

    private QuickAskViewModel QuickAsk => (QuickAskViewModel)DataContext;

    public void FocusQuestion()
    {
        QuestionBox.Focus();
        QuestionBox.CaretIndex = QuestionBox.Text.Length;
    }

    private void OnWindowPreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape)
        {
            e.Handled = true;
            if (QuickAsk.IsAsking) QuickAsk.Stop();
            else Close();
        }
        else if (e.Key == Key.Enter && Keyboard.Modifiers == ModifierKeys.Control && QuickAsk.SendCommand.CanExecute(null))
        {
            e.Handled = true;
            QuickAsk.SendCommand.Execute(null);
        }
        else if (e.Key == Key.T && (Keyboard.Modifiers & ModifierKeys.Control) == ModifierKeys.Control)
        {
            // Quick Ask's own effort, as its picker shows (Ctrl+T), like the prompt bar's.
            e.Handled = true;
            QuickAsk.Model.CycleReasoningLevel();
        }
    }

    private void OnThreadScrollChanged(object sender, ScrollChangedEventArgs e)
    {
        // The content grew (an answer streams in) while the user was at the bottom: stay at the bottom.
        bool wasAtBottom = e.VerticalOffset + e.ViewportHeight >= e.ExtentHeight - e.ExtentHeightChange - 4;
        if (e.ExtentHeightChange > 0 && wasAtBottom) ThreadScroll.ScrollToEnd();
    }
}
