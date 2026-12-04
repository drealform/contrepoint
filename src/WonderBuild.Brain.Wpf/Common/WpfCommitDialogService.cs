using System;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Threading;
using WonderBuild.Brain.Wpf.Views;
using WonderBuild.Presentation.Abstractions;
using WonderBuild.Presentation.ViewModels.Components;

namespace WonderBuild.Brain.Wpf.Common;

/// <summary>Shows the commit dialog as a modal window over the main window.</summary>
public sealed class WpfCommitDialogService : ICommitDialogService
{
    public async Task<bool> ShowAsync(CommitDialogViewModel dialog, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(dialog);
        ct.ThrowIfCancellationRequested();

        var dispatcher = Application.Current?.Dispatcher;
        if (dispatcher == null || dispatcher.CheckAccess())
        {
            ShowModal(dialog, dispatcher, ct);
        }
        else
        {
            await dispatcher.InvokeAsync(() => ShowModal(dialog, dispatcher, ct));
        }

        return await dialog.Result;
    }

    private static void ShowModal(CommitDialogViewModel dialog, Dispatcher? dispatcher, CancellationToken ct)
    {
        if (ct.IsCancellationRequested)
        {
            dialog.NotifyClosed();
            return;
        }

        var window = new CommitDialogWindow(dialog) { Owner = Application.Current?.MainWindow };
        using var registration = ct.Register(() =>
        {
            if (dispatcher != null)
            {
                dispatcher.BeginInvoke(dialog.NotifyClosed);
            }
            else
            {
                dialog.NotifyClosed();
            }
        });
        window.ShowDialog();
    }
}
