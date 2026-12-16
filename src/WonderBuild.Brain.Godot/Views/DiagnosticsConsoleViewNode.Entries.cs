using System;
using System.Collections.Generic;
using Godot;
using WonderBuild.Core.Configuration;
using WonderBuild.Brain.Godot.Themes;
using WonderBuild.Presentation.Common;
using WonderBuild.Presentation.ViewModels.Components;

namespace WonderBuild.Brain.Godot.Views;

/// <summary>
/// The structured log of the Diagnostics tab: the latest run in one line, filter chips with their counts, a search box,
/// and a tree with one row per entry (time, a coloured tag, the summary, a call's figures) whose details fold out under
/// it. Built in code around the scene's toolbar and text box; the text box shows the raw log and the raw plan.
/// </summary>
public partial class DiagnosticsConsoleViewNode
{
    private const int TimeColumn = 0;
    private const int TagColumn = 1;
    private const int SummaryColumn = 2;
    private const int MetricsColumn = 3;

    private CheckBox _rawLogCheck = null!;
    private PanelContainer _runSummaryPanel = null!;
    private Label _runSummaryLabel = null!;
    private HBoxContainer _filterBar = null!;
    private readonly List<(Button Button, DiagnosticFilterChip Chip)> _filterButtons = new();
    private ButtonGroup _filterGroup = null!;
    private LineEdit _searchEdit = null!;
    private Tree _entriesTree = null!;
    private Label _emptyLabel = null!;
    private readonly Dictionary<TreeItem, DiagnosticLogRow> _rowsByItem = new();
    private IReadOnlyList<DiagnosticLogRow>? _shownRows;
    private CelestialThemeDescriptor? _entriesPalette;

    /// <summary>Adds the structured log's controls around the scene's toolbar and text box.</summary>
    private void BuildEntriesView()
    {
        _logViewCheck.Text = "Log";
        _logViewCheck.TooltipText = "Calls, cache notes and pipeline steps, one row each";
        _rawLogCheck = new CheckBox
        {
            Text = "Raw log",
            ButtonGroup = _logViewCheck.ButtonGroup,
            ToggleMode = true,
            FocusMode = FocusModeEnum.None,
            SizeFlagsVertical = SizeFlags.ShrinkCenter,
            TooltipText = "The log as plain text"
        };
        _rawLogCheck.SetMeta("automation_id", "Diagnostics.RawLog");
        var toolbar = _logViewCheck.GetParent();
        toolbar.AddChild(_rawLogCheck);
        toolbar.MoveChild(_rawLogCheck, _logViewCheck.GetIndex() + 1);
        _rawLogCheck.Toggled += OnRawLogToggled;

        int insertAt = _logTextEdit.GetIndex();

        _runSummaryPanel = new PanelContainer { Visible = false };
        _runSummaryLabel = new Label { ClipText = true, TextOverrunBehavior = TextServer.OverrunBehavior.TrimEllipsis, MouseFilter = MouseFilterEnum.Pass };
        _runSummaryPanel.AddChild(_runSummaryLabel);
        var summaryMargin = Margin(_runSummaryPanel, left: 4, right: 4, bottom: 6);
        AddChild(summaryMargin);
        MoveChild(summaryMargin, insertAt++);

        _filterBar = new HBoxContainer();
        _filterBar.AddThemeConstantOverride("separation", 4);
        _filterGroup = new ButtonGroup();
        _searchEdit = new LineEdit
        {
            PlaceholderText = "Search the log…",
            CustomMinimumSize = new Vector2(220, 0),
            ClearButtonEnabled = true,
            SizeFlagsVertical = SizeFlags.ShrinkCenter
        };
        _searchEdit.SetMeta("automation_id", "Diagnostics.Search");
        _searchEdit.TextChanged += OnSearchChanged;
        var filterMargin = Margin(_filterBar, left: 4, right: 4, bottom: 6);
        AddChild(filterMargin);
        MoveChild(filterMargin, insertAt++);

        var entriesHost = new Control { SizeFlagsHorizontal = SizeFlags.ExpandFill, SizeFlagsVertical = SizeFlags.ExpandFill };
        _entriesTree = new Tree
        {
            Columns = 4,
            HideRoot = true,
            ColumnTitlesVisible = false,
            SelectMode = Tree.SelectModeEnum.Row,
            HideFolding = false,
            ScrollHorizontalEnabled = false,
        };
        _entriesTree.SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
        _entriesTree.SetMeta("automation_id", "Diagnostics.Entries");
        _entriesTree.SetColumnExpand(TimeColumn, false);
        _entriesTree.SetColumnCustomMinimumWidth(TimeColumn, 96);
        _entriesTree.SetColumnExpand(TagColumn, false);
        _entriesTree.SetColumnCustomMinimumWidth(TagColumn, 132);
        _entriesTree.SetColumnExpand(SummaryColumn, true);
        _entriesTree.SetColumnExpand(MetricsColumn, false);
        _entriesTree.SetColumnCustomMinimumWidth(MetricsColumn, 300);
        _entriesTree.ItemCollapsed += OnEntryFolded;
        _entriesTree.ItemActivated += OnEntryActivated;
        entriesHost.AddChild(_entriesTree);

        _emptyLabel = new Label
        {
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            AutowrapMode = TextServer.AutowrapMode.WordSmart,
            MouseFilter = MouseFilterEnum.Ignore
        };
        _emptyLabel.SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
        entriesHost.AddChild(_emptyLabel);

        var entriesMargin = Margin(entriesHost, left: 4, right: 4, bottom: 4);
        entriesMargin.SizeFlagsVertical = SizeFlags.ExpandFill;
        AddChild(entriesMargin);
        MoveChild(entriesMargin, insertAt);
    }

