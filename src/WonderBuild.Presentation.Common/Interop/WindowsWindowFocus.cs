using System;
using System.Collections.Generic;
using System.Linq;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;

namespace WonderBuild.Presentation.Common.Interop;

/// <summary>
/// Win32 window focus and host editor discovery shared by the WPF and Godot Brain hosts.
/// All public entry points are no-ops on non-Windows platforms.
/// </summary>
public static class WindowsWindowFocus
{
    private const int SwRestore = 9;
    private const byte VkMenu = 0x12;
    private const uint KeyEventFKeyUp = 0x0002;

    [DllImport("user32.dll")]
    private static extern IntPtr GetForegroundWindow();

    [DllImport("kernel32.dll")]
    private static extern uint GetCurrentThreadId();

    [DllImport("user32.dll")]
    private static extern void keybd_event(byte bVk, byte bScan, uint dwFlags, UIntPtr dwExtraInfo);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool ShowWindow(IntPtr hWnd, int nCmdShow);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetForegroundWindow(IntPtr hWnd);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool BringWindowToTop(IntPtr hWnd);

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint lpdwProcessId);

    [DllImport("user32.dll")]
    private static extern bool AttachThreadInput(uint idAttach, uint idAttachTo, bool fAttach);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool IsWindow(IntPtr hWnd);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool IsIconic(IntPtr hWnd);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool IsWindowVisible(IntPtr hWnd);

    [DllImport("kernel32.dll")]
    private static extern IntPtr GetConsoleWindow();

    [DllImport("user32.dll")]
    private static extern IntPtr GetAncestor(IntPtr hWnd, uint flags);

    private const uint GaRootOwner = 3;

    [DllImport("user32.dll")]
    private static extern int GetWindowTextLength(IntPtr hWnd);

    [DllImport("user32.dll", CharSet = CharSet.Auto)]
    private static extern int GetClassName(IntPtr hWnd, StringBuilder lpClassName, int nMaxCount);

    [DllImport("user32.dll", CharSet = CharSet.Auto)]
    private static extern int GetWindowText(IntPtr hWnd, StringBuilder lpString, int nMaxCount);

    private delegate bool EnumWindowsProc(IntPtr hWnd, IntPtr lParam);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool EnumWindows(EnumWindowsProc lpEnumFunc, IntPtr lParam);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool AllowSetForegroundWindow(int dwProcessId);

    public static bool IsWindowValid(IntPtr hWnd) =>
        OperatingSystem.IsWindows() && hWnd != IntPtr.Zero && IsWindow(hWnd);

    /// <summary>
    /// Brings the window forward, first with no key press: that works whenever Windows already lets this process hand
    /// the foreground over (it is in front itself, or the attached input threads allow it). Only when the window did
    /// not come forward is the foreground lock reset with a simulated Alt press, which other programs can see as a key
    /// (a key overlay draws it, an editor may light its menu bar).
    /// </summary>
    private static bool RaiseToForeground(IntPtr hWnd)
    {
        BringWindowToTop(hWnd);
        if (SetForegroundWindow(hWnd) && GetForegroundWindow() == hWnd) return true;

        keybd_event(VkMenu, 0, 0, UIntPtr.Zero);
        keybd_event(VkMenu, 0, KeyEventFKeyUp, UIntPtr.Zero);

        BringWindowToTop(hWnd);
        return SetForegroundWindow(hWnd);
    }

    /// <summary>
    /// Raises the console window this process runs in; false when it has none of its own. Windows Terminal owns the
    /// hidden window it gives its programs, so the owner is raised; an editor's terminal owns none, and is left alone
    /// (its plugin shows it).
    /// </summary>
    public static bool BringConsoleToFront()
    {
        if (!OperatingSystem.IsWindows()) return false;
        IntPtr console = GetConsoleWindow();
        if (console == IntPtr.Zero) return false;
        IntPtr window = GetAncestor(console, GaRootOwner);
        return window != IntPtr.Zero && IsWindowVisible(window) && BringToFrontAndFocus(window);
    }

    public static bool BringToFrontAndFocus(IntPtr hWnd)
    {
        if (!OperatingSystem.IsWindows() || hWnd == IntPtr.Zero || !IsWindow(hWnd)) return false;

        RestoreIfMinimized(hWnd);

        IntPtr foregroundHwnd = GetForegroundWindow();
        if (foregroundHwnd == hWnd) return true;

        uint foregroundThreadId = foregroundHwnd != IntPtr.Zero
            ? GetWindowThreadProcessId(foregroundHwnd, out _)
            : 0;
        uint targetThreadId = GetWindowThreadProcessId(hWnd, out _);

        bool threadsAttached = false;
        if (foregroundThreadId != 0 && targetThreadId != 0 && foregroundThreadId != targetThreadId)
        {
            threadsAttached = AttachThreadInput(foregroundThreadId, targetThreadId, true);
        }

        try
        {
            return RaiseToForeground(hWnd);
        }
        finally
        {
            if (threadsAttached)
            {
                AttachThreadInput(foregroundThreadId, targetThreadId, false);
            }
        }
    }

    /// <summary>
    /// The editor's top-level window to focus: one owned by the host process or its editor ancestors (see
    /// <see cref="HostEditorProfiles.ProcessFamily"/>) ranks first, then any window of the editor's processes. A title
    /// holding the workspace name outranks both; the editor's own name in the title breaks ties.
    /// </summary>
    /// <param name="pid">The process Hands runs in (host/getInfo, else WB_HOST_PID); 0 when unknown.</param>
    /// <param name="profile">The editor to look for; the VS Code family when null.</param>
    public static IntPtr FindHostEditorWindow(int pid, string? workspaceHint = null, HostEditorProfile? profile = null)
    {
        if (!OperatingSystem.IsWindows()) return IntPtr.Zero;
        profile ??= HostEditorProfiles.VsCodeFamily;

        IntPtr bestMatchHwnd = IntPtr.Zero;
        int bestMatchScore = 0;

        if (string.IsNullOrWhiteSpace(workspaceHint))
        {
            workspaceHint = Environment.GetEnvironmentVariable("WB_WORKSPACE_NAME");
        }

        var hostFamily = new HashSet<uint>();
        try
        {
            foreach (int member in HostEditorProfiles.ProcessFamily(pid, profile, ParentProcessIdOf, ProcessNameOf))
            {
                hostFamily.Add((uint)member);
            }
        }
        catch
        {
            if (pid > 0) hostFamily.Add((uint)pid);
        }

        var editorPids = new HashSet<uint>(hostFamily);
        try
        {
            foreach (var name in profile.WindowsProcessNames)
            {
                foreach (var p in Process.GetProcessesByName(name))
                {
                    editorPids.Add((uint)p.Id);
                    p.Dispose();
                }
            }
        }
        catch
        {
            // Ignore process enumeration permission faults
        }

        var classNameBuilder = new StringBuilder(256);
        var titleBuilder = new StringBuilder(512);

        EnumWindows((hWnd, lParam) =>
        {
            if (!IsWindowVisible(hWnd)) return true;

            GetWindowThreadProcessId(hWnd, out var windowPid);
            if (!editorPids.Contains(windowPid) || GetWindowTextLength(hWnd) <= 0)
            {
                return true;
            }

            if (profile.WindowsWindowClassPrefix != null)
            {
                classNameBuilder.Clear();
                GetClassName(hWnd, classNameBuilder, 256);
                if (!classNameBuilder.ToString().StartsWith(profile.WindowsWindowClassPrefix, StringComparison.OrdinalIgnoreCase))
                {
                    return true;
                }
            }

            titleBuilder.Clear();
            GetWindowText(hWnd, titleBuilder, 512);
            string title = titleBuilder.ToString();

            int score = 1;

            if (hostFamily.Contains(windowPid))
            {
                score += 10;
            }

            if (!string.IsNullOrWhiteSpace(workspaceHint) &&
                title.IndexOf(workspaceHint, StringComparison.OrdinalIgnoreCase) >= 0)
            {
                score += 100;
            }

            if (profile.TitleMarkers.Any(marker => title.Contains(marker, StringComparison.OrdinalIgnoreCase)))
            {
                score += 5;
            }

            if (score > bestMatchScore)
            {
                bestMatchScore = score;
                bestMatchHwnd = hWnd;

                // Nothing can rank higher: the host's own window, titled with the workspace and the editor's name
                if (score >= 116)
                {
                    return false;
                }
            }

            return true;
        }, IntPtr.Zero);

        return bestMatchHwnd;
    }

    private static int? ParentProcessIdOf(int pid)
    {
        IntPtr snapshot = CreateToolhelp32Snapshot(Th32csSnapProcess, 0);
        if (snapshot == InvalidHandleValue) return null;
        try
        {
            var entry = new ProcessEntry32 { dwSize = (uint)Marshal.SizeOf<ProcessEntry32>() };
            for (bool more = Process32First(snapshot, ref entry); more; more = Process32Next(snapshot, ref entry))
            {
                if (entry.th32ProcessID == (uint)pid) return (int)entry.th32ParentProcessID;
            }
            return null;
        }
        finally
        {
            CloseHandle(snapshot);
        }
    }

    private static string? ProcessNameOf(int pid)
    {
        try
        {
            using var process = Process.GetProcessById(pid);
            return process.ProcessName;
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            return null;
        }
    }

    private const uint Th32csSnapProcess = 0x00000002;
    private static readonly IntPtr InvalidHandleValue = new(-1);

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct ProcessEntry32
    {
        public uint dwSize;
        public uint cntUsage;
        public uint th32ProcessID;
        public IntPtr th32DefaultHeapID;
        public uint th32ModuleID;
        public uint cntThreads;
        public uint th32ParentProcessID;
        public int pcPriClassBase;
        public uint dwFlags;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)]
        public string szExeFile;
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr CreateToolhelp32Snapshot(uint dwFlags, uint th32ProcessID);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, EntryPoint = "Process32FirstW")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool Process32First(IntPtr hSnapshot, ref ProcessEntry32 lppe);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, EntryPoint = "Process32NextW")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool Process32Next(IntPtr hSnapshot, ref ProcessEntry32 lppe);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CloseHandle(IntPtr hObject);

    public static bool FocusHostWindow(IntPtr targetHwnd)
    {
        if (!OperatingSystem.IsWindows() || targetHwnd == IntPtr.Zero || !IsWindow(targetHwnd)) return false;

        RestoreIfMinimized(targetHwnd);

        IntPtr foregroundHwnd = GetForegroundWindow();
        if (foregroundHwnd == targetHwnd) return true;

        uint currentThreadId = GetCurrentThreadId();
        uint foregroundThreadId = foregroundHwnd != IntPtr.Zero
            ? GetWindowThreadProcessId(foregroundHwnd, out _)
            : 0;
        uint targetThreadId = GetWindowThreadProcessId(targetHwnd, out uint targetPid);

        AllowSetForegroundWindow((int)targetPid);

        bool attachedForeground = false;
        if (currentThreadId != 0 && foregroundThreadId != 0 && currentThreadId != foregroundThreadId)
        {
            attachedForeground = AttachThreadInput(currentThreadId, foregroundThreadId, true);
        }

        bool attachedTarget = false;
        if (currentThreadId != 0 && targetThreadId != 0 && currentThreadId != targetThreadId)
        {
            attachedTarget = AttachThreadInput(currentThreadId, targetThreadId, true);
        }

        try
        {
            return RaiseToForeground(targetHwnd);
        }
        finally
        {
            if (attachedTarget)
            {
                AttachThreadInput(currentThreadId, targetThreadId, false);
            }
            if (attachedForeground)
            {
                AttachThreadInput(currentThreadId, foregroundThreadId, false);
            }
        }
    }

    /// <summary>
    /// Un-minimizes a window, and only a minimized one. SW_RESTORE on a window that is snapped (docked to a screen
    /// half) or maximized puts it back to its pre-snap size and place.
    /// </summary>
    private static void RestoreIfMinimized(IntPtr hWnd)
    {
        if (IsIconic(hWnd)) ShowWindow(hWnd, SwRestore);
    }
}
