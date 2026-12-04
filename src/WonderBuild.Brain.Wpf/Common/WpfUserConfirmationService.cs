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
        return _dispatcher.InvokeAsync(() =>
        {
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
        ct.ThrowIfCancellationRequested();

        return _dispatcher.InvokeAsync(() => ChoiceDialog.Prompt(ResolveOwner(), title, message, choices));
    }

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
