using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;

namespace WonderBuild.Presentation.Common.Interop;

/// <summary>
/// Best-effort macOS and Linux (X11 + Wayland) host editor window focus helper.
/// </summary>
public static class UnixHostWindowFocus
{
    public readonly record struct FocusCommand(string FileName, string[] Arguments);

    private const int CommandTimeoutMs = 1500;

    private const string MacOsActivateScript = """
        on run argv
            set hint to ""
            if (count of argv) > 0 then set hint to item 1 of argv
            set appNames to {}
            if (count of argv) > 1 then set appNames to items 2 thru -1 of argv
            if hint is not "" then
                try
                    tell application "System Events"
                        repeat with appName in appNames
                            if exists process appName then
                                tell process appName
                                    repeat with w in windows
                                        if (name of w) contains hint then
                                            set frontmost to true
                                            perform action "AXRaise" of w
                                            return
                                        end if
                                    end repeat
                                end tell
                            end if
                        end repeat
                    end tell
                end try
            end if
            repeat with appName in appNames
                if application appName is running then
                    tell application appName to activate
                    return
                end if
            end repeat
            error "No running host editor found."
        end run
        """;

    /// <summary>One osascript run; its arguments are the workspace hint, then the editor's application names.</summary>
    public static IReadOnlyList<FocusCommand> BuildMacOsCommands(string? workspaceHint, HostEditorProfile? profile = null)
    {
        profile ??= HostEditorProfiles.VsCodeFamily;
        string hint = ResolveHint(workspaceHint, Environment.GetEnvironmentVariable);
        if (profile.MacAppNames.Count == 0) return [];
        return
        [
            new FocusCommand("osascript", ["-e", MacOsActivateScript, "--", hint, .. profile.MacAppNames])
        ];
    }

    public static IReadOnlyList<FocusCommand> BuildLinuxCommands(
        string? workspaceHint,
        string? displayBackend = null,
        Func<string, string?>? getEnv = null,
        HostEditorProfile? profile = null)
    {
        getEnv ??= Environment.GetEnvironmentVariable;
        profile ??= HostEditorProfiles.VsCodeFamily;
        string hint = ResolveHint(workspaceHint, getEnv);
        string? mainClass = profile.LinuxWindowClasses.Count > 0 ? profile.LinuxWindowClasses[0] : null;

        bool isWayland = string.Equals(displayBackend, "Wayland", StringComparison.OrdinalIgnoreCase)
            || (!string.Equals(displayBackend, "X11", StringComparison.OrdinalIgnoreCase)
                && (!string.IsNullOrEmpty(getEnv("WAYLAND_DISPLAY"))
                    || string.Equals(getEnv("XDG_SESSION_TYPE"), "wayland", StringComparison.OrdinalIgnoreCase)));

        var commands = new List<FocusCommand>(10);
        string? escapedHint = hint.Length > 0 ? Regex.Escape(hint) : null;

        if (isWayland)
        {
            // KDE Plasma Wayland
            if (escapedHint != null)
            {
                commands.Add(new FocusCommand("kdotool", ["search", "--name", escapedHint, "windowactivate"]));
            }
            if (mainClass != null) commands.Add(new FocusCommand("kdotool", ["search", "--class", mainClass, "windowactivate"]));

            // Hyprland
            if (!string.IsNullOrEmpty(getEnv("HYPRLAND_INSTANCE_SIGNATURE")))
            {
                if (escapedHint != null)
                {
                    commands.Add(new FocusCommand("hyprctl", ["dispatch", "focuswindow", $"title:{escapedHint}"]));
                }
                if (mainClass != null) commands.Add(new FocusCommand("hyprctl", ["dispatch", "focuswindow", $"class:^({string.Join("|", profile.LinuxWindowClasses.Select(Regex.Escape))})$"]));
            }

            // Sway / i3-compatible Wayland
            if (!string.IsNullOrEmpty(getEnv("SWAYSOCK")))
            {
                if (escapedHint != null)
                {
                    commands.Add(new FocusCommand("swaymsg", [$"[title=\"{EscapeSwayCriteria(escapedHint)}\"]", "focus"]));
                }
                if (mainClass != null) commands.Add(new FocusCommand("swaymsg", [$"[app_id=\"{EscapeSwayCriteria(mainClass)}\"]", "focus"]));
            }
        }

        // X11 (primary on X11, XWayland fallback on Wayland)
        if (escapedHint != null)
        {
            commands.Add(new FocusCommand("wmctrl", ["-a", hint]));
            commands.Add(new FocusCommand("xdotool", ["search", "--onlyvisible", "--name", escapedHint, "windowactivate"]));
        }

        foreach (string marker in profile.TitleMarkers)
        {
            commands.Add(new FocusCommand("wmctrl", ["-a", marker]));
        }
        if (mainClass != null)
        {
            commands.Add(new FocusCommand("xdotool", ["search", "--onlyvisible", "--class", mainClass, "windowactivate"]));
        }

        return commands;
    }

    public static bool TryFocus(IReadOnlyList<FocusCommand> commands, Func<FocusCommand, bool> runner)
    {
        ArgumentNullException.ThrowIfNull(commands);
        ArgumentNullException.ThrowIfNull(runner);

        for (int i = 0; i < commands.Count; i++)
        {
            if (runner(commands[i]))
            {
                return true;
            }
        }

        return false;
    }

    public static bool FocusHostWindow(string? workspaceHint, string? displayBackend = null, HostEditorProfile? profile = null)
    {
        if (OperatingSystem.IsMacOS())
        {
            return TryFocus(BuildMacOsCommands(workspaceHint, profile), RunAndLogCommand);
        }

        if (OperatingSystem.IsLinux())
        {
            return TryFocus(BuildLinuxCommands(workspaceHint, displayBackend, profile: profile), RunAndLogCommand);
        }

        return false;
    }

    // Each attempt is logged so a focus that fails (or a command that claims success without raising the window)
    // can be traced from the Brain log.
    private static bool RunAndLogCommand(FocusCommand command)
    {
        bool ok = RunCommand(command);
        Serilog.Log.Debug("[HostFocus] {Command} {Arguments} -> {Result}",
            command.FileName, string.Join(' ', command.Arguments), ok ? "ok" : "failed");
        return ok;
    }

    private static string ResolveHint(string? workspaceHint, Func<string, string?> getEnv)
    {
        if (!string.IsNullOrWhiteSpace(workspaceHint)) return workspaceHint.Trim();
        string? envHint = getEnv("WB_WORKSPACE_NAME");
        return string.IsNullOrWhiteSpace(envHint) ? string.Empty : envHint.Trim();
    }

    private static string EscapeSwayCriteria(string value) =>
        value.Replace("\\", "\\\\", StringComparison.Ordinal)
             .Replace("\"", "\\\"", StringComparison.Ordinal);

    private static bool RunCommand(FocusCommand command)
    {
        try
        {
            var psi = new ProcessStartInfo
            {
                FileName = command.FileName,
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true
            };

            foreach (string arg in command.Arguments)
            {
                psi.ArgumentList.Add(arg);
            }

            using var process = Process.Start(psi);
            if (process == null) return false;

            if (!process.WaitForExit(CommandTimeoutMs))
            {
                try
                {
                    process.Kill(entireProcessTree: true);
                }
                catch
                {
                    // Ignore cleanup race on timeout
                }
                return false;
            }

            return process.ExitCode == 0;
        }
        catch (Win32Exception)
        {
            return false;
        }
        catch (InvalidOperationException)
        {
            return false;
        }
        catch (IOException)
        {
            return false;
        }
    }
}
