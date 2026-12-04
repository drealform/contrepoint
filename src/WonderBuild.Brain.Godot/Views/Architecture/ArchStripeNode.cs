using Godot;

namespace WonderBuild.Brain.Godot.Views;

/// <summary>
/// The subsystem colour stripe on a plan or file card (Architecture DAG): a 4 px rounded bar drawn on the card's left
/// edge, outside the card's content layout, ignoring the mouse. Added only when the card has ▣ chips.
/// </summary>
internal sealed partial class ArchStripeNode : Control
{
    private readonly Color _color;

    public ArchStripeNode(Color color)
    {
        _color = color;
        MouseFilter = MouseFilterEnum.Ignore;
    }

    public override void _Ready()
    {
        if (GetParent() is Control card) card.Resized += QueueRedraw;
    }

    public override void _ExitTree()
    {
        if (GetParent() is Control card) card.Resized -= QueueRedraw;
    }

    public override void _Draw()
    {
        if (GetParent() is not Control card) return;
        var origin = -Position; // the card's top-left in this node's coordinates
        float height = Mathf.Max(0f, card.Size.Y - 14f);
        DrawRect(new Rect2(origin + new Vector2(1.5f, 7f), new Vector2(4f, height)), _color, true);
    }
}
