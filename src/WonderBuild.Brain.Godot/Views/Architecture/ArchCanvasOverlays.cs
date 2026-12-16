using System;
using System.Collections.Generic;
using Godot;
using WonderBuild.Brain.Godot.Themes;
using WonderBuild.Presentation.Architecture;
using WonderBuild.Presentation.Architecture.Graph;

namespace WonderBuild.Brain.Godot.Views;

/// <summary>The centered message over the canvas when the view has nothing to draw (title, text, one or two ways out).</summary>
internal sealed partial class ArchEmptyStateNode : CenterContainer
{
    private readonly List<Action> _teardowns = new();
    private readonly PanelContainer _card = new();
    private readonly VBoxContainer _box = new();

    public ArchEmptyStateNode()
    {
        MouseFilter = MouseFilterEnum.Ignore;
        _card.CustomMinimumSize = new Vector2(360, 0);
        _card.MouseFilter = MouseFilterEnum.Stop;
        _box.AddThemeConstantOverride("separation", 8);
        _card.AddChild(_box);
        AddChild(_card);
    }

    public override void _ExitTree()
    {
        ArchUi.RunTeardowns(_teardowns);
        base._ExitTree();
    }

    public void Render(ArchTabViewModel vm)
    {
        Visible = vm.HasEmptyState;
        ArchUi.RunTeardowns(_teardowns);
        ArchUi.ClearChildren(_box);
        if (!vm.HasEmptyState) return;

        _card.AddThemeStyleboxOverride("panel", GodotStyleFactory.CreateBox(WpfColors.PanelBackground, WpfColors.BorderMuted, 8, 22, 18));

        var title = ArchUi.WrappedLabel(vm.EmptyStateTitle ?? string.Empty, WpfColors.TextBright, 15, GodotFonts.Bold);
        title.HorizontalAlignment = HorizontalAlignment.Center;
        _box.AddChild(title);
        if (!string.IsNullOrWhiteSpace(vm.EmptyStateText))
        {
            var text = ArchUi.WrappedLabel(vm.EmptyStateText!, WpfColors.TextSecondary, 11);
            text.HorizontalAlignment = HorizontalAlignment.Center;
            _box.AddChild(text);
        }

        if (vm.EmptyStateAction == null && vm.EmptyStateSecondaryAction == null) return;

        var buttons = new HBoxContainer { Alignment = BoxContainer.AlignmentMode.Center };
        buttons.AddThemeConstantOverride("separation", 8);
        if (vm.EmptyStateAction != null)
        {
            buttons.AddChild(ArchUi.ActionRow(vm.EmptyStateAction, WpfButtonKind.Primary, _teardowns, 12, null, fill: false));
        }
        if (vm.EmptyStateSecondaryAction != null)
        {
            buttons.AddChild(ArchUi.ActionRow(vm.EmptyStateSecondaryAction, WpfButtonKind.Secondary, _teardowns, 12, null, fill: false));
        }
        _box.AddChild(buttons);
    }
}

/// <summary>The small legend at the canvas' bottom-left: one row per <see cref="ArchLegendItem"/>, collapsible.</summary>
internal sealed partial class ArchLegendNode : PanelContainer
{
    private readonly List<Action> _teardowns = new();
    private readonly VBoxContainer _rows = new();
    private readonly Button _toggle;
    // As the user last left it (saved).
    private bool _expanded = !WonderBuild.Core.Configuration.UserSettingsManager.Instance.Current.IsArchLegendCollapsed;
    private IReadOnlyList<ArchLegendItem> _items = Array.Empty<ArchLegendItem>();

    public ArchLegendNode()
    {
        MouseFilter = MouseFilterEnum.Stop;
        var root = new VBoxContainer();
        root.AddThemeConstantOverride("separation", 3);
        _toggle = ArchUi.PlainButton("Legend ▾", WpfButtonKind.PillSegment, Toggle, _teardowns, 11, "Show or hide the legend");
        _toggle.Alignment = HorizontalAlignment.Left;
        root.AddChild(_toggle);
        _rows.AddThemeConstantOverride("separation", 2);
        root.AddChild(_rows);
        AddChild(root);
    }

