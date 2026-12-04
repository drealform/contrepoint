using Godot;
using WonderBuild.Brain.Godot.Common;
using WonderBuild.Brain.Godot.Themes;
using WonderBuild.Core.Configuration;
using WonderBuild.Presentation.Common;

namespace WonderBuild.Brain.Godot.Views;

/// <summary>Theme/lifecycle helpers and UI hierarchy construction.</summary>
public partial class HealthViewNode : VBoxContainer
{
    #region Theme & Lifecycle

    private void ResolvePalette(CelestialGraphTheme theme)
    {
        _palette = CelestialThemePalette.Get(theme);
        _textPrimary = GodotStyleFactory.ParseHex(_palette.PrimaryTextHex);
        _textMuted = GodotStyleFactory.ParseHex(_palette.MutedTextHex);
        _brass = GodotStyleFactory.ParseHex(_palette.PrimaryAccentHex);
        _controlBg = GodotStyleFactory.ParseHex(_palette.CardHeaderBackgroundHex);
        _borderMuted = GodotStyleFactory.ParseHex(_palette.CardBorderColorHex);
        _danger = GodotStyleFactory.ParseHex(DangerHex);
        _altRowOverlay = WpfColors.IsLightTheme ? new Color(0f, 0f, 0f, 0.03f) : new Color(1.0f, 1.0f, 1.0f, 0.022f);
        _chassisBackground = GodotStyleFactory.ParseHex(_palette.CanvasBackgroundHex);
        _panelBg = GodotStyleFactory.ParseHex(_palette.CardBackgroundHex);
        _inputBg = WpfColors.IsLightTheme ? WpfColors.CanvasBackground : GodotStyleFactory.ParseHex("#121824");
    }

    private void OnSettingsChanged(UserSettings settings)
    {
        if (settings == null || settings.GraphTheme == _palette.Theme) return;
        _themeRebuildCallable.CallDeferred();
    }

    /// <summary>
    /// Rebuilds the whole view in the current theme. While hidden it waits: <see cref="OnVisibilityChanged"/> calls it
    /// again when the view is shown, so a theme change does not pay for a view nobody sees.
    /// </summary>
    private void RebuildForTheme()
    {
        // Not before _Ready: it builds the view itself, and a visibility change between _EnterTree and _Ready would
        // build it a second time next to the first.
        if (!IsInstanceValid(this) || !IsInsideTree() || !IsNodeReady() || !IsVisibleInTree()) return;

        var theme = UserSettingsManager.Instance.Current.GraphTheme;
        if (theme == _palette.Theme) return;
        using var probe = WonderBuild.Brain.Godot.Common.SaveTimingProbe.Measure("health view rebuild"); // TEMP [SaveTiming]

        var boundViewModel = _viewModel;
        Unbind();
        RunUiTeardowns();

        foreach (var child in GetChildren())
        {
            RemoveChild(child);
            child.QueueFree();
        }

        ResolvePalette(theme);
        BuildUiHierarchy();
        QueueRedraw();

        if (boundViewModel != null)
        {
            Bind(boundViewModel);
        }
    }

    private void OnVisibilityChanged()
    {
        if (IsVisibleInTree()) RebuildForTheme();
    }

    private void RunUiTeardowns()
    {
        for (int i = 0; i < _uiTeardowns.Count; i++)
        {
            _uiTeardowns[i].Invoke();
        }
        _uiTeardowns.Clear();
        _commandButtons.Clear();
    }

    #endregion

    #region UI Construction

    private void BuildUiHierarchy()
    {
        SizeFlagsHorizontal = SizeFlags.ExpandFill;
        SizeFlagsVertical = SizeFlags.ExpandFill;
        AddThemeConstantOverride("separation", 0);


        var chassis = new MarginContainer
        {
            SizeFlagsHorizontal = SizeFlags.ExpandFill,
            SizeFlagsVertical = SizeFlags.ExpandFill
        };
        chassis.AddThemeConstantOverride("margin_left", 6);
        chassis.AddThemeConstantOverride("margin_top", 6);
        chassis.AddThemeConstantOverride("margin_right", 6);
        chassis.AddThemeConstantOverride("margin_bottom", 6);
        AddChild(chassis);

        var rows = new VBoxContainer
        {
            SizeFlagsHorizontal = SizeFlags.ExpandFill,
            SizeFlagsVertical = SizeFlags.ExpandFill
        };
        rows.AddThemeConstantOverride("separation", 6);
        chassis.AddChild(rows);

        rows.AddChild(BuildInstrumentsRow());
        rows.AddChild(BuildDiagnosticsActions());
        rows.AddChild(BuildLedger());

        BuildTaskContextMenu();
    }

