using System;
using WonderBuild.Presentation.Abstractions;
using WonderBuild.Presentation.ViewModels;

namespace WonderBuild.Brain.Godot.Adapters;

/// <summary>
/// Opens the gamified Settings modal overlay inside the Godot 4.7 scene tree.
/// </summary>
public sealed class GodotSettingsDialogService : ISettingsDialogService
{
    private readonly Func<SettingsViewModel> _viewModelFactory;
    private Action<SettingsViewModel>? _openModalAction;

    public GodotSettingsDialogService(Func<SettingsViewModel> viewModelFactory)
    {
        _viewModelFactory = viewModelFactory ?? throw new ArgumentNullException(nameof(viewModelFactory));
    }

    public void RegisterModalHost(Action<SettingsViewModel> openModalAction)
    {
        _openModalAction = openModalAction ?? throw new ArgumentNullException(nameof(openModalAction));
    }

    public void UnregisterModalHost()
    {
        _openModalAction = null;
    }

    public bool? ShowDialog(string? startTab = null)
    {
        var vm = _viewModelFactory();
        vm.StartTab = startTab;
        _openModalAction?.Invoke(vm);
        return true;
    }
}
