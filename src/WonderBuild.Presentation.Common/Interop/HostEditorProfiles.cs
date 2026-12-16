using System;
using System.Collections.Generic;
using System.Linq;

namespace WonderBuild.Presentation.Common.Interop;

/// <summary>How to recognise one editor's windows on each platform, for focusing the editor from the Brain.</summary>
/// <param name="HostKind">The editor family (host/getInfo's hostKind), or "vscode-family" for the default.</param>
/// <param name="WindowsProcessNames">Process names (without .exe) that own the editor's windows.</param>
/// <param name="WindowsWindowClassPrefix">Top-level window class the editor's main windows start with; null for any.</param>
/// <param name="TitleMarkers">Text in the editor's window titles; a title with one ranks above one without.</param>
/// <param name="MacAppNames">macOS application names.</param>
/// <param name="LinuxWindowClasses">X11/Wayland window classes (app ids); the first is the usual one.</param>
/// <param name="ClimbThroughProcessNames">
/// Processes between the editor and the window that holds it, which own no window of their own: the shells between
/// Neovim and its terminal. The ancestor walk climbs past them to the terminal; none for editors with their own windows.
/// </param>
public sealed record HostEditorProfile(
    string HostKind,
    IReadOnlyList<string> WindowsProcessNames,
    string? WindowsWindowClassPrefix,
    IReadOnlyList<string> TitleMarkers,
    IReadOnlyList<string> MacAppNames,
    IReadOnlyList<string> LinuxWindowClasses,
    IReadOnlyList<string>? ClimbThroughProcessNames = null)
{
    public bool IsProcessName(string processName) =>
        WindowsProcessNames.Any(n => string.Equals(n, processName, StringComparison.OrdinalIgnoreCase));

    public bool IsClimbThrough(string processName) =>
        ClimbThroughProcessNames?.Any(n => string.Equals(n, processName, StringComparison.OrdinalIgnoreCase)) == true;
}

/// <summary>
/// The editors the Brain can focus, keyed by host/getInfo's hostKind. An unknown or
/// missing kind (an older Hands) gets the VS Code family, which is what the Brain looked for before host kinds existed.
/// </summary>
public static class HostEditorProfiles
{
    private const string ElectronWindowClass = "Chrome_WidgetWin_1";

    public static HostEditorProfile VsCode { get; } = new(
        "vscode",
        ["Code", "Code - Insiders"],
        ElectronWindowClass,
        ["Visual Studio Code"],
        ["Visual Studio Code", "Visual Studio Code - Insiders"],
        ["code", "Code", "code-url-handler", "code-insiders"]);

    public static HostEditorProfile VsCodium { get; } = new(
        "vscodium",
        ["VSCodium"],
        ElectronWindowClass,
        ["VSCodium"],
        ["VSCodium"],
        ["VSCodium", "codium"]);

    public static HostEditorProfile Cursor { get; } = new(
        "cursor",
        ["Cursor"],
        ElectronWindowClass,
        ["Cursor"],
        ["Cursor"],
        ["Cursor", "cursor"]);

    public static HostEditorProfile Windsurf { get; } = new(
        "windsurf",
        ["Windsurf"],
        ElectronWindowClass,
        ["Windsurf"],
        ["Windsurf"],
        ["Windsurf", "windsurf"]);

    public static HostEditorProfile VisualStudio { get; } = new(
        "visualstudio",
        ["devenv"],
        "HwndWrapper",
        ["Microsoft Visual Studio"],
        [],
        []);

    public static HostEditorProfile Rider { get; } = new(
        "rider",
        ["rider64", "rider"],
        "SunAwtFrame",
        [],
        ["Rider"],
        ["jetbrains-rider"]);

    /// <summary>
    /// Neovim, through the contrepoint.nvim plugin: a GUI front-end (Neovide, nvim-qt) owns its window; in a terminal the
    /// window belongs to the terminal above the shells, and the plugin's title marker tells its window from the others.
    /// </summary>
    public static HostEditorProfile Neovim { get; } = new(
        "neovim",
        ["neovide", "nvim-qt", "WindowsTerminal", "OpenConsole", "conhost", "wezterm-gui", "alacritty"],
        null,
        ["[Contrepoint:"],
        ["Neovide", "iTerm2", "Terminal", "kitty", "WezTerm", "Alacritty", "Ghostty"],
        ["neovide", "kitty", "org.wezfurlong.wezterm", "Alacritty", "foot", "com.mitchellh.ghostty", "gnome-terminal-server", "konsole"],
        ["nvim", "pwsh", "powershell", "cmd", "bash", "zsh", "fish", "nu", "sh", "wsl", "wslhost"]);

    /// <summary>VS Code and VSCodium: what the Brain looked for before Hands said which editor it runs in.</summary>
    public static HostEditorProfile VsCodeFamily { get; } = new(
        "vscode-family",
        ["Code", "Code - Insiders", "VSCodium"],
        ElectronWindowClass,
        ["Visual Studio Code", "VSCodium"],
        ["Visual Studio Code", "Visual Studio Code - Insiders", "VSCodium"],
        ["code", "Code", "code-url-handler", "VSCodium"]);

    private static readonly IReadOnlyDictionary<string, HostEditorProfile> ByKind =
        new[] { VsCode, VsCodium, Cursor, Windsurf, VisualStudio, Rider, Neovim }
            .ToDictionary(p => p.HostKind, StringComparer.OrdinalIgnoreCase);

    public static HostEditorProfile For(string? hostKind) =>
        hostKind != null && ByKind.TryGetValue(hostKind.Trim(), out var profile) ? profile : VsCodeFamily;

    /// <summary>
    /// The process ids whose windows belong to the editor hosting <paramref name="pid"/>: the pid itself and its
    /// ancestors while they are the editor's own processes. VS Code runs Hands in its extension host; the windows
    /// belong to the main process above it. The walk stops at the first ancestor that is not the editor (the shell
    /// or terminal it was started from), so their windows are never taken for the editor's. A profile's climb-through
    /// processes (Neovim's shells) are passed over without joining the family, so the walk reaches the terminal.
    /// </summary>
    public static IReadOnlySet<int> ProcessFamily(
        int pid,
        HostEditorProfile profile,
        Func<int, int?> parentOf,
        Func<int, string?> nameOf,
        int maxDepth = 8)
    {
        var family = new HashSet<int>();
        if (pid <= 0) return family;

        family.Add(pid);
        int current = pid;
        for (int depth = 0; depth < maxDepth; depth++)
        {
            int? parent = parentOf(current);
            if (parent is not > 0 || family.Contains(parent.Value)) break;
            string? name = nameOf(parent.Value);
            if (name == null) break;
            if (profile.IsProcessName(name)) family.Add(parent.Value);
            else if (!profile.IsClimbThrough(name)) break;
            current = parent.Value;
        }
        return family;
    }
}
