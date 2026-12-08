using System;
using System.Collections.ObjectModel;
using System.ComponentModel;
using Godot;
using WonderBuild.Brain.Godot.Common;
using WonderBuild.Brain.Godot.Themes;
using WonderBuild.Brain.Godot.Views.Components;
using WonderBuild.Architecture;
using WonderBuild.Presentation.Common;
using WonderBuild.Presentation.Staging.ViewModels.Graph;
using WonderBuild.Presentation.Architecture;
using WonderBuild.Presentation.Architecture.Graph;

namespace WonderBuild.Brain.Godot.Views;

/// <summary>
/// Godot card builders for Architecture DAG vertices (<see cref="ArchSubsystemVertex"/>, <see cref="ArchGroupVertex"/>,
/// <see cref="ArchStepVertex"/>, <see cref="ArchPortalVertex"/>, <see cref="ArchStructuralFileVertex"/>) and clickable
/// <c>▣</c> context chips on <see cref="FileGroupVertex"/> / <see cref="PlanTaskVertex"/>. Architecture cards are slim:
/// title, one meta line, at most one status badge and a selected outline; everything you can do with a node lives in
/// the tab's inspector and the card's right-click menu.
/// </summary>
public partial class StagingGraphViewNode
{
    private const float ArchCardWidth = 270f;
    private const float ArchPortalWidth = 250f;
    private const float ArchFileWidth = 240f;

    /// <summary>Notifies the Architecture tab when a user drags an <see cref="IArchPositionedVertex"/> card.</summary>
    public Action<string, double, double>? ArchNodePositionPinned { get; set; }

    /// <summary>A plain left click (no drag) on an Architecture card: the tab selects it (or completes a pick).</summary>
    public Action<string>? ArchNodeClicked { get; set; }

    /// <summary>The mouse entered an Architecture card (its node id) or left it (null): the tab shows its hidden links.</summary>
    public Action<string?>? ArchNodeHovered { get; set; }

    // The card the mouse last entered; a deferred leave of another card must not clear it.
    private string? _hoveredArchNodeId;

    /// <summary>A double-click on an Architecture card: the tab opens it.</summary>
    public Action<string>? ArchNodeOpened { get; set; }

    /// <summary>A right-click on an Architecture card: the tab shows that node's actions at the mouse.</summary>
    public Action<string>? ArchNodeContextRequested { get; set; }

    /// <summary>A plain left click on empty canvas while an Architecture graph is shown: the tab clears the selection.</summary>
    public Action? ArchCanvasClicked { get; set; }

    /// <summary>A plain left click on a selectable Architecture edge (its ArchEdgeId): the tab selects it.</summary>
    public Action<string>? ArchEdgeClicked { get; set; }

    /// <summary>A right-click on a selectable Architecture edge: the tab shows that edge's actions at the mouse.</summary>
    public Action<string>? ArchEdgeContextRequested { get; set; }

    /// <summary>Sort on the Architecture graph: the tab lays the view out again and saves it (Reset layout).</summary>
    public Action? ArchArrangeRequested { get; set; }

    /// <summary>Double-click on empty canvas (the Architecture tab goes one level up).</summary>
    public Action? ArchCanvasDoubleClicked { get; set; }

    private void AddArchContextChips(VBoxContainer vbox, ObservableCollection<ArchContextChipViewModel> chips, StagingGraphBrushSet brushes)
    {
        if (chips == null || chips.Count == 0) return;

        // The card's subsystem colour stripe, from the first chip (added once the card holds this content).
        if (chips[0].AccentColor is { Length: > 0 } stripeHex)
        {
            var stripeColor = GodotStyleFactory.ParseHex(stripeHex);
            Callable.From(() =>
            {
                if (GodotObject.IsInstanceValid(vbox) && vbox.GetParent() is Control card) card.AddChild(new ArchStripeNode(stripeColor));
            }).CallDeferred();
        }

        var flow = new HFlowContainer { MouseFilter = MouseFilterEnum.Pass };
        flow.AddThemeConstantOverride("h_separation", 4);
        flow.AddThemeConstantOverride("v_separation", 3);

        foreach (var chip in chips)
        {
            var btn = new Button
            {
                Text = chip.Label,
                TooltipText = chip.ToolTip,
                CustomMinimumSize = new Vector2(0, 20),
                MouseFilter = MouseFilterEnum.Stop
            };
            // A step found only through its file is muted and italic: near that step, not a precise link.
            StagingGraphStyleKit.ApplySecondaryButton(btn, brushes, 6, 1, chip.IsApproximate ? brushes.TextMuted : null);
            if (chip.IsApproximate) btn.AddThemeFontOverride("font", GodotFonts.GraphItalic);
            btn.SetAppFontSize(10);
            var cmd = chip.NavigateCommand;
            if (cmd != null)
            {
                Action onPressed = GuardedFromDive(() => { if (cmd.CanExecute(null)) cmd.Execute(null); });
                btn.Pressed += onPressed;
                btn.TreeExiting += () => btn.Pressed -= onPressed;
            }
            flow.AddChild(btn);
        }

        vbox.AddChild(flow);
    }

