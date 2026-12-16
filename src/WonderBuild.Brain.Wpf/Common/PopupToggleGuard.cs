using System;
using System.Windows;
using System.Windows.Controls.Primitives;
using System.Windows.Input;

namespace WonderBuild.Brain.Wpf.Common;

/// <summary>
/// For a menu popup bound two-way to the toggle that opens it, with StaysOpen=False: the ⋯ button could not close its
/// own menu. While the menu is open the popup holds the mouse; a press on the toggle closes the menu (the toggle
/// unchecks), then the popup passes the press on to the toggle, which checks itself on the release and opens the menu
/// again. Set on the popup (its PlacementTarget is the toggle): the press on the toggle that closed the menu is
/// remembered until its release has been handled, and a check during it is undone at once, before the popup's binding
/// reads it, so the menu stays closed however long the button is held.
/// </summary>
public static class PopupToggleGuard
{
    public static readonly DependencyProperty IsEnabledProperty = DependencyProperty.RegisterAttached(
        "IsEnabled", typeof(bool), typeof(PopupToggleGuard), new PropertyMetadata(false, OnIsEnabledChanged));

    // On the toggle: whether its Checked and Unchecked are watched.
    private static readonly DependencyProperty IsWatchedProperty = DependencyProperty.RegisterAttached(
        "IsWatched", typeof(bool), typeof(PopupToggleGuard), new PropertyMetadata(false));

    // The toggle whose menu the current left press closed (one mouse, one UI thread), until that press is released;
    // when, and the window it is in. A release can be lost (Alt+Tab or a capture loss mid-press, so no MouseUp comes):
    // the press is also forgotten when that window is deactivated, when the toggle unloads, and once it is this old.
    private static ToggleButton? _closedByPress;
    private static long _closedAt;
    private static Window? _closedInWindow;
    private const long StalePressMs = 10_000;

    public static bool GetIsEnabled(DependencyObject element) => (bool)element.GetValue(IsEnabledProperty);

    public static void SetIsEnabled(DependencyObject element, bool value) => element.SetValue(IsEnabledProperty, value);

    private static void OnIsEnabledChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is not Popup popup) return;

        popup.Opened -= OnPopupOpened;
        if (e.NewValue is true)
        {
            popup.Opened += OnPopupOpened;
        }
        else if (popup.PlacementTarget is ToggleButton toggle)
        {
            Unwatch(toggle);
        }
    }

    // The toggle is known once the popup opens (PlacementTarget is bound by ElementName).
    private static void OnPopupOpened(object? sender, EventArgs e)
    {
        if (sender is not Popup { PlacementTarget: ToggleButton toggle } || (bool)toggle.GetValue(IsWatchedProperty)) return;

        toggle.SetValue(IsWatchedProperty, true);
        toggle.Unchecked += OnToggleUnchecked;
        toggle.Checked += OnToggleChecked;
    }

    private static void Unwatch(ToggleButton toggle)
    {
        toggle.Unchecked -= OnToggleUnchecked;
        toggle.Checked -= OnToggleChecked;
        toggle.ClearValue(IsWatchedProperty);
        if (ReferenceEquals(_closedByPress, toggle)) ForgetPress();
    }

    // The menu closed while the left button is down over the toggle: this press must not open it again.
    private static void OnToggleUnchecked(object sender, RoutedEventArgs e)
    {
        if (sender is not ToggleButton toggle || Mouse.LeftButton != MouseButtonState.Pressed) return;
        if (!new Rect(toggle.RenderSize).Contains(Mouse.GetPosition(toggle))) return; // a press elsewhere closed it

        ForgetPress();
        InputManager.Current.PostProcessInput += OnPostProcessInput;
        _closedByPress = toggle;
        _closedAt = Environment.TickCount64;
        toggle.Unloaded += OnClosedToggleUnloaded;
        _closedInWindow = Window.GetWindow(toggle);
        if (_closedInWindow != null) _closedInWindow.Deactivated += OnClosedWindowDeactivated;
    }

    private static void OnToggleChecked(object sender, RoutedEventArgs e)
    {
        if (sender is ToggleButton toggle && ReferenceEquals(toggle, _closedByPress) &&
            Environment.TickCount64 - _closedAt < StalePressMs)
        {
            toggle.SetCurrentValue(ToggleButton.IsCheckedProperty, false); // the release of the closing press
        }
    }

    // After the release has been handled, the next press is a new one. The release is routed twice, PreviewMouseUp then
    // MouseUp; the toggle checks itself in MouseUp (as MouseLeftButtonUp), so the press is forgotten only after that.
    private static void OnPostProcessInput(object sender, ProcessInputEventArgs e)
    {
        if (e.StagingItem.Input is MouseButtonEventArgs { ChangedButton: MouseButton.Left } args &&
            args.RoutedEvent == Mouse.MouseUpEvent)
        {
            ForgetPress();
        }
    }

    private static void OnClosedToggleUnloaded(object sender, RoutedEventArgs e) => ForgetPress();

    private static void OnClosedWindowDeactivated(object? sender, EventArgs e) => ForgetPress();

    private static void ForgetPress()
    {
        InputManager.Current.PostProcessInput -= OnPostProcessInput;
        if (_closedByPress != null) _closedByPress.Unloaded -= OnClosedToggleUnloaded;
        if (_closedInWindow != null) _closedInWindow.Deactivated -= OnClosedWindowDeactivated;
        _closedByPress = null;
        _closedInWindow = null;
    }
}
