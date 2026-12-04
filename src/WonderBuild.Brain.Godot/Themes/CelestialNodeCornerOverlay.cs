using System;
using Godot;
using WonderBuild.Core.Configuration;

namespace WonderBuild.Brain.Godot.Themes;

/// <summary>
/// Vector overlay that draws the inner hairline plate bevel plus the top-left and bottom-right engraved
/// celestial corner ornaments matching the active <see cref="CelestialGraphTheme"/> (Copernicus, Cellarius,
/// Astrolabe, Conatus, Aquinas, Tabula Rasa), at parity with WPF's StagingNodeRootPlateStyle in GraphCoreStyles.xaml.
/// When hosted inside a <see cref="PanelContainer"/>, geometry is projected onto the plate's outer edge
/// rather than the padded content rect.
/// </summary>
[GlobalClass]
public partial class CelestialNodeCornerOverlay : Control
{
    private const float OrnamentMargin = 3.0f;
    private const float OrnamentThickness = 1.1f;
    private const float OrnamentOpacity = 0.85f;
    private const float BevelOpacity = 0.7f;

    private readonly Vector2[] _squareBuffer = new Vector2[4];
    private CelestialGraphTheme _celestialTheme = CelestialGraphTheme.CopernicanHeliocentric;
    private Color _borderColor = new(0.83f, 0.69f, 0.22f, 0.85f);
    private Color _bevelColor = Colors.Transparent;
    private float _bevelCornerRadius;
    private Vector2 _plateInsetTopLeft;
    private Vector2 _plateInsetBottomRight;

    public CelestialGraphTheme CelestialTheme
    {
        get => _celestialTheme;
        set
        {
            if (_celestialTheme != value)
            {
                _celestialTheme = value;
                QueueRedraw();
            }
        }
    }

    public Color BorderColor
    {
        get => _borderColor;
        set
        {
            if (_borderColor != value)
            {
                _borderColor = value;
                QueueRedraw();
            }
        }
    }

    public CelestialNodeCornerOverlay()
    {
        MouseFilter = MouseFilterEnum.Ignore;
        SetAnchorsPreset(LayoutPreset.FullRect);
    }

    public CelestialNodeCornerOverlay(CelestialGraphTheme theme, Color borderColor) : this()
    {
        _celestialTheme = theme;
        _borderColor = borderColor;
    }

    public CelestialNodeCornerOverlay(CelestialGraphTheme theme, Color borderColor, Color bevelColor, float bevelCornerRadius)
        : this(theme, borderColor)
    {
        _bevelColor = bevelColor;
        _bevelCornerRadius = Math.Max(0.0f, bevelCornerRadius);
    }

    public override void _Notification(int what)
    {
        base._Notification(what);
        if (what == NotificationResized)
        {
            ResolvePlateInsets();
            QueueRedraw();
        }
    }

    public override void _Draw()
    {
        var topLeft = -_plateInsetTopLeft;
        var bottomRight = Size + _plateInsetBottomRight;
        var plateSize = bottomRight - topLeft;
        if (plateSize.X < 20.0f || plateSize.Y < 20.0f) return;

        if (_bevelColor.A > 0.0f)
        {
            var bevelRect = new Rect2(
                topLeft + new Vector2(OrnamentMargin, OrnamentMargin),
                plateSize - new Vector2(OrnamentMargin * 2.0f, OrnamentMargin * 2.0f));
            DrawRect(bevelRect, new Color(_bevelColor, _bevelColor.A * BevelOpacity), false, 1.0f, _bevelCornerRadius > 0.0f);
        }

        var strokeColor = new Color(_borderColor.R, _borderColor.G, _borderColor.B, OrnamentOpacity);
        DrawOrnamentAt(topLeft + new Vector2(OrnamentMargin, OrnamentMargin), 1.0f, 1.0f, strokeColor);
        DrawOrnamentAt(bottomRight - new Vector2(OrnamentMargin, OrnamentMargin), -1.0f, -1.0f, strokeColor);
    }

    private void ResolvePlateInsets()
    {
        if (GetParent() is PanelContainer host && host.GetThemeStylebox("panel") is StyleBox plate)
        {
            _plateInsetTopLeft = new Vector2(plate.GetMargin(Side.Left), plate.GetMargin(Side.Top));
            _plateInsetBottomRight = new Vector2(plate.GetMargin(Side.Right), plate.GetMargin(Side.Bottom));
            return;
        }

        _plateInsetTopLeft = Vector2.Zero;
        _plateInsetBottomRight = Vector2.Zero;
    }