    /// <summary>
    /// A root card's impact line (the plan's or a task's): "Touches", one chip per subsystem ("▣ Core (3)", bordered in
    /// its colour) and the tail ("+1 more · 1 hint"). Hovering a chip fades the task or file cards that do not touch the
    /// subsystem; clicking opens the map.
    /// </summary>
    private void AddArchImpactLine(VBoxContainer vbox, IArchImpactCard vertex, StagingGraphBrushSet brushes)
    {
        if (!vertex.HasArchImpact) return;

        var flow = new HFlowContainer { MouseFilter = MouseFilterEnum.Pass, TooltipText = vertex.ArchImpactText ?? string.Empty };
        flow.AddThemeConstantOverride("h_separation", 4);
        flow.AddThemeConstantOverride("v_separation", 3);
        flow.AddChild(CreateWrappedLabel("Touches", brushes.TextMuted, 11));

        foreach (var chip in vertex.ArchImpactChips)
        {
            var btn = new Button
            {
                Text = chip.Label,
                TooltipText = chip.ToolTip,
                CustomMinimumSize = new Vector2(0, 20),
                MouseFilter = MouseFilterEnum.Stop,
                MouseDefaultCursorShape = CursorShape.PointingHand
            };
            StagingGraphStyleKit.ApplySecondaryButton(btn, brushes, 6, 1);
            if (chip.AccentColor is { Length: > 0 } hex)
            {
                var accent = GodotStyleFactory.ParseHex(hex);
                foreach (string state in new[] { "normal", "hover", "pressed" })
                {
                    if (btn.GetThemeStylebox(state) is StyleBoxFlat box && box.Duplicate() is StyleBoxFlat tinted)
                    {
                        tinted.BorderColor = accent;
                        btn.AddThemeStyleboxOverride(state, tinted);
                    }
                }
            }
            btn.SetAppFontSize(10);

            var open = chip.OpenCommand;
            Action onPressed = GuardedFromDive(() => { if (open?.CanExecute(null) == true) open.Execute(null); });
            Action onEnter = () => chip.SetHovered(true);
            Action onExit = () => chip.SetHovered(false);
            btn.Pressed += onPressed;
            btn.MouseEntered += onEnter;
            btn.MouseExited += onExit;
            btn.TreeExiting += () =>
            {
                chip.SetHovered(false);
                btn.Pressed -= onPressed;
                btn.MouseEntered -= onEnter;
                btn.MouseExited -= onExit;
            };
            flow.AddChild(btn);
        }

        if (vertex.HasArchImpactTail) flow.AddChild(CreateWrappedLabel(vertex.ArchImpactTail!, brushes.TextMuted, 10));
        vbox.AddChild(flow);
    }

    /// <summary>
    /// Rebuilds the plan root card when its impact line changes (WPF binds it live); other changes of the root vertex
    /// leave the card alone.
    /// </summary>
    private void FollowArchImpact(PlanGoalVertex vertex)
    {
        void OnChanged(object? sender, PropertyChangedEventArgs e)
        {
            if (e.PropertyName is nameof(PlanGoalVertex.ArchImpactText) or nameof(PlanGoalVertex.ArchImpactChips)) QueueRebuild();
        }

        vertex.PropertyChanged += OnChanged;
        _cardTeardowns.Add(() => vertex.PropertyChanged -= OnChanged);
    }

    /// <summary>
    /// Fades a plan task card (or a task's file card) while an impact chip of its root is hovered and the card does not
    /// touch that subsystem. Applied in place (a modulate on the card), never through a graph rebuild.
    /// </summary>
    private void FollowArchDimming<TVertex>(TVertex vertex, Control card) where TVertex : StagingVertexBase, IArchDimmable
    {
        void Apply() => card.Modulate = new Color(1f, 1f, 1f, vertex.IsArchDimmed ? 0.3f : 1f);

        void OnChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
        {
            if (e.PropertyName != nameof(IArchDimmable.IsArchDimmed)) return;
            Callable.From(() => { if (GodotObject.IsInstanceValid(card)) Apply(); }).CallDeferred();
        }

        Apply();
        vertex.PropertyChanged += OnChanged;
        _cardTeardowns.Add(() => vertex.PropertyChanged -= OnChanged);
    }

    /// <summary>
    /// Outlines a staging file card while Architecture's "Show in Staging Area" has it picked
    /// (<see cref="FileGroupVertex.IsArchLocated"/>). Applied in place, never through a graph rebuild.
    /// </summary>
    private void FollowArchLocated(FileGroupVertex vertex, Control card, StagingGraphBrushSet brushes)
    {
        var outline = new ArchLocatedOutlineNode(brushes.AccentSuccess) { Visible = vertex.IsArchLocated };
        card.AddChild(outline);

        void OnChanged(object? sender, PropertyChangedEventArgs e)
        {
            if (e.PropertyName != nameof(FileGroupVertex.IsArchLocated)) return;
            Callable.From(() =>
            {
                if (!GodotObject.IsInstanceValid(outline)) return;
                outline.Visible = vertex.IsArchLocated;
                outline.QueueRedraw();
            }).CallDeferred();
        }

        vertex.PropertyChanged += OnChanged;
        _cardTeardowns.Add(() => vertex.PropertyChanged -= OnChanged);
    }

    private Control BuildArchSubsystemCard(ArchSubsystemVertex sub, CelestialThemeDescriptor palette, StagingGraphBrushSet brushes, float minWidth)
    {
        var border = sub.Staleness == ArchNodeStaleness.Broken
            ? brushes.AccentDanger
            : sub.IsScopePinned
                ? brushes.AccentPrimary
                : brushes.BorderMuted;
        string meta = !string.IsNullOrWhiteSpace(sub.CardMetaText) ? sub.CardMetaText : sub.ScopeAndSizeLine;
        return BuildArchSlimCard(
            sub, palette, brushes, ArchCardWidth, sub.TierGlyph, brushes.AccentPrimary,
            () => sub.Title, meta, sub.StatusBadgeText, sub.StatusBadgeKind, border, sub.IsScopePinned, stacked: false,
            opacity: (float)sub.CardOpacity);
    }

    private Control BuildArchGroupCard(ArchGroupVertex group, CelestialThemeDescriptor palette, StagingGraphBrushSet brushes, float minWidth)
    {
        string meta = !string.IsNullOrWhiteSpace(group.CardMetaText) ? group.CardMetaText : group.MemberCountText;
        return BuildArchSlimCard(
            group, palette, brushes, ArchCardWidth, "▦", brushes.AccentPrimary,
            () => group.Title, meta, group.StatusBadgeText, group.StatusBadgeKind, brushes.AccentPrimary, group.IsScopePinned, stacked: true,
            opacity: (float)group.CardOpacity);
    }