    private static MarginContainer Margin(Control child, int left = 0, int right = 0, int bottom = 0)
    {
        var margin = new MarginContainer();
        margin.AddThemeConstantOverride("margin_left", left);
        margin.AddThemeConstantOverride("margin_right", right);
        margin.AddThemeConstantOverride("margin_bottom", bottom);
        margin.AddChild(child);
        return margin;
    }

    /// <summary>The chips follow the view model's (made once; their labels and state are refreshed).</summary>
    private void EnsureFilterButtons(DiagnosticConsoleViewModel viewModel)
    {
        if (_filterButtons.Count > 0) return;
        foreach (var chip in viewModel.FilterChips)
        {
            var button = new Button
            {
                ToggleMode = true,
                ButtonGroup = _filterGroup,
                FocusMode = FocusModeEnum.None,
                MouseDefaultCursorShape = CursorShape.PointingHand,
                SizeFlagsVertical = SizeFlags.ShrinkCenter
            };
            button.SetMeta("automation_id", $"Diagnostics.Filter.{chip.Name}");
            var target = chip;
            button.Toggled += pressed =>
            {
                if (pressed) target.IsSelected = true;
            };
            _filterBar.AddChild(button);
            _filterButtons.Add((button, chip));
        }

        _filterBar.AddChild(new Control { SizeFlagsHorizontal = SizeFlags.ExpandFill });
        _filterBar.AddChild(_searchEdit);
        if (_entriesPalette != null) ApplyEntriesTheme(_entriesPalette);
    }

    private void RefreshEntriesView()
    {
        if (_viewModel == null) return;
        bool entries = _viewModel.IsEntriesViewSelected;
        _rawLogCheck.SetPressedNoSignal(_viewModel.IsRawLogViewSelected);

        _runSummaryPanel.Visible = true;
        GetMarginOf(_runSummaryPanel).Visible = entries && _viewModel.HasRunSummary;
        _runSummaryLabel.Text = _viewModel.RunSummary;
        _runSummaryLabel.TooltipText = _viewModel.RunSummary;
        GetMarginOf(_filterBar).Visible = entries;
        GetMarginOf(_entriesTree.GetParent<Control>()).Visible = entries;
        _logTextEdit.Visible = !entries;

        EnsureFilterButtons(_viewModel);
        foreach (var (button, chip) in _filterButtons)
        {
            button.Text = chip.Label;
            button.SetPressedNoSignal(chip.IsSelected);
        }
        if (_searchEdit.Text != _viewModel.SearchText) _searchEdit.Text = _viewModel.SearchText;

        _emptyLabel.Text = _viewModel.EmptyEntriesText;
        _emptyLabel.Visible = _viewModel.HasNoVisibleEntries;
        if (entries && !ReferenceEquals(_shownRows, _viewModel.VisibleEntries)) RebuildEntriesTree(_viewModel.VisibleEntries);
    }

