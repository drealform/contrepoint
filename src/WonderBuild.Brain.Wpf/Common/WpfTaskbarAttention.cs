using System;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using WonderBuild.Presentation.Common.Abstractions;

namespace WonderBuild.Brain.Wpf.Common;

/// <summary>Flashes the main window's taskbar button (FlashWindowEx) until the window comes to the foreground.</summary>
public sealed class WpfTaskbarAttention : ITaskbarAttention
{
    private const uint FLASHW_ALL = 0x3;
    private const uint FLASHW_TIMERNOFG = 0xC;

    [StructLayout(LayoutKind.Sequential)]
    private struct FLASHWINFO
    {
        public uint cbSize;
        public IntPtr hwnd;
        public uint dwFlags;
        public uint uCount;
        public uint dwTimeout;
    }

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool FlashWindowEx(ref FLASHWINFO pwfi);

    public void FlashIfUnfocused()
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

                var info = new FLASHWINFO
                {
                    cbSize = (uint)Marshal.SizeOf<FLASHWINFO>(),
                    hwnd = hwnd,
                    dwFlags = FLASHW_ALL | FLASHW_TIMERNOFG,
                };
                FlashWindowEx(ref info);
            }
            catch (Exception ex)
            {
                Serilog.Log.Debug(ex, "[TaskbarAttention] Failed to flash the taskbar button.");
            }
        });
    }
}
