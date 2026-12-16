using System;
using System.Runtime.InteropServices;
using Serilog;

namespace WonderBuild.Brain.Godot.Adapters;

/// <summary>
/// Gives the borderless Godot window the frame Windows draws for the WPF Brain (WindowChrome with a glass frame):
/// native resizable/snappable window styles with the OS title bar removed via <c>WM_NCCALCSIZE</c>, plus a drop
/// shadow, thin system border and, on Windows 11, rounded corners.
/// </summary>
internal static class WindowsWindowFrame
{
    private const int GwlStyle = -16;
    private const uint WsPopup = 0x8000_0000u;
    private const uint WsCaption = 0x00C0_0000u;
    private const uint WsSysMenu = 0x0008_0000u;
    private const uint WsThickFrame = 0x0004_0000u;
    private const uint WsMinimizeBox = 0x0002_0000u;
    private const uint WsMaximizeBox = 0x0001_0000u;
    private const uint SnapWindowStyles = WsCaption | WsSysMenu | WsThickFrame | WsMinimizeBox | WsMaximizeBox;

    private const uint WmStyleChanging = 0x007C;
    private const uint WmNcDestroy = 0x0082;
    private const uint WmNcCalcSize = 0x0083;
    private const uint WmNcHitTest = 0x0084;
    private const uint WmNcActivate = 0x0086;

    private const int HtClient = 1;
    private const int HtTop = 12;
    private const int HtTopLeft = 13;
    private const int HtTopRight = 14;

    private const int SmCxSizeFrame = 32;
    private const int SmCySizeFrame = 33;
    private const int SmCxPaddedBorder = 92;

    private const uint SwpNoSize = 0x0001;
    private const uint SwpNoMove = 0x0002;
    private const uint SwpNoZOrder = 0x0004;
    private const uint SwpNoActivate = 0x0010;
    private const uint SwpFrameChanged = 0x0020;

    private const int DwmwaNcRenderingPolicy = 2;
    private const int DwmncrpEnabled = 2;
    private const int DwmwaWindowCornerPreference = 33; // Windows 11 and later; ignored before
    private const int DwmwcpRound = 2;
    private const int ShowMaximized = 3;
    private const int ShowRestored = 9;

    private static readonly nuint SubclassId = 0x5742_4652;
    private static readonly SubclassProc _subclassProc = WindowSubclassProc;

    private delegate IntPtr SubclassProc(
        IntPtr hwnd,
        uint msg,
        IntPtr wParam,
        IntPtr lParam,
        nuint uIdSubclass,
        nuint dwRefData);

    [StructLayout(LayoutKind.Sequential)]
    private struct Margins
    {
        public int Left, Right, Top, Bottom;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Rect
    {
        public int Left, Top, Right, Bottom;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct StyleStruct
    {
        public uint StyleOld, StyleNew;
    }

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attribute, ref int value, int size);

    [DllImport("dwmapi.dll")]
    private static extern int DwmExtendFrameIntoClientArea(IntPtr hwnd, ref Margins margins);

