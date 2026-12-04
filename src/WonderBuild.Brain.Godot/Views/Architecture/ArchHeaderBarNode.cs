using System;
using System.Collections.Generic;
using System.Linq;
using Godot;
using WonderBuild.Brain.Godot.Common;
using WonderBuild.Brain.Godot.Themes;
using WonderBuild.Presentation.Architecture;

namespace WonderBuild.Brain.Godot.Views;

/// <summary>
/// The Architecture tab's "where am I" chrome: the header row (breadcrumb, level badge, issues chip, the one primary
/// action and the "⋯" menu), the sub-header row (view caption, Graph | List, All | Scope | Task, Flow | Files, the
/// inspector toggle), the pick-mode bar and the git baseline notice.
/// </summary>
internal sealed partial class ArchHeaderBarNode : VBoxContainer
{
    private readonly List<Action> _teardowns = new();
    private readonly List<Action> _dynamicTeardowns = new();
    private ArchTabViewModel? _viewModel;

    private PanelContainer _headerBar = null!;
    private HBoxContainer _crumbs = null!;
    private PanelContainer _graphKindBadge = null!;
    private Label _graphKindLabel = null!;
    private Button _issuesChip = null!;
    private HBoxContainer _busyBox = null!;
    private WonderBuild.Brain.Godot.Views.Components.PromptBarWorkingSpinner _busySpinner = null!;
    private Label _busyLabel = null!;
    private HBoxContainer _primaryHost = null!;
    private Button _moreButton = null!;

    private PanelContainer _subBar = null!;
    private Label _caption = null!;
    private ArchSegmentedControl _viewSegments = null!;
    private ArchSegmentedControl _filterSegments = null!;
    private ArchSegmentedControl _levelSegments = null!;
    private ArchSegmentedControl _linkSegments = null!;
    private Button _inspectorToggle = null!;

    private PanelContainer _pickBar = null!;
    private Label _pickIcon = null!;
    private Label _pickLabel = null!;
    private Button _cancelPickButton = null!;
    private PanelContainer _gitBar = null!;
    private PanelContainer _lensBar = null!;
    private Label _lensIcon = null!;
    private Label _lensLabel = null!;
    private Button _clearLensButton = null!;
    private Label _gitLabel = null!;
    private Label _gitIcon = null!;

    private ArchActionPopup _menuPopup = null!;
    private ArchIssuesPopup _issuesPopup = null!;

    /// <summary>The inspector toggle was clicked (true = show).</summary>
    public Action<bool>? InspectorToggled { get; set; }

    public ArchHeaderBarNode()
    {
        AddThemeConstantOverride("separation", 0);
        BuildHeaderRow();
        BuildSubHeaderRow();
        BuildBars();

        _menuPopup = new ArchActionPopup { Name = "ArchMenuPopup" };
        AddChild(_menuPopup);
        _issuesPopup = new ArchIssuesPopup { Name = "ArchIssuesPopup" };
        AddChild(_issuesPopup);
    }

    public void Bind(ArchTabViewModel? viewModel)
    {
        _viewModel = viewModel;
        if (viewModel == null)
        {
            _menuPopup.Hide();
            _issuesPopup.Hide();
        }
    }

    public void SetInspectorShown(bool shown) => _inspectorToggle.SetPressedNoSignal(shown);

    public override void _ExitTree()
    {
        ArchUi.RunTeardowns(_dynamicTeardowns);
        ArchUi.RunTeardowns(_teardowns);
        base._ExitTree();
    }

    // ================================================================== Build

