using System;
using System.Collections.Generic;
using Godot;
using WonderBuild.Brain.Godot.Themes;
using WonderBuild.Presentation.Architecture;

namespace WonderBuild.Brain.Godot.Views;

/// <summary>
/// A dropdown of <see cref="ArchActionItem"/> rows (the header's "⋯" menu and a card's right-click menu). A PopupPanel
/// rather than a PopupMenu so destructive rows can be red and paid rows can carry the "LLM" marker.
/// </summary>
internal sealed partial class ArchActionPopup : PopupPanel
{
    private const float MinWidth = 220f;
    private readonly List<Action> _rowTeardowns = new();
    private readonly VBoxContainer _rows = new();

    public ArchActionPopup()
    {
        Transparent = true;
        _rows.AddThemeConstantOverride("separation", 2);
        _rows.CustomMinimumSize = new Vector2(MinWidth, 0);
        AddChild(_rows);
    }

    public override void _ExitTree()
    {
        ArchUi.RunTeardowns(_rowTeardowns);
        base._ExitTree();
    }

    /// <summary>Shows <paramref name="actions"/> under <paramref name="anchor"/> (viewport coordinates), or at the point when the rect is empty.</summary>
    /// <param name="bySection">A card's or edge's menu: its inspector's sections, a divider between two.</param>
    public void ShowActions(IReadOnlyList<ArchActionItem> actions, Rect2 anchor, string? title = null, bool bySection = false)
    {
        if (actions.Count == 0) return;

        ArchUi.RunTeardowns(_rowTeardowns);
        ArchUi.ClearChildren(_rows);
        Theme = (GetParent() as Control)?.GetWindow()?.Theme;
        AddThemeStyleboxOverride("panel", GodotStyleFactory.CreateBox(WpfColors.SurfaceBackground, WpfColors.BorderMuted, 6, 6, 6));

        if (!string.IsNullOrWhiteSpace(title))
        {
            var header = ArchUi.EllipsisLabel(title, WpfColors.TextMuted, 10, GodotFonts.Bold);
            header.CustomMinimumSize = new Vector2(MinWidth - 12, 0);
            _rows.AddChild(header);
        }

        bool anyNonDestructive = false;
        bool separated = false;
        ArchActionSection? lastSection = null;
        foreach (var action in actions)
        {
            bool divide = bySection
                ? lastSection != null && action.EffectiveSection != lastSection
                : action.IsDestructive && anyNonDestructive && !separated;
            if (divide)
            {
                _rows.AddChild(GodotStyleFactory.CreateDivider(WpfColors.BorderDark, 2, 2));
                separated = true;
            }
            lastSection = action.EffectiveSection;
            anyNonDestructive |= !action.IsDestructive;

            var row = ArchUi.ActionRow(action, WpfButtonKind.PillSegment, _rowTeardowns, 12, Hide);
            _rows.AddChild(row);
        }

        Place(anchor);
    }

    private void Place(Rect2 anchor)
    {
        Size = Vector2I.Zero;
        Vector2 content = GetContentsMinimumSize();
        int width = (int)Math.Ceiling(Math.Max(MinWidth, content.X));
        int height = (int)Math.Ceiling(content.Y);
        var viewport = (GetParent() as Node)?.GetViewport()?.GetVisibleRect() ?? new Rect2(0, 0, 4096, 4096);

        float x = anchor.Position.X;
        float y = anchor.End.Y + 2;
        if (x + width > viewport.End.X) x = Math.Max(viewport.Position.X, anchor.End.X - width);
        if (y + height > viewport.End.Y) y = Math.Max(viewport.Position.Y, anchor.Position.Y - height - 2);
        Popup(new Rect2I((int)x, (int)y, width, height));
    }
}

/// <summary>
/// The Hints dropdown under the header chip: one row per <see cref="ArchIssueItem"/> (kind glyph, text that selects
/// the node it is about, its actions as small buttons).
/// </summary>
internal sealed partial class ArchIssuesPopup : PopupPanel
{
    private const float PopupWidth = 440f;
    private readonly List<Action> _rowTeardowns = new();
    private readonly VBoxContainer _rows = new();
    private readonly ScrollContainer _scroll = new() { HorizontalScrollMode = ScrollContainer.ScrollMode.Disabled };
    private Action<string>? _selectNode;
    private Rect2 _anchor;
    private int _fitGeneration;

    public ArchIssuesPopup()
    {
        Transparent = true;
        _rows.AddThemeConstantOverride("separation", 6);
        _rows.SizeFlagsHorizontal = Control.SizeFlags.ExpandFill;
        _rows.CustomMinimumSize = new Vector2(PopupWidth - 24, 0);
        _scroll.AddChild(_rows);
        AddChild(_scroll);
    }

    public override void _ExitTree()
    {
        ArchUi.RunTeardowns(_rowTeardowns);
        base._ExitTree();
    }

    public static Color KindColor(ArchIssueKind kind) => kind switch
    {
        ArchIssueKind.LlmFailure => WpfColors.AccentDanger,
        ArchIssueKind.ForbiddenViolation => GodotStyleFactory.ParseHex(ArchEdgeColors.Forbidden),
        ArchIssueKind.ForbiddenRule => WpfColors.TextMuted,
        ArchIssueKind.NewDependency => WpfColors.AccentPrimary,
        _ => ArchUi.Amber
    };

    private static string KindGlyph(ArchIssueKind kind) => kind switch
    {
        ArchIssueKind.LlmFailure => "✕",
        ArchIssueKind.ForbiddenViolation => "◇",
        ArchIssueKind.ForbiddenRule => "⊘",
        ArchIssueKind.GitBaseline => "⎇",
        ArchIssueKind.NewDependency => "＋",
        _ => "⚠"
    };

