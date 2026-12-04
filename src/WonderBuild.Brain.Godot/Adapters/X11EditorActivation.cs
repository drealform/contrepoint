using System;
using System.Runtime.InteropServices;

namespace WonderBuild.Brain.Godot.Adapters;

internal static class X11EditorActivation
{
    private const string X11 = "libX11.so.6";
    private const string StartupNotification = "libstartup-notification-1.so.0";
    private const int PropertyChangeMask = 1 << 22;

    // Set once a native library is missing, so later clicks do not open the display only to fail again.
    private static volatile bool _nativeUnavailable;

    public static bool IsAvailable => !_nativeUnavailable;

    public static string CreateStartupId() =>
        WithStartupNotification((display, notification, screen) =>
            StartNotification(notification, screen, ReadServerTime(display)));

    // Sends "remove:" for an ID the editor never used: the desktop otherwise shows its busy cursor until a timeout.
    public static void CompleteStartupId(string startupId) =>
        WithStartupNotification((_, notification, screen) =>
        {
            nint context = sn_launchee_context_new(notification, screen, startupId);
            if (context == 0) throw new InvalidOperationException("Could not create a startup notification context.");
            try
            {
                sn_launchee_context_complete(context);
            }
            finally
            {
                sn_launchee_context_unref(context);
            }
            return true;
        });

    private static T WithStartupNotification<T>(Func<nint, nint, int, T> action)
    {
        if (_nativeUnavailable) throw new InvalidOperationException("The X11 startup notification libraries are not available.");
        try
        {
            nint display = XOpenDisplay(0);
            if (display == 0) throw new InvalidOperationException("Could not open the X11 display.");
            try
            {
                nint notification = sn_display_new(display, 0, 0);
                if (notification == 0) throw new InvalidOperationException("Could not open startup notification.");
                try
                {
                    return action(display, notification, XDefaultScreen(display));
                }
                finally
                {
                    sn_display_unref(notification);
                }
            }
            finally
            {
                XCloseDisplay(display);
            }
        }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException)
        {
            _nativeUnavailable = true;
            throw;
        }
    }

    private static string StartNotification(nint notification, int screen, nuint timestamp)
    {
        nint context = sn_launcher_context_new(notification, screen);
        if (context == 0) throw new InvalidOperationException("Could not create a startup notification context.");
        try
        {
            sn_launcher_context_initiate(context, "contrepoint", "code", timestamp);
            return Marshal.PtrToStringUTF8(sn_launcher_context_get_startup_id(context))
                ?? throw new InvalidOperationException("Startup notification returned no ID.");
        }
        finally
        {
            sn_launcher_context_unref(context);
        }
    }

    // Godot input events do not expose the X timestamp. Sample the server clock in the focused input handler.
    private static nuint ReadServerTime(nint display)
    {
        nuint window = XCreateSimpleWindow(display, XDefaultRootWindow(display), 0, 0, 1, 1, 0, 0, 0);
        if (window == 0) throw new InvalidOperationException("Could not create an X11 timestamp window.");
        nint xEvent = Marshal.AllocHGlobal(24 * IntPtr.Size); // XEvent is a native union of 24 longs.
        try
        {
            nuint property = XInternAtom(display, "_WONDERBUILD_ACTIVATION_TIME", 0);
            XSelectInput(display, window, PropertyChangeMask);
            XChangeProperty(display, window, property, property, 8, 0, 0, 0);
            XWindowEvent(display, window, PropertyChangeMask, xEvent);
            return Marshal.PtrToStructure<XPropertyEvent>(xEvent).Time;
        }
        finally
        {
            Marshal.FreeHGlobal(xEvent);
            XDestroyWindow(display, window);
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct XPropertyEvent
    {
        public int Type;
        public nuint Serial;
        public int SendEvent;
        public nint Display;
        public nuint Window;
        public nuint Atom;
        public nuint Time;
    }

    [DllImport(X11)] private static extern nint XOpenDisplay(nint name);
    [DllImport(X11)] private static extern int XCloseDisplay(nint display);
    [DllImport(X11)] private static extern int XDefaultScreen(nint display);
    [DllImport(X11)] private static extern nuint XDefaultRootWindow(nint display);
    [DllImport(X11)] private static extern nuint XCreateSimpleWindow(nint display, nuint parent, int x, int y, uint width, uint height, uint borderWidth, nuint border, nuint background);
    [DllImport(X11)] private static extern int XDestroyWindow(nint display, nuint window);
    [DllImport(X11)] private static extern nuint XInternAtom(nint display, [MarshalAs(UnmanagedType.LPUTF8Str)] string name, int onlyIfExists);
    [DllImport(X11)] private static extern int XSelectInput(nint display, nuint window, nint eventMask);
    [DllImport(X11)] private static extern int XChangeProperty(nint display, nuint window, nuint property, nuint type, int format, int mode, nint data, int length);
    [DllImport(X11)] private static extern int XWindowEvent(nint display, nuint window, nint eventMask, nint xEvent);
    [DllImport(StartupNotification)] private static extern nint sn_display_new(nint display, nint pushErrorTrap, nint popErrorTrap);
    [DllImport(StartupNotification)] private static extern void sn_display_unref(nint display);
    [DllImport(StartupNotification)] private static extern nint sn_launcher_context_new(nint display, int screen);
    [DllImport(StartupNotification)] private static extern void sn_launcher_context_unref(nint context);
    [DllImport(StartupNotification)] private static extern void sn_launcher_context_initiate(nint context, [MarshalAs(UnmanagedType.LPUTF8Str)] string launcher, [MarshalAs(UnmanagedType.LPUTF8Str)] string launchee, nuint timestamp);
    [DllImport(StartupNotification)] private static extern nint sn_launcher_context_get_startup_id(nint context);
    [DllImport(StartupNotification)] private static extern nint sn_launchee_context_new(nint display, int screen, [MarshalAs(UnmanagedType.LPUTF8Str)] string startupId);
    [DllImport(StartupNotification)] private static extern void sn_launchee_context_complete(nint context);
    [DllImport(StartupNotification)] private static extern void sn_launchee_context_unref(nint context);
}
