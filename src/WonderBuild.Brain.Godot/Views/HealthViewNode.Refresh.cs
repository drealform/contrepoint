using System.Collections.Specialized;
using System.ComponentModel;
using System.Windows.Input;
using Godot;
using WonderBuild.Brain.Godot.Effects;
using WonderBuild.Brain.Godot.Themes;
using WonderBuild.Brain.Godot.Views.Components;
using WonderBuild.Presentation.ViewModels.Components;

namespace WonderBuild.Brain.Godot.Views;

/// <summary>Control factories and the view-model refresh pipeline.</summary>
public partial class HealthViewNode : VBoxContainer
{
    #region Control Factories

    private PanelContainer CreateRackCard(string title, out HealthPilotLamp lamp, out HBoxContainer header, out VBoxContainer body)
    {
        var card = new PanelContainer
        {
            SizeFlagsHorizontal = SizeFlags.ExpandFill
        };
        card.AddThemeStyleboxOverride("panel", GodotStyleFactory.CreateBadgeStyle(_panelBg, _borderMuted, 4, 10, 10));

        body = new VBoxContainer { SizeFlagsVertical = SizeFlags.ExpandFill };
        body.AddThemeConstantOverride("separation", 6);
        card.AddChild(body);

        header = new HBoxContainer();
        header.AddThemeConstantOverride("separation", 0);
        body.AddChild(header);

        lamp = new HealthPilotLamp();
        header.AddChild(lamp);

        var titleLabel = CreateLabel(title, _brass, 11, GodotFonts.MonoBold);
        titleLabel.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        titleLabel.SizeFlagsVertical = SizeFlags.ShrinkCenter;
        header.AddChild(titleLabel);
        return card;
    }

    private Label AddStatusReadout(VBoxContainer body, Color color)
    {
        var label = CreateLabel(string.Empty, color, 11);
        label.TextOverrunBehavior = TextServer.OverrunBehavior.TrimEllipsis;
        label.MouseFilter = MouseFilterEnum.Stop;
        body.AddChild(label);
        return label;
    }

    private Control CreateCrtWell(string caption, int valueFontSize, out Label valueLabel)
    {
        var well = new PanelContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill };
        well.AddThemeStyleboxOverride("panel", CreateFlatStyle("#040805", "#152A1A", 3, 6, 4));

        var vbox = new VBoxContainer { Alignment = BoxContainer.AlignmentMode.Center };
        vbox.AddThemeConstantOverride("separation", 2);
        well.AddChild(vbox);

        var title = CreateLabel(caption, GodotStyleFactory.ParseHex("#66AA77"), 9, GodotFonts.MonoBold);
        title.HorizontalAlignment = HorizontalAlignment.Center;
        vbox.AddChild(title);