    private Control BuildArchStepCard(ArchStepVertex step, CelestialThemeDescriptor palette, StagingGraphBrushSet brushes, float minWidth)
    {
        // Decision, Boundary and Error handler steps get their own accent (border, chip, glyph, a faint tint) and shape.
        Color? kindColor = ArchStepKindColors.For(step.Kind) is { } hex ? ArchUi.Themed(hex) : null;
        var border = step.Staleness == ArchNodeStaleness.Broken
            ? brushes.AccentDanger
            : kindColor ?? (step.IsScopePinned ? brushes.AccentPrimary : brushes.BorderMuted);
        string glyph = step.Kind switch
        {
            ArchStepKind.Decision => "◇",
            ArchStepKind.Boundary => "⇥",
            ArchStepKind.ErrorHandler => "⚠",
            _ => "●"
        };
        string meta = !string.IsNullOrWhiteSpace(step.CardMetaText) ? step.CardMetaText : step.PrimaryAnchorText;
        Action<StyleBoxFlat>? reshape = null;
        if (kindColor is { } accent)
        {
            reshape = style =>
            {
                style.BgColor = style.BgColor.Lerp(accent, 0.07f);
                if (step.Kind == ArchStepKind.Boundary)
                {
                    // Gate posts: thick left and right edges, near-square corners (the flow passes to the outside here).
                    style.BorderWidthLeft = 5;
                    style.BorderWidthRight = 5;
                    style.SetCornerRadiusAll(3);
                }
                else
                {
                    style.BorderWidthTop = Math.Max(style.BorderWidthTop, 2);
                    style.BorderWidthBottom = Math.Max(style.BorderWidthBottom, 2);
                    style.BorderWidthLeft = Math.Max(style.BorderWidthLeft, 2);
                    style.BorderWidthRight = Math.Max(style.BorderWidthRight, 2);
                }
            };
        }
        string? chip = step.Kind switch
        {
            ArchStepKind.Decision => "Decision",
            ArchStepKind.Boundary => "Boundary",
            ArchStepKind.ErrorHandler => "Error handler",
            _ => null
        };
        var card = BuildArchSlimCard(
            step, palette, brushes, ArchCardWidth, glyph, kindColor ?? brushes.AccentPrimary,
            () => step.Title, meta, step.StatusBadgeText, step.StatusBadgeKind, border, step.IsScopePinned, stacked: false,
            opacity: (float)step.CardOpacity, reshape: reshape, kindChip: chip, kindChipColor: kindColor, start: step.IsStart);
        // Decision: the flowchart diamond, as two notches on the card's sides.
        if (step.Kind == ArchStepKind.Decision && kindColor is { } gold)
        {
            card.AddChild(new ArchDecisionNotchesNode(brushes.SurfaceBackground, gold));
        }
        // The flow's colour on a big multi-flow graph: a stripe along the top.
        if (step.FlowColorHex is { } flowHex) card.AddChild(new ArchFlowStripeNode(GodotStyleFactory.ParseHex(flowHex), 3f));
        // Expanded into a room: the step is the room seen from outside, so it wears a room card's dashed outline.
        if (step.HasRoom) card.AddChild(new ArchDashedOutlineNode(step.RoomColorHex is { } roomHex ? GodotStyleFactory.ParseHex(roomHex) : brushes.AccentLight, outset: 5f));
        return card;
    }

    private Control BuildArchPortalCard(ArchPortalVertex portal, CelestialThemeDescriptor palette, StagingGraphBrushSet brushes, float minWidth)
    {
        // A hop to another project: a square-cornered card with a thick side stripe in the hop colour, the project as
        // its title and what is done there under it; never a capsule (that is a jump card).
        var hop = ArchDashedOutlineNode.ForTheme(GodotStyleFactory.ParseHex(ArchPortalVertex.HopColorHex));
        return BuildArchSlimCard(
            portal, palette, brushes, ArchPortalWidth, portal.PortalGlyph, hop,
            () => portal.ProjectTitle, portal.PortalMetaText, portal.StatusBadgeText, portal.StatusBadgeKind,
            portal.IsOutOfScope ? new Color(hop, 0.45f) : new Color(hop, 0.8f), pinned: false, stacked: false,
            opacity: (float)portal.CardOpacity,
            reshape: box =>
            {
                box.BorderWidthLeft = 6;
                box.SetCornerRadiusAll(4);
            });
    }

    private Control BuildArchStructuralFileCard(ArchStructuralFileVertex file, CelestialThemeDescriptor palette, StagingGraphBrushSet brushes, float minWidth)
    {
        string meta = !string.IsNullOrWhiteSpace(file.CardMetaText) ? file.CardMetaText : file.SymbolsSummary;
        return BuildArchSlimCard(
            file, palette, brushes, ArchFileWidth, "▤", brushes.FileNodeTitle,
            () => file.FileName, meta, file.StatusBadgeText, file.StatusBadgeKind, brushes.FileNodeBorder, pinned: false, stacked: false,
            opacity: (float)file.CardOpacity);
    }

    /// <summary>
    /// A project the active plan creates where no subsystem owns code yet: "New: src/Billing" with the planned badge, on a
    /// dashed plate (no solid border), so it never reads as a real project.
    /// </summary>
    private Control BuildArchGhostCard(ArchGhostVertex ghost, CelestialThemeDescriptor palette, StagingGraphBrushSet brushes, float minWidth)
    {
        var card = BuildArchSlimCard(
            ghost, palette, brushes, ArchCardWidth, "✚", WpfColors.PlanAccent,
            () => ghost.Title, ghost.CardMetaText, ghost.StatusBadgeText, ghost.StatusBadgeKind, new Color(0, 0, 0, 0),
            pinned: false, stacked: false, opacity: (float)ghost.CardOpacity);
        card.AddChild(new ArchDashedOutlineNode(WpfColors.PlanAccent));
        return card;
    }