    private static Control GetMarginOf(Control child) => child.GetParent<Control>();

    private void RebuildEntriesTree(IReadOnlyList<DiagnosticLogRow> rows)
    {
        // Follows new entries while the last row is in view, and stays put while someone reads above it.
        // GetItemAreaRect is in the tree's content, from its top: the scroll offset says what is in view.
        var previousLast = _entriesTree.GetRoot()?.GetChildCount() > 0 ? _entriesTree.GetRoot().GetChild(-1) : null;
        bool atEnd = previousLast == null ||
                     _entriesTree.GetItemAreaRect(previousLast).Position.Y <= _entriesTree.GetScroll().Y + _entriesTree.Size.Y + 4;
        // The tree is rebuilt on every refresh and search keystroke: the selected entry is found again by its key.
        var selected = _entriesTree.GetSelected();
        bool selectedDetails = selected != null && !_rowsByItem.ContainsKey(selected);
        var selectedRow = selected == null ? null
            : _rowsByItem.GetValueOrDefault(selectedDetails ? selected.GetParent() : selected);
        string? selectedKey = selectedRow?.Entry.Key;
        TreeItem? toSelect = null;

        _shownRows = rows;
        _rowsByItem.Clear();
        _entriesTree.Clear();
        var root = _entriesTree.CreateItem();
        var palette = _entriesPalette ?? CelestialThemePalette.Get(UserSettingsManager.Instance.Current.GraphTheme);
        var muted = GodotStyleFactory.ParseHex(palette.MutedTextHex);
        var secondary = GodotStyleFactory.ParseHex(palette.SecondaryTextHex);
        var primary = GodotStyleFactory.ParseHex(palette.PrimaryTextHex);

        TreeItem? last = null;
        foreach (var row in rows)
        {
            var item = _entriesTree.CreateItem(root);
            var kind = KindColor(palette, row.Kind);
            item.SetText(TimeColumn, row.Time);
            item.SetCustomColor(TimeColumn, muted);
            item.SetCustomFont(TimeColumn, GodotFonts.Mono);
            item.SetText(TagColumn, row.Tag);
            item.SetCustomColor(TagColumn, kind);
            item.SetCustomFont(TagColumn, GodotFonts.MonoSemiBold);
            item.SetTooltipText(TagColumn, row.Tag);
            item.SetText(SummaryColumn, row.Summary);
            item.SetTooltipText(SummaryColumn, row.Summary);
            item.SetCustomColor(SummaryColumn, row.Kind switch
            {
                DiagnosticEntryKind.Warning or DiagnosticEntryKind.Error => kind,
                _ => primary
            });
            if (row.Kind == DiagnosticEntryKind.Run)
            {
                item.SetCustomFont(SummaryColumn, GodotFonts.SemiBold);
                item.SetCustomBgColor(SummaryColumn, new Color(kind, 0.08f));
                item.SetCustomBgColor(TimeColumn, new Color(kind, 0.08f));
                item.SetCustomBgColor(TagColumn, new Color(kind, 0.08f));
                item.SetCustomBgColor(MetricsColumn, new Color(kind, 0.08f));
            }
            if (row.HasMetrics)
            {
                item.SetText(MetricsColumn, row.Metrics);
                item.SetCustomColor(MetricsColumn, secondary);
                item.SetCustomFont(MetricsColumn, GodotFonts.Mono);
                item.SetTextAlignment(MetricsColumn, HorizontalAlignment.Right);
                if (row.CallId.Length > 0) item.SetTooltipText(MetricsColumn, $"Call {row.CallId}");
            }

            if (row.HasDetails)
            {
                var details = _entriesTree.CreateItem(item);
                details.SetText(TagColumn, row.Details);
                details.SetExpandRight(TagColumn, true);
                details.SetExpandRight(SummaryColumn, true);
                details.SetAutowrapMode(TagColumn, TextServer.AutowrapMode.WordSmart);
                details.SetCustomFont(TagColumn, GodotFonts.Mono);
                details.SetCustomColor(TagColumn, secondary);
                details.SetSelectable(TimeColumn, false);
                item.Collapsed = !row.IsExpanded;
                // The details line only while it shows; a collapsed entry keeps the selection on its own row.
                if (selectedDetails && row.IsExpanded && row.Entry.Key == selectedKey) toSelect = details;
            }
            if (toSelect == null && row.Entry.Key == selectedKey) toSelect = item;

            _rowsByItem[item] = row;
            last = item;
        }

        toSelect?.Select(TagColumn);
        if (atEnd && last != null) _entriesTree.ScrollToItem(last);
    }

