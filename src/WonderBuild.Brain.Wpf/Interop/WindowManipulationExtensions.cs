using System;
using System.Windows;
using System.Windows.Interop;
using WonderBuild.Presentation.Common.Interop;

namespace WonderBuild.Brain.Wpf.Interop;

public static class WindowManipulationExtensions
{
    public static bool IsWindowValid(IntPtr hWnd) => WindowsWindowFocus.IsWindowValid(hWnd);

    public static void BringToFrontAndFocus(this Window window)
    {
        if (window == null) return;

        var helper = new WindowInteropHelper(window);
        var hWnd = helper.Handle;
        if (hWnd == IntPtr.Zero) return;

        WindowsWindowFocus.BringToFrontAndFocus(hWnd);
        window.Activate();
        window.Focus();
    }

    public static IntPtr FindTopLevelWindow(int pid, string? workspaceHint = null, HostEditorProfile? profile = null) =>
        WindowsWindowFocus.FindHostEditorWindow(pid, workspaceHint, profile);

    public static bool FocusHostWindow(IntPtr targetHwnd) =>
        WindowsWindowFocus.FocusHostWindow(targetHwnd);
}