    public override void _ExitTree()
    {
        ArchUi.RunTeardowns(_teardowns);
        base._ExitTree();
    }

    public void Render(IReadOnlyList<ArchLegendItem> items, bool canvasShown)
    {
        _items = items;
        Visible = canvasShown && items.Count > 0;
        AddThemeStyleboxOverride("panel", GodotStyleFactory.CreateBox(new Color(WpfColors.PanelBackground, 0.92f), WpfColors.BorderMuted, 6, 8, 5));
        GodotStyleFactory.ApplyWpfButton(_toggle, WpfButtonKind.PillSegment, 2, 0, 3, 11);
        _toggle.AddThemeColorOverride("font_color", WpfColors.TextMuted);
        _toggle.Text = _expanded ? "Legend ▾" : "Legend ▸";

        ArchUi.ClearChildren(_rows);
        _rows.Visible = _expanded;
        if (!_expanded) return;
        foreach (var item in items)
        {
            var row = new HBoxContainer { MouseFilter = MouseFilterEnum.Ignore };
            row.AddThemeConstantOverride("separation", 6);
            row.AddChild(new ArchLegendSwatchNode(item.Swatch));
            row.AddChild(ArchUi.Label(item.Text, WpfColors.TextSecondary, 12));
            _rows.AddChild(row);
        }
    }

    private void Toggle()
    {
        _expanded = !_expanded;
        Render(_items, Visible);
        bool collapsed = !_expanded;
        _ = WonderBuild.Core.Configuration.UserSettingsManager.Instance.UpdateIfChangedAsync(settings =>
        {
            if (settings.IsArchLegendCollapsed == collapsed) return false;
            settings.IsArchLegendCollapsed = collapsed;
            return true;
        }, notify: false); // only this view reads it
    }
}

/// <summary>Draws one legend swatch the way the canvas draws that thing (arrow style, card look, badge colour).</summary>
internal sealed partial class ArchLegendSwatchNode : Control
{
    private readonly ArchLegendSwatch _swatch;

    public ArchLegendSwatchNode(ArchLegendSwatch swatch)
    {
        _swatch = swatch;
        CustomMinimumSize = new Vector2(28, 14);
        MouseFilter = MouseFilterEnum.Ignore;
        SizeFlagsVertical = SizeFlags.ShrinkCenter;
    }

