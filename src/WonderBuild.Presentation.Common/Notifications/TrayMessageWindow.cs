using System.ComponentModel;
using System.Runtime.InteropServices;

namespace WonderBuild.Presentation.Common.Notifications;

/// <summary>
/// The hidden window Windows reports to when the user clicks a notification. It runs on a thread of its own, so it needs
/// nothing from the message loop of the app's window (WPF's or Godot's).
/// </summary>
internal sealed class TrayMessageWindow : IDisposable
{
    /// <summary>The message the tray icon is registered with (WM_APP + 1); its lParam says what happened.</summary>
    public const uint CallbackMessage = 0x8001;

    /// <summary>NIN_BALLOONUSERCLICK: the user clicked the notification itself, not its close button.</summary>
    public const int NotificationClicked = 0x0405;

    private const uint WmDestroy = 0x0002;
    private const uint WmClose = 0x0010;
    private static readonly IntPtr HwndMessage = new(-3);

    private readonly Action _onClicked;
    private readonly Action<Exception>? _onError;
    private readonly WindowProc _windowProc; // INVARIANT: held here while the window lives; Windows calls it by address.
    private readonly ManualResetEventSlim _created = new();

    public TrayMessageWindow(Action onClicked, Action<Exception>? onError = null)
    {
        _onClicked = onClicked ?? throw new ArgumentNullException(nameof(onClicked));
        _onError = onError;
        _windowProc = OnMessage;
        new Thread(Run) { IsBackground = true, Name = "TrayNotifications" }.Start();
        _created.Wait();
    }

    /// <summary>Zero when the window could not be created.</summary>
    public IntPtr Handle { get; private set; }

    public void Dispose()
    {
        if (Handle != IntPtr.Zero) PostMessage(Handle, WmClose, IntPtr.Zero, IntPtr.Zero);
    }

    private void Run()
    {
        string className = $"ContrepointTray-{Guid.NewGuid():N}";
        IntPtr module = GetModuleHandle(null);
        try
        {
            var windowClass = new WindowClass
            {
                cbSize = (uint)Marshal.SizeOf<WindowClass>(),
                lpfnWndProc = Marshal.GetFunctionPointerForDelegate(_windowProc),
                hInstance = module,
                lpszClassName = className,
            };
            if (RegisterClassEx(ref windowClass) == 0) throw new Win32Exception();
            Handle = CreateWindowEx(0, className, null, 0, 0, 0, 0, 0, HwndMessage, IntPtr.Zero, module, IntPtr.Zero);
            if (Handle == IntPtr.Zero) throw new Win32Exception();
        }
        catch (Exception ex)
        {
            _onError?.Invoke(ex);
            return;
        }
        finally
        {
            _created.Set();
        }

        while (GetMessage(out var message, IntPtr.Zero, 0, 0) > 0) DispatchMessage(ref message);
        UnregisterClass(className, module);
        GC.KeepAlive(this); // and with it _windowProc, which the last messages still call
    }

    private IntPtr OnMessage(IntPtr window, uint message, IntPtr wParam, IntPtr lParam)
    {
        switch (message)
        {
            case CallbackMessage:
                if (lParam.ToInt64() == NotificationClicked) RaiseClicked();
                return IntPtr.Zero;
            case WmDestroy:
                PostQuitMessage(0);
                return IntPtr.Zero;
            default:
                return DefWindowProc(window, message, wParam, lParam);
        }
    }

    // INVARIANT: never throws. An exception that leaves a window procedure ends the process.
    private void RaiseClicked()
    {
        try
        {
            _onClicked();
        }
        catch (Exception ex)
        {
            _onError?.Invoke(ex);
        }
    }

    private delegate IntPtr WindowProc(IntPtr window, uint message, IntPtr wParam, IntPtr lParam);

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct WindowClass
    {
        public uint cbSize;
        public uint style;
        public IntPtr lpfnWndProc;
        public int cbClsExtra;
        public int cbWndExtra;
        public IntPtr hInstance;
        public IntPtr hIcon;
        public IntPtr hCursor;
        public IntPtr hbrBackground;
        public string? lpszMenuName;
        public string lpszClassName;
        public IntPtr hIconSm;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct WindowMessage
    {
        public IntPtr hwnd;
        public uint message;
        public IntPtr wParam;
        public IntPtr lParam;
        public uint time;
        public int x;
        public int y;
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, EntryPoint = "GetModuleHandleW")]
    private static extern IntPtr GetModuleHandle(string? moduleName);

    [DllImport("user32.dll", CharSet = CharSet.Unicode, EntryPoint = "RegisterClassExW", SetLastError = true)]
    private static extern ushort RegisterClassEx(ref WindowClass windowClass);

    [DllImport("user32.dll", CharSet = CharSet.Unicode, EntryPoint = "UnregisterClassW")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool UnregisterClass(string className, IntPtr instance);

    [DllImport("user32.dll", CharSet = CharSet.Unicode, EntryPoint = "CreateWindowExW", SetLastError = true)]
    private static extern IntPtr CreateWindowEx(
        uint exStyle, string className, string? windowName, uint style, int x, int y, int width, int height,
        IntPtr parent, IntPtr menu, IntPtr instance, IntPtr param);

    [DllImport("user32.dll", EntryPoint = "DefWindowProcW")]
    private static extern IntPtr DefWindowProc(IntPtr window, uint message, IntPtr wParam, IntPtr lParam);

    [DllImport("user32.dll", EntryPoint = "GetMessageW")]
    private static extern int GetMessage(out WindowMessage message, IntPtr window, uint filterMin, uint filterMax);

    [DllImport("user32.dll", EntryPoint = "DispatchMessageW")]
    private static extern IntPtr DispatchMessage(ref WindowMessage message);

    [DllImport("user32.dll", EntryPoint = "PostMessageW")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool PostMessage(IntPtr window, uint message, IntPtr wParam, IntPtr lParam);

    [DllImport("user32.dll")]
    private static extern void PostQuitMessage(int exitCode);
}
