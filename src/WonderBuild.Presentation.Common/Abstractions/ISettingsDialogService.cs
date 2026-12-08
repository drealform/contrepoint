namespace WonderBuild.Presentation.Abstractions;

public interface ISettingsDialogService
{
    /// <summary>Opens Settings, on <paramref name="startTab"/> (a <see cref="SettingsTabNames"/> value) when given.</summary>
    bool? ShowDialog(string? startTab = null);
}

/// <summary>The Settings tabs a caller can open on: the WPF tab header and the Godot page name.</summary>
public static class SettingsTabNames
{
    public const string Licence = "Licence";
}
