using System.Windows.Media;
using WonderBuild.Presentation.Common;

namespace WonderBuild.Brain.Wpf.Common;

/// <summary>The shared settings tab icons (<see cref="SettingsTabIcons"/>) as frozen geometries for XAML (x:Static).</summary>
public static class SettingsTabIconGeometry
{
    public static Geometry General { get; } = Create(SettingsTabIcons.General);
    public static Geometry Models { get; } = Create(SettingsTabIcons.Models);
    public static Geometry Pipeline { get; } = Create(SettingsTabIcons.Pipeline);
    public static Geometry Audio { get; } = Create(SettingsTabIcons.Audio);
    public static Geometry Workspace { get; } = Create(SettingsTabIcons.Workspace);
    public static Geometry Appearance { get; } = Create(SettingsTabIcons.Appearance);
    public static Geometry WhatsNew { get; } = Create(SettingsTabIcons.WhatsNew);
    public static Geometry About { get; } = Create(SettingsTabIcons.About);
    public static Geometry Licence { get; } = Create(SettingsTabIcons.Licence);

    private static Geometry Create(string pathData)
    {
        var geometry = Geometry.Parse(pathData);
        geometry.Freeze();
        return geometry;
    }
}
