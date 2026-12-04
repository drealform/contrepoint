using System.Windows;
using System.Windows.Input;

namespace WonderBuild.Brain.Wpf.Common;

/// <summary>
/// Runs a command with <c>true</c> when the mouse enters the element and <c>false</c> when the hover ends: the mouse
/// leaves, the element unloads or is hidden (a tab switch can do either without a MouseLeave), or the command is
/// replaced (the old command hears <c>false</c>). The behavior keeps its own hover flag, so every <c>true</c> is
/// followed by exactly one <c>false</c>.
/// </summary>
public static class HoverCommandBehavior
{
    public static readonly DependencyProperty CommandProperty =
        DependencyProperty.RegisterAttached(
            "Command",
            typeof(ICommand),
            typeof(HoverCommandBehavior),
            new PropertyMetadata(null, OnCommandChanged));

    // True between the true and the false this behavior sent.
    private static readonly DependencyProperty IsHoveredProperty =
        DependencyProperty.RegisterAttached("IsHovered", typeof(bool), typeof(HoverCommandBehavior), new PropertyMetadata(false));

    public static ICommand? GetCommand(DependencyObject obj) => (ICommand?)obj.GetValue(CommandProperty);

    public static void SetCommand(DependencyObject obj, ICommand? value) => obj.SetValue(CommandProperty, value);

    private static void OnCommandChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is not FrameworkElement element) return;

        element.MouseEnter -= OnMouseEnter;
        element.MouseLeave -= OnMouseLeave;
        element.Unloaded -= OnUnloaded;
        element.IsVisibleChanged -= OnIsVisibleChanged;
        if ((bool)element.GetValue(IsHoveredProperty))
        {
            element.SetValue(IsHoveredProperty, false);
            Execute(e.OldValue as ICommand, false);
        }
        if (e.NewValue == null) return;

        element.MouseEnter += OnMouseEnter;
        element.MouseLeave += OnMouseLeave;
        element.Unloaded += OnUnloaded;
        element.IsVisibleChanged += OnIsVisibleChanged;
    }

    private static void OnMouseEnter(object sender, MouseEventArgs e) => SetHovered(sender, true);

    private static void OnMouseLeave(object sender, MouseEventArgs e) => SetHovered(sender, false);

    private static void OnUnloaded(object sender, RoutedEventArgs e) => SetHovered(sender, false);

    private static void OnIsVisibleChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (e.NewValue is false) SetHovered(sender, false);
    }

    private static void SetHovered(object sender, bool hovered)
    {
        if (sender is not DependencyObject d || (bool)d.GetValue(IsHoveredProperty) == hovered) return;
        d.SetValue(IsHoveredProperty, hovered);
        Execute(GetCommand(d), hovered);
    }

    private static void Execute(ICommand? command, bool hovered)
    {
        if (command != null && command.CanExecute(hovered)) command.Execute(hovered);
    }
}