    /// <summary>
    /// A flow's title over its steps in All flows: "Export report · 6 steps" on a faint plate with an underline. A Button,
    /// so it takes its own clicks (no select, no drag); a click narrows the view to the flow.
    /// </summary>
    private Control BuildArchLaneTitleCard(ArchLaneTitleVertex lane, StagingGraphBrushSet brushes)
    {
        var button = new Button
        {
            TooltipText = lane.ToolTip,
            FocusMode = FocusModeEnum.None,
            MouseFilter = MouseFilterEnum.Stop,
            MouseDefaultCursorShape = CursorShape.PointingHand,
            Modulate = new Color(1, 1, 1, (float)lane.CardOpacity)
        }.WithAutomationId("Arch.LaneTitle");
        // The theme's text colour, faint: white would vanish on a light theme (TabulaRasa).
        StyleBoxFlat Plate(float alpha, Color line) => new()
        {
            BgColor = new Color(brushes.TextPrimary, alpha),
            BorderColor = line,
            BorderWidthBottom = 2,
            CornerRadiusTopLeft = 5, CornerRadiusTopRight = 5, CornerRadiusBottomLeft = 5, CornerRadiusBottomRight = 5,
            ContentMarginLeft = 8, ContentMarginRight = 8, ContentMarginTop = 3, ContentMarginBottom = 3,
            AntiAliasing = true
        };
        var line = lane.FlowColorHex is { } laneHex ? GodotStyleFactory.ParseHex(laneHex) : brushes.BorderMuted;
        button.AddThemeStyleboxOverride("normal", Plate(0.05f, line));
        button.AddThemeStyleboxOverride("focus", Plate(0.05f, line));
        button.AddThemeStyleboxOverride("hover", Plate(0.12f, brushes.AccentPrimary));
        button.AddThemeStyleboxOverride("pressed", Plate(0.18f, brushes.AccentPrimary));

        var row = new HBoxContainer { MouseFilter = MouseFilterEnum.Ignore };
        row.AddThemeConstantOverride("separation", 0);
        row.AddChild(StagingGraphStyleKit.CreateLabel(lane.FlowTitle, brushes.TextBright, 13, GodotFonts.SemiBold));
        row.AddChild(StagingGraphStyleKit.CreateLabel($" · {lane.CountText}", brushes.TextMuted, 11, GodotFonts.Ui));
        if (lane.HasDirtySteps) row.AddChild(StagingGraphStyleKit.CreateLabel($" · {lane.DirtyText}", brushes.AccentWarning, 11, GodotFonts.Ui));
        foreach (var child in row.GetChildren())
        {
            if (child is Control c)
            {
                c.MouseFilter = MouseFilterEnum.Ignore;
                c.SizeFlagsVertical = SizeFlags.ShrinkCenter;
            }
        }
        button.AddChild(row);
        row.Position = new Vector2(8, 3);

        // A plain holder: the canvas positions and sizes cards; the button keeps its own size inside it.
        var card = new Control { MouseFilter = MouseFilterEnum.Ignore, TooltipText = lane.ToolTip };
        card.AddChild(button);

        // The label row sizes the button (a Button does not size itself to child controls) and the holder too, whose
        // size is what hover hit-testing and fit-to-view read; the row is measured again once it is in the tree.
        void FitToRow()
        {
            if (!GodotObject.IsInstanceValid(button) || !GodotObject.IsInstanceValid(card)) return;
            button.CustomMinimumSize = row.GetCombinedMinimumSize() + new Vector2(16, 6);
            card.CustomMinimumSize = button.CustomMinimumSize;
        }
        row.Resized += FitToRow;
        FitToRow();

        var command = lane.OpenCommand;
        Action onPressed = GuardedFromDive(() => { if (command?.CanExecute(null) == true) command.Execute(null); });
        button.Pressed += onPressed;

        // Task lens dimming changes CardOpacity in place (no rebuild), as on the other cards.
        void OnLaneChanged(object? sender, PropertyChangedEventArgs e)
        {
            if (e.PropertyName != nameof(IArchPositionedVertex.CardOpacity)) return;
            Callable.From(() =>
            {
                if (GodotObject.IsInstanceValid(button)) button.Modulate = new Color(1, 1, 1, (float)lane.CardOpacity);
            }).CallDeferred();
        }
        lane.PropertyChanged += OnLaneChanged;

        _cardTeardowns.Add(() =>
        {
            lane.PropertyChanged -= OnLaneChanged;
            if (GodotObject.IsInstanceValid(button)) button.Pressed -= onPressed;
            if (GodotObject.IsInstanceValid(row)) row.Resized -= FitToRow;
        });
        return card;
    }

    /// <summary>One flow of a big graph in the Flows overview: name, step count and entry step, its colour on top.</summary>
    private Control BuildArchFlowCard(ArchFlowCardVertex flow, CelestialThemeDescriptor palette, StagingGraphBrushSet brushes)
    {
        var card = BuildArchSlimCard(
            flow, palette, brushes, ArchCardWidth, "≋", brushes.AccentLight,
            () => flow.Title, flow.CardMetaText, flow.StatusBadgeText, flow.StatusBadgeKind,
            brushes.BorderMuted, pinned: false, stacked: false, opacity: (float)flow.CardOpacity);
        if (flow.FlowColorHex is { } hex) card.AddChild(new ArchFlowStripeNode(GodotStyleFactory.ParseHex(hex), 4f));
        return card;
    }

    /// <summary>
    /// A door, back link or other room of a map seen as rooms: the room's name, where it enters, its step count; a dashed
    /// outline in the room's colour marks it as a way to another room rather than a step.
    /// </summary>
    // How much of the room's colour a connected room's card plate takes.
    private const float RoomCardTint = 0.12f;

