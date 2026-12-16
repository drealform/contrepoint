using System;
using System.Collections.Generic;
using System.Linq;
using Godot;
using WonderBuild.Brain.Godot.Common;
using WonderBuild.Brain.Godot.Themes;
using WonderBuild.Presentation.Architecture;

namespace WonderBuild.Brain.Godot.Views;

/// <summary>
/// The Architecture tab's "where am I" chrome: one header row (breadcrumb, level badge, git baseline chip, view caption,
/// Graph | List, All | Scope | Task, Flow | Files, Links, the inspector toggle, issues chip, the one primary action and
/// the "⋯" menu), then the pick-mode bar and the task lens. Only the caption gives way: whole, then its counts ("6
/// projects", the whole on hover), then on a second row with the view switches (<see cref="UpdateHeaderLayout"/>).
/// </summary>
internal sealed partial class ArchHeaderBarNode : VBoxContainer
{
    private readonly List<Action> _teardowns = new();
    private readonly List<Action> _dynamicTeardowns = new();
    private ArchTabViewModel? _viewModel;

    private const int RowSeparation = 8;

    private PanelContainer _headerBar = null!;
    private HBoxContainer _headerRow = null!;
    private HBoxContainer _crumbs = null!;
    private Button _gitChip = null!;
    private PanelContainer _graphKindBadge = null!;
    private Label _graphKindLabel = null!;
    private Button _issuesChip = null!;
    private HBoxContainer _busyBox = null!;
    private WonderBuild.Brain.Godot.Views.Components.PromptBarWorkingSpinner _busySpinner = null!;
    private Label _busyLabel = null!;
    private Button _busyStop = null!;
    private HBoxContainer _primaryHost = null!;
    private Button _moreButton = null!;

    private PanelContainer _subBar = null!;
    private HBoxContainer _subRow = null!;
    private HBoxContainer _switches = null!;
    private Label _linksLabel = null!;
    private Label _caption = null!;
    private bool _headerTwoRows;
    private bool _headerLayoutQueued;
    private ArchSegmentedControl _viewSegments = null!;
    private ArchSegmentedControl _filterSegments = null!;
    private ArchSegmentedControl _levelSegments = null!;
    private ArchSegmentedControl _linkSegments = null!;
    private Button _inspectorToggle = null!;

    private PanelContainer _pickBar = null!;
    private Label _pickIcon = null!;
    private Label _pickLabel = null!;
    private Button _cancelPickButton = null!;
    private PanelContainer _lensBar = null!;
    private Label _lensIcon = null!;
    private Label _lensLabel = null!;
    private Button _clearLensButton = null!;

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
        var row = _headerRow = new HBoxContainer();
        row.AddThemeConstantOverride("separation", RowSeparation);
        _headerBar.AddChild(row);
        _headerBar.Resized += ScheduleHeaderLayout;
        _teardowns.Add(() => { if (GodotObject.IsInstanceValid(_headerBar)) _headerBar.Resized -= ScheduleHeaderLayout; });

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

        // The git baseline / multi-root notice: a chip, the whole notice on hover; a click opens the hints (Refresh).
        _gitChip = new Button { FocusMode = FocusModeEnum.None, Visible = false, SizeFlagsVertical = SizeFlags.ShrinkCenter }
            .WithAutomationId("Arch.GitBaselineChip", "Git baseline");
        ArchUi.OnPressed(_gitChip, () => OpenIssues(_gitChip), _teardowns);
        row.AddChild(_gitChip);

        // The caption fills the room between (its text set by UpdateHeaderLayout); the view switches follow.
        _caption = ArchUi.EllipsisLabel(string.Empty, WpfColors.TextMuted, 11);
        _caption.MouseFilter = MouseFilterEnum.Stop;
        _caption.CustomMinimumSize = Vector2.Zero;
        row.AddChild(_caption);
        BuildSwitches();
        row.AddChild(_switches);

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
        // Stop: cancels the running paid call (shown only while one runs).
        _busyStop = new Button
        {
            Text = "■",
            TooltipText = "Stop this model call. Nothing of its answer is saved; what was sent may still be billed.",
            CustomMinimumSize = new Vector2(18, 18),
            SizeFlagsVertical = SizeFlags.ShrinkCenter,
            FocusMode = FocusModeEnum.None,
            Visible = false
        }.WithAutomationId("Arch.StopModelCall", "Stop");
        _busyStop.SetAppFontSize(9);
        GodotStyleFactory.ApplyButtonStates(_busyStop,
            GodotStyleFactory.CreateBox(Colors.Transparent, Colors.Transparent, 9, 0, 0, 0),
            GodotStyleFactory.CreateBox(WpfColors.AccentDanger, Colors.Transparent, 9, 0, 0, 0),
            GodotStyleFactory.CreateBox(WpfColors.AccentDanger, Colors.Transparent, 9, 0, 0, 0),
            GodotStyleFactory.CreateBox(Colors.Transparent, Colors.Transparent, 9, 0, 0, 0),
            WpfColors.TextPrimary, WpfColors.TextBright, WpfColors.TextPrimary);
        ArchUi.OnPressed(_busyStop, () =>
        {
            if (_viewModel?.StopModelCallCommand is { } stop && stop.CanExecute(null)) stop.Execute(null);
        }, _teardowns);
        _busyBox.AddChild(_busyStop);
        row.AddChild(_busyBox);

