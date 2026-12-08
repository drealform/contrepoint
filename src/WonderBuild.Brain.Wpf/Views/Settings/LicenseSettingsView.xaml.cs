using System;
using System.Windows;
using System.Windows.Controls;
using WonderBuild.Presentation.ViewModels.Settings;

namespace WonderBuild.Brain.Wpf.Views.Settings;

/// <summary>
/// Settings › Licence. A key copied to the clipboard is picked up when the tab is shown or its window gets focus; the
/// view model takes only text shaped like a Contrepoint key.
/// </summary>
public partial class LicenseSettingsView : UserControl
{
    private Window? _window;

    public LicenseSettingsView()
    {
        InitializeComponent();
        IsVisibleChanged += (_, _) => PickUp();
        Loaded += (_, _) =>
        {
            _window = Window.GetWindow(this);
            if (_window != null) _window.Activated += OnWindowActivated;
        };
        Unloaded += (_, _) =>
        {
            if (_window != null) _window.Activated -= OnWindowActivated;
            _window = null;
        };
    }

    private void OnWindowActivated(object? sender, EventArgs e) => PickUp();

    private void PickUp()
    {
        if (IsVisible && DataContext is LicenseSettingsSectionViewModel vm) _ = vm.PickUpCopiedKeyAsync();
    }
}