    // The same colours as the WPF view's chips (the active shell palette).
    private static Color KindColor(CelestialThemeDescriptor palette, DiagnosticEntryKind kind) => kind switch
    {
        DiagnosticEntryKind.Call => WpfColors.AccentPrimary,
        DiagnosticEntryKind.Cache => GodotStyleFactory.ParseHex(palette.SecondaryAccentHex),
        DiagnosticEntryKind.Pipeline => WpfColors.PlanAccent,
        DiagnosticEntryKind.Run => WpfColors.AccentSuccess,
        DiagnosticEntryKind.Warning => WpfColors.AccentWarning,
        DiagnosticEntryKind.Error => WpfColors.AccentDanger,
        _ => GodotStyleFactory.ParseHex(palette.MutedTextHex)
    };

    private void ApplyEntriesTheme(CelestialThemeDescriptor palette)
    {
        _entriesPalette = palette;
        var canvas = GodotStyleFactory.ParseHex(palette.CanvasBackgroundHex);
        var panel = GodotStyleFactory.ParseHex(palette.CardBackgroundHex);
        var border = GodotStyleFactory.ParseHex(palette.CardBorderColorHex);
        var grid = GodotStyleFactory.ParseHex(palette.GridLineColorHex);
        var textPrimary = GodotStyleFactory.ParseHex(palette.PrimaryTextHex);
        var textMuted = GodotStyleFactory.ParseHex(palette.MutedTextHex);
        var textBright = textPrimary.Lightened(0.1f);
        var accent = WpfColors.AccentPrimary;
        var controlBg = GodotStyleFactory.ParseHex(palette.CardHeaderBackgroundHex);

        _runSummaryPanel.AddThemeStyleboxOverride("panel", GodotStyleFactory.CreateBadgeStyle(panel, border, cornerRadius: 4, padX: 10, padY: 5));
        _runSummaryLabel.AddThemeFontOverride("font", GodotFonts.Mono);
        _runSummaryLabel.AddThemeColorOverride("font_color", textBright);
        _runSummaryLabel.SetAppFontSize(11);

        foreach (var (button, _) in _filterButtons) ApplyPillTheme(button, controlBg, border, accent, textMuted, textBright);
        ApplyModeRadioTheme(_rawLogCheck, textPrimary, textMuted);

        var searchStyle = GodotStyleFactory.CreateBadgeStyle(controlBg, border, cornerRadius: 3, padX: 6, padY: 2);
        _searchEdit.AddThemeStyleboxOverride("normal", searchStyle);
        _searchEdit.AddThemeStyleboxOverride("focus", GodotStyleFactory.CreateBadgeStyle(controlBg, new Color(accent, 0.7f), cornerRadius: 3, padX: 6, padY: 2));
        _searchEdit.AddThemeColorOverride("font_color", textPrimary);
        _searchEdit.AddThemeColorOverride("font_placeholder_color", textMuted);
        _searchEdit.SetAppFontSize(11);

        var treeStyle = GodotStyleFactory.CreateBadgeStyle(canvas, grid, cornerRadius: 0, padX: 4, padY: 4);
        _entriesTree.AddThemeStyleboxOverride("panel", treeStyle);
        _entriesTree.AddThemeStyleboxOverride("focus", GodotStyleFactory.CreateBadgeStyle(new Color(0, 0, 0, 0), new Color(accent, 0.4f), cornerRadius: 0, padX: 4, padY: 4));
        var selected = GodotStyleFactory.CreateBadgeStyle(new Color(accent, 0.16f), new Color(accent, 0.0f), cornerRadius: 3, padX: 0, padY: 0);
        _entriesTree.AddThemeStyleboxOverride("selected", selected);
        _entriesTree.AddThemeStyleboxOverride("selected_focus", selected);
        _entriesTree.AddThemeStyleboxOverride("hovered", GodotStyleFactory.CreateBadgeStyle(new Color(panel, 0.6f), new Color(0, 0, 0, 0), cornerRadius: 3, padX: 0, padY: 0));
        _entriesTree.AddThemeColorOverride("font_color", textPrimary);
        _entriesTree.AddThemeColorOverride("font_selected_color", textBright);
        _entriesTree.AddThemeColorOverride("guide_color", new Color(grid, 0.5f));
        _entriesTree.AddThemeConstantOverride("draw_guides", 1);
        _entriesTree.AddThemeConstantOverride("v_separation", 6);
        _entriesTree.AddThemeConstantOverride("item_margin", 14);
        _entriesTree.SetAppFontSize(11);

        _emptyLabel.AddThemeColorOverride("font_color", textMuted);
        _emptyLabel.SetAppFontSize(11);

        if (_shownRows != null) RebuildEntriesTree(_shownRows);
    }

