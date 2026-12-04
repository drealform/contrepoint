using Godot;

namespace WonderBuild.Brain.Godot.Views.Components;

/// <summary>
/// The bookmark sign of a change card: the WPF ribbon Path (10x14, notched at the bottom) drawn in one color. A color
/// emoji would ignore the theme's color.
/// </summary>
internal sealed partial class BookmarkGlyph : Control
{
    private static readonly Vector2[] Ribbon =
    {
        new(0f, 0f), new(10f, 0f), new(10f, 14f), new(5f, 10f), new(0f, 14f)
    };

    private readonly Color _color;

    public BookmarkGlyph(Color color)
    {
        _color = color;
        CustomMinimumSize = new Vector2(10f, 14f);
        SizeFlagsVertical = SizeFlags.ShrinkCenter;
        MouseFilter = MouseFilterEnum.Pass;
        TooltipText = "Bookmarked";
    }

    public override void _Draw() => DrawColoredPolygon(Ribbon, _color);
}
