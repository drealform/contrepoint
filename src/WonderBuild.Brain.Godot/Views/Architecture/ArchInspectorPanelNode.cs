using System;
using System.Collections.Generic;
using System.Linq;
using Godot;
using WonderBuild.Brain.Godot.Common;
using WonderBuild.Brain.Godot.Themes;
using WonderBuild.Presentation.Architecture;

namespace WonderBuild.Brain.Godot.Views;

/// <summary>
/// The Architecture tab's right-hand inspector, bound to <see cref="ArchTabViewModel.Inspector"/>: the selected node
/// (kind, title, subtitle, details, actions, forbidden rules, members / anchors) or the current view's overview.
/// </summary>
internal sealed partial class ArchInspectorPanelNode : PanelContainer
{
    /// <summary>Wide enough for the inspector's text, a step larger than the canvas's (see <see cref="TextStep"/>).</summary>
    public const float PanelWidth = 340f;

    /// <summary>
    /// How much larger the inspector's text is than its base sizes (on top of the app's font size setting): it is read,
    /// not glanced at like a card.
    /// </summary>
    private const int TextStep = 1;

    /// <summary>An inspector font size: <paramref name="baseSize"/> stepped up by <see cref="TextStep"/>.</summary>
    private static int Sz(int baseSize) => baseSize + TextStep;

    /// <summary>The width inside the panel's 12 px side margins (and a little room for the scrollbar).</summary>
    private const float ContentWidth = PanelWidth - 24f - 8f;

    /// <summary>Makes an action row exactly one line wide, its label ellipsized; the full label moves to the tooltip.</summary>
    private static void FitToLine(HBoxContainer row, ArchActionItem action)
    {
        row.CustomMinimumSize = new Vector2(ContentWidth, 0);
        row.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        if (row.GetChildCount() == 0 || row.GetChild(0) is not Button button) return;
        button.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        button.ClipText = true;
        button.TextOverrunBehavior = TextServer.OverrunBehavior.TrimEllipsis;
        button.Alignment = HorizontalAlignment.Left;
        button.TooltipText = string.IsNullOrWhiteSpace(action.ToolTip) ? action.Label : action.Label + "\n" + action.ToolTip;
    }

    private readonly List<Action> _contentTeardowns = new();
    private readonly VBoxContainer _content;
    private readonly Label _kindLabel;
    private ArchInspectorModel? _shown;

    /// <summary>Whether More is open; kept across selections, so a user who opened it once keeps it open.</summary>
    private bool _moreOpen;

    /// <summary>The collapsible sections the user opened, by title; kept across selections.</summary>
    private readonly HashSet<string> _openSections = new(StringComparer.OrdinalIgnoreCase);

