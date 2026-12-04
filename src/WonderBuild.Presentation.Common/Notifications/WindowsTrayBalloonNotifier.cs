using System.Runtime.InteropServices;

namespace WonderBuild.Presentation.Common.Notifications;

/// <summary>
/// Shows native Windows 10/11 toast notifications via Win32 <c>Shell_NotifyIconW</c> balloon tips without requiring
/// MSIX packaging, and removes the temporary tray icon once the notification times out.
/// </summary>
public sealed class WindowsTrayBalloonNotifier : IDisposable
{
    private const uint NimAdd = 0x00000000;
    private const uint NimModify = 0x00000001;
    private const uint NimDelete = 0x00000002;
    private const uint NifIcon = 0x00000002;
    private const uint NifTip = 0x00000004;
    private const uint NifInfo = 0x00000010;
    private const uint NiifInfo = 0x00000001;
    private const uint NiifNoSound = 0x00000010;
    private const uint WmGetIcon = 0x007F;
    private const uint IconSmall = 0;
    private const uint IconBig = 1;
    private const uint TrayIconId = 0x5742;
    private static readonly IntPtr IdiApplication = new(32512);
    private static readonly TimeSpan AutoCleanupDelay = TimeSpan.FromSeconds(12);

    private readonly Action<Exception>? _onError;
    private readonly object _lock = new();
    private Timer? _cleanupTimer;
    private IntPtr _activeHwnd;
    private bool _iconAdded;
    private bool _disposed;

    public WindowsTrayBalloonNotifier(Action<Exception>? onError = null)
    {
        _onError = onError;
    }

    public static IntPtr ResolveWindowIcon(IntPtr hwnd)
    {
        if (!OperatingSystem.IsWindows() || hwnd == IntPtr.Zero) return IntPtr.Zero;

        try
        {
            IntPtr icon = SendMessage(hwnd, WmGetIcon, new IntPtr(IconSmall), IntPtr.Zero);
            if (icon == IntPtr.Zero)
            {
                icon = SendMessage(hwnd, WmGetIcon, new IntPtr(IconBig), IntPtr.Zero);
            }
            if (icon == IntPtr.Zero)
            {
                icon = LoadIcon(IntPtr.Zero, IdiApplication);
            }
            return icon;
        }
        catch
        {
            return IntPtr.Zero;
        }
    }

    public void Show(IntPtr hwnd, IntPtr iconHandle, string title, string message)
    {
        if (!OperatingSystem.IsWindows() || hwnd == IntPtr.Zero) return;

        string safeTitle = Truncate(title, 63);
        string safeMessage = Truncate(message, 255);

        lock (_lock)
        {
            if (_disposed) return;

            try
            {
                if (_iconAdded && _activeHwnd != hwnd)
                {
                    RemoveIconLocked();
                }

                var data = new NotifyIconData
                {
                    cbSize = Marshal.SizeOf<NotifyIconData>(),
                    hWnd = hwnd,
                    uID = TrayIconId,
                    uFlags = NifIcon | NifTip | NifInfo,
                    hIcon = iconHandle,
                    szTip = "Contrepoint",
                    szInfo = safeMessage,
                    szInfoTitle = safeTitle,
                    dwInfoFlags = NiifInfo | NiifNoSound,
                };

                bool shown = _iconAdded
                    ? Shell_NotifyIcon(NimModify, ref data)
                    : Shell_NotifyIcon(NimAdd, ref data) || Shell_NotifyIcon(NimModify, ref data);

                if (shown)
                {
                    _iconAdded = true;
                    _activeHwnd = hwnd;
                    _cleanupTimer?.Dispose();
                    _cleanupTimer = new Timer(_ => RemoveIcon(), null, AutoCleanupDelay, Timeout.InfiniteTimeSpan);
                }
            }
            catch (Exception ex)
            {
                _onError?.Invoke(ex);
            }
        }
    }

    public void Dispose()
    {
        lock (_lock)
        {
            if (_disposed) return;
            _disposed = true;
            _cleanupTimer?.Dispose();
            _cleanupTimer = null;
            RemoveIconLocked();
        }
    }

    private void RemoveIcon()
    {
        lock (_lock)
        {
            RemoveIconLocked();
        }
    }

    private void RemoveIconLocked()
    {
        if (!OperatingSystem.IsWindows() || !_iconAdded || _activeHwnd == IntPtr.Zero) return;

        try
        {
            var data = new NotifyIconData
            {
                cbSize = Marshal.SizeOf<NotifyIconData>(),
                hWnd = _activeHwnd,
                uID = TrayIconId,
            };
            Shell_NotifyIcon(NimDelete, ref data);
        }
        catch (Exception ex)
        {
            _onError?.Invoke(ex);
        }
        finally
        {
            _iconAdded = false;
            _activeHwnd = IntPtr.Zero;
        }
    }

    private static string Truncate(string? value, int maxLength)
    {
        if (string.IsNullOrEmpty(value)) return string.Empty;
        return value.Length <= maxLength ? value : value[..(maxLength - 1)] + "…";
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct NotifyIconData
    {
        public int cbSize;
        public IntPtr hWnd;
        public uint uID;
        public uint uFlags;
        public uint uCallbackMessage;
        public IntPtr hIcon;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)]
        public string szTip;
        public uint dwState;
        public uint dwStateMask;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 256)]
        public string szInfo;
        public uint uTimeoutOrVersion;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 64)]
        public string szInfoTitle;
        public uint dwInfoFlags;
        public Guid guidItem;
        public IntPtr hBalloonIcon;
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode, EntryPoint = "Shell_NotifyIconW")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool Shell_NotifyIcon(uint dwMessage, ref NotifyIconData lpData);

    [DllImport("user32.dll", CharSet = CharSet.Auto)]
    private static extern IntPtr SendMessage(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam);

    [DllImport("user32.dll", CharSet = CharSet.Unicode, EntryPoint = "LoadIconW")]
    private static extern IntPtr LoadIcon(IntPtr hInstance, IntPtr lpIconName);
}
