using Godot;
using WonderBuild.Brain.Godot.Effects;

namespace WonderBuild.Brain.Godot.Views;

/// <summary>
/// The outline drawn around a staging file card that Architecture's "Show in Staging Area" picked: a thick ring a few
/// pixels outside the card with a soft halo, pulsing while shown (steady when visual effects are off). Takes no clicks.
/// </summary>
internal sealed partial class ArchLocatedOutlineNode : Control
{
    private const float Gap = 5f;
    private readonly Color _color;
    private double _time;

    public ArchLocatedOutlineNode(Color color)
    {
        _color = color;
        MouseFilter = MouseFilterEnum.Ignore;
        Visible = false;
    }

    public override void _Ready()
    {
        if (GetParent() is Control card) card.Resized += QueueRedraw;
        UpdateProcessing();
    }

    public override void _ExitTree()
    {
        if (GetParent() is Control card) card.Resized -= QueueRedraw;
    }

    public override void _Notification(int what)
    {
        if (what == NotificationVisibilityChanged) UpdateProcessing();
    }

    // Every file card has one of these; only a shown one with effects on needs a per-frame tick.
    private void UpdateProcessing() => SetProcess(IsVisibleInTree() && GodotVfxHelper.AreEffectsEnabled);

    public override void _Process(double delta)
    {
        // Decoration: holds its pulse while another app has focus, and stops redrawing once effects are turned off
        // (processing is only re-evaluated on visibility changes, so it can still be on here).
        if (!GodotFrameBudget.AnimateDecorations) return;
        _time += delta;
        QueueRedraw();
    }

    public override void _Draw()
    {
        if (GetParent() is not Control card) return;
        var origin = -Position; // the card's top-left in this node's coordinates
        var rect = new Rect2(origin - new Vector2(Gap, Gap), card.Size + new Vector2(Gap * 2, Gap * 2));
        float pulse = GodotVfxHelper.AreEffectsEnabled ? 0.55f + 0.45f * Mathf.Sin((float)_time * 5f) : 1f;
        DrawRect(rect.Grow(4f), new Color(_color, 0.18f * pulse), false, 8f);
        DrawRect(rect, new Color(_color, 0.6f + 0.4f * pulse), false, 3f);
    }
}