    public ArchInspectorPanelNode()
    {
        CustomMinimumSize = new Vector2(PanelWidth, 0);
        SizeFlagsHorizontal = SizeFlags.Fill;
        SizeFlagsVertical = SizeFlags.ExpandFill;

        var root = new VBoxContainer();
        root.AddThemeConstantOverride("separation", 6);
        AddChild(root);

        var header = new HBoxContainer();
        _kindLabel = ArchUi.EllipsisLabel("OVERVIEW", WpfColors.TextMuted, Sz(11), GodotFonts.Bold);
        // The header's Copy & Read: the inspected node or edge (its name and description, as its card's Read does).
        _kindLabel.EnableTextContextMenu(() => _shown?.ReadAloudText ?? _kindLabel.Text);
        header.AddChild(_kindLabel);
        root.AddChild(header);

        var scroll = new ScrollContainer
        {
            HorizontalScrollMode = ScrollContainer.ScrollMode.Disabled,
            SizeFlagsVertical = SizeFlags.ExpandFill
        };
        _content = new VBoxContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill };
        _content.AddThemeConstantOverride("separation", 6);
        scroll.AddChild(_content);
        root.AddChild(scroll);
    }

    public override void _ExitTree()
    {
        ArchUi.RunTeardowns(_contentTeardowns);
        base._ExitTree();
    }

    public void ApplyTheme()
    {
        var style = GodotStyleFactory.CreateBox(WpfColors.PanelBackground, WpfColors.BorderDark, 0, 12, 10);
        style.BorderWidthTop = 0;
        style.BorderWidthRight = 0;
        style.BorderWidthBottom = 0;
        AddThemeStyleboxOverride("panel", style);
        _kindLabel.AddThemeColorOverride("font_color", WpfColors.TextMuted);
        _shown = null;
    }

    /// <summary>Re-renders when <paramref name="model"/> is a different instance (the VM replaces it on every change).</summary>
    public void Render(ArchInspectorModel? model, bool force = false)
    {
        model ??= ArchInspectorModel.Empty;
        if (!force && ReferenceEquals(model, _shown)) return;
        _shown = model;

        ArchUi.RunTeardowns(_contentTeardowns);
        ArchUi.ClearChildren(_content);

        _kindLabel.Text = string.IsNullOrWhiteSpace(model.KindLabel) ? "OVERVIEW" : model.KindLabel.ToUpperInvariant();

        if (!string.IsNullOrWhiteSpace(model.Title))
        {
            _content.AddChild(ArchUi.WrappedLabel(model.Title, WpfColors.TextBright, Sz(16), GodotFonts.Bold)
                .EnableTextContextMenu(() => model.ReadAloudText ?? model.Title));
        }
        if (!string.IsNullOrWhiteSpace(model.Subtitle))
        {
            _content.AddChild(ArchUi.WrappedLabel(model.Subtitle!, WpfColors.TextMuted, Sz(12))
                .EnableTextContextMenu(() => model.ReadAloudText ?? model.Subtitle));
        }

        if (model.HasDetails)
        {
            var details = new VBoxContainer();
            details.AddThemeConstantOverride("separation", 3);
            foreach (var line in model.Details)
            {
                if (!string.IsNullOrWhiteSpace(line)) details.AddChild(ArchUi.WrappedLabel(line, WpfColors.TextSecondary, Sz(12)).EnableTextContextMenu());
            }
            _content.AddChild(details);
        }

        if (model.HasChips) AddChips(model);

        if (model.HasActions)
        {
            AddSectionHeader("Actions");
            // By section (Go, Next run, Map with <model>, Edit, Rules, Remove), each under a small heading. Buttons as
            // wide as their labels, wrapping to the next line; a label wider than the panel takes a line, ellipsized.
            foreach (var group in model.ActionGroups)
            {
                _content.AddChild(ArchUi.Label(group.Title, WpfColors.TextMuted, Sz(10), GodotFonts.SemiBold));
                var actions = new HFlowContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill };
                actions.AddThemeConstantOverride("h_separation", 4);
                actions.AddThemeConstantOverride("v_separation", 4);
                foreach (var action in group.Actions)
                {
                    var row = ArchUi.ActionRow(action, WpfButtonKind.Secondary, _contentTeardowns, Sz(11), null, fill: false);
                    if (row.GetCombinedMinimumSize().X > ContentWidth) FitToLine(row, action);
                    actions.AddChild(row);
                }
                _content.AddChild(actions);
            }
            if (model.HasMoreActions) AddMore(model);
        }

        if (model.HasRules) AddRules(model);
        if (model.HasMembers) AddMembers(model);
        if (model.HasSections) AddSections(model);

        if (model.IsOverview && !model.HasDetails && !model.HasActions && string.IsNullOrWhiteSpace(model.Title))
        {
            _content.AddChild(ArchUi.WrappedLabel("Select a card to see what it is and what you can do with it.", WpfColors.TextMuted, Sz(12)));
        }
    }

    /// <summary>Status chips (a project's "5 edited"), each explained in its tooltip.</summary>
    private void AddChips(ArchInspectorModel model)
    {
        var chips = new HFlowContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill };
        chips.AddThemeConstantOverride("h_separation", 4);
        chips.AddThemeConstantOverride("v_separation", 4);
        foreach (var chip in model.Chips)
        {
            var color = chip.IsWarning ? WpfColors.AccentWarning : WpfColors.TextMuted;
            var pill = ArchUi.Pill(chip.Text, color, color, Sz(10));
            pill.MouseFilter = MouseFilterEnum.Stop;
            pill.TooltipText = chip.ToolTip;
            chips.AddChild(pill);
        }
        _content.AddChild(chips);
    }

    /// <summary>
    /// More ▾: editing, Avoid…, removing and the rarely used actions, folded under one toggle (the right-click menu
    /// keeps them in their sections).
    /// </summary>
    private void AddMore(ArchInspectorModel model)
    {
        var more = model.MoreActions;
        var flow = new HFlowContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill, Visible = _moreOpen };
        flow.AddThemeConstantOverride("h_separation", 4);
        flow.AddThemeConstantOverride("v_separation", 4);
        foreach (var action in more)
        {
            var row = ArchUi.ActionRow(action, WpfButtonKind.Secondary, _contentTeardowns, Sz(11), null, fill: false);
            if (row.GetCombinedMinimumSize().X > ContentWidth) FitToLine(row, action);
            flow.AddChild(row);
        }

        var toggle = new LinkButton
        {
            Text = MoreText(_moreOpen, more.Count),
            Underline = LinkButton.UnderlineMode.OnHover,
            FocusMode = FocusModeEnum.None,
            TooltipText = string.Join("\n", more.Select(a => a.Name))
        };
        toggle.AddThemeColorOverride("font_color", WpfColors.TextMuted);
        toggle.AddThemeColorOverride("font_hover_color", WpfColors.TextBright);
        toggle.SetAppFontSize(Sz(10));
        ArchUi.OnPressed(toggle, () =>
        {
            _moreOpen = !_moreOpen;
            flow.Visible = _moreOpen;
            toggle.Text = MoreText(_moreOpen, more.Count);
        }, _contentTeardowns);
        _content.AddChild(toggle);
        _content.AddChild(flow);
    }

    private static string MoreText(bool open, int count) => open ? "More ▴" : $"More ({count}) ▾";

    private void AddRules(ArchInspectorModel model)
    {
        AddSectionHeader("Dependencies to avoid");
        foreach (var rule in model.Rules)
        {
            var row = new HBoxContainer();
            row.AddThemeConstantOverride("separation", 4);
            row.AddChild(ArchUi.Label("◇", GodotStyleFactory.ParseHex(ArchEdgeColors.Forbidden), Sz(10), GodotFonts.UiWithEmoji));
            var text = ArchUi.WrappedLabel(rule.Text, WpfColors.TextSecondary, Sz(12));
            row.AddChild(text);
            var remove = ArchUi.ActionButton(rule.RemoveAction, WpfButtonKind.Ghost, _contentTeardowns, Sz(11));
            remove.Text = "×";
            remove.TooltipText = string.IsNullOrWhiteSpace(rule.RemoveAction.ToolTip) ? rule.RemoveAction.Label : rule.RemoveAction.ToolTip;
            remove.SizeFlagsVertical = SizeFlags.ShrinkBegin;
            row.AddChild(remove);
            _content.AddChild(row);
        }

    }

    private void AddMembers(ArchInspectorModel model)
    {
        AddSectionHeader(model.MembersHeader);
        foreach (var member in model.Members) AddLinkRow(member);
    }

    /// <summary>Titled link lists (a step's Calls / Called by), each with an optional muted note.</summary>
    private void AddSections(ArchInspectorModel model)
    {
        foreach (var section in model.Sections)
        {
            if (section.IsCollapsible)
            {
                AddCollapsibleSection(section);
                continue;
            }
            AddSectionHeader(section.Title);
            if (!string.IsNullOrWhiteSpace(section.Note)) _content.AddChild(SectionNote(section));
            foreach (var link in section.Links) AddLinkRow(link, _content);
        }
    }

    private static Label SectionNote(ArchInspectorSection section)
    {
        var note = ArchUi.WrappedLabel(section.Note!, WpfColors.TextMuted, Sz(11), GodotFonts.Ui);
        if (!string.IsNullOrWhiteSpace(section.NoteToolTip))
        {
            note.TooltipText = section.NoteToolTip;
            note.MouseFilter = MouseFilterEnum.Stop;
        }
        return note;
    }

    /// <summary>A section that starts collapsed: its ▸ title and one-line summary, the rows shown once opened.</summary>
    private void AddCollapsibleSection(ArchInspectorSection section)
    {
        bool open = _openSections.Contains(section.Title);
        _content.AddChild(GodotStyleFactory.CreateDivider(WpfColors.BorderDark, 4, 2));
        var header = new LinkButton
        {
            Text = CollapsibleTitle(section.Title, open),
            Underline = LinkButton.UnderlineMode.OnHover,
            FocusMode = FocusModeEnum.None,
            TooltipText = open ? "Hide the list" : "Show the list"
        };
        header.AddThemeColorOverride("font_color", WpfColors.TextMuted);
        header.AddThemeColorOverride("font_hover_color", WpfColors.TextBright);
        header.AddThemeFontOverride("font", GodotFonts.Bold);
        header.SetAppFontSize(Sz(10));
        _content.AddChild(header);
        if (!string.IsNullOrWhiteSpace(section.Note)) _content.AddChild(SectionNote(section));

        var body = new VBoxContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill, Visible = open };
        body.AddThemeConstantOverride("separation", 6);
        foreach (var link in section.Links) AddLinkRow(link, body);
        _content.AddChild(body);

        string title = section.Title;
        ArchUi.OnPressed(header, () =>
        {
            bool nowOpen = !_openSections.Remove(title);
            if (nowOpen) _openSections.Add(title);
            body.Visible = nowOpen;
            header.Text = CollapsibleTitle(title, nowOpen);
            header.TooltipText = nowOpen ? "Hide the list" : "Show the list";
        }, _contentTeardowns);
    }

    private static string CollapsibleTitle(string title, bool open) => $"{(open ? "▾" : "▸")} {title.ToUpperInvariant()}";

    private void AddLinkRow(ArchInspectorLink member) => AddLinkRow(member, _content);

    private void AddLinkRow(ArchInspectorLink member, Container parent)
    {
        if (!string.IsNullOrWhiteSpace(member.GroupHeading))
        {
            parent.AddChild(ArchUi.Label(member.GroupHeading!, WpfColors.TextMuted, Sz(10), GodotFonts.SemiBold));
        }

        var row = new VBoxContainer();
        row.AddThemeConstantOverride("separation", 0);
        if (member.Command != null)
        {
            // A link-styled Button, not a LinkButton: it clips and ellipsizes, so a long label cannot push the row's Map button out of the panel.
            var link = new Button
            {
                Text = member.Label,
                Flat = true,
                SizeFlagsHorizontal = SizeFlags.ExpandFill,
                ClipText = true,
                TextOverrunBehavior = TextServer.OverrunBehavior.TrimEllipsis,
                Alignment = HorizontalAlignment.Left,
                FocusMode = FocusModeEnum.None,
                TooltipText = member.Detail ?? member.Label,
                Disabled = !ArchUi.CanExecute(member.Command)
            };
            foreach (var style in new[] { "normal", "hover", "pressed", "focus", "disabled" })
            {
                link.AddThemeStyleboxOverride(style, new StyleBoxEmpty());
            }
            link.AddThemeColorOverride("font_color", WpfColors.AccentLight);
            link.AddThemeColorOverride("font_hover_color", WpfColors.TextBright);
            link.AddThemeColorOverride("font_pressed_color", WpfColors.TextBright);
            link.AddThemeColorOverride("font_focus_color", WpfColors.AccentLight);
            link.AddThemeColorOverride("font_disabled_color", WpfColors.TextMuted);
            link.SetAppFontSize(Sz(12));
            var command = member.Command;
            ArchUi.OnPressed(link, () => ArchUi.Execute(command), _contentTeardowns);
            ArchUi.BindEnabled(link, command, _contentTeardowns);
            row.AddChild(link);
        }
        else
        {
            row.AddChild(ArchUi.EllipsisLabel(member.Label, WpfColors.TextPrimary, Sz(12)));
        }

        if (!string.IsNullOrWhiteSpace(member.Detail))
        {
            row.AddChild(ArchUi.EllipsisLabel(member.Detail!, WpfColors.TextMuted, Sz(11)));
        }
        if (member.Action is not { } action)
        {
            parent.AddChild(row);
            return;
        }
        // A row's own action (a Coverage area's paid Map) sits at its end, the text taking the rest of the line.
        var line = new HBoxContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill };
        line.AddThemeConstantOverride("separation", 6);
        row.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        line.AddChild(row);
        var button = ArchUi.ActionRow(action, WpfButtonKind.Secondary, _contentTeardowns, Sz(11), null, fill: false);
        button.SizeFlagsVertical = SizeFlags.ShrinkCenter;
        line.AddChild(button);
        parent.AddChild(line);
    }

    private void AddSectionHeader(string text)
    {
        _content.AddChild(GodotStyleFactory.CreateDivider(WpfColors.BorderDark, 4, 2));
        _content.AddChild(ArchUi.Label(text.ToUpperInvariant(), WpfColors.TextMuted, Sz(10), GodotFonts.Bold));
    }
}