    private Control BuildArchRoomLinkCard(ArchRoomLinkVertex link, CelestialThemeDescriptor palette, StagingGraphBrushSet brushes)
    {
        var outline = link.FlowColorHex is { } hex ? GodotStyleFactory.ParseHex(hex) : brushes.BorderMuted;
        bool jump = link.Kind == ArchRoomLinkKind.Jump;
        // A jump stands in for a long edge: a small pill, not a room card.
        // A jump stands in for a long edge, not a room: a pill with a solid thin outline. Doors and back links keep the
        // dashed outline of a way to another room.
        // A jump shows what it leads to: another room keeps the dashed outline (in the room's colour); a step gets a
        // solid outline in its kind's colour (muted for a plain step), the arrow and symbol in that colour too.
        // A ghost step of another room: faded (its opacity), the room's dashed outline, the step kind's symbol and colour.
        bool ghost = link.Kind == ArchRoomLinkKind.Ghost;
        Color? kind = (jump || ghost) && link.JumpKindColorHex is { } kindHex ? ArchUi.Themed(kindHex) : null;
        bool dashed = !jump || link.JumpToRoom;
        float width = jump ? (float)ArchRoomLinkVertex.JumpWidth
            : ghost ? (float)ArchRoomLinkVertex.GhostWidth
            : ArchCardWidth;
        // A ghost is a see-through copy of a step that lives in another room: no plate (the canvas shows through), a
        // thin dotted outline. A connected room's card is a place: its plate tinted with the room's colour.
        bool roomCard = link.Kind is ArchRoomLinkKind.Door or ArchRoomLinkKind.Other && link.FlowColorHex != null;
        Action<StyleBoxFlat>? reshape = ghost
            ? box => box.BgColor = new Color(0, 0, 0, 0)
            : roomCard ? box => box.BgColor = box.BgColor.Lerp(outline, RoomCardTint) : null;
        var card = BuildArchSlimCard(
            link, palette, brushes, width, link.Glyph, kind ?? brushes.AccentLight,
            () => link.Title, link.CardMetaText, link.StatusBadgeText, link.StatusBadgeKind,
            dashed ? new Color(0, 0, 0, 0) : kind ?? brushes.BorderMuted,
            pinned: false, stacked: false, opacity: (float)link.CardOpacity, pill: jump, reshape: reshape);
        // A jump card is a capsule: its dashes follow the round ends.
        if (dashed) card.AddChild(new ArchDashedOutlineNode(outline, radius: jump ? 26f : 0f, dotted: ghost));
        return card;
    }

    /// <summary>A folder's heading over its block of file cards (the Files view's grid): text only, no plate.</summary>
    private Control BuildArchFolderLabelCard(ArchFolderLabelVertex folder, StagingGraphBrushSet brushes)
    {
        var card = new PanelContainer { CustomMinimumSize = new Vector2(ArchFileWidth, 0), MouseFilter = MouseFilterEnum.Pass, TooltipText = folder.Label };
        card.AddThemeStyleboxOverride("panel", new StyleBoxEmpty());
        var row = new HBoxContainer { MouseFilter = MouseFilterEnum.Pass };
        row.AddThemeConstantOverride("separation", 6);
        row.AddChild(StagingGraphStyleKit.CreateLabel("▸", brushes.TextMuted, 12, GodotFonts.Bold));
        row.AddChild(StagingGraphStyleKit.CreateLabel(folder.Label, brushes.TextSecondary, 12, GodotFonts.SemiBold));
        card.AddChild(row);
        return card;
    }

