using Godot;

namespace WonderBuild.Brain.Godot.Views.Components;

/// <summary>
/// A line parchment scroll drawn as strokes, mirroring the WPF attach button's Path (16x16, 1.5 px round-capped
/// stroke). Colour follows the parent button's font colour for its normal, hover and disabled states.
/// </summary>
public partial class PromptBarAttachGlyph : Control
{
    private const float StrokeWidth = 1.5f;
    private const float Half = 8f; // the WPF path is laid out in a 16x16 box; draw around its centre
    private const int ArcPoints = 16;

    private Button? _button;

    public override void _Ready()
    {
        MouseFilter = MouseFilterEnum.Ignore;
    }

    public override void _EnterTree()
    {
        base._EnterTree();
        if (_button != null) return;
        _button = GetParent() as Button;
        if (_button != null)
        {
            // The button redraws on every hover/press/disabled change; follow it.
            _button.Draw += QueueRedraw;
        }
    }

    public override void _ExitTree()
    {
        if (_button != null)
        {
            _button.Draw -= QueueRedraw;
            _button = null;
        }
        base._ExitTree();
    }

    public override void _Draw()
    {
        Color color = ResolveColor();
        DrawSetTransform((Size * 0.5f).Round(), 0f, Vector2.One);

        // Same segments as the WPF Path, in its 16x16 coordinates shifted to the centre.
        // Godot arc angles: 0 = +x, increasing clockwise on screen (y down).
        Vector2 P(float x, float y) => new(x - Half, y - Half);
        const float r = 1.5f;
        const float halfPi = Mathf.Pi * 0.5f;

        // Sheet: left edge, bottom curl, bottom edge, bottom-right curl, right edge.
        DrawLine(P(5f, 4.5f), P(5f, 12.5f), color, StrokeWidth, true);
        DrawArc(P(6.5f, 12.5f), r, Mathf.Pi, halfPi, ArcPoints, color, StrokeWidth, true);
        DrawLine(P(6.5f, 14f), P(13f, 14f), color, StrokeWidth, true);
        DrawArc(P(13f, 12.5f), r, halfPi, Mathf.Pi, ArcPoints, color, StrokeWidth, true);
        DrawLine(P(11.5f, 12.5f), P(11.5f, 3.5f), color, StrokeWidth, true);

        // Top roll: top edge, right bend, left curl back into the sheet.
        DrawLine(P(3.5f, 2f), P(10f, 2f), color, StrokeWidth, true);
        DrawArc(P(10f, 3.5f), r, -halfPi, 0f, ArcPoints, color, StrokeWidth, true);
        DrawArc(P(3.5f, 3.5f), r, -halfPi, -3f * halfPi, ArcPoints, color, StrokeWidth, true);
        DrawLine(P(3.5f, 5f), P(5f, 5f), color, StrokeWidth, true);

        // Two lines of writing.
        DrawLine(P(7f, 7f), P(9.5f, 7f), color, StrokeWidth, true);
        DrawLine(P(7f, 9.5f), P(9.5f, 9.5f), color, StrokeWidth, true);

        // Round caps and the left corner join, as StrokeLineCap/StrokeLineJoin="Round" in WPF.
        float cap = StrokeWidth * 0.5f;
        foreach (Vector2 end in new[] { P(5f, 4.5f), P(5f, 5f), P(7f, 7f), P(9.5f, 7f), P(7f, 9.5f), P(9.5f, 9.5f) })
        {
            DrawCircle(end, cap, color, true, -1f, true);
        }
    }

    private Color ResolveColor()
    {
        if (_button == null)
        {
            return GetThemeColor("font_color", "Button");
        }

        if (_button.Disabled)
        {
            return _button.GetThemeColor("font_disabled_color");
        }

        return _button.IsHovered() ? _button.GetThemeColor("font_hover_color") : _button.GetThemeColor("font_color");
    }
}
