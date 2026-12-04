using Godot;
using WonderBuild.Brain.Godot.Themes;

namespace WonderBuild.Brain.Godot.Views.Components;

internal enum WindowCaptionGlyphKind
{
    Minimize,
    Maximize,
    Restore,
    Close
}

/// <summary>
/// Vector stroke glyphs for the window caption buttons, mirroring the WPF MainWindow Paths
/// (10x10 logical box, 1.2 px stroke) so both shells render identical crisp icons on every theme and font.
/// </summary>
internal partial class WindowCaptionGlyph : Control
{
    private const float StrokeWidth = 1.2f;

    private readonly Vector2[] _restoreBack = new Vector2[4];
    private WindowCaptionGlyphKind _kind;
    private Color _glyphColor = WpfColors.TextSecondary;

    public WindowCaptionGlyphKind Kind
    {
        get => _kind;
        set
        {
            if (_kind == value) return;
            _kind = value;
            QueueRedraw();
        }
    }

    public Color GlyphColor
    {
        get => _glyphColor;
        set
        {
            if (_glyphColor == value) return;
            _glyphColor = value;
            QueueRedraw();
        }
    }

    public override void _Ready()
    {
        MouseFilter = MouseFilterEnum.Ignore;
        SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
    }

    public override void _Draw()
    {
        Vector2 origin = ((Size - new Vector2(10f, 10f)) * 0.5f).Round();

        switch (_kind)
        {
            case WindowCaptionGlyphKind.Minimize:
                DrawLine(origin + new Vector2(0f, 5f), origin + new Vector2(10f, 5f), _glyphColor, StrokeWidth, true);
                break;

            case WindowCaptionGlyphKind.Maximize:
                DrawRect(new Rect2(origin + new Vector2(1f, 1f), new Vector2(8f, 8f)), _glyphColor, false, StrokeWidth, true);
                break;

            case WindowCaptionGlyphKind.Restore:
                _restoreBack[0] = origin + new Vector2(3f, 1f);
                _restoreBack[1] = origin + new Vector2(9f, 1f);
                _restoreBack[2] = origin + new Vector2(9f, 7f);
                _restoreBack[3] = origin + new Vector2(7f, 7f);
                DrawPolyline(_restoreBack, _glyphColor, StrokeWidth, true);
                DrawRect(new Rect2(origin + new Vector2(1f, 3f), new Vector2(6f, 6f)), _glyphColor, false, StrokeWidth, true);
                break;

            case WindowCaptionGlyphKind.Close:
                DrawLine(origin + new Vector2(1.5f, 1.5f), origin + new Vector2(8.5f, 8.5f), _glyphColor, StrokeWidth, true);
                DrawLine(origin + new Vector2(8.5f, 1.5f), origin + new Vector2(1.5f, 8.5f), _glyphColor, StrokeWidth, true);
                break;
        }
    }
}
