namespace WonderBuild.Presentation.Abstractions;

public interface ISettingsDialogService
{
    /// <summary>
    /// Opens Settings, on <paramref name="startTab"/> (a <see cref="SettingsTabNames"/> value) when given. INVARIANT: the
    /// task completes when Settings closes, with true only when it was saved. A shell whose Settings is not a blocking
    /// window (Godot's overlay) therefore cannot answer when it opens it.
    /// </summary>
    System.Threading.Tasks.Task<bool?> ShowDialogAsync(string? startTab = null);
}

/// <summary>The Settings tabs a caller can open on: the Godot page name, and the WPF tab's automation id without "Settings." and "Tab".</summary>
public static class SettingsTabNames
{
    public const string Licence = "Licence";
    public const string Audio = "Audio";
}