    private static void ApplyPillTheme(Button button, Color bg, Color border, Color accent, Color idle, Color selected)
    {
        var normal = GodotStyleFactory.CreateBadgeStyle(new Color(bg, 0.0f), border, cornerRadius: 10, padX: 10, padY: 2);
        var hover = GodotStyleFactory.CreateBadgeStyle(new Color(bg, 0.6f), border.Lightened(0.2f), cornerRadius: 10, padX: 10, padY: 2);
        var pressed = GodotStyleFactory.CreateBadgeStyle(bg, accent, cornerRadius: 10, padX: 10, padY: 2);
        button.AddThemeStyleboxOverride("normal", normal);
        button.AddThemeStyleboxOverride("hover", hover);
        button.AddThemeStyleboxOverride("pressed", pressed);
        button.AddThemeStyleboxOverride("hover_pressed", pressed);
        button.AddThemeStyleboxOverride("focus", new StyleBoxEmpty());
        button.AddThemeColorOverride("font_color", idle);
        button.AddThemeColorOverride("font_hover_color", selected);
        button.AddThemeColorOverride("font_pressed_color", selected);
        button.AddThemeColorOverride("font_hover_pressed_color", selected);
        button.AddThemeFontOverride("font", GodotFonts.SemiBold);
        button.SetAppFontSize(11);
    }

    private void OnRawLogToggled(bool pressed)
    {
        if (_viewModel != null && pressed) _viewModel.IsRawLogViewSelected = true;
    }

    private void OnSearchChanged(string text)
    {
        if (_viewModel != null) _viewModel.SearchText = text;
    }

    private void OnEntryFolded(TreeItem item)
    {
        if (_rowsByItem.TryGetValue(item, out var row)) row.IsExpanded = !item.Collapsed;
    }

    // A double-click or Enter on a row opens or closes its details.
    private void OnEntryActivated()
    {
        var item = _entriesTree.GetSelected();
        if (item != null && item.GetChildCount() > 0) item.Collapsed = !item.Collapsed;
    }
}