    private void DrawOrnamentAt(Vector2 origin, float scaleX, float scaleY, Color color)
    {
        Vector2 Pt(float x, float y) => origin + new Vector2(x * scaleX, y * scaleY);

        switch (_celestialTheme)
        {
            case CelestialGraphTheme.CellariusHarmoniaMacrocosmica:
                // M 0,11 L 0,0 L 11,0 M 0,3 L 3,0 M 3,6 L 3,3 L 6,3
                DrawLine(Pt(0f, 11f), Pt(0f, 0f), color, OrnamentThickness, true);
                DrawLine(Pt(0f, 0f), Pt(11f, 0f), color, OrnamentThickness, true);
                DrawLine(Pt(0f, 3f), Pt(3f, 0f), color, OrnamentThickness, true);
                DrawLine(Pt(3f, 6f), Pt(3f, 3f), color, OrnamentThickness, true);
                DrawLine(Pt(3f, 3f), Pt(6f, 3f), color, OrnamentThickness, true);
                break;

            case CelestialGraphTheme.BrassAstrolabePlanisphere:
                // M 0,10 L 0,2.5 L 2.5,0 L 10,0 M 4.8,3.5 A 1.3,1.3 0 1 1 2.2,3.5 A 1.3,1.3 0 1 1 4.8,3.5 Z
                DrawLine(Pt(0f, 10f), Pt(0f, 2.5f), color, OrnamentThickness, true);
                DrawLine(Pt(0f, 2.5f), Pt(2.5f, 0f), color, OrnamentThickness, true);
                DrawLine(Pt(2.5f, 0f), Pt(10f, 0f), color, OrnamentThickness, true);
                DrawArc(Pt(3.5f, 3.5f), 1.3f, 0f, Mathf.Tau, 16, color, OrnamentThickness, true);
                break;

            case CelestialGraphTheme.RenaissanceCodexDrafting:
                DrawLine(Pt(0f, 11f), Pt(0f, 5f), color, OrnamentThickness, true);
                DrawLine(Pt(0f, 5f), Pt(5f, 0f), color, OrnamentThickness, true);
                DrawLine(Pt(5f, 0f), Pt(11f, 0f), color, OrnamentThickness, true);
                DrawLine(Pt(4f, 11f), Pt(4f, 7f), color, OrnamentThickness, true);
                DrawLine(Pt(4f, 7f), Pt(7f, 4f), color, OrnamentThickness, true);
                DrawLine(Pt(7f, 4f), Pt(11f, 4f), color, OrnamentThickness, true);
                break;

            case CelestialGraphTheme.AquinasNaturalLaw:
                DrawLine(Pt(0f, 11f), Pt(0f, 0f), color, OrnamentThickness, true);
                DrawLine(Pt(0f, 0f), Pt(11f, 0f), color, OrnamentThickness, true);
                DrawLine(Pt(3f, 8f), Pt(3f, 3f), color, OrnamentThickness, true);
                DrawLine(Pt(3f, 3f), Pt(8f, 3f), color, OrnamentThickness, true);
                break;

            case CelestialGraphTheme.TabulaRasa:
                // M 0,11 L 0,0 L 11,0 M 0,3.5 L 3.5,0 M 2.5,4.5 L 4.5,2.5 L 6.5,4.5 L 4.5,6.5 Z
                DrawLine(Pt(0f, 11f), Pt(0f, 0f), color, OrnamentThickness, true);
                DrawLine(Pt(0f, 0f), Pt(11f, 0f), color, OrnamentThickness, true);
                DrawLine(Pt(0f, 3.5f), Pt(3.5f, 0f), color, OrnamentThickness, true);
                _squareBuffer[0] = Pt(2.5f, 4.5f);
                _squareBuffer[1] = Pt(4.5f, 2.5f);
                _squareBuffer[2] = Pt(6.5f, 4.5f);
                _squareBuffer[3] = Pt(4.5f, 6.5f);
                DrawColoredPolygon(_squareBuffer, color);
                break;

            case CelestialGraphTheme.CopernicanHeliocentric:
            default:
                // M 0,9 L 0,0 L 9,0 M 2.5,2.5 L 3.5,2.5 L 3.5,3.5 L 2.5,3.5 Z
                DrawLine(Pt(0f, 9f), Pt(0f, 0f), color, OrnamentThickness, true);
                DrawLine(Pt(0f, 0f), Pt(9f, 0f), color, OrnamentThickness, true);
                _squareBuffer[0] = Pt(2.5f, 2.5f);
                _squareBuffer[1] = Pt(3.8f, 2.5f);
                _squareBuffer[2] = Pt(3.8f, 3.8f);
                _squareBuffer[3] = Pt(2.5f, 3.8f);
                DrawColoredPolygon(_squareBuffer, color);
                break;
        }
    }
}