    public override void _Draw()
    {
        var size = Size;
        float midY = size.Y / 2f;
        switch (_swatch)
        {
            // The same colours the canvas draws these edges in (ArchEdgeColors).
            case ArchLegendSwatch.SolidArrow:
                DrawArrow(ArchUi.EdgeColor(ArchEdgeColors.Normal), dashed: false);
                break;
            case ArchLegendSwatch.DashedErrorArrow:
                DrawArrow(GodotStyleFactory.ParseHex(ArchEdgeColors.ErrorBranch), dashed: true);
                break;
            case ArchLegendSwatch.DivergenceArrow:
                DrawArrow(ArchUi.EdgeColor(ArchEdgeColors.Divergence), dashed: true);
                break;
            case ArchLegendSwatch.ForbiddenArrow:
                DrawArrow(GodotStyleFactory.ParseHex(ArchEdgeColors.Forbidden), dashed: true);
                break;
            case ArchLegendSwatch.DashedLinkArrow:
                DrawArrow(ArchUi.EdgeColor(ArchEdgeColors.Normal), dashed: true);
                break;
            case ArchLegendSwatch.ParallelArrow:
            {
                // The canvas's double line (a hollow edge): two thin rails into the arrowhead.
                var normal = ArchUi.EdgeColor(ArchEdgeColors.Normal);
                DrawLine(new Vector2(2, midY - 1.7f), new Vector2(size.X - 6, midY - 1.7f), normal, 1.2f, true);
                DrawLine(new Vector2(2, midY + 1.7f), new Vector2(size.X - 6, midY + 1.7f), normal, 1.2f, true);
                _arrowPoints[0] = new Vector2(size.X - 1, midY);
                _arrowPoints[1] = new Vector2(size.X - 7, midY - 4);
                _arrowPoints[2] = new Vector2(size.X - 7, midY + 4);
                DrawColoredPolygon(_arrowPoints, normal);
                break;
            }
            case ArchLegendSwatch.StartChip:
                DrawBadge(WpfColors.AccentLight);
                DrawString(GodotFonts.Ui, new Vector2(3, midY + 3), "\u25B6", HorizontalAlignment.Center, size.X - 6, 8, WpfColors.AccentLight);
                break;
            case ArchLegendSwatch.GhostCard:
            {
                // The ghost card's dashed plate (ArchDashedOutlineNode), small.
                var tl = new Vector2(3, 1);
                var br = new Vector2(size.X - 3, size.Y - 1);
                DrawRect(new Rect2(tl, br - tl), new Color(WpfColors.PlanAccent, 0.10f));
                DrawDashedLine(tl, new Vector2(br.X, tl.Y), WpfColors.PlanAccent, 1.2f, 3f);
                DrawDashedLine(new Vector2(br.X, tl.Y), br, WpfColors.PlanAccent, 1.2f, 3f);
                DrawDashedLine(br, new Vector2(tl.X, br.Y), WpfColors.PlanAccent, 1.2f, 3f);
                DrawDashedLine(new Vector2(tl.X, br.Y), tl, WpfColors.PlanAccent, 1.2f, 3f);
                break;
            }
            case ArchLegendSwatch.GroupCard:
            {
                _cachedBox1 ??= GodotStyleFactory.CreateBox(WpfColors.SurfaceBackground, WpfColors.BorderMuted, 3, 0, 0);
                _cachedBox1.BgColor = WpfColors.SurfaceBackground;
                _cachedBox1.BorderColor = WpfColors.BorderMuted;
                DrawStyleBox(_cachedBox1, new Rect2(7, 0, size.X - 9, size.Y - 4));
                _cachedBox2 ??= GodotStyleFactory.CreateBox(WpfColors.SurfaceBackground, WpfColors.AccentPrimary, 3, 0, 0);
                _cachedBox2.BgColor = WpfColors.SurfaceBackground;
                _cachedBox2.BorderColor = WpfColors.AccentPrimary;
                DrawStyleBox(_cachedBox2, new Rect2(3, 3, size.X - 9, size.Y - 4));
                break;
            }
            case ArchLegendSwatch.PortalPill:
            {
                var hop = ArchDashedOutlineNode.ForTheme(GodotStyleFactory.ParseHex(ArchPortalVertex.HopColorHex));
                _cachedBox1 ??= GodotStyleFactory.CreateBox(WpfColors.PanelBackground, hop, 2, 0, 0);
                _cachedBox1.BgColor = WpfColors.PanelBackground;
                _cachedBox1.BorderColor = hop;
                _cachedBox1.BorderWidthLeft = 4;
                DrawStyleBox(_cachedBox1, new Rect2(2, 1, size.X - 4, size.Y - 2));
                DrawString(GodotFonts.Ui, new Vector2(10, midY + 4), "↗", HorizontalAlignment.Left, -1, 10, hop);
                break;
            }
            // Step kinds: a small card drawn like the canvas draws it (ArchStepKindColors).
            case ArchLegendSwatch.DecisionStep:
            {
                var gold = ArchUi.Themed(ArchStepKindColors.Decision);
                DrawStepCard(gold, sideWidth: 1);
                var rect = StepCardRect();
                DrawNotch(new Vector2(rect.Position.X, midY), gold);
                DrawNotch(new Vector2(rect.End.X, midY), gold);
                break;
            }
            case ArchLegendSwatch.BoundaryStep:
                DrawStepCard(ArchUi.Themed(ArchStepKindColors.Boundary), sideWidth: 3);
                break;
            case ArchLegendSwatch.ErrorHandlerStep:
                DrawStepCard(ArchUi.Themed(ArchStepKindColors.ErrorHandler), sideWidth: 1);
                break;
            default:
                DrawBadge(BadgeColor(_swatch));
                break;
        }
    }

