using System;
using Godot;
using WonderBuild.Brain.Godot.Themes;

namespace WonderBuild.Brain.Godot.Views.Components;

/// <summary>
/// The icon of the always-on-top button: the Polaris line icon (LineIcons.Polaris, 16x16 grid: an eight-ray star
/// over a horizon arc), stroked in the button's state color (cyan when pinned, brighter on hover) like WPF.
/// </summary>
internal sealed partial class PinGlyph : Control
{
    private const float GlyphSize = 12f;
    private const float GridSize = 16f;
    private const float StrokeWidth = 1.2f;
    private const int ArcSegments = 12;
    private static readonly Color PinnedColor = GodotStyleFactory.ParseHex("#00F0FF");
    private static readonly Color PinnedHoverColor = GodotStyleFactory.ParseHex("#66F5FF");

    // The star rays of LineIcons.Polaris: M8,1.4 L8,9.2 M4.1,5.3 L11.9,5.3 M6.4,3.7 L9.6,6.9 M9.6,3.7 L6.4,6.9.
    private static readonly (Vector2 From, Vector2 To)[] Rays =
    {
        (new(8f, 1.4f), new(8f, 9.2f)),
        (new(4.1f, 5.3f), new(11.9f, 5.3f)),
        (new(6.4f, 3.7f), new(9.6f, 6.9f)),
        (new(9.6f, 3.7f), new(6.4f, 6.9f))
    };

    // The horizon of LineIcons.Polaris: M1.5,14.5 A9,9 0 0,1 14.5,14.5 (the short arc, bulging upward).
    private static readonly Vector2[] Horizon = BuildHorizon();

    private readonly Vector2[] _horizon = new Vector2[Horizon.Length];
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
        bool pinned = _button?.ButtonPressed == true;
        bool hovered = _button?.IsHovered() == true;
        Color color = pinned
            ? hovered ? PinnedHoverColor : PinnedColor
            : hovered ? WpfColors.TextBright : WpfColors.TextSecondary;

        float scale = GlyphSize / GridSize;
        Vector2 origin = (Size - new Vector2(GlyphSize, GlyphSize)) * 0.5f;
        foreach (var (from, to) in Rays)
        {
            DrawLine(origin + from * scale, origin + to * scale, color, StrokeWidth, true);
        }

        for (int i = 0; i < Horizon.Length; i++)
        {
            _horizon[i] = origin + Horizon[i] * scale;
        }
        DrawPolyline(_horizon, color, StrokeWidth, true);
    }

    private void OnToggled(bool pressed) => QueueRedraw();

    private static Vector2[] BuildHorizon()
    {
        // Chord (1.5,14.5)-(14.5,14.5), radius 9: the centre sits below the chord's midpoint.
        const float radius = 9f;
        var start = new Vector2(1.5f, 14.5f);
        var end = new Vector2(14.5f, 14.5f);
        float halfChord = (end.X - start.X) * 0.5f;
        var center = new Vector2((start.X + end.X) * 0.5f, start.Y + MathF.Sqrt(radius * radius - halfChord * halfChord));
        float startAngle = MathF.Atan2(start.Y - center.Y, start.X - center.X);
        float endAngle = MathF.Atan2(end.Y - center.Y, end.X - center.X);

        var points = new Vector2[ArcSegments + 1];
        for (int i = 0; i <= ArcSegments; i++)
        {
            float angle = startAngle + (endAngle - startAngle) * i / ArcSegments;
            points[i] = center + new Vector2(MathF.Cos(angle), MathF.Sin(angle)) * radius;
        }
        return points;
    }
}
