namespace WonderBuild.Presentation.Common;

/// <summary>
/// The settings tabs' icons: line art in the app's celestial drafting style, one source for both front ends.
/// Each is SVG path data on a 16 x 16 grid, drawn as a stroke only (no fill) in the tab's text colour, so it follows
/// every theme and the tab's hover and selected states. WPF parses it as a Geometry; Godot renders it as an SVG.
/// </summary>
public static class SettingsTabIcons
{
    public const double Size = 16;
    public const double StrokeThickness = 1.2;

    /// <summary>General: an astrolabe dial, its rim, hub, four quarter marks and the alidade across it.</summary>
    public const string General =
        "M2.8,8 A5.2,5.2 0 1,1 13.2,8 A5.2,5.2 0 1,1 2.8,8 Z " +
        "M7,8 A1,1 0 1,1 9,8 A1,1 0 1,1 7,8 Z " +
        "M8,0.9 L8,2.6 M8,13.4 L8,15.1 M0.9,8 L2.6,8 M13.4,8 L15.1,8 " +
        "M4.6,11.4 L11.4,4.6";

    /// <summary>Models: a small constellation, the agent profiles linked as stars.</summary>
    public const string Models =
        "M1.65,12.4 A1.15,1.15 0 1,1 3.95,12.4 A1.15,1.15 0 1,1 1.65,12.4 Z " +
        "M4.45,5.2 A1.15,1.15 0 1,1 6.75,5.2 A1.15,1.15 0 1,1 4.45,5.2 Z " +
        "M9.45,7.4 A1.15,1.15 0 1,1 11.75,7.4 A1.15,1.15 0 1,1 9.45,7.4 Z " +
        "M12.05,2.6 A1.15,1.15 0 1,1 14.35,2.6 A1.15,1.15 0 1,1 12.05,2.6 Z " +
        "M11.25,13.2 A1.15,1.15 0 1,1 13.55,13.2 A1.15,1.15 0 1,1 11.25,13.2 Z " +
        "M3.217,11.328 L5.183,6.272 M6.653,5.663 L9.547,6.937 M11.148,6.389 L12.652,3.611 M10.941,8.498 L12.059,12.102";

    /// <summary>Pipeline: three bodies on one orbit above the horizon, the phases a prompt passes through.</summary>
    public const string Pipeline =
        "M2,12 A6,6 0 0,1 2.344,9.997 M3.437,8.103 A6,6 0 0,1 6.907,6.1 " +
        "M9.093,6.1 A6,6 0 0,1 12.563,8.103 M13.656,9.997 A6,6 0 0,1 14,12 " +
        "M1.704,9 A1.1,1.1 0 1,1 3.904,9 A1.1,1.1 0 1,1 1.704,9 Z " +
        "M6.9,6 A1.1,1.1 0 1,1 9.1,6 A1.1,1.1 0 1,1 6.9,6 Z " +
        "M12.096,9 A1.1,1.1 0 1,1 14.296,9 A1.1,1.1 0 1,1 12.096,9 Z " +
        "M1,14.2 L15,14.2";

    /// <summary>Audio: musica universalis, a source and the widening spheres of its sound.</summary>
    public const string Audio =
        "M2.5,8 A1.5,1.5 0 1,1 5.5,8 A1.5,1.5 0 1,1 2.5,8 Z " +
        "M6.314,5.242 A3.6,3.6 0 0,1 6.314,10.758 " +
        "M7.921,3.327 A6.1,6.1 0 0,1 7.921,12.673 " +
        "M9.528,1.412 A8.6,8.6 0 0,1 9.528,14.588";

    /// <summary>Workspace: a draftsman's dividers with their quadrant arc, measuring out the code.</summary>
    public const string Workspace =
        "M6.8,2.6 A1.2,1.2 0 1,1 9.2,2.6 A1.2,1.2 0 1,1 6.8,2.6 Z " +
        "M7.5,3.7 L3.6,14.6 M8.5,3.7 L12.4,14.6 " +
        "M5.175,10.2 A8.108,8.108 0 0,0 10.825,10.2";

    /// <summary>Appearance: a crescent moon with a small star in its hollow, the look of the sky rather than its mechanics.</summary>
    public const string Appearance =
        "M11,2.8 A6,6 0 1,0 13.2,11 A4.8,4.8 0 0,1 11,2.8 Z " +
        "M13,4.9 L13,7.5 M11.7,6.2 L14.3,6.2";

    /// <summary>What's new: a nova, a star that was not there before.</summary>
    public const string WhatsNew =
        "M8,1.4 L9.5,6.5 L14.6,8 L9.5,9.5 L8,14.6 L6.5,9.5 L1.4,8 L6.5,6.5 Z";

    /// <summary>About: an inscribed "i".</summary>
    public const string About =
        "M2,8 A6,6 0 1,1 14,8 A6,6 0 1,1 2,8 Z " +
        "M7.45,5.1 A0.55,0.55 0 1,1 8.55,5.1 A0.55,0.55 0 1,1 7.45,5.1 Z " +
        "M8,7.3 L8,11.2";

    /// <summary>Licence: a key, its bow, shaft and two bits.</summary>
    public const string Licence =
        "M1.9,8 A2.6,2.6 0 1,1 7.1,8 A2.6,2.6 0 1,1 1.9,8 Z " +
        "M7.1,8 L14.6,8 M12,8 L12,10.6 M14.6,8 L14.6,10.2";

    /// <summary>The icon as a standalone SVG drawn in <paramref name="strokeHex"/> (e.g. "#FFFFFF").</summary>
    public static string ToSvg(string pathData, string strokeHex) =>
        $"<svg xmlns=\"http://www.w3.org/2000/svg\" width=\"{Size}\" height=\"{Size}\" viewBox=\"0 0 {Size} {Size}\">" +
        $"<path d=\"{pathData}\" fill=\"none\" stroke=\"{strokeHex}\" stroke-width=\"{StrokeThickness.ToString(System.Globalization.CultureInfo.InvariantCulture)}\" " +
        "stroke-linecap=\"round\" stroke-linejoin=\"round\"/></svg>";
}
