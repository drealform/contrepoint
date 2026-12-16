using System.Windows;
using System.Windows.Input;
using WonderBuild.Presentation.Abstractions;

namespace WonderBuild.Brain.Wpf.Common;

public static class HoldDirectApplyBehavior
{
    public static readonly DependencyProperty TargetProperty =
        DependencyProperty.RegisterAttached(
            "Target",
            typeof(object),
            typeof(HoldDirectApplyBehavior),
            new PropertyMetadata(null, OnTargetChanged));

    public static object? GetTarget(DependencyObject obj) => obj.GetValue(TargetProperty);

    public static void SetTarget(DependencyObject obj, object? value) => obj.SetValue(TargetProperty, value);

    private static void OnTargetChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is not UIElement element)
        {
            return;
        }

        if (e.OldValue != null)
        {
            // INVARIANT: a hold applies only the change it was started on. Every release (key up, mouse up, leave)
            // cancels the element's current target, so a hold still running on the old one would never be cancelled
            // and would apply a change the user is no longer looking at.
            CancelForTarget(e.OldValue);
            element.PreviewMouseLeftButtonDown -= OnPreviewMouseLeftButtonDown;
            element.PreviewMouseLeftButtonUp -= OnPreviewMouseLeftButtonUp;
            element.MouseLeave -= OnMouseLeave;
            element.LostMouseCapture -= OnLostMouseCapture;
            element.PreviewKeyDown -= OnPreviewKeyDown;
            element.PreviewKeyUp -= OnPreviewKeyUp;
            element.LostKeyboardFocus -= OnLostKeyboardFocus;
        }

        if (e.NewValue != null)
        {
            element.PreviewMouseLeftButtonDown += OnPreviewMouseLeftButtonDown;
            element.PreviewMouseLeftButtonUp += OnPreviewMouseLeftButtonUp;
            element.MouseLeave += OnMouseLeave;
            element.LostMouseCapture += OnLostMouseCapture;
            element.PreviewKeyDown += OnPreviewKeyDown;
            element.PreviewKeyUp += OnPreviewKeyUp;
            element.LostKeyboardFocus += OnLostKeyboardFocus;
        }
    }

    private static void OnPreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (sender is not UIElement element) return;
        BeginForTarget(GetTarget(element));
    }

    private static void OnPreviewMouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        if (sender is not UIElement element) return;
        CancelForTarget(GetTarget(element));
    }

    private static void OnMouseLeave(object sender, MouseEventArgs e)
    {
        if (sender is not UIElement element) return;
        CancelForTarget(GetTarget(element));
    }

    private static void OnLostMouseCapture(object sender, MouseEventArgs e)
    {
        if (sender is not UIElement element) return;
        CancelForTarget(GetTarget(element));
    }

    private static void OnPreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.IsRepeat || (e.Key != Key.Space && e.Key != Key.Enter)) return;
        if (sender is not UIElement element) return;
        BeginForTarget(GetTarget(element));
        e.Handled = true;
    }

    private static void OnPreviewKeyUp(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Space && e.Key != Key.Enter) return;
        if (sender is not UIElement element) return;
        CancelForTarget(GetTarget(element));
        e.Handled = true;
    }

    // A Space/Enter hold whose key-up goes elsewhere (Alt+Tab, focus moved mid-hold) must not go on to apply the change.
    private static void OnLostKeyboardFocus(object sender, KeyboardFocusChangedEventArgs e)
    {
        if (sender is not UIElement element) return;
        CancelForTarget(GetTarget(element));
    }

    private static void BeginForTarget(object? target)
    {
        if (target is IDirectApplyTarget directApplyTarget)
        {
            directApplyTarget.BeginDirectApply();
        }
    }

    private static void CancelForTarget(object? target)
    {
        if (target is IDirectApplyTarget directApplyTarget)
        {
            directApplyTarget.CancelDirectApply();
        }
    }
}
