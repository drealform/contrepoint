using System;
using Godot;

namespace WonderBuild.Brain.Godot.Common;

/// <summary>
/// A modal card asks for its preferred size, but never more than the window less a margin, so its footer buttons stay on
/// screen in a small window (the window can be 600×200). Follows the window as it is resized. The card's content goes in
/// the returned scroll area: when the content's own minimum is still larger than the window (pickers and a row of
/// buttons are wider than 600 px), it scrolls instead of running off the edge.
/// </summary>
public static class ModalCardFit
{
    private const float Margin = 24f;

    /// <summary>Sizes <paramref name="card"/> to the window and returns the container its content goes in.</summary>
    public static ScrollContainer Attach(PanelContainer card, Vector2 preferred)
    {
        ArgumentNullException.ThrowIfNull(card);

        Viewport? viewport = null;
        Action fit = () =>
        {
            if (!GodotObject.IsInstanceValid(card) || !card.IsInsideTree()) return;
            Vector2 window = card.GetViewportRect().Size;
            card.CustomMinimumSize = new Vector2(
                Mathf.Max(0f, Mathf.Min(preferred.X, window.X - Margin)),
                Mathf.Max(0f, Mathf.Min(preferred.Y, window.Y - Margin)));
        };

        void Hook()
        {
            viewport = card.GetViewport();
            viewport.SizeChanged += fit;
            fit();
        }

        void Unhook()
        {
            if (viewport != null && GodotObject.IsInstanceValid(viewport)) viewport.SizeChanged -= fit;
            viewport = null;
        }

        card.CustomMinimumSize = preferred;
        card.TreeEntered += Hook;
        card.TreeExiting += Unhook;
        if (card.IsInsideTree()) Hook();

        var body = new ScrollContainer
        {
            HorizontalScrollMode = ScrollContainer.ScrollMode.Auto,
            VerticalScrollMode = ScrollContainer.ScrollMode.Auto,
            FollowFocus = true
        };
        card.AddChild(body);
        return body;
    }

    /// <summary>Adds the card's content to its scroll area; it fills the card whenever the card is larger.</summary>
    public static void AddContent(ScrollContainer body, Control content)
    {
        ArgumentNullException.ThrowIfNull(body);
        ArgumentNullException.ThrowIfNull(content);
        content.SizeFlagsHorizontal = Control.SizeFlags.ExpandFill;
        content.SizeFlagsVertical = Control.SizeFlags.ExpandFill;
        body.AddChild(content);
    }
}