    [DllImport("comctl32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetWindowSubclass(IntPtr hwnd, SubclassProc pfnSubclass, nuint uIdSubclass, nuint dwRefData);

    [DllImport("comctl32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool RemoveWindowSubclass(IntPtr hwnd, SubclassProc pfnSubclass, nuint uIdSubclass);

    [DllImport("comctl32.dll")]
    private static extern IntPtr DefSubclassProc(IntPtr hwnd, uint uMsg, IntPtr wParam, IntPtr lParam);

    [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW", SetLastError = true)]
    private static extern IntPtr GetWindowLongPtr64(IntPtr hwnd, int nIndex);

    [DllImport("user32.dll", EntryPoint = "GetWindowLongW", SetLastError = true)]
    private static extern int GetWindowLong32(IntPtr hwnd, int nIndex);

    [DllImport("user32.dll", EntryPoint = "SetWindowLongPtrW", SetLastError = true)]
    private static extern IntPtr SetWindowLongPtr64(IntPtr hwnd, int nIndex, IntPtr dwNewLong);

    [DllImport("user32.dll", EntryPoint = "SetWindowLongW", SetLastError = true)]
    private static extern int SetWindowLong32(IntPtr hwnd, int nIndex, int dwNewLong);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetWindowPos(IntPtr hwnd, IntPtr hwndInsertAfter, int x, int y, int cx, int cy, uint flags);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetWindowRect(IntPtr hwnd, out Rect lpRect);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool IsZoomed(IntPtr hwnd);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool IsIconic(IntPtr hwnd);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool ShowWindow(IntPtr hwnd, int command);

    [DllImport("user32.dll")]
    private static extern uint GetDpiForWindow(IntPtr hwnd);

    [DllImport("user32.dll")]
    private static extern int GetSystemMetricsForDpi(int nIndex, uint dpi);

    [DllImport("user32.dll")]
    private static extern int GetSystemMetrics(int nIndex);

    public static bool Apply(IntPtr hwnd)
    {
        if (!OperatingSystem.IsWindows() || hwnd == IntPtr.Zero) return false;

        try
        {
            // Install the subclass before changing GWL_STYLE so WM_NCCALCSIZE suppresses any title-bar flash.
            if (!SetWindowSubclass(hwnd, _subclassProc, SubclassId, 0))
            {
                ApplyDwmFrame(hwnd);
                return false;
            }

            uint updatedStyle = (GetWindowStyle(hwnd) & ~WsPopup) | SnapWindowStyles;
            SetWindowStyle(hwnd, updatedStyle);
            ApplyDwmFrame(hwnd);
            RefreshWindowFrame(hwnd);
            return true;
        }
        catch (Exception ex)
        {
            Log.Debug(ex, "[WindowFrame] Could not apply the Windows window frame.");
            return false;
        }
    }

    public static void SetMaximized(IntPtr handle, bool maximized) =>
        ShowWindow(handle, maximized ? ShowMaximized : ShowRestored);

    private static void ApplyDwmFrame(IntPtr hwnd)
    {
        int policy = DwmncrpEnabled;
        DwmSetWindowAttribute(hwnd, DwmwaNcRenderingPolicy, ref policy, sizeof(int));
        int corners = DwmwcpRound;
        DwmSetWindowAttribute(hwnd, DwmwaWindowCornerPreference, ref corners, sizeof(int));

        // A one-pixel frame extension is what makes DWM draw the shadow around a window without a caption.
        var margins = new Margins { Left = 1, Right = 1, Top = 1, Bottom = 1 };
        DwmExtendFrameIntoClientArea(hwnd, ref margins);
    }

    private static void RefreshWindowFrame(IntPtr hwnd)
    {
        if (!IsZoomed(hwnd) && GetWindowRect(hwnd, out Rect rect))
        {
            (int frameX, int frameY) = GetFrameInsets(hwnd);
            SetWindowPos(
                hwnd,
                IntPtr.Zero,
                rect.Left - frameX,
                rect.Top,
                (rect.Right - rect.Left) + frameX * 2,
                (rect.Bottom - rect.Top) + frameY,
                SwpNoZOrder | SwpNoActivate | SwpFrameChanged);
            return;
        }

        SetWindowPos(hwnd, IntPtr.Zero, 0, 0, 0, 0, SwpNoMove | SwpNoSize | SwpNoZOrder | SwpNoActivate | SwpFrameChanged);
    }

    private static IntPtr WindowSubclassProc(
        IntPtr hwnd,
        uint msg,
        IntPtr wParam,
        IntPtr lParam,
        nuint uIdSubclass,
        nuint dwRefData)
    {
        return msg switch
        {
            WmNcDestroy => HandleNcDestroy(hwnd, msg, wParam, lParam),
            WmStyleChanging => HandleStyleChanging(hwnd, msg, wParam, lParam),
            WmNcCalcSize => HandleNcCalcSize(hwnd, msg, wParam, lParam),
            WmNcHitTest => HandleNcHitTest(hwnd, msg, wParam, lParam),
            WmNcActivate => DefSubclassProc(hwnd, msg, wParam, IsIconic(hwnd) ? lParam : new IntPtr(-1)),
            _ => DefSubclassProc(hwnd, msg, wParam, lParam)
        };
    }

    private static IntPtr HandleNcDestroy(IntPtr hwnd, uint msg, IntPtr wParam, IntPtr lParam)
    {
        RemoveWindowSubclass(hwnd, _subclassProc, SubclassId);
        return DefSubclassProc(hwnd, msg, wParam, lParam);
    }

    private static IntPtr HandleStyleChanging(IntPtr hwnd, uint msg, IntPtr wParam, IntPtr lParam)
    {
        if (wParam == (IntPtr)GwlStyle && lParam != IntPtr.Zero)
        {
            var style = Marshal.PtrToStructure<StyleStruct>(lParam);
            style.StyleNew = (style.StyleNew & ~WsPopup) | SnapWindowStyles;
            Marshal.StructureToPtr(style, lParam, fDeleteOld: false);
        }

        return DefSubclassProc(hwnd, msg, wParam, lParam);
    }

    private static IntPtr HandleNcCalcSize(IntPtr hwnd, uint msg, IntPtr wParam, IntPtr lParam)
    {
        if (wParam == IntPtr.Zero || lParam == IntPtr.Zero)
            return DefSubclassProc(hwnd, msg, wParam, lParam);

        int originalTop = Marshal.PtrToStructure<Rect>(lParam).Top;
        IntPtr result = DefSubclassProc(hwnd, msg, wParam, lParam);
        Rect client = Marshal.PtrToStructure<Rect>(lParam);
        client.Top = IsZoomed(hwnd) ? originalTop + GetFrameInsets(hwnd).Y : originalTop;
        Marshal.StructureToPtr(client, lParam, fDeleteOld: false);
        return result;
    }

    private static IntPtr HandleNcHitTest(IntPtr hwnd, uint msg, IntPtr wParam, IntPtr lParam)
    {
        IntPtr hit = DefSubclassProc(hwnd, msg, wParam, lParam);
        if (hit != (IntPtr)HtClient || IsZoomed(hwnd) || !GetWindowRect(hwnd, out Rect rect))
            return hit;

        long packed = lParam.ToInt64();
        int x = unchecked((short)(packed & 0xFFFF));
        int y = unchecked((short)((packed >> 16) & 0xFFFF));
        uint dpi = GetWindowDpi(hwnd);
        int topResize = Math.Max(4, (int)Math.Round(6 * dpi / 96.0));
        if (y < rect.Top || y >= rect.Top + topResize)
            return hit;

        int cornerReach = GetFrameInsets(hwnd).X + Math.Max(6, (int)Math.Round(8 * dpi / 96.0));
        if (x < rect.Left + cornerReach) return (IntPtr)HtTopLeft;
        if (x >= rect.Right - cornerReach) return (IntPtr)HtTopRight;
        return (IntPtr)HtTop;
    }

    internal static (int X, int Y) GetFrameInsets(IntPtr hwnd)
    {
        uint dpi = GetWindowDpi(hwnd);
        int padded = GetMetric(SmCxPaddedBorder, dpi);
        return (GetMetric(SmCxSizeFrame, dpi) + padded, GetMetric(SmCySizeFrame, dpi) + padded);
    }

    private static uint GetWindowDpi(IntPtr hwnd)
    {
        uint dpi = GetDpiForWindow(hwnd);
        return dpi > 0 ? dpi : 96u;
    }

    private static int GetMetric(int index, uint dpi) =>
        OperatingSystem.IsWindowsVersionAtLeast(10, 0, 14393)
            ? GetSystemMetricsForDpi(index, dpi)
            : GetSystemMetrics(index);

    private static uint GetWindowStyle(IntPtr hwnd) =>
        IntPtr.Size == 8
            ? unchecked((uint)GetWindowLongPtr64(hwnd, GwlStyle).ToInt64())
            : unchecked((uint)GetWindowLong32(hwnd, GwlStyle));

    private static void SetWindowStyle(IntPtr hwnd, uint style)
    {
        if (IntPtr.Size == 8)
            SetWindowLongPtr64(hwnd, GwlStyle, new IntPtr(unchecked((int)style)));
        else
            SetWindowLong32(hwnd, GwlStyle, unchecked((int)style));
    }
}