    private void BuildHeaderRow()
    {
        _headerBar = new PanelContainer();
        var row = new HBoxContainer();
        row.AddThemeConstantOverride("separation", 8);
        _headerBar.AddChild(row);

        // Back is the crumbs themselves, plus Backspace, the mouse back button, or double-click empty canvas.
        _crumbs = new HBoxContainer { SizeFlagsVertical = SizeFlags.ShrinkCenter }.WithAutomationId("Arch.Breadcrumb", "Breadcrumb");
        _crumbs.AddThemeConstantOverride("separation", 2);
        row.AddChild(_crumbs);

        // Only when it reports something: Dependencies · DAG, or the loops / cycles (amber).
        _graphKindBadge = new PanelContainer { SizeFlagsVertical = SizeFlags.ShrinkCenter, MouseFilter = MouseFilterEnum.Stop, Visible = false }
            .WithAutomationId("Arch.GraphKind", "Graph kind");
        _graphKindLabel = ArchUi.Label(string.Empty, WpfColors.TextSecondary, 10, GodotFonts.Bold);
        _graphKindBadge.AddChild(_graphKindLabel);
        // Hovering a chip with loops lights their cards on the canvas.
        void OnGraphKindEntered() => _viewModel?.HighlightGraphKindLoops(true);
        void OnGraphKindExited() => _viewModel?.HighlightGraphKindLoops(false);
        _graphKindBadge.MouseEntered += OnGraphKindEntered;
        _graphKindBadge.MouseExited += OnGraphKindExited;
        _teardowns.Add(() =>
        {
            if (!GodotObject.IsInstanceValid(_graphKindBadge)) return;
            _graphKindBadge.MouseEntered -= OnGraphKindEntered;
            _graphKindBadge.MouseExited -= OnGraphKindExited;
        });
        row.AddChild(_graphKindBadge);

        row.AddChild(ArchUi.Spacer());

        // Working indicator: shown while the tab is busy, with what a paid call does and on which model.
        _busyBox = new HBoxContainer { Visible = false, SizeFlagsVertical = SizeFlags.ShrinkCenter, MouseFilter = MouseFilterEnum.Ignore }
            .WithAutomationId("Arch.Busy", "Working");
        _busyBox.AddThemeConstantOverride("separation", 6);
        _busySpinner = new WonderBuild.Brain.Godot.Views.Components.PromptBarWorkingSpinner
        {
            CustomMinimumSize = new Vector2(14, 14),
            SizeFlagsVertical = SizeFlags.ShrinkCenter,
            ArcColor = WpfColors.AccentLight
        };
        _busyBox.AddChild(_busySpinner);
        _busyLabel = ArchUi.Label(string.Empty, WpfColors.AccentLight, 11, GodotFonts.SemiBold);
        _busyBox.AddChild(_busyLabel);
        row.AddChild(_busyBox);

        _issuesChip = new Button { FocusMode = FocusModeEnum.None, Visible = false, TooltipText = "Show the hints about this view" }
            .WithAutomationId("Arch.Issues", "Issues");
        ArchUi.OnPressed(_issuesChip, OpenIssues, _teardowns);
        row.AddChild(_issuesChip);

        _primaryHost = new HBoxContainer { SizeFlagsVertical = SizeFlags.ShrinkCenter };
        _primaryHost.AddThemeConstantOverride("separation", 4);
        row.AddChild(_primaryHost);

        _moreButton = new Button { Text = "⋯", FocusMode = FocusModeEnum.None, TooltipText = "More actions", CustomMinimumSize = new Vector2(30, 0) }
            .WithAutomationId("Arch.More", "More actions");
        ArchUi.OnPressed(_moreButton, OpenMenu, _teardowns);
        row.AddChild(_moreButton);

        AddChild(_headerBar);
    }

    private void BuildSubHeaderRow()
    {
        _subBar = new PanelContainer();
        var row = new HBoxContainer();
        row.AddThemeConstantOverride("separation", 8);
        _subBar.AddChild(row);

        _caption = ArchUi.EllipsisLabel(string.Empty, WpfColors.TextMuted, 11);
        _caption.MouseFilter = MouseFilterEnum.Stop;
        row.AddChild(_caption);

        _viewSegments = new ArchSegmentedControl();
        _viewSegments.AddSegment("Graph", ArchHeaderToolTips.Graph, () => ArchUi.Execute(_viewModel?.ShowGraphCommand), _teardowns);
        _viewSegments.AddSegment("List", ArchHeaderToolTips.List, () => ArchUi.Execute(_viewModel?.ShowListCommand), _teardowns);
        row.AddChild(_viewSegments);

        _filterSegments = new ArchSegmentedControl();
        _filterSegments.AddSegment("All", ArchHeaderToolTips.FilterAll, () => _viewModel?.SetFilterAll(), _teardowns);
        _filterSegments.AddSegment("Scope", ArchHeaderToolTips.FilterScope, () => _viewModel?.SetFilterScope(), _teardowns);
        _filterSegments.AddSegment("Task", ArchHeaderToolTips.FilterTask, () => _viewModel?.SetFilterTask(), _teardowns);
        row.AddChild(_filterSegments);

        _levelSegments = new ArchSegmentedControl { Visible = false };
        _levelSegments.AddSegment("Flow", ArchHeaderToolTips.Flow, () => ArchUi.Execute(_viewModel?.ShowFlowCommand), _teardowns);
        _levelSegments.AddSegment("Files", ArchHeaderToolTips.Files, () => ArchUi.Execute(_viewModel?.ShowFilesCommand), _teardowns);
        row.AddChild(_levelSegments);

        _linkSegments = new ArchSegmentedControl { Visible = false };
        _linkSegments.AddSegment("All links", ArchHeaderToolTips.LinksAll, () => ArchUi.Execute(_viewModel?.ShowAllLinksCommand), _teardowns);
        _linkSegments.AddSegment("Busy hidden", ArchHeaderToolTips.LinksBusyHidden, () => ArchUi.Execute(_viewModel?.HideBusyLinksCommand), _teardowns);
        row.AddChild(_linkSegments);

        _inspectorToggle = new Button { Text = "◧", ToggleMode = true, ButtonPressed = true, FocusMode = FocusModeEnum.None, TooltipText = "Show or hide the inspector" };
        void OnInspectorToggled(bool on) => InspectorToggled?.Invoke(on);
        _inspectorToggle.Toggled += OnInspectorToggled;
        _teardowns.Add(() => { if (GodotObject.IsInstanceValid(_inspectorToggle)) _inspectorToggle.Toggled -= OnInspectorToggled; });
        row.AddChild(_inspectorToggle);

        AddChild(_subBar);
    }

