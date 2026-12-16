using System;
using System.Collections.Generic;
using System.Linq;
using WonderBuild.Presentation.Common.Interop;
using Xunit;

namespace WonderBuild.Presentation.Tests;

/// <summary>Focusing the editor that hosts Hands.</summary>
public class HostEditorProfilesTests
{
    [Theory]
    [InlineData("vscode", "vscode")]
    [InlineData("Cursor", "cursor")]
    [InlineData("windsurf", "windsurf")]
    [InlineData("vscodium", "vscodium")]
    [InlineData("visualstudio", "visualstudio")]
    [InlineData("rider", "rider")]
    [InlineData("neovim", "neovim")]
    [InlineData(null, "vscode-family")]
    [InlineData("emacs", "vscode-family")]
    public void For_PicksTheEditorsProfile_AndTheVsCodeFamilyWhenUnknown(string? hostKind, string expected)
    {
        Assert.Equal(expected, HostEditorProfiles.For(hostKind).HostKind);
    }

    [Fact]
    public void TheDefaultFamily_IsWhatTheBrainLookedForBeforeHostKinds()
    {
        var family = HostEditorProfiles.VsCodeFamily;
        Assert.Equal(new[] { "Code", "Code - Insiders", "VSCodium" }, family.WindowsProcessNames);
        Assert.Equal("Chrome_WidgetWin_1", family.WindowsWindowClassPrefix);
    }

    // Code (main, 100) -> Code (extension host, 200, where Hands runs); 100's parent is explorer (10).
    private static readonly Dictionary<int, (int? Parent, string Name)> Processes = new()
    {
        [10] = (1, "explorer"),
        [100] = (10, "Code"),
        [200] = (100, "Code"),
        [300] = (200, "Code"),
        [400] = (401, "Code"),
        [401] = (400, "Code"),
        // Windows Terminal (500) -> OpenConsole (510) -> pwsh (520) -> nvim (530, where the plugin runs).
        [500] = (10, "WindowsTerminal"),
        [510] = (500, "OpenConsole"),
        [520] = (510, "pwsh"),
        [530] = (520, "nvim"),
        // Neovide (600) -> nvim (610).
        [600] = (10, "neovide"),
        [610] = (600, "nvim")
    };

    [Fact]
    public void ProcessFamily_ForNeovim_ClimbsPastTheShellsToTheTerminal_AndStopsAboveIt()
    {
        Assert.Equal(new[] { 500, 510, 530 }, FamilyOf(530, HostEditorProfiles.Neovim).Order());
        Assert.Equal(new[] { 600, 610 }, FamilyOf(610, HostEditorProfiles.Neovim).Order());
    }

    [Fact]
    public void ProcessFamily_ForOtherEditors_StillStopsAtTheShell()
    {
        Assert.Equal(new[] { 530 }, FamilyOf(530, HostEditorProfiles.VsCode).Order());
    }

    private static IReadOnlySet<int> FamilyOf(int pid, HostEditorProfile profile) =>
        HostEditorProfiles.ProcessFamily(
            pid,
            profile,
            p => Processes.TryGetValue(p, out var entry) ? entry.Parent : null,
            p => Processes.TryGetValue(p, out var entry) ? entry.Name : null);

    [Fact]
    public void ProcessFamily_ClimbsFromTheExtensionHostToTheWindowOwningMainProcess_AndStopsAtTheShell()
    {
        Assert.Equal(new[] { 100, 200 }, FamilyOf(200, HostEditorProfiles.VsCode).Order());
    }

    [Fact]
    public void ProcessFamily_TakesNoAncestorOfAnotherEditor()
    {
        Assert.Equal(new[] { 200 }, FamilyOf(200, HostEditorProfiles.Cursor).Order());
    }

    [Fact]
    public void ProcessFamily_IsEmptyWithoutAPid_AndSurvivesAParentLoop()
    {
        Assert.Empty(FamilyOf(0, HostEditorProfiles.VsCode));
        Assert.Equal(new[] { 400, 401 }, FamilyOf(400, HostEditorProfiles.VsCode).Order());
    }

    [Fact]
    public void Linux_ForCursor_LooksForCursorWindowsOnly()
    {
        var commands = UnixHostWindowFocus.BuildLinuxCommands(
            null,
            displayBackend: "Wayland",
            getEnv: k => k == "HYPRLAND_INSTANCE_SIGNATURE" || k == "SWAYSOCK" ? "set" : null,
            profile: HostEditorProfiles.Cursor);

        Assert.Contains(commands, c => c.FileName == "kdotool" && c.Arguments is ["search", "--class", "Cursor", "windowactivate"]);
        Assert.Contains(commands, c => c.FileName == "hyprctl" && c.Arguments is ["dispatch", "focuswindow", "class:^(Cursor|cursor)$"]);
        Assert.Contains(commands, c => c.FileName == "swaymsg" && c.Arguments is ["[app_id=\"Cursor\"]", "focus"]);
        Assert.Contains(commands, c => c.FileName == "wmctrl" && c.Arguments is ["-a", "Cursor"]);
        Assert.DoesNotContain(commands, c => c.Arguments.Any(a => a.Contains("Visual Studio Code") || a == "code"));
    }

    [Fact]
    public void Linux_DefaultFamily_KeepsTheEarlierVsCodeCommands()
    {
        var commands = UnixHostWindowFocus.BuildLinuxCommands(null, displayBackend: "Wayland", getEnv: k => k == "HYPRLAND_INSTANCE_SIGNATURE" ? "set" : null);

        Assert.Contains(commands, c => c.FileName == "hyprctl" && c.Arguments is ["dispatch", "focuswindow", "class:^(code|Code|code-url-handler|VSCodium)$"]);
        Assert.Contains(commands, c => c.FileName == "xdotool" && c.Arguments is ["search", "--onlyvisible", "--class", "code", "windowactivate"]);
    }

    [Fact]
    public void MacOs_PassesTheEditorsAppNamesAfterTheHint_AndHasNothingForAnEditorWithoutMacApps()
    {
        var cmd = Assert.Single(UnixHostWindowFocus.BuildMacOsCommands("WonderBuild", HostEditorProfiles.Cursor));
        Assert.Equal(new[] { "--", "WonderBuild", "Cursor" }, cmd.Arguments.Skip(2));

        Assert.Empty(UnixHostWindowFocus.BuildMacOsCommands("WonderBuild", HostEditorProfiles.VisualStudio));
    }
}