    /// <summary>
    /// One slim Architecture card: glyph + title (+ pin mark) + status badge on the first row, the meta line under it.
    /// The plate swaps to the selected outline when <see cref="IArchPositionedVertex.IsSelected"/> changes, and the
    /// title follows the vertex's title (the edit dialog changes it without a redraw).
    /// </summary>
    private PanelContainer BuildArchSlimCard(
        IArchPositionedVertex vertex,
        CelestialThemeDescriptor palette,
        StagingGraphBrushSet brushes,
        float width,
        string glyph,
        Color glyphColor,
        Func<string> title,
        string? meta,
        string? badgeText,
        ArchStatusBadgeKind badgeKind,
        Color border,
        bool pinned,
        bool stacked,
        float opacity,
        bool pill = false,
        Action<StyleBoxFlat>? reshape = null,
        string? kindChip = null,
        Color? kindChipColor = null,
        bool start = false)
    {
        int padX = pill ? 10 : 12;
        int padY = pill ? 5 : 8;
        var background = pill ? brushes.PanelBackground : brushes.SurfaceBackground;
        // The card's structured tooltip (IArchPositionedVertex.CardTip), read when it opens (a rename shows at once); the
        // plain text only makes Godot ask for it.
        var card = CreatePlateCard(palette, brushes, width, background, border, 1.5f, padX, padY, false, new ArchTipPanel { TipSource = () => vertex.CardTip });
        card.TooltipText = vertex.CardTip.ToString();

        var normalStyle = StagingGraphStyleKit.CreatePlate(brushes, background, border, 1.5f, padX, padY, false);
        // Selected: the accent light outline and glow, as the WPF cards. INVARIANT: a step of a kind keeps its kind's colour
        // on the border; the selection shows as the thicker border and the glow.
        var selectedStyle = StagingGraphStyleKit.CreatePlate(brushes, background, kindChipColor ?? brushes.AccentLight, 3f, padX, padY, false);
        selectedStyle.ShadowColor = new Color(brushes.AccentLight, 0.45f);
        selectedStyle.ShadowSize = 10;
        // A card with no border of its own (a room card, its dashed outline drawn over it): selected, it glows, with no
        // solid border showing under the dashes.
        if (border.A <= 0.001f) selectedStyle.BorderColor = new Color(0, 0, 0, 0);
        reshape?.Invoke(normalStyle);
        reshape?.Invoke(selectedStyle);
        // A jump card: a true capsule (round ends), unlike every other card.
        if (pill)
        {
            normalStyle.SetCornerRadiusAll(26);
            selectedStyle.SetCornerRadiusAll(26);
        }
        card.AddThemeStyleboxOverride("panel", vertex.IsSelected ? selectedStyle : normalStyle);

        if (stacked)
        {
            var backdrop = new ArchStackBackdropNode(background, border, brushes.NodeCornerRadius);
            card.AddChild(backdrop);
            card.MoveChild(backdrop, 0);
        }

        var vbox = new VBoxContainer { MouseFilter = MouseFilterEnum.Pass };
        vbox.AddThemeConstantOverride("separation", 3);
        card.AddChild(vbox);

        var header = new HBoxContainer { MouseFilter = MouseFilterEnum.Pass };
        header.AddThemeConstantOverride("separation", 6);
        // Expand in place: ▸ / ▾ before the glyph, the details under the footer.
        var expandable = vertex is IArchExpandableVertex { HasDetails: true } exp ? exp : null;
        Button? expandToggle = null;
        if (expandable != null)
        {
            expandToggle = BuildArchExpandToggle(expandable, brushes);
            header.AddChild(expandToggle);
        }
        header.AddChild(StagingGraphStyleKit.CreateLabel(glyph, glyphColor, pill ? 11 : 13, GodotFonts.Bold));
        var titleLabel = StagingGraphStyleKit.CreateLabel(title(), brushes.TextBright, pill ? 11 : 13, pill ? GodotFonts.SemiBold : GodotFonts.Bold);
        titleLabel.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        titleLabel.CustomMinimumSize = new Vector2(40, 0);
        // Full names: up to two lines, then an ellipsis (the tooltip has the rest).
        titleLabel.AutowrapMode = TextServer.AutowrapMode.WordSmart;
        titleLabel.MaxLinesVisible = 2;
        titleLabel.TextOverrunBehavior = TextServer.OverrunBehavior.TrimEllipsis;
        header.AddChild(titleLabel);
        vbox.AddChild(header);

        var action = vertex.CardAction;
        bool hasKindChip = !string.IsNullOrWhiteSpace(kindChip);
        bool hasBadge = !string.IsNullOrWhiteSpace(badgeText) && badgeKind != ArchStatusBadgeKind.None;
        var hiddenLinks = vertex is IArchLinkBadgeVertex { HasHiddenLinks: true } badged ? badged : null;
        if (!string.IsNullOrWhiteSpace(meta) || action != null || hasKindChip || hasBadge || pinned || start || hiddenLinks != null)
        {
            var footer = new HBoxContainer { MouseFilter = MouseFilterEnum.Pass };
            footer.AddThemeConstantOverride("separation", 8);
            // The kind chip, the status badge ("1 staged") and the pin lead the meta line, so the name above keeps the
            // card's full width. Start comes first: where the flow begins.
            if (start)
            {
                var startChip = StagingGraphStyleKit.CreateMetaChipLabel(ArchStepVertex.StartBadgeText, brushes.AccentLight, brushes.AccentLight, 9, GodotFonts.Bold);
                startChip.TooltipText = ArchStepVertex.StartBadgeToolTip;
                footer.AddChild(startChip);
            }
            if (hasKindChip)
            {
                var chipColor = kindChipColor ?? brushes.TextMuted;
                footer.AddChild(StagingGraphStyleKit.CreateMetaChipLabel(kindChip!, chipColor, chipColor, 9, GodotFonts.Bold));
            }
            if (hasBadge)
            {
                var badgeColor = ResolveArchBadgeColor(badgeKind, brushes);
                footer.AddChild(vertex.StatusBadgeCommand is { } badgeCommand
                    ? BuildArchBadgeButton(badgeText!, badgeColor, badgeCommand, vertex.StatusBadgeToolTip, brushes)
                    : badgeKind == ArchStatusBadgeKind.Unsaved
                        // Unsaved is the loudest work-in-progress state: a filled chip (a pale tint on a light theme).
                        ? BuildUnsavedChip(badgeText!)
                        : StagingGraphStyleKit.CreateMetaChipLabel(badgeText!, badgeColor, badgeColor, 9, GodotFonts.Bold));
            }
            if (hiddenLinks != null)
            {
                // Busy cards' hidden links (ArchBusyLinks): a filled blue chip, unlike the outlined status badges and the teal lines.
                var (linkFill, linkText) = ArchUi.LinkBadge();
                // A drawn circled plus leads the text: these are links beyond the ones drawn (ArchCirclePlusIcon).
                var links = new PanelContainer { MouseFilter = MouseFilterEnum.Pass, SizeFlagsVertical = SizeFlags.ShrinkCenter }
                    .WithAutomationId("Arch.CardHiddenLinks");
                links.AddThemeStyleboxOverride("panel", StagingGraphStyleKit.CreateStatusChip(linkFill, padX: 6));
                var linksRow = new HBoxContainer { MouseFilter = MouseFilterEnum.Pass };
                linksRow.AddThemeConstantOverride("separation", 3);
                linksRow.AddChild(new ArchCirclePlusIcon(linkText));
                linksRow.AddChild(StagingGraphStyleKit.CreateLabel(hiddenLinks.HiddenLinksText!, linkText, 9, GodotFonts.Bold));
                links.AddChild(linksRow);
                links.TooltipText = hiddenLinks.HiddenLinksToolTip ?? string.Empty;
                footer.AddChild(links);
            }
            if (pinned)
            {
                var pin = StagingGraphStyleKit.CreateLabel(SymbolGlyphs.Scope, brushes.TextMuted, 9, GodotFonts.Ui);
                pin.TooltipText = "Pinned into the prompt scope (itself or through its room)";
                footer.AddChild(pin);
            }
            var metaLabel = StagingGraphStyleKit.CreateLabel(meta ?? string.Empty, brushes.TextMuted, 10, GodotFonts.Ui);
            metaLabel.SizeFlagsHorizontal = SizeFlags.ExpandFill;
            metaLabel.CustomMinimumSize = new Vector2(40, 0);
            metaLabel.ClipText = true;
            metaLabel.TextOverrunBehavior = TextServer.OverrunBehavior.TrimEllipsis;
            footer.AddChild(metaLabel);
            if (action != null) footer.AddChild(BuildArchCardActionButton(action, brushes));
            vbox.AddChild(footer);
        }

        VBoxContainer? details = null;
        if (expandable != null)
        {
            details = new VBoxContainer { MouseFilter = MouseFilterEnum.Pass, Visible = expandable.IsExpanded };
            details.AddThemeConstantOverride("separation", 3);
            FillArchDetails(details, expandable, brushes);
            vbox.AddChild(details);
        }

        // A paid map call running for this card (Map flow for a project, Map this area for an area): a spell drawn around it.
        ArchMappingSpellNode? spell = null;
        if (vertex is IArchMappingVertex mappable)
        {
            spell = new ArchMappingSpellNode { Visible = mappable.IsMapping };
            card.AddChild(spell);
        }

        if (vertex is INotifyPropertyChanged observable)
        {
            void OnVertexChanged(object? sender, PropertyChangedEventArgs e)
            {
                if (e.PropertyName == nameof(IArchMappingVertex.IsMapping) && spell != null && vertex is IArchMappingVertex mapped)
                {
                    Callable.From(() =>
                    {
                        if (GodotObject.IsInstanceValid(spell)) spell.Visible = mapped.IsMapping;
                    }).CallDeferred();
                }
                else if (e.PropertyName == nameof(IArchPositionedVertex.IsSelected))
                {
                    Callable.From(() =>
                    {
                        if (GodotObject.IsInstanceValid(card)) card.AddThemeStyleboxOverride("panel", vertex.IsSelected ? selectedStyle : normalStyle);
                    }).CallDeferred();
                }
                else if (e.PropertyName == nameof(IArchPositionedVertex.CardOpacity))
                {
                    Callable.From(() =>
                    {
                        if (GodotObject.IsInstanceValid(card)) ApplyPlateOpacity(card, (float)vertex.CardOpacity);
                    }).CallDeferred();
                }
                else if (e.PropertyName == nameof(IStagingVertex.DisplayTitle))
                {
                    Callable.From(() =>
                    {
                        if (GodotObject.IsInstanceValid(titleLabel)) titleLabel.Text = title();
                    }).CallDeferred();
                }
                else if (e.PropertyName == nameof(IArchExpandableVertex.IsExpanded) && expandable != null)
                {
                    Callable.From(() =>
                    {
                        if (GodotObject.IsInstanceValid(details)) details!.Visible = expandable.IsExpanded;
                        if (GodotObject.IsInstanceValid(expandToggle))
                        {
                            expandToggle!.Text = expandable.ExpandToggleText;
                            expandToggle.TooltipText = expandable.ExpandToggleToolTip;
                        }
                    }).CallDeferred();
                }
                else if (e.PropertyName == nameof(IArchExpandableVertex.DetailLines) && expandable != null)
                {
                    Callable.From(() =>
                    {
                        if (GodotObject.IsInstanceValid(details)) FillArchDetails(details!, expandable, brushes);
                    }).CallDeferred();
                }
            }

            observable.PropertyChanged += OnVertexChanged;
            _cardTeardowns.Add(() => observable.PropertyChanged -= OnVertexChanged);
        }

        ApplyPlateOpacity(card, opacity);
        return card;
    }

