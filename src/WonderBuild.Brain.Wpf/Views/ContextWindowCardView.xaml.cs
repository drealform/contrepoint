using System.Windows;
using System.Windows.Controls;

namespace WonderBuild.Brain.Wpf.Views;

/// <summary>
/// The Context window card of the prompt bar's ring; its DataContext is the <c>MainWindowViewModel</c>. Pinned, it
/// also shows the buttons that step through earlier prompts.
/// </summary>
public partial class ContextWindowCardView : UserControl
{
    public static readonly DependencyProperty IsPinnedProperty = DependencyProperty.Register(
        nameof(IsPinned), typeof(bool), typeof(ContextWindowCardView), new PropertyMetadata(false));

    public ContextWindowCardView()
    {
        InitializeComponent();
    }

    public bool IsPinned
    {
        get => (bool)GetValue(IsPinnedProperty);
        set => SetValue(IsPinnedProperty, value);
    }
}
