using System;
using System.Threading.Tasks;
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
    private OpenDialog? _open;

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
        _open?.Finish(null);
    }

    public Task<bool?> ShowDialogAsync(string? startTab = null)
    {
        var vm = _viewModelFactory();
        vm.StartTab = startTab;
        if (_openModalAction is not { } open) return Task.FromResult<bool?>(null);

        // INVARIANT: every task handed out here completes. The modal shows one view model, and opening it again (or
        // losing the host) detaches the shown one without a close request; its task is answered "not saved" here,
        // or the command awaiting it would run forever and the Settings button stay disabled.
        _open?.Finish(null);

        var dialog = new OpenDialog(vm, finished => { if (ReferenceEquals(_open, finished)) _open = null; });
        _open = dialog;
        try
        {
            open(vm);
        }
        catch
        {
            dialog.Finish(null);
            throw;
        }

        return dialog.Closed;
    }

    /// <summary>
    /// The Settings shown now. The overlay does not block, so its answer is the view model's own close request (true
    /// after a Save), or null when it was replaced or its host went away.
    /// </summary>
    private sealed class OpenDialog
    {
        private readonly SettingsViewModel _viewModel;
        private readonly Action<OpenDialog> _onFinished;
        private readonly TaskCompletionSource<bool?> _closed = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public OpenDialog(SettingsViewModel viewModel, Action<OpenDialog> onFinished)
        {
            _viewModel = viewModel;
            _onFinished = onFinished;
            _viewModel.RequestClose += Finish;
        }

        public Task<bool?> Closed => _closed.Task;

        public void Finish(bool? saved)
        {
            _viewModel.RequestClose -= Finish;
            _onFinished(this);
            _closed.TrySetResult(saved);
        }
    }
}
