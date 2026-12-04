using System;
using System.Collections.Generic;
using WonderBuild.Core.Llm;
using WonderBuild.Presentation.Abstractions;
using WonderBuild.Presentation.ViewModels;

namespace WonderBuild.Brain.Godot.Adapters;

/// <summary>
/// Opens the Model Benchmark modal overlay inside the Godot scene tree.
/// </summary>
public sealed class GodotBenchmarkDialogService : IBenchmarkDialogService
{
    private readonly Func<ModelBenchmarkViewModel> _viewModelFactory;
    private Action<ModelBenchmarkViewModel>? _openModalAction;

    public GodotBenchmarkDialogService(Func<ModelBenchmarkViewModel> viewModelFactory)
    {
        _viewModelFactory = viewModelFactory ?? throw new ArgumentNullException(nameof(viewModelFactory));
    }

    public void RegisterModalHost(Action<ModelBenchmarkViewModel> openModalAction)
    {
        _openModalAction = openModalAction ?? throw new ArgumentNullException(nameof(openModalAction));
    }

    public void UnregisterModalHost()
    {
        _openModalAction = null;
    }

    public void ShowDialog(string? initialProfileName = null, IReadOnlyList<ModelProviderConfig>? draftProfiles = null)
    {
        var vm = _viewModelFactory();
        vm.Initialize(initialProfileName, draftProfiles);
        _openModalAction?.Invoke(vm);
    }
}
