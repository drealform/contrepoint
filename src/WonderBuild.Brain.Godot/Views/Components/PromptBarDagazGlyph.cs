using Godot;
using WonderBuild.Brain.Godot.Themes;

namespace WonderBuild.Brain.Godot.Views.Components;

/// <summary>
/// The Dagaz rune drawn as strokes, mirroring the WPF focus button's Path (a bow-tie between two uprights,
/// 18x18 with a 2 px round-joined stroke), so both shells show the same glyph instead of a font fallback.
/// </summary>
public partial class PromptBarDagazGlyph : Control
{
    private const float HalfExtent = 8f; // 18 px box minus half the stroke on each side
    private const float StrokeWidth = 2f;

    private readonly Vector2[] _outline = new Vector2[5];
    private Color _glyphColor = WpfColors.AccentPrimary;

    public Color GlyphColor
    {
        get => _glyphColor;
        set
        {
            _glyphColor = value;
            QueueRedraw();
        }
    }

    public override void _Ready()
    {
        MouseFilter = MouseFilterEnum.Ignore;
    }

    public override void _Draw()
    {
        Vector2 c = (Size * 0.5f).Round();
        var topLeft = c + new Vector2(-HalfExtent, -HalfExtent);
        var topRight = c + new Vector2(HalfExtent, -HalfExtent);
        var bottomLeft = c + new Vector2(-HalfExtent, HalfExtent);
        var bottomRight = c + new Vector2(HalfExtent, HalfExtent);

        // Same order as the WPF Path: diagonal, right upright, diagonal, left upright (closed).
        _outline[0] = topLeft;
        _outline[1] = bottomRight;
        _outline[2] = topRight;
        _outline[3] = bottomLeft;
        _outline[4] = topLeft;
        DrawPolyline(_outline, _glyphColor, StrokeWidth, true);

        // Round joins, as StrokeLineJoin="Round" in WPF.
        float r = StrokeWidth * 0.5f;
        DrawCircle(topLeft, r, _glyphColor, true, -1f, true);
        DrawCircle(topRight, r, _glyphColor, true, -1f, true);
        DrawCircle(bottomLeft, r, _glyphColor, true, -1f, true);
        DrawCircle(bottomRight, r, _glyphColor, true, -1f, true);
    }
}