    private void BuildBars()
    {
        _pickBar = new PanelContainer { Visible = false };
        var pickRow = new HBoxContainer();
        pickRow.AddThemeConstantOverride("separation", 8);
        _pickIcon = ArchUi.Label("◎", WpfColors.PlanAccent, 13, GodotFonts.Bold);
        pickRow.AddChild(_pickIcon);
        _pickLabel = ArchUi.EllipsisLabel(string.Empty, WpfColors.TextBright, 11, GodotFonts.SemiBold);
        pickRow.AddChild(_pickLabel);
        _cancelPickButton = ArchUi.PlainButton("Cancel", WpfButtonKind.Secondary, () => ArchUi.Execute(_viewModel?.CancelPickCommand), _teardowns, 10, "Cancel the pick (Esc)");
        pickRow.AddChild(_cancelPickButton);
        _pickBar.AddChild(pickRow);
        AddChild(_pickBar);

        _gitBar = new PanelContainer { Visible = false };
        var gitRow = new HBoxContainer();
        gitRow.AddThemeConstantOverride("separation", 6);
        _gitIcon = ArchUi.Label("⎇", ArchUi.Amber, 11, GodotFonts.Bold);
        gitRow.AddChild(_gitIcon);
        _gitLabel = ArchUi.EllipsisLabel(string.Empty, WpfColors.TextSecondary, 10);
        _gitLabel.MouseFilter = MouseFilterEnum.Stop;
        gitRow.AddChild(_gitLabel);
        _gitBar.AddChild(gitRow);
        AddChild(_gitBar);

        // Task lens: one plan task's footprint lit (opened from a ▣ chip on a task card in the plan graph).
        _lensBar = new PanelContainer { Visible = false }.WithAutomationId("Arch.TaskLens", "Task lens");
        var lensRow = new HBoxContainer();
        lensRow.AddThemeConstantOverride("separation", 6);
        _lensIcon = ArchUi.Label("◉", WpfColors.PlanAccent, 11, GodotFonts.Bold);
        lensRow.AddChild(_lensIcon);
        _lensLabel = ArchUi.EllipsisLabel(string.Empty, WpfColors.PlanAccent, 11);
        _lensLabel.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        lensRow.AddChild(_lensLabel);
        _clearLensButton = ArchUi.PlainButton("Clear", WpfButtonKind.Secondary, () => ArchUi.Execute(_viewModel?.ClearTaskLensCommand), _teardowns, 10, "Show the whole map again");
        lensRow.AddChild(_clearLensButton);
        _lensBar.AddChild(lensRow);
        AddChild(_lensBar);
    }

    private void ApplyGraphKindColors(bool hasLoops)
    {
        var border = hasLoops ? WpfColors.AccentWarning : WpfColors.BorderMuted;
        _graphKindBadge.AddThemeStyleboxOverride("panel", GodotStyleFactory.CreateBox(WpfColors.ControlDarkBackground, border, 9, 8, 1));
        _graphKindLabel.AddThemeColorOverride("font_color", hasLoops ? WpfColors.AccentWarning : WpfColors.TextSecondary);
    }