    private Rect2 StepCardRect() => new(5, 2, Size.X - 10, Size.Y - 4);

    private void DrawStepCard(Color color, int sideWidth)
    {
        _cachedBox1 ??= GodotStyleFactory.CreateBox(WpfColors.SurfaceBackground, color, 2, 0, 0);
        _cachedBox1.BgColor = WpfColors.SurfaceBackground.Lerp(color, 0.12f);
        _cachedBox1.BorderColor = color;
        _cachedBox1.SetBorderWidthAll(1);
        _cachedBox1.BorderWidthLeft = sideWidth;
        _cachedBox1.BorderWidthRight = sideWidth;
        DrawStyleBox(_cachedBox1, StepCardRect());
    }

    private void DrawNotch(Vector2 center, Color color)
    {
        const float half = 3f;
        var points = new[]
        {
            center + new Vector2(0, -half), center + new Vector2(half, 0),
            center + new Vector2(0, half), center + new Vector2(-half, 0)
        };
        DrawColoredPolygon(points, WpfColors.SurfaceBackground);
        DrawPolyline(new[] { points[0], points[1], points[2], points[3], points[0] }, color, 1f, true);
    }

    public static Color BadgeColor(ArchLegendSwatch swatch) => swatch switch
    {
        ArchLegendSwatch.BrokenBadge => WpfColors.AccentDanger,
        ArchLegendSwatch.DriftedBadge => ArchUi.Amber,
        ArchLegendSwatch.EditedBadge => WpfColors.TextMuted,
        ArchLegendSwatch.InProgressBadge => ArchUi.Themed(ArchStatusColors.InProgress),
        ArchLegendSwatch.StagedBadge => ArchUi.Themed(ArchStatusColors.Staged),
        ArchLegendSwatch.BlastRadiusBadge => WpfColors.TextSecondary,
        _ => WpfColors.TextMuted
    };

    private StyleBoxFlat? _cachedBox1;
    private StyleBoxFlat? _cachedBox2;
    private readonly Vector2[] _arrowPoints = new Vector2[3];

    private void DrawBadge(Color color)
    {
        var size = Size;
        _cachedBox1 ??= GodotStyleFactory.CreateBox(new Color(color, 0.18f), color, 6, 0, 0);
        _cachedBox1.BgColor = new Color(color, 0.18f);
        _cachedBox1.BorderColor = color;
        DrawStyleBox(_cachedBox1, new Rect2(3, 2, size.X - 6, size.Y - 4));
    }

    private void DrawArrow(Color color, bool dashed)
    {
        var size = Size;
        float y = size.Y / 2f;
        const float width = 1.8f;
        var from = new Vector2(2, y);
        var to = new Vector2(size.X - 6, y);
        if (dashed) DrawDashedLine(from, to, color, width, 3.5f);
        else DrawLine(from, to, color, width, true);
        _arrowPoints[0] = new Vector2(size.X - 1, y);
        _arrowPoints[1] = new Vector2(size.X - 7, y - 4);
        _arrowPoints[2] = new Vector2(size.X - 7, y + 4);
        DrawColoredPolygon(_arrowPoints, color);
    }
}

/// <summary>
/// Two small diamonds on a Decision step card's left and right edges, so a branching step reads as a decision at a
/// glance (the flowchart diamond), whatever its border color.
/// </summary>
internal sealed partial class ArchDecisionNotchesNode : Control
{
    private const float Half = 6f;
    private readonly Color _fill;
    private readonly Color _outline;

    public ArchDecisionNotchesNode(Color fill, Color outline)
    {
        _fill = fill;
        _outline = outline;
        MouseFilter = MouseFilterEnum.Ignore;
    }

    public override void _Notification(int what)
    {
        base._Notification(what);
        if (what is (int)NotificationResized or (int)NotificationEnterTree) QueueRedraw();
    }

    public override void _Draw()
    {
        if (GetParent() is not Control plate) return;
        // This node sits in the plate's content rect: draw on the plate's own edges.
        var origin = -Position;
        float midY = origin.Y + plate.Size.Y / 2f;
        DrawDiamond(new Vector2(origin.X, midY));
        DrawDiamond(new Vector2(origin.X + plate.Size.X, midY));
    }

