using System;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using WonderBuild.Brain.Wpf.Views;
using WonderBuild.Presentation.Abstractions;
using WonderBuild.Presentation.ViewModels.Components;

namespace WonderBuild.Brain.Wpf.Common;

/// <summary>Shows the session manager as a modal window over the main window.</summary>
public sealed class WpfSessionManagerDialogService : ISessionManagerDialogService
{
    public async Task ShowAsync(SessionManagerViewModel dialog, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(dialog);
        ct.ThrowIfCancellationRequested();

        var dispatcher = Application.Current?.Dispatcher
            ?? throw new InvalidOperationException("The session manager needs a running WPF application.");
        await dispatcher.InvokeAsync(() =>
        {
            using var registration = ct.Register(() => dispatcher.BeginInvoke(dialog.NotifyClosed));
            new SessionManagerWindow(dialog) { Owner = Application.Current?.MainWindow }.ShowDialog();
        });

        await dialog.Closed;
    }
}