    /// <summary>The ▸ / ▾ that expands a card in place; it takes its own clicks (no select or drag).</summary>
    private Button BuildArchExpandToggle(IArchExpandableVertex card, StagingGraphBrushSet brushes)
    {
        var toggle = new Button
        {
            Text = card.ExpandToggleText,
            TooltipText = card.ExpandToggleToolTip,
            // Not Flat: a flat Button skips its styleboxes, and the plate below is what shows it is a button.
            FocusMode = FocusModeEnum.None,
            MouseFilter = MouseFilterEnum.Stop,
            MouseDefaultCursorShape = CursorShape.PointingHand,
            SizeFlagsVertical = SizeFlags.ShrinkBegin,
            // A real target: the ▸ glyph alone is a few pixels wide at any zoom.
            CustomMinimumSize = new Vector2(18, 18),
            Alignment = HorizontalAlignment.Center
        }.WithAutomationId("Arch.CardExpand");
        toggle.SetAppFontSize(15);
        toggle.AddThemeColorOverride("font_color", brushes.TextSecondary);
        toggle.AddThemeColorOverride("font_hover_color", brushes.TextBright);
        toggle.AddThemeColorOverride("font_pressed_color", brushes.TextBright);
        // The theme's text colour, faint: white would vanish on a light theme (TabulaRasa).
        StyleBoxFlat Plate(float alpha) => new()
        {
            BgColor = new Color(brushes.TextPrimary, alpha),
            CornerRadiusTopLeft = 4, CornerRadiusTopRight = 4, CornerRadiusBottomLeft = 4, CornerRadiusBottomRight = 4,
            ContentMarginLeft = 2, ContentMarginRight = 2, ContentMarginTop = 0, ContentMarginBottom = 0,
            AntiAliasing = true
        };
        // A faint plate shows it is a button; hover and press light it up.
        toggle.AddThemeStyleboxOverride("normal", Plate(0.05f));
        toggle.AddThemeStyleboxOverride("focus", Plate(0.05f));
        toggle.AddThemeStyleboxOverride("hover", Plate(0.14f));
        toggle.AddThemeStyleboxOverride("pressed", Plate(0.2f));
        var command = card.ToggleExpandCommand;
        Action onPressed = GuardedFromDive(() => { if (command.CanExecute(null)) command.Execute(null); });
        toggle.Pressed += onPressed;
        _cardTeardowns.Add(() => { if (GodotObject.IsInstanceValid(toggle)) toggle.Pressed -= onPressed; });
        return toggle;
    }

