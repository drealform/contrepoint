using System;
using System.Windows;
using System.Windows.Interop;
using WonderBuild.Brain.Wpf.Interop;

namespace WonderBuild.Brain.Wpf.Common;

/// <summary>
/// For a dialog window with a fixed design size (Settings is 900×800): on a small screen, or at 1080p with 150% scaling,
/// that is taller than the work area and the Save and Cancel buttons sit under the taskbar. Set on the window: before it
/// shows it shrinks to the work area of its owner's monitor, and once placed it is moved inside it. Its content scrolls.
/// </summary>
public static class WorkAreaFit
{
    public static readonly DependencyProperty IsEnabledProperty = DependencyProperty.RegisterAttached(
        "IsEnabled", typeof(bool), typeof(WorkAreaFit), new PropertyMetadata(false, OnIsEnabledChanged));

    public static bool GetIsEnabled(DependencyObject element) => (bool)element.GetValue(IsEnabledProperty);

    public static void SetIsEnabled(DependencyObject element, bool value) => element.SetValue(IsEnabledProperty, value);

    private static void OnIsEnabledChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is not Window window) return;

        window.SourceInitialized -= OnSourceInitialized;
        window.Loaded -= OnLoaded;
        if (e.NewValue is true)
        {
            window.SourceInitialized += OnSourceInitialized;
            window.Loaded += OnLoaded;
        }
    }

    private static void OnSourceInitialized(object? sender, EventArgs e)
    {
        if (sender is not Window window || !TryGetWorkArea(window, out Rect work)) return;

        if (window.Height > work.Height) window.Height = Math.Max(window.MinHeight, work.Height);
        if (window.Width > work.Width) window.Width = Math.Max(window.MinWidth, work.Width);
    }

    // CenterOwner centres on the owner, which can put a tall dialog's bottom off the screen.
    private static void OnLoaded(object sender, RoutedEventArgs e)
    {
        if (sender is not Window window || window.WindowState != WindowState.Normal ||
            !TryGetWorkArea(window, out Rect work)) return;

        window.Left = Math.Max(work.Left, Math.Min(window.Left, work.Right - window.ActualWidth));
        window.Top = Math.Max(work.Top, Math.Min(window.Top, work.Bottom - window.ActualHeight));
    }

    // The owner's monitor (the dialog has no place of its own yet), in the dialog's device-independent units.
    private static bool TryGetWorkArea(Window window, out Rect work)
    {
        work = default;
        IntPtr handle = window.Owner is { } owner ? new WindowInteropHelper(owner).Handle : IntPtr.Zero;
        if (handle == IntPtr.Zero) handle = new WindowInteropHelper(window).Handle; // no owner, or one not yet shown
        if (handle == IntPtr.Zero || !MaximizedWorkArea.TryGetWorkArea(handle, out Rect pixels)) return false;

        if (PresentationSource.FromVisual(window)?.CompositionTarget is not { } target) return false;
        work = Rect.Transform(pixels, target.TransformFromDevice);
        return work.Width > 0 && work.Height > 0;
    }
}
