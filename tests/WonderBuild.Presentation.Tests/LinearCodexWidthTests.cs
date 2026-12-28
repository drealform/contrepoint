using System;
using System.IO;
using WonderBuild.Presentation.Common;
using Xunit;

namespace WonderBuild.Presentation.Tests;

public class LinearCodexWidthTests
{
    [Theory]
    [InlineData(800f, 736f)]    // narrow: the view less 32 px each side
    [InlineData(1664f, 1600f)]  // exactly fills to the cap
    [InlineData(2000f, 1600f)]  // wide: capped, centred by the caller
    [InlineData(3456f, 1600f)]
    [InlineData(40f, 0f)]       // smaller than the margins: nothing left, never negative
    public void TheColumnFillsTheViewLessItsMargins_UpToTheCap(float view, float expected)
    {
        Assert.Equal(expected, LinearCodexWidth.Content(view));
    }
    /// <summary>
    /// The Godot Codex centres its column with margins taken from its own width. With sideways scrolling off, content
    /// wider than the column then widened the view on every layout, until the app hung (2026-12-28).
    /// </summary>
    [Fact]
    public void GodotCodex_ScrollsSideways_SoWideContentCannotWidenTheView()
    {
        string? folder = AppContext.BaseDirectory;
        while (folder != null && !File.Exists(Path.Combine(folder, "LICENSE"))) folder = Path.GetDirectoryName(folder);
        string scene = File.ReadAllText(Path.Combine(folder!, "src", "WonderBuild.Brain.Godot", "Scenes", "LinearManuscriptView.tscn"));

        int start = scene.IndexOf("[node name=\"ScrollContainer\" type=\"ScrollContainer\" parent=\".\"]", StringComparison.Ordinal);
        Assert.True(start >= 0);
        string node = scene[start..scene.IndexOf("[node ", start + 1, StringComparison.Ordinal)];

        Assert.DoesNotContain("horizontal_scroll_mode = 0", node);
    }
}