    public void ShowIssues(IReadOnlyList<ArchIssueItem> issues, Rect2 anchor, Action<string> selectNode)
    {
        _selectNode = selectNode;
        Rebuild(issues);
        Place(anchor);
    }

    /// <summary>Rebuilds the rows while open (the issues changed); closes when none are left.</summary>
    public void RefreshIfOpen(IReadOnlyList<ArchIssueItem> issues, Rect2 anchor)
    {
        if (!Visible) return;
        if (issues.Count == 0)
        {
            Hide();
            return;
        }
        Rebuild(issues);
        Place(anchor);
    }

    private void Rebuild(IReadOnlyList<ArchIssueItem> issues)
    {
        ArchUi.RunTeardowns(_rowTeardowns);
        ArchUi.ClearChildren(_rows);
        Theme = (GetParent() as Control)?.GetWindow()?.Theme;
        AddThemeStyleboxOverride("panel", GodotStyleFactory.CreateBox(WpfColors.SurfaceBackground, WpfColors.BorderMuted, 6, 10, 8));

        for (int i = 0; i < issues.Count; i++)
        {
            if (i > 0) _rows.AddChild(GodotStyleFactory.CreateDivider(WpfColors.BorderDark, 0, 0));
            _rows.AddChild(BuildRow(issues[i]));
        }
    }

    private Control BuildRow(ArchIssueItem issue)
    {
        var box = new VBoxContainer { SizeFlagsHorizontal = Control.SizeFlags.ExpandFill };
        box.AddThemeConstantOverride("separation", 3);

        var line = new HBoxContainer { SizeFlagsHorizontal = Control.SizeFlags.ExpandFill };
        line.AddThemeConstantOverride("separation", 6);
        var glyph = ArchUi.Label(KindGlyph(issue.Kind), KindColor(issue.Kind), 12, GodotFonts.UiWithEmoji);
        glyph.VerticalAlignment = VerticalAlignment.Top;
        line.AddChild(glyph);

        if (!string.IsNullOrWhiteSpace(issue.NodeId))
        {
            var text = new Button
            {
                Text = issue.Text,
                Flat = true,
                Alignment = HorizontalAlignment.Left,
                AutowrapMode = TextServer.AutowrapMode.WordSmart,
                SizeFlagsHorizontal = Control.SizeFlags.ExpandFill,
                FocusMode = Control.FocusModeEnum.None,
                TooltipText = "Select the node this is about"
            };
            GodotStyleFactory.ApplyWpfButton(text, WpfButtonKind.PillSegment, 2, 0, 3, 11);
            text.AddThemeColorOverride("font_color", WpfColors.TextPrimary);
            text.AddThemeColorOverride("font_hover_color", WpfColors.AccentLight);
            string nodeId = issue.NodeId!;
            ArchUi.OnPressed(text, () =>
            {
                Hide();
                _selectNode?.Invoke(nodeId);
            }, _rowTeardowns);
            line.AddChild(text);
        }
        else
        {
            line.AddChild(ArchUi.WrappedLabel(issue.Text, WpfColors.TextPrimary, 11));
        }
        box.AddChild(line);

        if (issue.Actions.Count > 0)
        {
            var actions = new HFlowContainer();
            actions.AddThemeConstantOverride("h_separation", 4);
            actions.AddThemeConstantOverride("v_separation", 4);
            actions.AddChild(new Control { CustomMinimumSize = new Vector2(18, 0), MouseFilter = Control.MouseFilterEnum.Ignore });
            foreach (var action in issue.Actions)
            {
                actions.AddChild(ArchUi.ActionRow(action, action.IsDestructive ? WpfButtonKind.Danger : WpfButtonKind.Secondary, _rowTeardowns, 10, null, fill: false));
            }
            box.AddChild(actions);
        }

        return box;
    }

    private void Place(Rect2 anchor)
    {
        _anchor = anchor;
        ApplySize(anchor);
        FitAfterLayoutAsync(++_fitGeneration);
    }

    /// <summary>
    /// Wrapped rows report their real height only after a layout pass at the popup's width; measured before it, every
    /// row counts as one line and the list opened one line tall with a scrollbar. Re-measures after the next frames.
    /// </summary>
    private async void FitAfterLayoutAsync(int generation)
    {
        for (int pass = 0; pass < 2; pass++)
        {
            await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
            if (!IsInstanceValid(this) || !Visible || generation != _fitGeneration) return;
            ApplySize(_anchor);
        }
    }

    private void ApplySize(Rect2 anchor)
    {
        if (!Visible) Size = Vector2I.Zero;
        var viewport = (GetParent() as Node)?.GetViewport()?.GetVisibleRect() ?? new Rect2(0, 0, 4096, 4096);
        float maxHeight = Math.Max(160f, viewport.End.Y - anchor.End.Y - 24f);
        float contentHeight = _rows.GetCombinedMinimumSize().Y;
        _scroll.CustomMinimumSize = new Vector2(PopupWidth - 20, Math.Min(contentHeight, maxHeight));

        Vector2 content = GetContentsMinimumSize();
        int width = (int)Math.Ceiling(Math.Max(PopupWidth, content.X));
        int height = (int)Math.Ceiling(content.Y);
        float x = Math.Min(anchor.Position.X, viewport.End.X - width - 4);
        x = Math.Max(viewport.Position.X, x);
        var rect = new Rect2I((int)x, (int)(anchor.End.Y + 2), width, height);
        if (Visible)
        {
            Position = rect.Position;
            Size = rect.Size;
        }
        else
        {
            Popup(rect);
        }
    }
}
