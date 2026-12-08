using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;

namespace WonderBuild.Brain.Wpf.Common;

/// <summary>
/// A button in a popup menu closes the popup when clicked: set <c>helpers:MenuToggleCloser.ClosesPopup="True"</c>
/// (for menus in templates, which have no code-behind; a popup bound to its toggle's IsChecked unchecks it too).
/// </summary>
public static class MenuToggleCloser
{
    public static readonly DependencyProperty ClosesPopupProperty = DependencyProperty.RegisterAttached(
        "ClosesPopup", typeof(bool), typeof(MenuToggleCloser), new PropertyMetadata(false, OnClosesPopupChanged));

    public static bool GetClosesPopup(DependencyObject element) => (bool)element.GetValue(ClosesPopupProperty);

    public static void SetClosesPopup(DependencyObject element, bool value) => element.SetValue(ClosesPopupProperty, value);

    private static void OnClosesPopupChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is not ButtonBase button) return;
        button.Click -= OnClick;
        if (e.NewValue is true) button.Click += OnClick;
    }

    private static void OnClick(object sender, RoutedEventArgs e)
    {
        // Up the visual tree to the popup's content, whose logical parent is the popup.
        for (DependencyObject? d = sender as DependencyObject; d != null; d = VisualTreeHelper.GetParent(d))
        {
            if (d is FrameworkElement { Parent: Popup popup })
            {
                popup.IsOpen = false;
                return;
            }
        }
    }
}