    public void ApplyTheme()
    {
        _headerBar.AddThemeStyleboxOverride("panel", ArchUi.BarStyle(WpfColors.PanelBackground, 10, 6));
        _subBar.AddThemeStyleboxOverride("panel", ArchUi.BarStyle(WpfColors.SurfaceBackground, 10, 4));
        _busySpinner.ArcColor = WpfColors.AccentLight;
        _busyLabel.AddThemeColorOverride("font_color", _viewModel?.IsModelBusy == true ? WpfColors.AccentLight : WpfColors.TextMuted);
        _caption.AddThemeColorOverride("font_color", WpfColors.TextMuted);
        GodotStyleFactory.ApplyWpfButton(_moreButton, WpfButtonKind.Secondary, 8, 2, 4, 13);
        GodotStyleFactory.ApplyWpfButton(_inspectorToggle, WpfButtonKind.Secondary, 7, 1, 4, 12);
        _inspectorToggle.AddThemeColorOverride("font_pressed_color", WpfColors.AccentLight);
        _viewSegments.ApplyTheme();
        _filterSegments.ApplyTheme();
        _levelSegments.ApplyTheme();
        _linkSegments.ApplyTheme();

        // The Hints chip: one quiet, neutral style whatever the kinds (hints about the map, never alarms).
        Color hint = WpfColors.TextSecondary;
        GodotStyleFactory.ApplyButtonStates(
            _issuesChip,
            GodotStyleFactory.CreateBox(new Color(hint, 0.06f), WpfColors.BorderMuted, 10, 9, 2),
            GodotStyleFactory.CreateBox(new Color(hint, 0.14f), WpfColors.BorderMuted, 10, 9, 2),
            GodotStyleFactory.CreateBox(new Color(hint, 0.20f), WpfColors.BorderMuted, 10, 9, 2),
            GodotStyleFactory.CreateBox(Colors.Transparent, WpfColors.BorderMuted, 10, 9, 2),
            hint,
            hint.Lightened(0.15f),
            WpfColors.TextDisabled,
            GodotFonts.Ui);
        _issuesChip.SetAppFontSize(11);

        var pickStyle = GodotStyleFactory.CreateBox(new Color(WpfColors.PlanAccent, 0.12f), WpfColors.PlanAccent, 0, 10, 4);
        pickStyle.BorderWidthTop = 0;
        pickStyle.BorderWidthRight = 0;
        pickStyle.BorderWidthLeft = 3;
        _pickBar.AddThemeStyleboxOverride("panel", pickStyle);
        _pickIcon.AddThemeColorOverride("font_color", WpfColors.PlanAccent);
        _pickLabel.AddThemeColorOverride("font_color", WpfColors.TextBright);
        GodotStyleFactory.ApplyWpfButton(_cancelPickButton, WpfButtonKind.Secondary, 9, 2, 4, 10);

        var gitStyle = GodotStyleFactory.CreateBox(WpfColors.ControlDarkBackground, ArchUi.Amber, 0, 10, 3);
        gitStyle.BorderWidthTop = 0;
        gitStyle.BorderWidthRight = 0;
        gitStyle.BorderWidthBottom = 0;
        gitStyle.BorderWidthLeft = 3;
        _gitBar.AddThemeStyleboxOverride("panel", gitStyle);
        _gitIcon.AddThemeColorOverride("font_color", ArchUi.Amber);
        _gitLabel.AddThemeColorOverride("font_color", WpfColors.TextSecondary);

        var lensStyle = GodotStyleFactory.CreateBox(WpfColors.PlanAccentBackground, WpfColors.PlanAccent, 0, 10, 3);
        lensStyle.BorderWidthTop = 0;
        lensStyle.BorderWidthRight = 0;
        lensStyle.BorderWidthBottom = 0;
        lensStyle.BorderWidthLeft = 3;
        _lensBar.AddThemeStyleboxOverride("panel", lensStyle);
        _lensIcon.AddThemeColorOverride("font_color", WpfColors.PlanAccent);
        _lensLabel.AddThemeColorOverride("font_color", WpfColors.PlanAccent);
        GodotStyleFactory.ApplyWpfButton(_clearLensButton, WpfButtonKind.Secondary, 9, 2, 4, 10);
    }

    // ================================================================== Refresh

