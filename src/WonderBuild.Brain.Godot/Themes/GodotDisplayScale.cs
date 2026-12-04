using System;
using Godot;

namespace WonderBuild.Brain.Godot.Themes;

/// <summary>
/// The Windows display scaling of the screen a window is on (1.5 at 150%). WPF applies it on its own (its sizes are
/// 1/96 inch); Godot sizes are screen pixels, so the Brain sets it as the window's content scale factor to match WPF.
/// DisplayServer.ScreenGetScale is 1 on Windows, so the scale comes from the screen's DPI.
/// </summary>
internal static class GodotDisplayScale
{
    private const float BaseDpi = 96f;

    public static float For(Window window)
    {
        int dpi = DisplayServer.ScreenGetDpi(window.CurrentScreen);
        return dpi > 0 ? Math.Clamp(dpi / BaseDpi, 1f, 4f) : 1f;
    }
}
