namespace WonderBuild.Presentation.Common;

/// <summary>
/// The app's action and object icons: line art in the same Renaissance drafting style as <see cref="SettingsTabIcons"/>,
/// one source for both front ends. Each is SVG path data on a 16 x 16 grid, drawn as a stroke only (no fill) in the
/// caller's colour. WPF parses it as a Geometry; Godot renders it as an SVG (<see cref="SettingsTabIcons.ToSvg"/>).
/// Each icon means one thing: none repeats a settings tab icon, so a glyph never points at two features.
/// </summary>
public static class LineIcons
{
    /// <summary>Settings: a plain gear, eight teeth around a hub (the usual settings sign, no colour of its own).</summary>
    public const string Gear =
        "M6.74,2.95 L7.03,1.07 L8.97,1.07 L9.26,2.95 L10.68,3.54 L12.21,2.41 L13.59,3.79 L12.46,5.32 L13.05,6.74 " +
        "L14.93,7.03 L14.93,8.97 L13.05,9.26 L12.46,10.68 L13.59,12.21 L12.21,13.59 L10.68,12.46 L9.26,13.05 " +
        "L8.97,14.93 L7.03,14.93 L6.74,13.05 L5.32,12.46 L3.79,13.59 L2.41,12.21 L3.54,10.68 L2.95,9.26 L1.07,8.97 " +
        "L1.07,7.03 L2.95,6.74 L3.54,5.32 L2.41,3.79 L3.79,2.41 L5.32,3.54 Z " +
        "M5.8,8 A2.2,2.2 0 1,1 10.2,8 A2.2,2.2 0 1,1 5.8,8 Z";

    /// <summary>
    /// Always on top: a plain push pin, upright: its cap, body, collar and needle. Straight lines only, so the Godot
    /// pin button draws the same segments itself (PinGlyph).
    /// </summary>
    public const string Pushpin =
        "M5.5,1.8 L10.5,1.8 M6.6,1.8 L6.6,6.6 M9.4,1.8 L9.4,6.6 " +
        "M6.6,6.6 L4.2,9.2 L11.8,9.2 L9.4,6.6 M8,9.2 L8,14.6";

    /// <summary>Apply: a wax seal with its two ribbon tails, the change set sealed into the code.</summary>
    public const string WaxSeal =
        "M3,7 A5,5 0 1,1 13,7 A5,5 0 1,1 3,7 Z " +
        "M5.6,7 A2.4,2.4 0 1,1 10.4,7 A2.4,2.4 0 1,1 5.6,7 Z " +
        "M5.8,11.5 L4.8,15 L6.6,14.2 M10.2,11.5 L11.2,15 L9.4,14.2";

    /// <summary>Read aloud: a lyre, its arms, yoke and three strings.</summary>
    public const string Lyre =
        "M5.5,13.5 C2,11 2,6 3.5,4 C4.3,3 3.8,1.8 3,1.6 M10.5,13.5 C14,11 14,6 12.5,4 C11.7,3 12.2,1.8 13,1.6 " +
        "M5.5,13.5 L10.5,13.5 M3.4,4.3 L12.6,4.3 " +
        "M6.5,4.3 L6.5,13.5 M8,4.3 L8,13.5 M9.5,4.3 L9.5,13.5";

    /// <summary>Pause reading: two bars.</summary>
    public const string Pause = "M5.5,3 L5.5,13 M10.5,3 L10.5,13";

    /// <summary>Resume reading: a triangle pointing right.</summary>
    public const string Play = "M5,2.8 L12.5,8 L5,13.2 Z";

    /// <summary>Stop reading: a square.</summary>
    public const string Stop = "M4,4 L12,4 L12,12 L4,12 Z";

    /// <summary>Collapse the reading pill: a chevron pointing left.</summary>
    public const string ChevronLeft = "M10,3 L5,8 L10,13";

    /// <summary>Copy: two folio leaves, the copy lying over the original.</summary>
    public const string Folios =
        "M5.2,4.8 L5.2,1.8 L11.2,1.8 L13.2,3.8 L13.2,11.2 L10.8,11.2 M11.2,1.8 L11.2,3.8 L13.2,3.8 " +
        "M2.8,4.8 L8.8,4.8 L10.8,6.8 L10.8,14.2 L2.8,14.2 Z M8.8,4.8 L8.8,6.8 L10.8,6.8";

    /// <summary>A file: one folio leaf with a turned corner and lines of script.</summary>
    public const string Folio =
        "M3.5,1.5 L9.5,1.5 L12.5,4.5 L12.5,14.5 L3.5,14.5 Z M9.5,1.5 L9.5,4.5 L12.5,4.5 " +
        "M5.5,7.5 L10.5,7.5 M5.5,9.8 L10.5,9.8 M5.5,12.1 L8.8,12.1";

    /// <summary>Search and inspection: Galileo's telescope on its tripod.</summary>
    public const string Telescope =
        "M2,8.8 L12.2,2.8 L13.6,5.2 L3.4,11.2 Z M4.4,7.4 L5.8,9.8 " +
        "M8.4,8.2 L5.4,14.8 M8.4,8.2 L11.4,14.8";

    /// <summary>Fit to view: Dürer's drawing frame, the grid a draughtsman sets the whole scene in.</summary>
    public const string DurerFrame =
        "M2,2 L14,2 L14,14 L2,14 Z M6,2 L6,14 M10,2 L10,14 M2,6 L14,6 M2,10 L14,10";

    /// <summary>Browse for a folder or file: a scroll case (capsa) with rolls standing in it.</summary>
    public const string ScrollCase =
        "M4,4 L4,13.4 A4,1.6 0 0,0 12,13.4 L12,4 " +
        "M4,4 A4,1.6 0 0,1 12,4 A4,1.6 0 0,1 4,4 Z " +
        "M6.2,3.4 L6.2,1.4 M8,3.6 L8,0.9 M9.8,3.4 L9.8,1.6";

    /// <summary>Attach, and an attachment: a parchment scroll (drawn at stroke 1.5 on the prompt bar's attach button).</summary>
    public const string Scroll =
        "M5,4.5 L5,12.5 A1.5,1.5 0 0,0 6.5,14 L13,14 A1.5,1.5 0 0,1 11.5,12.5 L11.5,4.5 " +
        "M3.5,2 L10,2 A1.5,1.5 0 0,1 11.5,3.5 L11.5,4.5 M3.5,2 A1.5,1.5 0 0,0 3.5,5 L5,5 M7,7 L9.5,7 M7,9.5 L9.5,9.5";

    /// <summary>Defense: a heater shield parted down the middle.</summary>
    public const string Shield =
        "M8,1.6 L13.6,3.4 L13.6,7.6 C13.6,11 11.2,13.2 8,14.6 C4.8,13.2 2.4,11 2.4,7.6 L2.4,3.4 Z M8,1.6 L8,14.6";

    /// <summary>An image: a framed panel on its easel.</summary>
    public const string Easel =
        "M3,2.5 L13,2.5 L13,10.5 L3,10.5 Z M4.6,9 L7,6 L9,8 L10.5,6.6 L11.6,8 " +
        "M5.5,10.5 L4,15 M10.5,10.5 L12,15 M8,1 L8,2.5";
}
