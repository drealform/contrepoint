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

    public System.Threading.Tasks.Task<bool?> ShowDialogAsync(string? startTab = null)
    {
        var viewModel = _viewModelFactory();
        viewModel.StartTab = startTab;
        var window = new SettingsWindow(viewModel)
        {
            Owner = Application.Current?.MainWindow
        };

        return System.Threading.Tasks.Task.FromResult(window.ShowDialog());
    }
}