using System;
using System.Windows;
using WonderBuild.Presentation.Abstractions;
using WonderBuild.Presentation.ViewModels;

namespace WonderBuild.Brain.Wpf.Common;

public sealed class WpfSettingsDialogService : ISettingsDialogService
{
    private readonly Func<SettingsViewModel> _viewModelFactory;

    public WpfSettingsDialogService(Func<SettingsViewModel> viewModelFactory)
    {
        _viewModelFactory = viewModelFactory ?? throw new ArgumentNullException(nameof(viewModelFactory));
    }

    public bool? ShowDialog()
    {
        var viewModel = _viewModelFactory();
        var window = new SettingsWindow(viewModel)
        {
            Owner = Application.Current?.MainWindow
        };

        return window.ShowDialog();
    }
}