    public void Refresh()
    {
        var vm = _viewModel;
        if (vm == null) return;

        ArchUi.RunTeardowns(_dynamicTeardowns);
        RebuildBreadcrumb(vm);
        _graphKindLabel.Text = vm.GraphKindText;
        _graphKindBadge.TooltipText = vm.GraphKindToolTip;
        _graphKindBadge.Visible = !string.IsNullOrWhiteSpace(vm.GraphKindText);
        ApplyGraphKindColors(vm.GraphKindHasLoops);
        // The blue spinner means a paid model call; a refresh (0 tok) is a muted label without one.
        _busyBox.Visible = vm.IsBusy;
        _busyLabel.Text = vm.BusyText ?? "Working…";
        _busySpinner.Visible = vm.IsModelBusy;
        _busyLabel.AddThemeColorOverride("font_color", vm.IsModelBusy ? WpfColors.AccentLight : WpfColors.TextMuted);
        _busyLabel.AddThemeFontOverride("font", vm.IsModelBusy ? GodotFonts.SemiBold : GodotFonts.Ui);
        RebuildPrimaryAction(vm);
        _moreButton.Visible = vm.MenuActions.Count > 0;

        _caption.Text = vm.ViewCaptionText;
        _caption.TooltipText = vm.ViewCaptionText;
        _viewSegments.Select(vm.IsGraphMode ? 0 : 1);
        _filterSegments.Select(vm.IsFilterAll ? 0 : vm.IsFilterScope ? 1 : 2);
        _levelSegments.Visible = vm.IsLevel1 || vm.IsStructuralView;
        _levelSegments.Select(vm.IsLevel1 ? 0 : 1);
        _linkSegments.Visible = vm.ShowsLinksToggle;
        _linkSegments.Select(vm.IsLinksAll ? 0 : 1);

        _pickBar.Visible = vm.IsPickMode;
        _pickLabel.Text = vm.PickModeText;
        _pickLabel.TooltipText = vm.PickModeText;
        _gitBar.Visible = vm.HasGitBaselineNotice;
        _lensBar.Visible = vm.HasTaskLens;
        _lensLabel.Text = vm.TaskLensText;
        _lensLabel.TooltipText = vm.TaskLensText;
        _gitLabel.Text = vm.GitBaselineNotice ?? string.Empty;
        _gitLabel.TooltipText = vm.GitBaselineNotice ?? string.Empty;

        RefreshIssues();
    }

    public void RefreshIssues()
    {
        var vm = _viewModel;
        if (vm == null) return;

        _issuesChip.Visible = vm.HasIssues;
        if (!vm.HasIssues)
        {
            _issuesPopup.Hide();
            return;
        }

        // Styled once in ApplyTheme (one neutral style); only the count changes here.
        // A failed model call turns the chip red (its hint is first in the list); otherwise one quiet style.
        _issuesChip.Text = vm.HasLlmFailure ? $"⚠ {vm.IssuesChipText}" : $"ℹ {vm.IssuesChipText}";
        Color chipText = vm.HasLlmFailure ? WpfColors.AccentDanger : WpfColors.TextSecondary;
        _issuesChip.AddThemeColorOverride("font_color", chipText);
        _issuesChip.AddThemeColorOverride("font_hover_color", chipText.Lightened(0.15f));
        _issuesChip.TooltipText = vm.LlmFailure switch
        {
            { NotSent: true } => "A model call was not sent: show the hints",
            not null => "A model call failed: show the hints",
            _ => "Show the hints about this view"
        };

        _issuesPopup.RefreshIfOpen(vm.Issues.ToList(), _issuesChip.GetGlobalRect());
    }

    private void RebuildBreadcrumb(ArchTabViewModel vm)
    {
        ArchUi.ClearChildren(_crumbs);
        var crumbs = vm.Breadcrumb;
        for (int i = 0; i < crumbs.Count; i++)
        {
            var crumb = crumbs[i];
            if (i > 0) _crumbs.AddChild(ArchUi.Label("›", WpfColors.TextMuted, 13));

            if (crumb.IsCurrent || crumb.NavigateCommand == null)
            {
                _crumbs.AddChild(ArchUi.Label(crumb.Label, crumb.IsCurrent ? WpfColors.TextBright : WpfColors.TextSecondary, 13, GodotFonts.Bold));
            }
            else
            {
                var link = new Button { Text = crumb.Label, Flat = true, FocusMode = FocusModeEnum.None, TooltipText = $"Go to {crumb.Label}" };
                GodotStyleFactory.ApplyWpfButton(link, WpfButtonKind.PillSegment, 4, 1, 3, 13);
                link.AddThemeColorOverride("font_color", WpfColors.TextSecondary);
                link.AddThemeColorOverride("font_hover_color", WpfColors.AccentLight);
                var command = crumb.NavigateCommand;
                ArchUi.OnPressed(link, () => ArchUi.Execute(command), _dynamicTeardowns);
                _crumbs.AddChild(link);
            }

            if (crumb.HasSiblings) _crumbs.AddChild(BuildSiblingsButton(crumb));
        }
    }