    private Control BuildInstrumentsRow()
    {
        var section = new VBoxContainer();
        var row = new HBoxContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill };
        row.AddThemeConstantOverride("separation", 6);
        row.AddChild(BuildIpcModule());
        row.AddChild(BuildDatabaseModule());
        row.AddChild(BuildLlmModule());
        section.AddChild(row);
        section.AddChild(BuildDispatchDetails());
        return section;
    }

    private Control BuildIpcModule()
    {
        var card = CreateRackCard("Editor", out _ipcLamp, out var header, out var body);
        var ping = CreateCommandButton("Test connection", 10, 6, 2, vm => vm.PingIpcCommand, bg: ActionBackground);
        ping.SizeFlagsVertical = SizeFlags.ShrinkCenter;
        header.AddChild(ping.WithAutomationId("Health.Ping"));
        _ipcStatusLabel = AddStatusReadout(body, _textPrimary);
        _ipcDetailLabel = AddStatusReadout(body, _textMuted);
        return card;
    }

    private Control BuildDatabaseModule()
    {
        var card = CreateRackCard("History", out _dbLamp, out _, out var body);
        _dbStatusLabel = AddStatusReadout(body, _textPrimary);
        _dbDetailLabel = AddStatusReadout(body, _textMuted);
        return card;
    }

    private Control BuildLlmModule()
    {
        var card = CreateRackCard("LLM", out _llmLamp, out _, out var body);
        _llmStatusLabel = AddStatusReadout(body, _textPrimary);
        _llmStatusNote = AddStatusReadout(body, _textMuted);
        _llmLastCallMetrics = AddStatusReadout(body, _textMuted);
        return card;
    }

    private Control BuildDispatchDetails()
    {
        var section = new VBoxContainer();
        var toggle = new Button { Text = "LLM call details", ToggleMode = true, SizeFlagsHorizontal = SizeFlags.ShrinkBegin };
        GodotStyleFactory.ApplyButtonTheme(toggle, _controlBg, _borderMuted, _textPrimary, cornerRadius: 3, padX: 8, padY: 3);
        toggle.SetAppFontSize(11);
        section.AddChild(toggle);

        var details = new VBoxContainer { Visible = false };
        section.AddChild(details);
        details.AddChild(BuildDispatchSelectorRow());
        details.AddChild(BuildDispatchMeasurements());

        void OnToggled(bool expanded) => details.Visible = expanded;
        toggle.Toggled += OnToggled;
        _uiTeardowns.Add(() => toggle.Toggled -= OnToggled);
        return section;
    }

    private Control BuildDispatchMeasurements()
    {
        var measurements = new HBoxContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill };
        measurements.AddThemeConstantOverride("separation", 4);
        measurements.AddChild(CreateCrtWell("First signal", 13, out _crtTtfsLabel));
        measurements.AddChild(CreateCrtWell("Ingestion", 12, out _crtIngestLabel));
        measurements.AddChild(CreateCrtWell("Generation", 12, out _crtGenLabel));
        measurements.AddChild(CreateCrtWell("Cache hit", 12, out _crtCacheLabel));
        return measurements;
    }

    private Control BuildDispatchSelectorRow()
    {
        var row = new HBoxContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill };
        row.AddThemeConstantOverride("separation", 6);

        var caption = CreateLabel("Call", _textMuted, 10);
        caption.SizeFlagsVertical = SizeFlags.ShrinkCenter;
        row.AddChild(caption);

        _dispatchPicker = new OptionButton
        {
            SizeFlagsHorizontal = SizeFlags.ExpandFill,
            CustomMinimumSize = new Vector2(120, 22),
            FitToLongestItem = false,
            ClipText = true,
            TextOverrunBehavior = TextServer.OverrunBehavior.TrimEllipsis
        };
        GodotStyleFactory.ApplyButtonTheme(_dispatchPicker, _inputBg, _borderMuted, _textPrimary, cornerRadius: 3, padX: 6, padY: 1);
        GodotStyleFactory.ApplyPopupMenuStyle(_dispatchPicker.GetPopup());
        _dispatchPicker.AddThemeFontOverride("font", GodotFonts.Mono);
        _dispatchPicker.SetAppFontSize(10);
        _dispatchPicker.ItemSelected += OnDispatchSelected;
        _uiTeardowns.Add(() => _dispatchPicker.ItemSelected -= OnDispatchSelected);
        row.AddChild(_dispatchPicker.WithAutomationId("Health.Dispatch", "LLM call"));

        _latencyBadgeStyle = GodotStyleFactory.CreateBadgeStyle(_inputBg, _borderMuted, 3, 6, 2);
        _latencyBadge = new PanelContainer { SizeFlagsVertical = SizeFlags.ShrinkCenter, Visible = false };
        _latencyBadge.AddThemeStyleboxOverride("panel", _latencyBadgeStyle);
        _latencyBadgeLabel = CreateLabel(string.Empty, _textMuted, 9, GodotFonts.MonoBold);
        _latencyBadge.AddChild(_latencyBadgeLabel);
        row.AddChild(_latencyBadge);
        return row;
    }

    private Control BuildDiagnosticsActions()
    {
        var actions = new HFlowContainer
        {
            SizeFlagsHorizontal = SizeFlags.ExpandFill,
            Alignment = FlowContainer.AlignmentMode.End
        };
        actions.AddThemeConstantOverride("h_separation", 6);
        actions.AddThemeConstantOverride("v_separation", 4);
        actions.AddChild(CreateCommandButton("Open logs", 11, 8, 4, vm => vm.OpenLogsFolderCommand, bg: ActionBackground).WithAutomationId("Health.OpenLogs"));

        var analyze = CreateCommandButton("Analyze logs", 11, 8, 4, vm => vm.AnalyzeLogTailCommand, bg: ActionBackground);
        analyze.TooltipText = "Analyze the last 1,000 log lines";
        actions.AddChild(analyze.WithAutomationId("Health.AnalyzeLogs"));

        actions.AddChild(CreateCommandButton("Copy diagnostic bundle", 11, 8, 4, vm => vm.CopyDiagnosticBundleCommand, bg: ActionBackground).WithAutomationId("Health.CopyBundle"));
        actions.AddChild(CreateCommandButton("Refresh", 11, 8, 4, vm => vm.RefreshHealthCommand, bg: ActionBackground).WithAutomationId("Health.Refresh"));
        return actions;
    }

    private Control BuildLedger()
    {
        var panel = new PanelContainer
        {
            SizeFlagsHorizontal = SizeFlags.ExpandFill,
            SizeFlagsVertical = SizeFlags.ExpandFill
        };
        panel.AddThemeStyleboxOverride("panel", GodotStyleFactory.CreateBadgeStyle(_panelBg, _borderMuted, 4, 6, 6));

        var tableVBox = new VBoxContainer
        {
            SizeFlagsHorizontal = SizeFlags.ExpandFill,
            SizeFlagsVertical = SizeFlags.ExpandFill
        };
        tableVBox.AddThemeConstantOverride("separation", 4);
        panel.AddChild(tableVBox);

        var headerMargin = new MarginContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill };
        headerMargin.AddThemeConstantOverride("margin_left", 4);
        headerMargin.AddThemeConstantOverride("margin_top", 2);
        headerMargin.AddThemeConstantOverride("margin_right", 4);
        headerMargin.AddThemeConstantOverride("margin_bottom", 2);
        headerMargin.AddChild(BuildLedgerHeader());
        tableVBox.AddChild(headerMargin);

        tableVBox.AddChild(BuildLedgerTree());
        tableVBox.AddChild(BuildTaskDetails());
        return panel;
    }

    private Control BuildLedgerHeader()
    {
        var content = new VBoxContainer();
        var header = new HFlowContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill };
        header.AddThemeConstantOverride("h_separation", 4);
        header.AddThemeConstantOverride("v_separation", 4);
        content.AddChild(header);

        _modeTasksBtn = CreateToggleCommandButton("Task runs", _textPrimary, 11, 3, vm => vm.SetHealthViewModeCommand, ModeTasks).WithAutomationId("Health.TasksView");
        _modeRetriesBtn = CreateToggleCommandButton("Retries", _textPrimary, 11, 3, vm => vm.SetHealthViewModeCommand, ModeRetries).WithAutomationId("Health.RetriesView");
        _modeMissingBtn = CreateToggleCommandButton("Context requests", _textPrimary, 11, 3, vm => vm.SetHealthViewModeCommand, ModeMissing).WithAutomationId("Health.MissingFilesView");
        _modeLatencyBtn = CreateToggleCommandButton("Slow calls", _textPrimary, 11, 3, vm => vm.SetHealthViewModeCommand, ModeLatency).WithAutomationId("Health.LatencyView");
        header.AddChild(_modeTasksBtn);
        header.AddChild(_modeRetriesBtn);
        header.AddChild(_modeMissingBtn);
        header.AddChild(_modeLatencyBtn);

        _taskControlsBox = new HBoxContainer { SizeFlagsVertical = SizeFlags.ShrinkCenter };
        _taskControlsBox.AddThemeConstantOverride("separation", 3);
        header.AddChild(_taskControlsBox);

        _taskControlsBox.AddChild(BuildTaskSearchBox());

        _filterAllBtn = CreateToggleCommandButton("All", _textPrimary, 10, 2, vm => vm.SetTaskStatusFilterCommand, "All").WithAutomationId("Health.AllTasks");
        _filterCompletedBtn = CreateToggleCommandButton("Completed", _textPrimary, 10, 2, vm => vm.SetTaskStatusFilterCommand, "Completed").WithAutomationId("Health.CompletedTasks");
        _filterErrorsBtn = CreateToggleCommandButton("Errors Only", _danger, 10, 2, vm => vm.SetTaskStatusFilterCommand, "Errors").WithAutomationId("Health.FailedTasks");
        _taskControlsBox.AddChild(_filterAllBtn);
        _taskControlsBox.AddChild(_filterCompletedBtn);
        _taskControlsBox.AddChild(_filterErrorsBtn);
        _ledgerScopeLabel = AddStatusReadout(content, _textMuted);
        return content;
    }

    private Control BuildTaskSearchBox()
    {
        var searchPanel = new PanelContainer { SizeFlagsVertical = SizeFlags.ShrinkCenter };
        searchPanel.AddThemeStyleboxOverride("panel", GodotStyleFactory.CreateBadgeStyle(_inputBg, _borderMuted, 3, 4, 2));

        var searchRow = new HBoxContainer();
        searchRow.AddThemeConstantOverride("separation", 4);
        searchPanel.AddChild(searchRow);

        _taskSearchEdit = new LineEdit
        {
            PlaceholderText = "Search tasks…",
            CustomMinimumSize = new Vector2(120, 0),
            SizeFlagsVertical = SizeFlags.ShrinkCenter,
            ClearButtonEnabled = true
        };
        var transparent = new StyleBoxEmpty();
        _taskSearchEdit.AddThemeStyleboxOverride("normal", transparent);
        _taskSearchEdit.AddThemeStyleboxOverride("focus", transparent);
        _taskSearchEdit.AddThemeColorOverride("font_color", _textPrimary);
        _taskSearchEdit.AddThemeColorOverride("font_placeholder_color", new Color(_textMuted, 0.7f));
        _taskSearchEdit.AddThemeColorOverride("caret_color", _textPrimary);
        _taskSearchEdit.SetAppFontSize(11);
        _taskSearchEdit.TextChanged += OnTaskSearchTextChanged;
        _uiTeardowns.Add(() => _taskSearchEdit.TextChanged -= OnTaskSearchTextChanged);
        searchRow.AddChild(_taskSearchEdit.WithAutomationId("Health.TaskSearch", "Search tasks"));
        return searchPanel;
    }

    private Control BuildLedgerTree()
    {
        _tasksTree = new Tree
        {
            Columns = TaskColumns.Length,
            SizeFlagsHorizontal = SizeFlags.ExpandFill,
            SizeFlagsVertical = SizeFlags.ExpandFill,
            HideRoot = true,
            ColumnTitlesVisible = true,
            SelectMode = Tree.SelectModeEnum.Row,
            AllowRmbSelect = true
        };
        ApplyLedgerTreeTheme(_tasksTree);

        _tasksTree.ItemSelected += OnTaskTreeItemSelected;
        _tasksTree.ItemMouseSelected += OnTaskTreeItemMouseSelected;
        _tasksTree.ColumnTitleClicked += OnLedgerColumnTitleClicked;
        _uiTeardowns.Add(() =>
        {
            _tasksTree.ItemSelected -= OnTaskTreeItemSelected;
            _tasksTree.ItemMouseSelected -= OnTaskTreeItemMouseSelected;
            _tasksTree.ColumnTitleClicked -= OnLedgerColumnTitleClicked;
        });
        return _tasksTree;
    }

    private void ApplyLedgerTreeTheme(Tree tree)
    {
        bool light = WpfColors.IsLightTheme;
        Color selectedBg = GodotStyleFactory.ParseHex(light ? "#DBEAFE" : "#1F3556");
        tree.AddThemeStyleboxOverride("panel", GodotStyleFactory.CreateBadgeStyle(_panelBg, _borderMuted, 0, 0, 0));
        tree.AddThemeStyleboxOverride("focus", new StyleBoxEmpty());
        tree.AddThemeStyleboxOverride("cursor", new StyleBoxEmpty());
        tree.AddThemeStyleboxOverride("cursor_unfocused", new StyleBoxEmpty());
        tree.AddThemeStyleboxOverride("hovered", GodotStyleFactory.CreateBadgeStyle(WpfColors.SecondaryButtonHover, WpfColors.SecondaryButtonHover, 0, 0, 0));
        tree.AddThemeStyleboxOverride("selected", GodotStyleFactory.CreateBadgeStyle(selectedBg, WpfColors.AccentPrimary, 0, 0, 0));
        tree.AddThemeStyleboxOverride("selected_focus", GodotStyleFactory.CreateBadgeStyle(selectedBg, WpfColors.AccentPrimary, 0, 0, 0));

        var headerNormal = GodotStyleFactory.CreateBadgeStyle(_controlBg, _borderMuted, 0, 6, 5);
        headerNormal.BorderWidthLeft = 0;
        headerNormal.BorderWidthTop = 0;
        var headerHover = (StyleBoxFlat)headerNormal.Duplicate();
        headerHover.BgColor = WpfColors.SecondaryButtonHover;
        tree.AddThemeStyleboxOverride("title_button_normal", headerNormal);
        tree.AddThemeStyleboxOverride("title_button_hover", headerHover);
        tree.AddThemeStyleboxOverride("title_button_pressed", headerHover);
        tree.AddThemeColorOverride("title_button_color", _brass);
        tree.AddThemeFontOverride("title_button_font", GodotFonts.MonoBold);
        tree.SetAppFontSize("title_button_font_size", 11);

        tree.AddThemeFontOverride("font", GodotFonts.Mono);
        tree.SetAppFontSize(11);
        tree.AddThemeColorOverride("font_color", _textPrimary);
        tree.AddThemeColorOverride("font_selected_color", WpfColors.TextBright);
        tree.AddThemeColorOverride("guide_color", WpfColors.BorderDark);
        tree.AddThemeConstantOverride("draw_guides", 1);
        tree.AddThemeConstantOverride("draw_relationship_lines", 0);
        tree.AddThemeConstantOverride("item_margin", 0);
        tree.AddThemeConstantOverride("inner_item_margin_left", 6);
        tree.AddThemeConstantOverride("inner_item_margin_right", 6);
        tree.AddThemeConstantOverride("v_separation", 8);
    }

    private Control BuildTaskDetails()
    {
        _taskDetails = new PanelContainer
        {
            SizeFlagsHorizontal = SizeFlags.ExpandFill,
            Visible = false
        };
        _taskDetails.AddThemeStyleboxOverride("panel", GodotStyleFactory.CreateBadgeStyle(_panelBg, _borderMuted, 3, 8, 4));
        var content = new VBoxContainer();
        _taskDetails.AddChild(content);
        var summary = new HBoxContainer();
        content.AddChild(summary);
        _taskDetailLabel = CreateLabel(string.Empty, _textMuted, 11);
        _taskDetailLabel.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        _taskDetailLabel.TextOverrunBehavior = TextServer.OverrunBehavior.TrimEllipsis;
        _taskDetailLabel.MouseFilter = MouseFilterEnum.Stop;
        summary.AddChild(_taskDetailLabel);
        summary.AddChild(CreateCommandButton("Open task", 11, 8, 3,
            vm => vm.OpenSelectedTaskCommand, bg: ActionBackground).WithAutomationId("Health.OpenTask"));
        content.AddChild(BuildTaskErrorRow());
        content.AddChild(BuildTaskCalls());
        return _taskDetails;
    }

    private Control BuildTaskErrorRow()
    {
        _taskErrorRow = new HBoxContainer { Visible = false };
        _taskErrorRow.AddThemeConstantOverride("separation", 6);

        _taskErrorMessageLabel = CreateLabel(string.Empty, _danger, 11);
        _taskErrorMessageLabel.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        _taskErrorMessageLabel.SizeFlagsVertical = SizeFlags.ShrinkCenter;
        _taskErrorMessageLabel.TextOverrunBehavior = TextServer.OverrunBehavior.TrimEllipsis;
        _taskErrorMessageLabel.EnableTextContextMenu();
        _taskErrorRow.AddChild(_taskErrorMessageLabel);

        var copyErrorBtn = CreateCommandButton("Copy error", 10, 8, 2, vm => vm.CopySelectedTaskErrorCommand, bg: ActionBackground);
        copyErrorBtn.SizeFlagsVertical = SizeFlags.ShrinkCenter;
        _taskErrorRow.AddChild(copyErrorBtn.WithAutomationId("Health.CopyError"));
        return _taskErrorRow;
    }

    private Control BuildTaskCalls()
    {
        var section = new VBoxContainer();
        var toggle = new Button { Text = "LLM calls by phase", ToggleMode = true, SizeFlagsHorizontal = SizeFlags.ShrinkBegin };
        GodotStyleFactory.ApplyButtonTheme(toggle, ActionBackground, _borderMuted, _textPrimary, cornerRadius: 3, padX: 8, padY: 3);
        toggle.SetAppFontSize(11);
        section.AddChild(toggle.WithAutomationId("Health.TaskCalls"));
        _taskCallsLabel = new RichTextLabel
        {
            Visible = false,
            SelectionEnabled = true,
            CustomMinimumSize = new Vector2(0, 150)
        };
        _taskCallsLabel.AddThemeColorOverride("default_color", _textPrimary);
        _taskCallsLabel.SetAppFontSize("normal_font_size", 11);
        section.AddChild(_taskCallsLabel);

        void OnToggled(bool expanded)
        {
            _taskCallsLabel.Visible = expanded;
            QueueRefresh();
        }
        toggle.Toggled += OnToggled;
        _uiTeardowns.Add(() => toggle.Toggled -= OnToggled);
        return section;
    }

    private void BuildTaskContextMenu()
    {
        _taskContextMenu = new PopupMenu { GuiSnapControlsToPixels = true, Oversampling = true };
        GodotStyleFactory.ApplyPopupMenuStyle(_taskContextMenu);
        _taskContextMenu.AddItem("Copy task title", MenuCopyTitleId);
        _taskContextMenu.AddItem("Copy error", MenuCopyErrorId);
        _taskContextMenu.IdPressed += OnTaskContextMenuIdPressed;
        _uiTeardowns.Add(() => _taskContextMenu.IdPressed -= OnTaskContextMenuIdPressed);
        AddChild(_taskContextMenu);
    }

    #endregion
}
