using Godot;
using WonderBuild.Brain.Godot.Themes;

namespace WonderBuild.Brain.Godot.Effects;

/// <summary>How a <see cref="CardLightOverlay"/> lights the card.</summary>
public enum CardLightKind
{
    /// <summary>A wash, a bright edge and a glow around it: the code-loaded flash.</summary>
    Flash,
    /// <summary>Only a thin edge with a faint glow: the seam a materializing card opens out of.</summary>
    Edge,
    /// <summary>A dark fill, no edge: the void a materializing card emerges from.</summary>
    Void,
}

/// <summary>
/// Light laid over a whole card plate for a moment (a card materializing, its code arriving). For a flash: a wash, a
/// bright edge and a glow around it. On a dark theme it is added light, a white-cyan wash, which shows on any dark card colour (brightening
/// the card's own colours barely shows). On a light theme added light would vanish into the white, so it is a blue tint
/// with a deep-blue edge and a blue halo instead. The plate is a container that insets its children by its padding, so
/// this draws out past those insets to cover all of it. Fade it with <c>modulate:a</c>.
/// </summary>
public partial class CardLightOverlay : Control
{
    private readonly StyleBoxFlat _light;

    public CardLightOverlay() : this(CardLightKind.Flash)
    {
    }

    public CardLightOverlay(CardLightKind kind)
    {
        Name = "CardLight" + kind;
        MouseFilter = MouseFilterEnum.Ignore;
        SetAnchorsPreset(LayoutPreset.FullRect);
        ZIndex = 1;
        bool lightTheme = WpfColors.IsLightTheme;
        // The void darkens (mixed) on any theme; the light adds on a dark theme and mixes on a light one.
        bool add = kind != CardLightKind.Void && !lightTheme;
        Material = new CanvasItemMaterial { BlendMode = add ? CanvasItemMaterial.BlendModeEnum.Add : CanvasItemMaterial.BlendModeEnum.Mix };
        var none = new Color(0f, 0f, 0f, 0f);
        _light = (kind, lightTheme) switch
        {
            (CardLightKind.Flash, true) => Create(new Color(0.35f, 0.65f, 1f, 0.28f), new Color(0.1f, 0.45f, 0.95f, 1f), new Color(0.2f, 0.55f, 1f, 0.55f), 18),
            (CardLightKind.Flash, false) => Create(new Color(0.75f, 0.92f, 1f, 0.55f), new Color(0.85f, 0.97f, 1f, 1f), new Color(0.4f, 0.85f, 1f, 0.8f), 18),
            (CardLightKind.Edge, true) => Create(none, new Color(0.25f, 0.35f, 0.75f, 1f), new Color(0.3f, 0.35f, 0.8f, 0.35f), 8),
            (CardLightKind.Edge, false) => Create(none, new Color(0.7f, 0.75f, 1f, 1f), new Color(0.55f, 0.5f, 1f, 0.45f), 8),
            (_, true) => Create(new Color(0.16f, 0.17f, 0.24f, 1f), none, none, 0, 0),
            _ => Create(new Color(0.01f, 0.01f, 0.03f, 1f), none, none, 0, 0),
        };
    }

    /// <summary>Puts a fresh, still invisible light of <paramref name="kind"/> on <paramref name="card"/>, replacing one still there.</summary>
    public static CardLightOverlay AddTo(Control card, CardLightKind kind = CardLightKind.Flash)
    {
        var overlay = new CardLightOverlay(kind) { Modulate = new Color(1f, 1f, 1f, 0f) };
        // Detached now, not only queued: a sibling still named like the new light would make Godot rename the new one,
        // and the next AddTo would no longer find it to replace (lights would stack).
        foreach (Node child in card.GetChildren())
        {
            if (child.Name != overlay.Name) continue;
            card.RemoveChild(child);
            child.QueueFree();
        }
        card.AddChild(overlay);
        return overlay;
    }

    /// <summary>Removes every light still on <paramref name="card"/>.</summary>
    public static void RemoveFrom(Control card)
    {
        foreach (Node child in card.GetChildren())
        {
            if (child is CardLightOverlay) child.QueueFree();
        }
    }

    public override void _Notification(int what)
    {
        base._Notification(what);
        if (what == NotificationResized) QueueRedraw();
    }

    public override void _Draw()
    {
        var (topLeft, bottomRight) = PlateInsets();
        DrawStyleBox(_light, new Rect2(-topLeft, Size + topLeft + bottomRight));
    }

    /// <summary>How far the plate's padding moved this overlay in from its edges.</summary>
    private (Vector2 TopLeft, Vector2 BottomRight) PlateInsets()
    {
        if (GetParent() is not PanelContainer plate || plate.GetThemeStylebox("panel") is not { } box) return (Vector2.Zero, Vector2.Zero);
        return (new Vector2(box.GetMargin(Side.Left), box.GetMargin(Side.Top)),
                new Vector2(box.GetMargin(Side.Right), box.GetMargin(Side.Bottom)));
    }

    private static StyleBoxFlat Create(Color wash, Color edge, Color glow, int glowSize, int edgeWidth = 2)
    {
        var style = new StyleBoxFlat { BgColor = wash, BorderColor = edge, ShadowColor = glow, ShadowSize = glowSize };
        style.SetBorderWidthAll(edgeWidth);
        style.SetCornerRadiusAll(6);
        return style;
    }
}
