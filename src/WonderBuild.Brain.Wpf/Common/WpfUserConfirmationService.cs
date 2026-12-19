using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using WonderBuild.Brain.Wpf.Views;
using WonderBuild.Presentation.Abstractions;

namespace WonderBuild.Brain.Wpf.Common;

public sealed class WpfUserConfirmationService : IUserConfirmationService
{
    private readonly IUiDispatcher _dispatcher;

    public WpfUserConfirmationService(IUiDispatcher dispatcher)
    {
        _dispatcher = dispatcher ?? throw new ArgumentNullException(nameof(dispatcher));
    }

    public Task<bool> ConfirmAsync(string title, string message, CancellationToken ct = default)
    {
        if (IsClosing) return Task.FromResult(false);
        return _dispatcher.InvokeAsync(() =>
        {
            if (IsClosing) return false;
            var owner = ResolveOwner();
            var result = owner != null
                ? MessageBox.Show(owner, message, title, MessageBoxButton.YesNo, MessageBoxImage.Warning)
                : MessageBox.Show(message, title, MessageBoxButton.YesNo, MessageBoxImage.Warning);

            return result == MessageBoxResult.Yes;
        });
    }

    public Task<int> ChooseAsync(string title, string message, IReadOnlyList<string> choices, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(title);
        ArgumentNullException.ThrowIfNull(message);
        ArgumentNullException.ThrowIfNull(choices);
        if (choices.Count == 0) throw new ArgumentException("A choice dialog needs at least one choice.", nameof(choices));
        ct.ThrowIfCancellationRequested();
        // The safe way out, as closing the dialog gives (the last choice); checked again inside, since the app can start
        // closing while the call is on its way to the UI thread.
        if (IsClosing) return Task.FromResult(choices.Count - 1);

        return _dispatcher.InvokeAsync(() => IsClosing ? choices.Count - 1 : ChoiceDialog.Prompt(ResolveOwner(), title, message, choices));
    }

    public Task<(int Choice, bool Checked)> ChooseWithCheckAsync(
        string title, string message, IReadOnlyList<string> choices, string checkLabel, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(title);
        ArgumentNullException.ThrowIfNull(message);
        ArgumentNullException.ThrowIfNull(choices);
        if (choices.Count == 0) throw new ArgumentException("A choice dialog needs at least one choice.", nameof(choices));
        ct.ThrowIfCancellationRequested();
        if (IsClosing) return Task.FromResult((choices.Count - 1, false));

        return _dispatcher.InvokeAsync(() => IsClosing
            ? (choices.Count - 1, false)
            : ChoiceDialog.PromptWithCheck(ResolveOwner(), title, message, choices, checkLabel));
    }

    /// <summary>
    /// The app is closing: no dialog can be shown, and asking from a pool thread then threw on Application.Windows
    /// (1.0.3 item 3). Answers no, or the last choice, as a closed dialog does. (Before, the throw made the answer the
    /// default: the first choice.)
    /// </summary>
    private static bool IsClosing =>
        WpfUiDispatcher.IsShuttingDown || Application.Current?.Dispatcher is not { } d || d.HasShutdownStarted;

    /// <summary>
    /// The window a dialog belongs to: the active one (e.g. Settings, so the dialog is not hidden behind it), else the
    /// main window. Null before the main window is shown (startup), or when the main window is a closed startup dialog.
    /// </summary>
    private static Window? ResolveOwner()
    {
        var app = Application.Current;
        if (app == null) return null;

        var active = app.Windows.OfType<Window>().FirstOrDefault(w => w.IsActive && w.IsVisible);
        if (active != null) return active;

        var main = app.MainWindow;
        return main is { IsVisible: true } ? main : null;
    }
}
