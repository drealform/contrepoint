using System;
using System.Threading;
using System.Threading.Tasks;
using WonderBuild.Presentation.Abstractions;
using WonderBuild.Presentation.ViewModels.Components;

namespace WonderBuild.Brain.Godot.Adapters;

/// <summary>Shows the session manager as a modal overlay inside the Godot scene tree; completes when it closes.</summary>
public sealed class GodotSessionManagerDialogService : ISessionManagerDialogService
{
    private readonly IUiDispatcher _dispatcher;
    private Action<SessionManagerViewModel>? _openModalAction;

    public GodotSessionManagerDialogService(IUiDispatcher dispatcher)
    {
        _dispatcher = dispatcher ?? throw new ArgumentNullException(nameof(dispatcher));
    }

    public void RegisterModalHost(Action<SessionManagerViewModel> openModalAction)
    {
        _openModalAction = openModalAction ?? throw new ArgumentNullException(nameof(openModalAction));
    }

    public async Task ShowAsync(SessionManagerViewModel dialog, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(dialog);
        ct.ThrowIfCancellationRequested();

        var open = _openModalAction
            ?? throw new InvalidOperationException("No session manager host is registered in the Godot scene tree.");
        _dispatcher.Invoke(() => open(dialog));

        using var registration = ct.Register(() => _dispatcher.Invoke(dialog.NotifyClosed));
        await dialog.Closed;
    }
}
