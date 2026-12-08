using Godot;

namespace WonderBuild.Brain.Godot.Views;

/// <summary>
/// A circled plus drawn as a shape: it leads the hidden-links badge ("(+) ←2 →1", ArchBusyLinks), so the badge reads as
/// links beyond the ones drawn. Drawn rather than typed, as the UI font's ⊕ comes out too small next to bold digits.
/// It takes its size from the row it sits in (the badge's label), so it follows the app's font size.
/// </summary>
internal sealed partial class ArchCirclePlusIcon : Control
{
    /// <summary>The icon's side as a share of the row height (the label's line height, a bit taller than its digits).</summary>
    private const float ShareOfRow = 0.78f;

    private readonly Color _color;

    /// <param name="color">The stroke: the badge's text colour.</param>
    public ArchCirclePlusIcon(Color color)
    {
        _color = color;
        MouseFilter = MouseFilterEnum.Pass;
        SizeFlagsVertical = SizeFlags.Fill;
        Resized += OnResized;
    }

    private void OnResized()
    {
        float side = Mathf.Round(Size.Y * ShareOfRow);
        if (!Mathf.IsEqualApprox(CustomMinimumSize.X, side)) CustomMinimumSize = new Vector2(side, 0);
        QueueRedraw();
    }

    public override void _Draw()
    {
        float side = Mathf.Min(Size.X, Size.Y * ShareOfRow);
        if (side <= 0) return;
        float width = Mathf.Max(1.2f, side * 0.13f);
        var center = Size / 2f;
        float radius = side / 2f - width / 2f;
        DrawArc(center, radius, 0f, Mathf.Tau, 32, _color, width, antialiased: true);
        float arm = radius * 0.5f;
        DrawLine(center - new Vector2(arm, 0), center + new Vector2(arm, 0), _color, width, antialiased: true);
        DrawLine(center - new Vector2(0, arm), center + new Vector2(0, arm), _color, width, antialiased: true);
    }
}