        var phosphor = GodotStyleFactory.ParseHex("#39FF88");
        valueLabel = CreateLabel("—", phosphor, valueFontSize, GodotFonts.MonoBold);
        valueLabel.HorizontalAlignment = HorizontalAlignment.Center;
        valueLabel.AddThemeColorOverride("font_shadow_color", new Color(phosphor, 0.35f));
        valueLabel.AddThemeConstantOverride("shadow_offset_x", 0);
        valueLabel.AddThemeConstantOverride("shadow_offset_y", 0);
        valueLabel.AddThemeConstantOverride("shadow_outline_size", 4);
        vbox.AddChild(valueLabel);
        return well;
    }

    private Button CreateCommandButton(
        string text,
        int fontSize,
        int padX,
        int padY,
        Func<SystemHealthViewModel, ICommand> commandSelector,
        object? parameter = null,
        Color? bg = null,
        Color? border = null,
        Color? foreground = null)
    {
        var btn = new Button
        {
            Text = text,
            MouseDefaultCursorShape = CursorShape.PointingHand
        };
        GodotStyleFactory.ApplyButtonTheme(btn, bg ?? _controlBg, border ?? _borderMuted, foreground ?? _textPrimary, cornerRadius: 3, padX: padX, padY: padY);
        btn.SetAppFontSize(fontSize);

        void OnPressed() => ExecuteCommand(commandSelector, parameter);
        btn.Pressed += OnPressed;
        _uiTeardowns.Add(() =>
        {
            if (IsInstanceValid(btn)) btn.Pressed -= OnPressed;
        });
        _uiTeardowns.Add(GodotVfxHelper.AttachButtonJuice(btn));
        _commandButtons.Add(new CommandButtonSpec(btn, commandSelector, parameter));
        return btn;
    }

    private Button CreateToggleCommandButton(string text, Color foreground, int fontSize, int padY, Func<SystemHealthViewModel, ICommand> commandSelector, string parameter)
    {
        var btn = CreateCommandButton(text, fontSize, 8, padY, commandSelector, parameter, null, null, foreground);
        btn.ToggleMode = true;
        btn.SizeFlagsVertical = SizeFlags.ShrinkCenter;

        var activeStyle = GodotStyleFactory.CreateBadgeStyle(WpfColors.SecondaryButtonHover, foreground, 3, 8, padY);
        activeStyle.BorderWidthBottom = 2;
        btn.AddThemeStyleboxOverride("pressed", activeStyle);
        btn.AddThemeStyleboxOverride("hover_pressed", activeStyle);
        btn.AddThemeColorOverride("font_pressed_color", foreground);
        btn.AddThemeColorOverride("font_hover_pressed_color", foreground);
        return btn;
    }

    private Label CreateLabel(string text, Color color, int fontSize, Font? font = null)
    {
        var label = new Label { Text = text };
        label.AddThemeColorOverride("font_color", color);
        label.SetAppFontSize(fontSize);
        if (font != null)
        {
            label.AddThemeFontOverride("font", font);
        }
        return label;
    }

    private static StyleBoxFlat CreateFlatStyle(string bgHex, string borderHex, int cornerRadius, int padX, int padY)
    {
        return GodotStyleFactory.CreateBadgeStyle(
            GodotStyleFactory.ParseHex(bgHex),
            GodotStyleFactory.ParseHex(borderHex),
            cornerRadius,
            padX,
            padY);
    }

    #endregion

    #region Refresh Pipeline

    private void OnViewModelPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(SystemHealthViewModel.HealthViewMode))
        {
            _ledgerDirty = true;
        }
        QueueRefresh();
    }

    private void OnLedgerCollectionChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        _ledgerDirty = true;
        QueueRefresh();
    }

    private void OnDispatchCollectionChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        _dispatchesDirty = true;
        QueueRefresh();
    }

    private void QueueRefresh()
    {
        if (_refreshQueued) return;
        _refreshQueued = true;
        _refreshCallable.CallDeferred();
    }

    private void FlushRefresh()
    {
        _refreshQueued = false;
        if (_viewModel == null || !IsInstanceValid(this) || !IsInsideTree()) return;

        RefreshIpcModule(_viewModel);
        RefreshDatabaseModule(_viewModel);
        RefreshLlmModule(_viewModel);
        RefreshDispatchSelector(_viewModel);
        RefreshLedgerHeader(_viewModel);

        if (_ledgerDirty)
        {
            _ledgerDirty = false;
            PopulateLedger(_viewModel);
        }

        RefreshTaskDetails(_viewModel);
    }

    private void RefreshIpcModule(SystemHealthViewModel vm)
    {
        _ipcLamp.SetStatus(vm.IpcLampStatus);
        _ipcStatusLabel.Text = vm.IpcStatusText;
        _ipcDetailLabel.Text = vm.IpcStatusDetail;
        _ipcDetailLabel.TooltipText = vm.IpcStatusDetail;
    }

    private void RefreshDatabaseModule(SystemHealthViewModel vm)
    {
        _dbLamp.SetStatus(vm.DatabaseLampStatus);
        _dbStatusLabel.Text = vm.DatabaseStatusText;
        _dbDetailLabel.Text = vm.DatabaseStatusDetail;
        _dbDetailLabel.TooltipText = vm.DatabaseStatusDetail;
    }

    private void RefreshLlmModule(SystemHealthViewModel vm)
    {
        _llmLamp.SetStatus(vm.LlmLampStatus);
        _llmStatusLabel.Text = vm.LlmStatusText;
        _llmStatusLabel.TooltipText = vm.LlmStatusDetail;
        _llmStatusNote.Text = vm.LlmStatusNote;
        _llmStatusNote.TooltipText = vm.LlmStatusDetail;
        _llmLastCallMetrics.Text = vm.LlmLastCallMetrics;
        _llmLastCallMetrics.TooltipText = string.IsNullOrEmpty(vm.LlmLastCallMetrics) ? vm.LlmStatusDetail : vm.LlmLastCallMetrics;
        _crtTtfsLabel.Text = vm.TtfsDisplay;
        _crtIngestLabel.Text = vm.IngestionSpeedDisplay;
        _crtGenLabel.Text = vm.GenerationSpeedDisplay;
        _crtCacheLabel.Text = vm.CacheHitDisplay;

        var selected = vm.SelectedDispatch;
        _latencyBadge.Visible = selected != null;
        if (selected == null) return;
        _latencyBadgeStyle.BorderColor = GodotStyleFactory.ParseHex(selected.LatencyBadgeColorHex);
        _latencyBadgeStyle.BgColor = GodotStyleFactory.ParseHex(selected.LatencyBadgeBackgroundHex);
        _latencyBadgeLabel.Text = selected.LatencyStatusText;
        _latencyBadgeLabel.AddThemeColorOverride("font_color", GodotStyleFactory.ParseHex(selected.LatencyBadgeColorHex));
        _latencyBadge.TooltipText = selected.LatencyThresholdDetail;
    }

    private void RefreshDispatchSelector(SystemHealthViewModel vm)
    {
        if (_dispatchesDirty)
        {
            _dispatchesDirty = false;
            _dispatchPicker.Clear();
            for (int i = 0; i < vm.RecentDispatches.Count; i++)
            {
                string text = vm.RecentDispatches[i].DisplayText;
                _dispatchPicker.AddItem(text, i);
                _dispatchPicker.SetItemTooltip(i, text);
            }
        }

        int selectedIndex = vm.SelectedDispatch != null ? vm.RecentDispatches.IndexOf(vm.SelectedDispatch) : -1;
        if (_dispatchPicker.Selected != selectedIndex)
        {
            _dispatchPicker.Select(selectedIndex);
        }
        _dispatchPicker.TooltipText = vm.SelectedDispatch?.DispatchDetail ?? string.Empty;
    }

    private void RefreshLedgerHeader(SystemHealthViewModel vm)
    {
        string mode = vm.HealthViewMode ?? ModeTasks;
        bool isTasksMode = mode is not (ModeRetries or ModeMissing or ModeLatency);

        _modeRetriesBtn.Text = vm.RetriesTabText;
        _modeMissingBtn.Text = vm.ContextRequestsTabText;
        _modeLatencyBtn.Text = vm.SlowCallsTabText;
        _modeRetriesBtn.TooltipText = vm.RetriesCountDisplay;
        _modeMissingBtn.TooltipText = vm.MissingFilesCountDisplay;
        _modeLatencyBtn.TooltipText = vm.LatencyAnomaliesCountDisplay;
        _modeTasksBtn.SetPressedNoSignal(isTasksMode);
        _modeRetriesBtn.SetPressedNoSignal(mode == ModeRetries);
        _modeMissingBtn.SetPressedNoSignal(mode == ModeMissing);
        _modeLatencyBtn.SetPressedNoSignal(mode == ModeLatency);

        _taskControlsBox.Visible = isTasksMode;
        _ledgerScopeLabel.Text = vm.LedgerScopeDisplay;
        _ledgerScopeLabel.TooltipText = vm.LedgerScopeDisplay;

        string filter = vm.TaskStatusFilter ?? "All";
        _filterAllBtn.SetPressedNoSignal(string.Equals(filter, "All", StringComparison.OrdinalIgnoreCase));
        _filterCompletedBtn.SetPressedNoSignal(string.Equals(filter, "Completed", StringComparison.OrdinalIgnoreCase));
        _filterErrorsBtn.SetPressedNoSignal(string.Equals(filter, "Errors", StringComparison.OrdinalIgnoreCase));

        string query = vm.TaskSearchQuery ?? string.Empty;
        if (_taskSearchEdit.Text != query)
        {
            int caret = _taskSearchEdit.CaretColumn;
            _taskSearchEdit.Text = query;
            _taskSearchEdit.CaretColumn = Math.Min(caret, query.Length);
        }
    }

    private void RefreshTaskDetails(SystemHealthViewModel vm)
    {
        var task = vm.SelectedRecentTask;
        _taskDetails.Visible = vm.HealthViewMode == ModeTasks && task != null;
        if (task == null) return;
        _taskDetailLabel.Text = task.DetailText;
        _taskDetailLabel.TooltipText = task.DetailText;
        _taskErrorRow.Visible = task.HasError;
        _taskErrorMessageLabel.Text = task.ErrorMessage ?? string.Empty;
        _taskErrorMessageLabel.TooltipText = task.ErrorMessage ?? string.Empty;
        if (_taskCallsLabel.Visible && _taskCallsLabel.Text != task.CallDetails)
        {
            _taskCallsLabel.Text = task.CallDetails;
            _taskCallsLabel.ScrollToLine(0);
        }
    }

    #endregion
}