    private void DrawDiamond(Vector2 center)
    {
        var points = new[]
        {
            center + new Vector2(0, -Half), center + new Vector2(Half, 0),
            center + new Vector2(0, Half), center + new Vector2(-Half, 0)
        };
        DrawColoredPolygon(points, _fill);
        DrawPolyline(new[] { points[0], points[1], points[2], points[3], points[0] }, _outline, 1.5f, true);
    }
}

/// <summary>
/// Drawn behind a group card's plate (two offset sheets peeking out at the bottom-right) so groups read as "several
/// cards stacked" at a glance.
/// </summary>
internal sealed partial class ArchStackBackdropNode : Control
{
    /// <summary>How far the back sheet reaches past the plate, right and down: edges end there, not under the sheets.</summary>
    public const float Depth = 10f;

    private readonly StyleBoxFlat _backSheet;
    private readonly StyleBoxFlat _midSheet;

    public ArchStackBackdropNode(Color background, Color border, int cornerRadius)
    {
        _backSheet = GodotStyleFactory.CreateBox(background.Darkened(0.16f), new Color(border, 0.35f), cornerRadius, 0, 0);
        _midSheet = GodotStyleFactory.CreateBox(background.Darkened(0.08f), new Color(border, 0.55f), cornerRadius, 0, 0);
        MouseFilter = MouseFilterEnum.Ignore;
        ShowBehindParent = true;
    }

    public override void _Notification(int what)
    {
        base._Notification(what);
        if (what is (int)NotificationResized or (int)NotificationEnterTree) QueueRedraw();
    }

    public override void _Draw()
    {
        if (GetParent() is not Control plate) return;
        // This node sits in the plate's content rect: draw relative to the plate itself.
        var origin = -Position;
        var size = plate.Size;
        DrawStyleBox(_backSheet, new Rect2(origin + new Vector2(Depth, Depth), size));
        DrawStyleBox(_midSheet, new Rect2(origin + new Vector2(Depth / 2f, Depth / 2f), size));
    }
}

/// <summary>A flow's colour as a stripe along the top of a card (inside its border), drawn on the plate's own edges.</summary>
internal sealed partial class ArchFlowStripeNode : Control
{
    private readonly Color _color;
    private readonly float _height;

    public ArchFlowStripeNode(Color color, float height)
    {
        _color = color;
        _height = height;
        MouseFilter = MouseFilterEnum.Ignore;
    }

    public override void _Notification(int what)
    {
        base._Notification(what);
        if (what is (int)NotificationResized or (int)NotificationEnterTree) QueueRedraw();
    }

    public override void _Draw()
    {
        if (GetParent() is not Control plate) return;
        // This node sits in the plate's content rect: draw from the plate's top edge, inset from its rounded corners.
        var origin = -Position;
        DrawRect(new Rect2(origin + new Vector2(12, 1.5f), new Vector2(Math.Max(0, plate.Size.X - 24), _height)), _color);
    }
}

/// <summary>
/// A dashed outline on a card plate's edges (or <c>outset</c> pixels outside them): a way into another room (room cards,
/// ghost steps, a step expanded into a room) and the plan's ghost cards. Bold enough to read on every theme: a soft band
/// of the colour behind dashes of it, the dashes darkened on a light theme (the room palette is pastel, made for dark).
/// </summary>
internal sealed partial class ArchDashedOutlineNode : Control
{
    private const float Dash = 7f, Width = 2.4f, BandWidth = 6f, BandAlpha = 0.2f;
    private const float LightThemeDarkening = (float)ArchThemeColors.LightThemeDarkening;
    private readonly Color _color;
    private readonly float _outset;
    private readonly float _radius;
    private readonly bool _dotted;

    /// <summary>
    /// A room or project-link colour as drawn on the canvas: the colours are pastel, made for dark themes, so a light theme
    /// darkens them enough to read against its panels.
    /// </summary>
    public static Color ForTheme(Color color) => WpfColors.IsLightTheme ? color.Darkened(LightThemeDarkening) : color;

