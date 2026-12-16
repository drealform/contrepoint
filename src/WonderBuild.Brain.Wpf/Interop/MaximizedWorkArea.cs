using System;
using System.Runtime.InteropServices;

namespace WonderBuild.Brain.Wpf.Interop;

/// <summary>
/// Keeps a frameless window (WindowStyle None) off the taskbar when maximized: Windows would size it to the whole
/// monitor, so <c>WM_GETMINMAXINFO</c> gets the work area of the monitor the window is on. An auto-hidden taskbar keeps a
/// 1-pixel edge so it can still slide out.
/// </summary>
internal static class MaximizedWorkArea
{
    public const int WM_GETMINMAXINFO = 0x0024;

    private const uint MonitorDefaultToNearest = 2;
    private const uint AbmGetAutoHideBarEx = 0x0000000B;
    private const uint EdgeLeft = 0, EdgeTop = 1, EdgeRight = 2, EdgeBottom = 3;

    /// <summary>
    /// Sets the maximized position and size in the <c>MINMAXINFO</c> at <paramref name="lParam"/>. The message is left
    /// unhandled so WPF still applies MinWidth / MinHeight to it.
    /// </summary>
    public static void Apply(IntPtr window, IntPtr lParam)
    {
        IntPtr monitor = MonitorFromWindow(window, MonitorDefaultToNearest);
        var info = new MonitorInfo { Size = (uint)Marshal.SizeOf<MonitorInfo>() };
        if (monitor == IntPtr.Zero || !GetMonitorInfo(monitor, ref info)) return;

        Rect work = info.WorkArea, screen = info.Screen;
        // No taskbar takes room here (auto-hidden, or none): leave the edge an auto-hidden one slides out from.
        if (work.Equals(screen))
        {
            if (HasAutoHideBar(EdgeBottom, screen)) work.Bottom -= 1;
            else if (HasAutoHideBar(EdgeTop, screen)) work.Top += 1;
            else if (HasAutoHideBar(EdgeLeft, screen)) work.Left += 1;
            else if (HasAutoHideBar(EdgeRight, screen)) work.Right -= 1;
        }

        var mmi = Marshal.PtrToStructure<MinMaxInfo>(lParam);
        mmi.MaxPosition = new Point(work.Left - screen.Left, work.Top - screen.Top);
        mmi.MaxSize = new Point(work.Right - work.Left, work.Bottom - work.Top);
        Marshal.StructureToPtr(mmi, lParam, fDeleteOld: false);
    }

    /// <summary>The work area of the monitor nearest <paramref name="window"/>, in device pixels.</summary>
    public static bool TryGetWorkArea(IntPtr window, out System.Windows.Rect workArea)
    {
        workArea = default;
        IntPtr monitor = MonitorFromWindow(window, MonitorDefaultToNearest);
        var info = new MonitorInfo { Size = (uint)Marshal.SizeOf<MonitorInfo>() };
        if (monitor == IntPtr.Zero || !GetMonitorInfo(monitor, ref info)) return false;

        Rect work = info.WorkArea;
        workArea = new System.Windows.Rect(work.Left, work.Top, work.Right - work.Left, work.Bottom - work.Top);
        return true;
    }

    private static bool HasAutoHideBar(uint edge, Rect screen)
    {
        var data = new AppBarData { Size = (uint)Marshal.SizeOf<AppBarData>(), Edge = edge, Bounds = screen };
        return SHAppBarMessage(AbmGetAutoHideBarEx, ref data) != IntPtr.Zero;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Point(int x, int y)
    {
        public int X = x;
        public int Y = y;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Rect : IEquatable<Rect>
    {
        public int Left, Top, Right, Bottom;

        public readonly bool Equals(Rect other) =>
            Left == other.Left && Top == other.Top && Right == other.Right && Bottom == other.Bottom;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MinMaxInfo
    {
        public Point Reserved;
        public Point MaxSize;
        public Point MaxPosition;
        public Point MinTrackSize;
        public Point MaxTrackSize;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MonitorInfo
    {
        public uint Size;
        public Rect Screen;
        public Rect WorkArea;
        public uint Flags;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct AppBarData
    {
        public uint Size;
        public IntPtr Window;
        public uint CallbackMessage;
        public uint Edge;
        public Rect Bounds;
        public IntPtr Param;
    }

    [DllImport("user32.dll")]
    private static extern IntPtr MonitorFromWindow(IntPtr window, uint flags);

    [DllImport("user32.dll", EntryPoint = "GetMonitorInfoW")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetMonitorInfo(IntPtr monitor, ref MonitorInfo info);

    [DllImport("shell32.dll")]
    private static extern IntPtr SHAppBarMessage(uint message, ref AppBarData data);
}
