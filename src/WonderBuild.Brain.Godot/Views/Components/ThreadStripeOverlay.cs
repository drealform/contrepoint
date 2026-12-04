using Godot;

namespace WonderBuild.Brain.Godot.Views.Components;

/// <summary>
/// Draws a vertical file-thread stripe along the left edge of its host plate (inside the plate border),
/// so a file card and its change cards read as one thread.
/// </summary>
public partial class ThreadStripeOverlay : Control
{
    private const float StripeWidth = 3.0f;
    private const float VerticalInset = 3.0f;

    private Color _stripeColor;
    private Vector2 _plateInsetTopLeft;
    private Vector2 _plateInsetBottomRight;
    private float _borderLeft;
    private float _borderTop;
    private float _borderBottom;

    public ThreadStripeOverlay()
    {
        MouseFilter = MouseFilterEnum.Ignore;
        SetAnchorsPreset(LayoutPreset.FullRect);
    }

    public ThreadStripeOverlay(Color stripeColor) : this()
    {
        _stripeColor = stripeColor;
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
        float top = -_plateInsetTopLeft.Y + _borderTop + VerticalInset;
        float bottom = Size.Y + _plateInsetBottomRight.Y - _borderBottom - VerticalInset;
        if (bottom - top < 4.0f) return;

        float left = -_plateInsetTopLeft.X + _borderLeft;
        DrawRect(new Rect2(left, top, StripeWidth, bottom - top), _stripeColor);
    }

    private void ResolvePlateInsets()
    {
        if (GetParent() is PanelContainer host && host.GetThemeStylebox("panel") is StyleBox plate)
        {
            _plateInsetTopLeft = new Vector2(plate.GetMargin(Side.Left), plate.GetMargin(Side.Top));
            _plateInsetBottomRight = new Vector2(plate.GetMargin(Side.Right), plate.GetMargin(Side.Bottom));
            if (plate is StyleBoxFlat flat)
            {
                _borderLeft = flat.BorderWidthLeft;
                _borderTop = flat.BorderWidthTop;
                _borderBottom = flat.BorderWidthBottom;
            }

            return;
        }

        _plateInsetTopLeft = Vector2.Zero;
        _plateInsetBottomRight = Vector2.Zero;
        _borderLeft = 0f;
        _borderTop = 0f;
        _borderBottom = 0f;
    }
}
