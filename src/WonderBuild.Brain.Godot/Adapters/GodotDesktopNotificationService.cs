using System;
using System.Diagnostics;
using System.Threading.Tasks;
using Godot;
using Serilog;
using WonderBuild.Presentation.Common.Abstractions;
using WonderBuild.Presentation.Common.Notifications;

namespace WonderBuild.Brain.Godot.Adapters;

/// <summary>
/// Shows a desktop notification when the Godot Brain is unfocused (Windows tray balloon, Linux notify-send, or macOS
/// osascript). A click on it brings the Brain forward on Windows only: the other two tools do not report clicks.
/// </summary>
public sealed class GodotDesktopNotificationService : IDesktopNotificationService, IDisposable
{
    private readonly Func<Window?> _windowProvider;
    private readonly WindowsTrayBalloonNotifier _windowsNotifier;

    public GodotDesktopNotificationService(Func<Window?> windowProvider, Action onClicked)
    {
        _windowProvider = windowProvider ?? throw new ArgumentNullException(nameof(windowProvider));
        _windowsNotifier = new WindowsTrayBalloonNotifier(
            onClicked, ex => Log.Debug(ex, "[DesktopNotification] The Windows notification failed."));
    }

    public void NotifyIfUnfocused(string title, string message)
    {
        Callable.From(() =>
        {
            try
            {
                if (DisplayServer.WindowIsFocused()) return;

                if (OperatingSystem.IsWindows())
                {
                    var window = _windowProvider();
                    if (window == null || !GodotObject.IsInstanceValid(window)) return;

                    var hwnd = (IntPtr)DisplayServer.WindowGetNativeHandle(DisplayServer.HandleType.WindowHandle, window.GetWindowId());
                    if (hwnd == IntPtr.Zero) return;

                    var icon = WindowsTrayBalloonNotifier.ResolveWindowIcon(hwnd);
                    _ = Task.Run(() => _windowsNotifier.Show(icon, title, message));
                }
                else if (OperatingSystem.IsLinux())
                {
                    var info = new ProcessStartInfo("notify-send")
                    {
                        UseShellExecute = false,
                        CreateNoWindow = true
                    };
                    info.ArgumentList.Add("--app-name=Contrepoint");
                    info.ArgumentList.Add("--"); // a title or message that starts with "-" is no option
                    info.ArgumentList.Add(title);
                    info.ArgumentList.Add(message);
                    using var _ = Process.Start(info);
                }
                else if (OperatingSystem.IsMacOS())
                {
                    var info = new ProcessStartInfo("/usr/bin/osascript")
                    {
                        UseShellExecute = false,
                        CreateNoWindow = true
                    };
                    info.ArgumentList.Add("-e");
                    info.ArgumentList.Add("on run {t, m}");
                    info.ArgumentList.Add("-e");
                    info.ArgumentList.Add("display notification m with title t");
                    info.ArgumentList.Add("-e");
                    info.ArgumentList.Add("end run");
                    info.ArgumentList.Add("--");
                    info.ArgumentList.Add(title);
                    info.ArgumentList.Add(message);
                    using var _ = Process.Start(info);
                }
            }
            catch (Exception ex)
            {
                Log.Debug(ex, "[DesktopNotification] Failed to show desktop notification.");
            }
        }).CallDeferred();
    }

    public void Dispose() => _windowsNotifier.Dispose();
}
