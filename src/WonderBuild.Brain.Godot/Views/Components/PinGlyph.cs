using Godot;
using WonderBuild.Brain.Godot.Themes;

namespace WonderBuild.Brain.Godot.Views.Components;

/// <summary>
/// The icon of the always-on-top button: the push pin line icon (LineIcons.Pushpin, 16x16 grid: cap, body, collar and
/// needle), stroked in the text colours like WPF: secondary, bright on hover and while pinned. The pinned state shows in
/// the button's own frame, so the pin itself has no colour.
/// </summary>
internal sealed partial class PinGlyph : Control
{
    private const float GlyphSize = 12f;
    private const float GridSize = 16f;
    private const float StrokeWidth = 1.2f;

    // The strokes of LineIcons.Pushpin: M5.5,1.8 L10.5,1.8 M6.6,1.8 L6.6,6.6 M9.4,1.8 L9.4,6.6
    // M6.6,6.6 L4.2,9.2 L11.8,9.2 L9.4,6.6 M8,9.2 L8,14.6.
    private static readonly Vector2[][] Strokes =
    {
        new Vector2[] { new(5.5f, 1.8f), new(10.5f, 1.8f) },
        new Vector2[] { new(6.6f, 1.8f), new(6.6f, 6.6f) },
        new Vector2[] { new(9.4f, 1.8f), new(9.4f, 6.6f) },
        new Vector2[] { new(6.6f, 6.6f), new(4.2f, 9.2f), new(11.8f, 9.2f), new(9.4f, 6.6f) },
        new Vector2[] { new(8f, 9.2f), new(8f, 14.6f) }
    };

    private Button? _button;

    public override void _Ready()
    {
        MouseFilter = MouseFilterEnum.Ignore;
        SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
        _button = GetParent() as Button;
        if (_button == null) return;
        _button.MouseEntered += QueueRedraw;
        _button.MouseExited += QueueRedraw;
        _button.Toggled += OnToggled;
    }

    public override void _ExitTree()
    {
        if (_button != null && IsInstanceValid(_button))
        {
            _button.MouseEntered -= QueueRedraw;
            _button.MouseExited -= QueueRedraw;
            _button.Toggled -= OnToggled;
        }
        base._ExitTree();
    }

    public override void _Draw()
    {
        bool bright = _button?.ButtonPressed == true || _button?.IsHovered() == true;
        Color color = bright ? WpfColors.TextBright : WpfColors.TextSecondary;

        float scale = GlyphSize / GridSize;
        Vector2 origin = (Size - new Vector2(GlyphSize, GlyphSize)) * 0.5f;
        foreach (var stroke in Strokes)
        {
            var points = new Vector2[stroke.Length];
            for (int i = 0; i < stroke.Length; i++) points[i] = origin + stroke[i] * scale;
            DrawPolyline(points, color, StrokeWidth, true);
        }
    }

    private void OnToggled(bool pressed) => QueueRedraw();
}
