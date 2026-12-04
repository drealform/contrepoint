using System;
using System.Threading;
using System.Threading.Tasks;
using WonderBuild.Presentation.Abstractions;
using WonderBuild.Presentation.ViewModels.Components;

namespace WonderBuild.Brain.Godot.Adapters;

/// <summary>
/// Shows the commit dialog as a modal overlay inside the Godot scene tree; the result is the dialog's own
/// <see cref="CommitDialogViewModel.Result"/> (Commit, Cancel, or closed without a button).
/// </summary>
public sealed class GodotCommitDialogService : ICommitDialogService
{
    private readonly IUiDispatcher _dispatcher;
    private Action<CommitDialogViewModel>? _openModalAction;

    public GodotCommitDialogService(IUiDispatcher dispatcher)
    {
        _dispatcher = dispatcher ?? throw new ArgumentNullException(nameof(dispatcher));
    }

    public void RegisterModalHost(Action<CommitDialogViewModel> openModalAction)
    {
        _openModalAction = openModalAction ?? throw new ArgumentNullException(nameof(openModalAction));
    }

    public void UnregisterModalHost()
    {
        _openModalAction = null;
    }

    public async Task<bool> ShowAsync(CommitDialogViewModel dialog, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(dialog);
        ct.ThrowIfCancellationRequested();

        var open = _openModalAction
            ?? throw new InvalidOperationException("No commit dialog host is registered in the Godot scene tree.");
        _dispatcher.Invoke(() => open(dialog));

        using var registration = ct.Register(() => _dispatcher.Invoke(dialog.NotifyClosed));
        return await dialog.Result;
    }
}
