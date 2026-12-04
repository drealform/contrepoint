using System;
using System.Collections.Generic;
using WonderBuild.Presentation.Common.Interop;
using Xunit;

namespace WonderBuild.Presentation.Tests;

public class UnixHostWindowFocusTests
{
    [Fact]
    public void BuildMacOsCommands_PassesHintAsArgvWithoutScriptInterpolation()
    {
        string specialHint = "my\"project\\name";
        var commands = UnixHostWindowFocus.BuildMacOsCommands(specialHint);

        var cmd = Assert.Single(commands);
        Assert.Equal("osascript", cmd.FileName);
        Assert.Equal("-e", cmd.Arguments[0]);
        Assert.DoesNotContain(specialHint, cmd.Arguments[1]);
        Assert.Equal("--", cmd.Arguments[2]);
        Assert.Equal(specialHint, cmd.Arguments[3]);
    }

    [Fact]
    public void BuildMacOsCommands_NullHint_PassesEmptyArg()
    {
        var original = Environment.GetEnvironmentVariable("WB_WORKSPACE_NAME");
        try
        {
            Environment.SetEnvironmentVariable("WB_WORKSPACE_NAME", null);
            var cmd = Assert.Single(UnixHostWindowFocus.BuildMacOsCommands(null));
            Assert.Equal("--", cmd.Arguments[2]);
            Assert.Equal(string.Empty, cmd.Arguments[3]);
        }
        finally
        {
            Environment.SetEnvironmentVariable("WB_WORKSPACE_NAME", original);
        }
    }

    [Fact]
    public void BuildLinuxCommands_X11_UsesWmctrlAndEscapedXdotoolWithoutWaylandTools()
    {
        var commands = UnixHostWindowFocus.BuildLinuxCommands(
            "repo.v2",
            displayBackend: "X11",
            getEnv: _ => null);

        Assert.DoesNotContain(commands, c => c.FileName is "kdotool" or "hyprctl" or "swaymsg");
        Assert.Contains(commands, c => c.FileName == "wmctrl" && c.Arguments is ["-a", "repo.v2"]);
        Assert.Contains(commands, c => c.FileName == "xdotool" && c.Arguments is ["search", "--onlyvisible", "--name", @"repo\.v2", "windowactivate"]);
        Assert.Contains(commands, c => c.FileName == "wmctrl" && c.Arguments is ["-a", "Visual Studio Code"]);
        Assert.Contains(commands, c => c.FileName == "wmctrl" && c.Arguments is ["-a", "VSCodium"]);
    }

    [Fact]
    public void BuildLinuxCommands_Wayland_IncludesActiveCompositorAndXWaylandFallbacks()
    {
        var env = new Dictionary<string, string?>
        {
            ["WAYLAND_DISPLAY"] = "wayland-0",
            ["HYPRLAND_INSTANCE_SIGNATURE"] = "sig123",
            ["SWAYSOCK"] = "/run/user/1000/sway-ipc.sock"
        };

        var commands = UnixHostWindowFocus.BuildLinuxCommands(
            "my\"app",
            displayBackend: "Wayland",
            getEnv: k => env.GetValueOrDefault(k));

        Assert.Contains(commands, c => c.FileName == "kdotool" && c.Arguments is ["search", "--name", "my\"app", "windowactivate"]);
        Assert.Contains(commands, c => c.FileName == "hyprctl" && c.Arguments is ["dispatch", "focuswindow", "title:my\"app"]);
        Assert.Contains(commands, c => c.FileName == "swaymsg" && c.Arguments is ["[title=\"my\\\"app\"]", "focus"]);
        Assert.Contains(commands, c => c.FileName == "wmctrl" && c.Arguments is ["-a", "my\"app"]);
    }

    [Fact]
    public void BuildLinuxCommands_WaylandWithoutHyprOrSwayEnv_OmitsHyprctlAndSwaymsg()
    {
        var commands = UnixHostWindowFocus.BuildLinuxCommands(
            "WonderBuild",
            displayBackend: "Wayland",
            getEnv: _ => null);

        Assert.Contains(commands, c => c.FileName == "kdotool");
        Assert.DoesNotContain(commands, c => c.FileName is "hyprctl" or "swaymsg");
    }

    [Fact]
    public void TryFocus_ShortCircuitsOnFirstSuccessAndHandlesAllFailure()
    {
        var commands = new[]
        {
            new UnixHostWindowFocus.FocusCommand("cmd1", []),
            new UnixHostWindowFocus.FocusCommand("cmd2", []),
            new UnixHostWindowFocus.FocusCommand("cmd3", [])
        };

        var visited = new List<string>();
        bool result = UnixHostWindowFocus.TryFocus(commands, c =>
        {
            visited.Add(c.FileName);
            return c.FileName == "cmd2";
        });

        Assert.True(result);
        Assert.Equal(["cmd1", "cmd2"], visited);
        Assert.False(UnixHostWindowFocus.TryFocus(commands, _ => false));
        Assert.False(UnixHostWindowFocus.TryFocus([], _ => true));
    }
}
