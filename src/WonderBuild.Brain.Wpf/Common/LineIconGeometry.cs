using System.Windows.Media;
using WonderBuild.Presentation.Common;

namespace WonderBuild.Brain.Wpf.Common;

/// <summary>
/// The shared line icons (<see cref="LineIcons"/>) as frozen geometries for XAML (x:Static). Draw them as a stroke only,
/// like the settings tab icons: a 16 x 16 Path, StrokeThickness 1.2, round caps and joins, no fill.
/// </summary>
public static class LineIconGeometry
{
    public static Geometry Armillary { get; } = Create(LineIcons.Armillary);
    public static Geometry Polaris { get; } = Create(LineIcons.Polaris);
    public static Geometry WaxSeal { get; } = Create(LineIcons.WaxSeal);
    public static Geometry Lyre { get; } = Create(LineIcons.Lyre);
    public static Geometry Folios { get; } = Create(LineIcons.Folios);
    public static Geometry Folio { get; } = Create(LineIcons.Folio);
    public static Geometry Telescope { get; } = Create(LineIcons.Telescope);
    public static Geometry DurerFrame { get; } = Create(LineIcons.DurerFrame);
    public static Geometry ScrollCase { get; } = Create(LineIcons.ScrollCase);
    public static Geometry Scroll { get; } = Create(LineIcons.Scroll);
    public static Geometry Shield { get; } = Create(LineIcons.Shield);
    public static Geometry Easel { get; } = Create(LineIcons.Easel);

    private static Geometry Create(string pathData)
    {
        var geometry = Geometry.Parse(pathData);
        geometry.Freeze();
        return geometry;
    }
}