        _issuesChip = new Button { FocusMode = FocusModeEnum.None, Visible = false, TooltipText = "Show the hints about this view" }
            .WithAutomationId("Arch.Issues", "Issues");
        ArchUi.OnPressed(_issuesChip, () => OpenIssues(_issuesChip), _teardowns);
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

    /// <summary>The second header row: empty and hidden unless the caption and the view switches moved down to it.</summary>
    private void BuildSubHeaderRow()
    {
        _subBar = new PanelContainer { Visible = false };
        _subRow = new HBoxContainer();
        _subRow.AddThemeConstantOverride("separation", RowSeparation);
        _subBar.AddChild(_subRow);
        AddChild(_subBar);
    }

    /// <summary>Graph | List, All | Scope | Task, Flow | Files, Links, the inspector toggle.</summary>
    private void BuildSwitches()
    {
        var row = _switches = new HBoxContainer { SizeFlagsVertical = SizeFlags.ShrinkCenter };
        row.AddThemeConstantOverride("separation", RowSeparation);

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

        // Links: all of them, or the main ones (busy cards' minor links hidden; ArchBusyLinks).
        _linksLabel = ArchUi.Label("Links", WpfColors.TextMuted, 10);
        _linksLabel.Visible = false;
        row.AddChild(_linksLabel);
        _linkSegments = new ArchSegmentedControl { Visible = false };
        _linkSegments.AddSegment("All", ArchHeaderToolTips.LinksAll, () => ArchUi.Execute(_viewModel?.ShowAllLinksCommand), _teardowns);
        _linkSegments.AddSegment("Main", ArchHeaderToolTips.LinksBusyHidden, () => ArchUi.Execute(_viewModel?.HideBusyLinksCommand), _teardowns);
        row.AddChild(_linkSegments);

        _inspectorToggle = new Button { Text = "◧", ToggleMode = true, ButtonPressed = true, FocusMode = FocusModeEnum.None, TooltipText = "Show or hide the inspector" };
        void OnInspectorToggled(bool on) => InspectorToggled?.Invoke(on);
        _inspectorToggle.Toggled += OnInspectorToggled;
        _teardowns.Add(() => { if (GodotObject.IsInstanceValid(_inspectorToggle)) _inspectorToggle.Toggled -= OnInspectorToggled; });
        row.AddChild(_inspectorToggle);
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
        _subBar.AddThemeStyleboxOverride("panel", ArchUi.BarStyle(WpfColors.PanelBackground, 10, 4));
        _busySpinner.ArcColor = WpfColors.AccentLight;
        _busyLabel.AddThemeColorOverride("font_color", _viewModel?.IsModelBusy == true ? WpfColors.AccentLight : WpfColors.TextMuted);
        _caption.AddThemeColorOverride("font_color", WpfColors.TextMuted);
        _linksLabel.AddThemeColorOverride("font_color", WpfColors.TextMuted);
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

        // The git baseline chip: amber, like the bar it replaced.
        Color amber = ArchUi.Amber;
        GodotStyleFactory.ApplyButtonStates(
            _gitChip,
            GodotStyleFactory.CreateBox(new Color(amber, 0.12f), new Color(amber, 0.55f), 10, 8, 1),
            GodotStyleFactory.CreateBox(new Color(amber, 0.20f), amber, 10, 8, 1),
            GodotStyleFactory.CreateBox(new Color(amber, 0.26f), amber, 10, 8, 1),
            GodotStyleFactory.CreateBox(Colors.Transparent, new Color(amber, 0.55f), 10, 8, 1),
            amber,
            amber.Lightened(0.15f),
            WpfColors.TextDisabled,
            GodotFonts.SemiBold);
        _gitChip.SetAppFontSize(10);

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
        _busyStop.Visible = vm.IsModelBusy;
        _busyLabel.AddThemeColorOverride("font_color", vm.IsModelBusy ? WpfColors.AccentLight : WpfColors.TextMuted);
        _busyLabel.AddThemeFontOverride("font", vm.IsModelBusy ? GodotFonts.SemiBold : GodotFonts.Ui);
        RebuildPrimaryAction(vm);
        _moreButton.Visible = vm.MenuActions.Count > 0;

        _caption.TooltipText = vm.ViewCaptionText;
        _viewSegments.Select(vm.IsGraphMode ? 0 : 1);
        _filterSegments.Select(vm.IsFilterAll ? 0 : vm.IsFilterScope ? 1 : 2);
        _levelSegments.Visible = vm.IsLevel1 || vm.IsStructuralView;
        _levelSegments.Select(vm.IsLevel1 ? 0 : 1);
        _linkSegments.Visible = vm.ShowsLinksToggle;
        _linksLabel.Visible = vm.ShowsLinksToggle;
        _linkSegments.Select(vm.IsLinksAll ? 0 : 1);

        _pickBar.Visible = vm.IsPickMode;
        _pickLabel.Text = vm.PickModeText;
        _pickLabel.TooltipText = vm.PickModeText;
        _gitChip.Visible = vm.HasGitBaselineNotice;
        _gitChip.Text = vm.GitBaselineChipText;
        _gitChip.TooltipText = vm.GitBaselineNotice ?? string.Empty;
        _lensBar.Visible = vm.HasTaskLens;
        _lensLabel.Text = vm.TaskLensText;
        _lensLabel.TooltipText = vm.TaskLensText;

        RefreshIssues();
        ScheduleHeaderLayout();
    }

