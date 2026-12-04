using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using WonderBuild.Presentation.Abstractions;

namespace WonderBuild.Brain.Godot.Adapters;

/// <summary>
/// Platform confirmation service for Godot 4.7. Delegates to the active root overlay modal when mounted,
/// with a safe headless fallback for automated tests.
/// </summary>
public sealed class GodotUserConfirmationService : IUserConfirmationService
{
    private readonly IUiDispatcher _dispatcher;
    private Func<string, string, CancellationToken, Task<bool>>? _dialogHandler;
    private Func<string, string, IReadOnlyList<string>, CancellationToken, Task<int>>? _choiceHandler;

    public GodotUserConfirmationService(IUiDispatcher dispatcher)
    {
        _dispatcher = dispatcher ?? throw new ArgumentNullException(nameof(dispatcher));
    }

    public void RegisterDialogHandler(Func<string, string, CancellationToken, Task<bool>> handler)
    {
        _dialogHandler = handler ?? throw new ArgumentNullException(nameof(handler));
    }

    public void UnregisterDialogHandler()
    {
        _dialogHandler = null;
    }

    public void RegisterChoiceHandler(Func<string, string, IReadOnlyList<string>, CancellationToken, Task<int>> handler)
    {
        _choiceHandler = handler ?? throw new ArgumentNullException(nameof(handler));
    }

    public void UnregisterChoiceHandler()
    {
        _choiceHandler = null;
    }

    public async Task<bool> ConfirmAsync(string title, string message, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(title);
        ArgumentNullException.ThrowIfNull(message);

        var handler = _dialogHandler;
        if (handler == null)
        {
            return true;
        }

        Task<bool>? dialogTask = null;
        await _dispatcher.InvokeAsync(() =>
        {
            dialogTask = handler(title, message, ct);
        });

        return dialogTask != null && await dialogTask;
    }

    /// <summary>Unlike <see cref="ConfirmAsync"/> there is no headless answer: a choice without a dialog host throws.</summary>
    public async Task<int> ChooseAsync(string title, string message, IReadOnlyList<string> choices, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(title);
        ArgumentNullException.ThrowIfNull(message);
        ArgumentNullException.ThrowIfNull(choices);
        if (choices.Count == 0) throw new ArgumentException("A choice dialog needs at least one choice.", nameof(choices));

        var handler = _choiceHandler
            ?? throw new InvalidOperationException($"No choice dialog is registered; cannot ask '{title}':\n{message}");

        Task<int>? dialogTask = null;
        await _dispatcher.InvokeAsync(() =>
        {
            dialogTask = handler(title, message, choices, ct);
        });

        return await (dialogTask ?? throw new InvalidOperationException("The choice dialog did not start."));
    }
}
