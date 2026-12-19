using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using WonderBuild.Presentation.Abstractions;

namespace WonderBuild.Brain.Godot.Adapters;

/// <summary>
/// Platform confirmation service for Godot. Delegates to the root overlay's dialogs. A question with no dialog
/// registered to ask it throws: nobody was asked, so it has no answer.
/// </summary>
public sealed class GodotUserConfirmationService : IUserConfirmationService
{
    private readonly IUiDispatcher _dispatcher;
    private Func<string, string, CancellationToken, Task<bool>>? _dialogHandler;
    private Func<string, string, IReadOnlyList<string>, CancellationToken, Task<int>>? _choiceHandler;
    private Func<string, string, IReadOnlyList<string>, string, CancellationToken, Task<(int, bool)>>? _choiceWithCheckHandler;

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
        _choiceWithCheckHandler = null;
    }

    public void RegisterChoiceWithCheckHandler(Func<string, string, IReadOnlyList<string>, string, CancellationToken, Task<(int, bool)>> handler)
    {
        _choiceWithCheckHandler = handler ?? throw new ArgumentNullException(nameof(handler));
    }

    public async Task<bool> ConfirmAsync(string title, string message, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(title);
        ArgumentNullException.ThrowIfNull(message);

        // Never a silent yes: the callers ask before deleting or discarding.
        var handler = _dialogHandler
            ?? throw new InvalidOperationException($"No confirmation dialog is registered; cannot ask '{title}':\n{message}");

        Task<bool>? dialogTask = null;
        await _dispatcher.InvokeAsync(() =>
        {
            dialogTask = handler(title, message, ct);
        });

        return dialogTask != null && await dialogTask;
    }

    /// <summary>Like <see cref="ConfirmAsync"/> there is no headless answer: a choice without a dialog host throws.</summary>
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

    /// <summary>The choice with its checkbox; without a checkbox dialog registered, asked as a plain choice (never ticked).</summary>
    public async Task<(int Choice, bool Checked)> ChooseWithCheckAsync(
        string title, string message, IReadOnlyList<string> choices, string checkLabel, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(title);
        ArgumentNullException.ThrowIfNull(message);
        ArgumentNullException.ThrowIfNull(choices);
        ArgumentNullException.ThrowIfNull(checkLabel);
        if (choices.Count == 0) throw new ArgumentException("A choice dialog needs at least one choice.", nameof(choices));
        if (_choiceWithCheckHandler is not { } handler) return (await ChooseAsync(title, message, choices, ct), false);

        Task<(int, bool)>? dialogTask = null;
        await _dispatcher.InvokeAsync(() =>
        {
            dialogTask = handler(title, message, choices, checkLabel, ct);
        });

        return await (dialogTask ?? throw new InvalidOperationException("The choice dialog did not start."));
    }
}