    // ================================================================== Header layout

    private void ScheduleHeaderLayout()
    {
        if (_headerLayoutQueued) return;
        _headerLayoutQueued = true;
        Callable.From(UpdateHeaderLayout).CallDeferred();
    }

    /// <summary>
    /// The breadcrumb, the switches and the actions keep their size; the caption shows whole when it fits, then its counts
    /// ("6 projects"), and when even those do not fit it moves to a second row with the switches.
    /// </summary>
    private void UpdateHeaderLayout()
    {
        _headerLayoutQueued = false;
        var vm = _viewModel;
        if (vm == null || !GodotObject.IsInstanceValid(_headerRow) || _headerRow.Size.X <= 0) return;

        // What the first row needs without the caption and the switches, wherever they are now.
        float switchesWidth = _switches.GetCombinedMinimumSize().X;
        float rowMin = _headerRow.GetCombinedMinimumSize().X;
        if (_caption.GetParent() == _headerRow) rowMin -= _caption.GetCombinedMinimumSize().X + RowSeparation;
        if (_switches.GetParent() == _headerRow) rowMin -= switchesWidth + RowSeparation;
        float room = _headerRow.Size.X - rowMin - 2 * RowSeparation - switchesWidth;

        string whole = vm.ViewCaptionText ?? string.Empty;
        string counts = vm.ViewCaptionShortText ?? string.Empty;
        bool twoRows = false;
        string text = whole;
        if (CaptionWidth(whole) > room)
        {
            if (CaptionWidth(counts) <= room) text = counts;
            else twoRows = true;
        }
        _caption.Text = text;
        if (twoRows == _headerTwoRows) return;
        _headerTwoRows = twoRows;

        if (twoRows)
        {
            _caption.Reparent(_subRow, false);
            _switches.Reparent(_subRow, false);
        }
        else
        {
            // Back between the git chip and the busy indicator.
            int at = _gitChip.GetIndex() + 1;
            _caption.Reparent(_headerRow, false);
            _headerRow.MoveChild(_caption, at);
            _switches.Reparent(_headerRow, false);
            _headerRow.MoveChild(_switches, at + 1);
        }
        _subBar.Visible = twoRows;
    }

    private float CaptionWidth(string text)
    {
        if (string.IsNullOrEmpty(text)) return 0;
        var font = _caption.GetThemeFont("font");
        int size = _caption.GetThemeFontSize("font_size");
        return Mathf.Ceil(font.GetStringSize(text, HorizontalAlignment.Left, -1, size).X);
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

        _issuesPopup.RefreshIfOpen(vm.Issues.ToList(), (_issuesAnchor ?? _issuesChip).GetGlobalRect());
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

    /// <summary>The chip the hints popup opened under: the Hints chip or the git baseline chip.</summary>
    private Control? _issuesAnchor;

    private void OpenIssues(Control anchor)
    {
        var vm = _viewModel;
        if (vm == null || !vm.HasIssues) return;
        if (_issuesPopup.Visible)
        {
            _issuesPopup.Hide();
            return;
        }
        _issuesAnchor = anchor;
        _issuesPopup.ShowIssues(vm.Issues.ToList(), anchor.GetGlobalRect(), id => _viewModel?.SelectNode(id));
    }

    /// <summary>Opens <paramref name="actions"/> as a dropdown at <paramref name="viewportPosition"/> (a card's right-click menu).</summary>
    public void ShowContextActions(IReadOnlyList<ArchActionItem> actions, Vector2 viewportPosition, string? title)
    {
        _menuPopup.ShowActions(actions, new Rect2(viewportPosition, Vector2.Zero), title, bySection: true);
    }
}
