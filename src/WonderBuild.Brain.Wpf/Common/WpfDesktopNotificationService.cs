using System;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Interop;
using WonderBuild.Presentation.Common.Abstractions;
using WonderBuild.Presentation.Common.Notifications;

namespace WonderBuild.Brain.Wpf.Common;

/// <summary>Shows a Windows toast/balloon notification when the WPF Brain is unfocused; a click on it brings the Brain forward.</summary>
public sealed class WpfDesktopNotificationService : IDesktopNotificationService, IDisposable
{
    private readonly WindowsTrayBalloonNotifier _notifier;

    public WpfDesktopNotificationService(Action onClicked)
    {
        _notifier = new WindowsTrayBalloonNotifier(
            onClicked, ex => Serilog.Log.Debug(ex, "[DesktopNotification] The Windows notification failed."));
    }

    public void NotifyIfUnfocused(string title, string message)
    {
        var dispatcher = Application.Current?.Dispatcher;
        if (dispatcher == null) return;

        dispatcher.BeginInvoke(() =>
        {
            try
            {
                var window = Application.Current?.MainWindow;
                if (window == null || window.IsActive) return;

                var hwnd = new WindowInteropHelper(window).Handle;
                if (hwnd == IntPtr.Zero) return;

                var icon = WindowsTrayBalloonNotifier.ResolveWindowIcon(hwnd);
                _ = Task.Run(() => _notifier.Show(icon, title, message));
            }
            catch (Exception ex)
            {
                Serilog.Log.Debug(ex, "[DesktopNotification] Failed to dispatch Windows notification.");
            }
        });
    }

    public void Dispose() => _notifier.Dispose();
}