    /// <summary>The expanded card's lines: the description wrapped, then "Label  text" rows (full text in the tooltip).</summary>
    private static void FillArchDetails(VBoxContainer details, IArchExpandableVertex card, StagingGraphBrushSet brushes)
    {
        foreach (var child in details.GetChildren()) child.QueueFree();
        details.AddChild(new HSeparator { MouseFilter = MouseFilterEnum.Ignore, Modulate = new Color(1, 1, 1, 0.35f) });
        foreach (var line in card.DetailLines)
        {
            var text = StagingGraphStyleKit.CreateLabel(line.Text, line.HasLabel ? brushes.TextSecondary : brushes.TextPrimary, 10, GodotFonts.Ui);
            text.AutowrapMode = TextServer.AutowrapMode.WordSmart;
            text.SizeFlagsHorizontal = SizeFlags.ExpandFill;
            text.CustomMinimumSize = new Vector2(40, 0);
            text.TooltipText = line.ToolTip;
            text.MouseFilter = MouseFilterEnum.Pass;
            if (!line.HasLabel)
            {
                details.AddChild(text);
                continue;
            }

            var row = new HBoxContainer { MouseFilter = MouseFilterEnum.Pass };
            row.AddThemeConstantOverride("separation", 6);
            var label = StagingGraphStyleKit.CreateLabel(line.Label!, brushes.TextMuted, 9, GodotFonts.Bold);
            label.CustomMinimumSize = new Vector2(46, 0);
            label.VerticalAlignment = VerticalAlignment.Top;
            row.AddChild(label);
            row.AddChild(text);
            details.AddChild(row);
        }
    }

    /// <summary>
    /// A status badge that does something when clicked (Staged: Show in Staging Area): the badge's chip with a faint fill,
    /// "⇢" before the text, filled on hover; it takes its own clicks (no select or drag).
    /// </summary>
    private Control BuildArchBadgeButton(string text, Color color, System.Windows.Input.ICommand command, string? toolTip, StagingGraphBrushSet brushes)
    {
        var button = new Button
        {
            Text = "⇢ " + text,
            TooltipText = toolTip ?? text,
            FocusMode = FocusModeEnum.None,
            MouseFilter = MouseFilterEnum.Stop,
            MouseDefaultCursorShape = CursorShape.PointingHand,
            SizeFlagsVertical = SizeFlags.ShrinkCenter
        }.WithAutomationId("Arch.CardStatusBadge");
        button.SetAppFontSize(9);
        button.AddThemeFontOverride("font", GodotFonts.Bold);
        button.AddThemeColorOverride("font_color", color);
        button.AddThemeColorOverride("font_hover_color", brushes.TextBright);
        button.AddThemeColorOverride("font_pressed_color", brushes.TextBright);
        var normal = GodotStyleFactory.CreateBox(new Color(color, 0.14f), color, 9, 7, 2, 1);
        var hover = GodotStyleFactory.CreateBox(new Color(color, 0.45f), color, 9, 7, 2, 1);
        button.AddThemeStyleboxOverride("normal", normal);
        button.AddThemeStyleboxOverride("hover", hover);
        button.AddThemeStyleboxOverride("pressed", hover);
        Action onPressed = GuardedFromDive(() => { if (command.CanExecute(null)) command.Execute(null); });
        button.Pressed += onPressed;
        _cardTeardowns.Add(() => { if (GodotObject.IsInstanceValid(button)) button.Pressed -= onPressed; });
        return button;
    }

    /// <summary>The card's one action (Open flow, Map flow, Bind to code, Code); it takes its own clicks.</summary>
    private Control BuildArchCardActionButton(ArchActionItem action, StagingGraphBrushSet brushes)
    {
        var button = new Button
        {
            Text = action.Label,
            TooltipText = action.ToolTip ?? action.Label,
            FocusMode = FocusModeEnum.None,
            MouseFilter = MouseFilterEnum.Stop,
            MouseDefaultCursorShape = CursorShape.PointingHand
        }.WithAutomationId("Arch.CardAction");
        button.SetAppFontSize(10);
        var color = action.IsPaid ? WpfColors.PlanAccent : brushes.AccentLight;
        button.AddThemeColorOverride("font_color", color);
        button.AddThemeColorOverride("font_hover_color", brushes.TextBright);
        var normal = GodotStyleFactory.CreateBox(new Color(0, 0, 0, 0), brushes.BorderMuted, 4, 7, 1, 1);
        var hover = GodotStyleFactory.CreateBox(brushes.PanelBackground, brushes.AccentPrimary, 4, 7, 1, 1);
        button.AddThemeStyleboxOverride("normal", normal);
        button.AddThemeStyleboxOverride("hover", hover);
        button.AddThemeStyleboxOverride("pressed", hover);
        var command = action.Command;
        Action onPressed = GuardedFromDive(() => { if (command.CanExecute(null)) command.Execute(null); });
        button.Pressed += onPressed;
        _cardTeardowns.Add(() => { if (GodotObject.IsInstanceValid(button)) button.Pressed -= onPressed; });
        return button;
    }

    private static Color ArchInProgress => ArchUi.Themed(ArchStatusColors.InProgress);

    private static PanelContainer BuildUnsavedChip(string text)
    {
        var (fill, foreground) = ArchUi.InProgressChip();
        return StagingGraphStyleKit.CreateStatusChipLabel(text, fill, foreground, 9, padX: 7);
    }

    private static Color ResolveArchBadgeColor(ArchStatusBadgeKind kind, StagingGraphBrushSet brushes) => kind switch
    {
        ArchStatusBadgeKind.Broken => brushes.AccentDanger,
        ArchStatusBadgeKind.Drifted => ArchUi.Amber,
        // Committed since the map was made: quiet, so a pile of them does not light the map up.
        ArchStatusBadgeKind.Edited => brushes.TextMuted,
        ArchStatusBadgeKind.Unsaved or ArchStatusBadgeKind.Uncommitted => ArchInProgress,
        ArchStatusBadgeKind.Staged => ArchUi.Themed(ArchStatusColors.Staged),
        ArchStatusBadgeKind.Planned => WpfColors.PlanAccent,
        // Facts that ask for no action: the secondary text colour, so amber means only "out of date" (ArchStatusColors).
        ArchStatusBadgeKind.BlastRadius or ArchStatusBadgeKind.SplitScope => brushes.TextSecondary,
        ArchStatusBadgeKind.StepCode => brushes.AccentPrimary,
        _ => brushes.TextMuted
    };
}
