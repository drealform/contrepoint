using System;
using System.Linq;
using System.Windows;
using System.Windows.Controls;

namespace WonderBuild.Brain.Wpf.Views;

public partial class FocusSpotlightHeaderView : UserControl
{
    /// <summary>True while a window of this app is the foreground window; lights the header candle.</summary>
    public static readonly DependencyProperty IsAppFocusedProperty = DependencyProperty.Register(
        nameof(IsAppFocused), typeof(bool), typeof(FocusSpotlightHeaderView), new PropertyMetadata(false));

    public FocusSpotlightHeaderView()
    {
        InitializeComponent();
        Loaded += OnLoaded;
        Unloaded += OnUnloaded;
    }

    public bool IsAppFocused
    {
        get => (bool)GetValue(IsAppFocusedProperty);
        set => SetValue(IsAppFocusedProperty, value);
    }

    // Application events outlive this view, so subscribe only while it is loaded.
    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        Application? app = Application.Current;
        if (app == null) return;
        app.Activated -= OnAppActivated;
        app.Deactivated -= OnAppDeactivated;
        app.Activated += OnAppActivated;
        app.Deactivated += OnAppDeactivated;
        IsAppFocused = app.Windows.OfType<Window>().Any(w => w.IsActive);
    }

    private void OnUnloaded(object sender, RoutedEventArgs e)
    {
        Application? app = Application.Current;
        if (app == null) return;
        app.Activated -= OnAppActivated;
        app.Deactivated -= OnAppDeactivated;
    }

    private void OnAppActivated(object? sender, EventArgs e) => IsAppFocused = true;

    private void OnAppDeactivated(object? sender, EventArgs e) => IsAppFocused = false;
}