    /// <param name="outset">How far outside the plate's edges (0: on them; a step's own border keeps clear of it).</param>
    /// <param name="radius">Round corners (a jump card's capsule); 0: square.</param>
    /// <param name="dotted">A thin dotted line with no band (a ghost step): fainter than a room card's bold dashes.</param>
    public ArchDashedOutlineNode(Color color, float outset = 0f, float radius = 0f, bool dotted = false)
    {
        _color = color;
        _outset = outset;
        _radius = radius;
        _dotted = dotted;
        MouseFilter = MouseFilterEnum.Ignore;
    }

    public override void _Notification(int what)
    {
        base._Notification(what);
        if (what is (int)NotificationResized or (int)NotificationEnterTree) QueueRedraw();
    }

    public override void _Draw()
    {
        if (GetParent() is not Control plate) return;
        // This node sits in the plate's content rect: draw on the plate's own edges (or outside them).
        var tl = -Position + new Vector2(1 - _outset, 1 - _outset);
        var br = tl + plate.Size + new Vector2(2 * _outset - 2, 2 * _outset - 2);
        var tr = new Vector2(br.X, tl.Y);
        var bl = new Vector2(tl.X, br.Y);
        var dash = ForTheme(_color);
        if (_dotted)
        {
            const float dotWidth = 1.4f, dot = 2.5f;
            DrawDashedLine(tl, tr, dash, dotWidth, dot);
            DrawDashedLine(tr, br, dash, dotWidth, dot);
            DrawDashedLine(br, bl, dash, dotWidth, dot);
            DrawDashedLine(bl, tl, dash, dotWidth, dot);
            return;
        }
        if (_radius > 0f)
        {
            DrawRounded(tl, br, Math.Min(_radius, Math.Min(br.X - tl.X, br.Y - tl.Y) / 2f), dash);
            return;
        }
        DrawRect(new Rect2(tl, br - tl), new Color(_color, BandAlpha), filled: false, BandWidth);
        DrawDashedLine(tl, tr, dash, Width, Dash);
        DrawDashedLine(tr, br, dash, Width, Dash);
        DrawDashedLine(br, bl, dash, Width, Dash);
        DrawDashedLine(bl, tl, dash, Width, Dash);
    }

    /// <summary>The band and dashes along a rounded rectangle: its outline as a closed path, dashed by length.</summary>
    private void DrawRounded(Vector2 tl, Vector2 br, float r, Color dash)
    {
        const int arcSteps = 8;
        var path = new List<Vector2>();
        void Arc(Vector2 centre, float from)
        {
            for (int i = 0; i <= arcSteps; i++)
            {
                float a = from + (Mathf.Pi / 2f) * i / arcSteps;
                path.Add(centre + new Vector2(Mathf.Cos(a), Mathf.Sin(a)) * r);
            }
        }
        Arc(new Vector2(tl.X + r, tl.Y + r), Mathf.Pi);
        Arc(new Vector2(br.X - r, tl.Y + r), 1.5f * Mathf.Pi);
        Arc(new Vector2(br.X - r, br.Y - r), 0f);
        Arc(new Vector2(tl.X + r, br.Y - r), 0.5f * Mathf.Pi);
        path.Add(path[0]);
        DrawPolyline(path.ToArray(), new Color(_color, BandAlpha), BandWidth);
        // Dashes of Dash, gaps of Dash, along the path's length.
        bool on = true;
        float left = Dash;
        for (int i = 1; i < path.Count; i++)
        {
            var a = path[i - 1];
            var b = path[i];
            float length = a.DistanceTo(b);
            float at = 0f;
            while (at < length)
            {
                float piece = Math.Min(left, length - at);
                var from = a.Lerp(b, at / length);
                var to = a.Lerp(b, (at + piece) / length);
                if (on) DrawLine(from, to, dash, Width);
                at += piece;
                left -= piece;
                if (left <= 0.001f)
                {
                    on = !on;
                    left = Dash;
                }
            }
        }
    }
}
