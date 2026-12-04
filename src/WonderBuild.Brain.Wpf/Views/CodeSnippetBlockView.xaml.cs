using System.Windows;
using System.Windows.Controls;
using WonderBuild.Presentation.Abstractions;

namespace WonderBuild.Brain.Wpf.Views;

public partial class CodeSnippetBlockView : UserControl
{
    public static readonly DependencyProperty MaxCodeHeightProperty =
        DependencyProperty.Register(
            nameof(MaxCodeHeight),
            typeof(double),
            typeof(CodeSnippetBlockView),
            new PropertyMetadata(1100.0));

    public static readonly DependencyProperty VerticalScrollBarVisibilityProperty =
        DependencyProperty.Register(
            nameof(VerticalScrollBarVisibility),
            typeof(ScrollBarVisibility),
            typeof(CodeSnippetBlockView),
            new PropertyMetadata(ScrollBarVisibility.Auto));

    public double MaxCodeHeight
    {
        get => (double)GetValue(MaxCodeHeightProperty);
        set => SetValue(MaxCodeHeightProperty, value);
    }

    public ScrollBarVisibility VerticalScrollBarVisibility
    {
        get => (ScrollBarVisibility)GetValue(VerticalScrollBarVisibilityProperty);
        set => SetValue(VerticalScrollBarVisibilityProperty, value);
    }

    public CodeSnippetBlockView()
    {
        InitializeComponent();
    }

    private async void CopyButton_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            if (DataContext is ICodeResponseSegment codeSegment)
            {
                await codeSegment.CopyToClipboardAsync();
            }
        }
        catch (Exception ex)
        {
            Serilog.Log.Warning(ex, "[CodeSnippetBlockView] Failed to copy code snippet to clipboard.");
        }
    }
}