    /// <summary>The crumb's ▾: a menu of the other places at its depth (other groups, projects, rooms or steps); on the root, every project.</summary>
    private Button BuildSiblingsButton(ArchBreadcrumbItem crumb)
    {
        var button = new Button { Text = "▾", Flat = true, FocusMode = FocusModeEnum.None, TooltipText = crumb.MenuToolTip ?? $"Go to another place beside {crumb.Label}" }
            .WithAutomationId("Arch.CrumbSiblings", crumb.Label);
        GodotStyleFactory.ApplyWpfButton(button, WpfButtonKind.PillSegment, 3, 1, 3, 11);
        button.AddThemeColorOverride("font_color", WpfColors.TextMuted);
        button.AddThemeColorOverride("font_hover_color", WpfColors.AccentLight);
        var siblings = crumb.Siblings!;
        ArchUi.OnPressed(button, () => _menuPopup.ShowActions(siblings, button.GetGlobalRect()), _dynamicTeardowns);
        return button;
    }

    private void RebuildPrimaryAction(ArchTabViewModel vm)
    {
        ArchUi.ClearChildren(_primaryHost);
        var action = vm.PrimaryAction;
        _primaryHost.Visible = action != null || vm.HasFollowUpActions;
        if (action != null)
        {
            // The name on the button, the estimate in the marker beside it (as in the inspector).
            var button = ArchUi.ActionButton(action, action.IsDestructive ? WpfButtonKind.Danger : WpfButtonKind.Primary, _dynamicTeardowns, 11, null, action.Name);
            button.AddThemeFontOverride("font", GodotFonts.SemiBold);
            button.WithAutomationId("Arch.PrimaryAction", action.Label);
            _primaryHost.AddChild(button);
            if (action.IsPaid) _primaryHost.AddChild(ArchUi.PaidMarker(action.CostText));
        }
        if (!vm.HasFollowUpActions) return;

        // The primary action's follow-ups (paid redos, Refine names): "▾" beside it, "Map ▾" alone.
        var followUps = new Button { Text = vm.FollowUpButtonText, FocusMode = FocusModeEnum.None, TooltipText = "More next steps" };
        GodotStyleFactory.ApplyWpfButton(followUps, WpfButtonKind.Secondary, 8, 2, 4, 11);
        followUps.WithAutomationId("Arch.FollowUps", vm.FollowUpButtonText);
        ArchUi.OnPressed(followUps, () =>
        {
            if (_viewModel is { HasFollowUpActions: true } current) _menuPopup.ShowActions(current.FollowUpActions, followUps.GetGlobalRect());
        }, _dynamicTeardowns);
        _primaryHost.AddChild(followUps);
    }

    private void OpenMenu()
    {
        var vm = _viewModel;
        if (vm == null || vm.MenuActions.Count == 0) return;
        _menuPopup.ShowActions(vm.MenuActions, _moreButton.GetGlobalRect());
    }

    private void OpenIssues()
    {
        var vm = _viewModel;
        if (vm == null || !vm.HasIssues) return;
        if (_issuesPopup.Visible)
        {
            _issuesPopup.Hide();
            return;
        }
        _issuesPopup.ShowIssues(vm.Issues.ToList(), _issuesChip.GetGlobalRect(), id => _viewModel?.SelectNode(id));
    }

    /// <summary>Opens <paramref name="actions"/> as a dropdown at <paramref name="viewportPosition"/> (a card's right-click menu).</summary>
    public void ShowContextActions(IReadOnlyList<ArchActionItem> actions, Vector2 viewportPosition, string? title)
    {
        _menuPopup.ShowActions(actions, new Rect2(viewportPosition, Vector2.Zero), title, bySection: true);
    }
}
