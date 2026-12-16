using System;
using System.Globalization;
using System.IO;
using Godot;
using Serilog;
using WonderBuild.Core.Configuration;
using WonderBuild.Presentation.Common.Interop;

namespace WonderBuild.Brain.Godot.Adapters;

/// <summary>
/// Where the window opens. Godot creates the window, with its boot splash, before any of the app's code runs, so the
/// saved placement is also written as Godot settings to the project's settings override file (project.godot:
/// application/config/project_settings_override), which Godot reads at start: the splash then opens where the app will
/// be. The file is per Windows user, not per profile: only the default profile writes or uses it.
/// </summary>
internal static class GodotWindowStartPlacement
{
    private const string OverrideSetting = "application/config/project_settings_override";
    private const string WidthOverride = "display/window/size/window_width_override";

    /// <summary>The start-up window settings belong to this run: the default profile, with someone at the screen.</summary>
    public static bool AppliesToThisRun =>
        BrainLaunchOptions.Current.ProfileRoot == null && !BrainLaunchOptions.Current.IsUnattended;

    /// <summary>Godot opened the window from the saved placement (the override file existed and set a size).</summary>
    public static bool OpenedFromSavedPlacement => ProjectSettings.GetSetting(WidthOverride, 0).AsInt32() > 0;

    /// <summary>
    /// Writes <paramref name="placement"/> (outer bounds, frame borders included) as the window Godot opens next time.
    /// Godot places the borderless window's client area, so the native frame's invisible borders are taken off.
    /// </summary>
    public static void Write(SavedWindowPlacement placement, (int X, int Y) frameInsets)
    {
        if (!AppliesToThisRun) return;
        string setting = ProjectSettings.GetSetting(OverrideSetting, "").AsString();
        if (string.IsNullOrEmpty(setting)) return;

        int left = placement.Left + frameInsets.X;
        int width = placement.Width - (2 * frameInsets.X);
        int height = placement.Height - frameInsets.Y;
        if (width <= 0 || height <= 0) return;

        string text = string.Create(CultureInfo.InvariantCulture, $"""
            ; Written by Contrepoint: where the window opens next time (its saved placement). Safe to delete.
            [display]

            window/size/initial_position_type=0
            window/size/initial_position=Vector2i({left}, {placement.Top})
            window/size/window_width_override={width}
            window/size/window_height_override={height}
            window/size/mode={(placement.Maximized ? 2 : 0)}

            """);
        string path = ProjectSettings.GlobalizePath(setting);
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            string temporary = path + ".tmp";
            File.WriteAllText(temporary, text);
            File.Move(temporary, path, overwrite: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Log.Warning(ex, "[Window] Could not save where the window opens to {Path}.", path);
        }
    }
}
