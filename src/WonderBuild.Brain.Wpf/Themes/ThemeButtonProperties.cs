using System.Windows;
using System.Windows.Media;

namespace WonderBuild.Brain.Wpf.Themes;

/// <summary>
/// Attached brush properties for parameterizing shared WPF button ControlTemplates.
/// </summary>
public static class ThemeButtonProperties
{
    public static readonly DependencyProperty HoverBackgroundProperty =
        DependencyProperty.RegisterAttached(
            "HoverBackground",
            typeof(Brush),
            typeof(ThemeButtonProperties),
            new PropertyMetadata(null));

    public static readonly DependencyProperty PressedBackgroundProperty =
        DependencyProperty.RegisterAttached(
            "PressedBackground",
            typeof(Brush),
            typeof(ThemeButtonProperties),
            new PropertyMetadata(null));

    public static Brush? GetHoverBackground(DependencyObject obj) =>
        (Brush?)obj.GetValue(HoverBackgroundProperty);

    public static void SetHoverBackground(DependencyObject obj, Brush? value) =>
        obj.SetValue(HoverBackgroundProperty, value);

    public static Brush? GetPressedBackground(DependencyObject obj) =>
        (Brush?)obj.GetValue(PressedBackgroundProperty);

    public static void SetPressedBackground(DependencyObject obj, Brush? value) =>
        obj.SetValue(PressedBackgroundProperty, value);
}
