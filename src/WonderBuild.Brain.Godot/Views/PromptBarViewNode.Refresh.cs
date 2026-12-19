using System.Collections.Generic;
using System.Collections.Specialized;
using System.ComponentModel;
using System.Globalization;
using Godot;
using WonderBuild.Brain.Godot.Common;
using WonderBuild.Brain.Godot.Effects;
using WonderBuild.Brain.Godot.Themes;
using WonderBuild.Core.Configuration;
using WonderBuild.Core.Llm;
using WonderBuild.Presentation.Common;
using WonderBuild.Presentation.ViewModels;
using WonderBuild.Presentation.ViewModels.Components;

namespace WonderBuild.Brain.Godot.Views;

/// <summary>Refreshes the prompt bar's visual state from the view model (status, mode chrome, ask context, context ring).</summary>
public partial class PromptBarViewNode
{
    private void OnTokenBudgetPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(TokenBudgetViewModel.RingDashArray) or nameof(TokenBudgetViewModel.ContextUsageColor))
        {
            RefreshContextRing();
        }
        else if (e.PropertyName is nameof(TokenBudgetViewModel.HasProviderUsage) or nameof(TokenBudgetViewModel.ProviderUsageDisplay)
                 && _contextPopup is { Visible: true })
        {
            RefreshContextPopup();
        }
    }

    private void RefreshAll()
    {
        if (_viewModel == null || _agentConfig == null || !IsInsideTree()) return;

        // As the box keeps it: a TextEdit drops every '\r'. A prompt set with "\r\n" (a plan task's prompt) otherwise
        // never compares equal, and every refresh reset the box (caret to the start) until the first keystroke.
        string prompt = (_viewModel.UserPrompt ?? string.Empty).Replace("\r", string.Empty);
        if (!_suppressTextCallback && _promptTextEdit.Text != prompt)
        {
            _suppressTextCallback = true;
            _promptTextEdit.Text = prompt;
            _suppressTextCallback = false;
            UpdatePromptHeight();
        }

        bool canConfigure = _viewModel.CanConfigurePrompt;
        _askContextDirty = true;
        _planTaskStyleDirty = true;
        _craftStubDirty = true;
        _openFileBtn.Visible = _viewModel.HasOpenEditorFile;
        _openFileDivider.Visible = _viewModel.HasOpenEditorFile;
        _openFileBtn.Text = Truncate(_viewModel.AttachOpenFileText, 28);
        _openFileBtn.TooltipText = _viewModel.AttachOpenFileToolTip;
        RefreshStatus();
        RefreshModeChrome();

        _hydrationFilesBtn.Visible = _viewModel.HasHydrationFiles;
        _hydrationFilesBtn.Disabled = !_viewModel.HasHydrationFiles;
        _hydrationFilesBtn.Text = _viewModel.HydrationFilesButtonText ?? "Hydrated";

        _taskModeBtn.Disabled = !canConfigure;
        _bugModeBtn.Disabled = !canConfigure;
        _askModeBtn.Disabled = !canConfigure;
        _planModeBtn.Disabled = !canConfigure;
        _modeSegments.Modulate = canConfigure ? Colors.White : new Color(1f, 1f, 1f, 0.5f);
        _scopeButtonContent.SetDisabled(!canConfigure);
        _attachBtn.Disabled = !canConfigure;
        _openFileBtn.Disabled = !_viewModel.AttachOpenFileCommand.CanExecute(null);
        _modelEffortPicker.SetEnabled(canConfigure);
        RefreshScopeText();
        RefreshTrayState();

        _sendBtn.Visible = !_viewModel.CanCancelGeneration;
        _sendBtn.Disabled = !_viewModel.CanSendPrompt;
        _stopBtn.Visible = _viewModel.CanCancelGeneration;
        RefreshFocusFirstButton();
    }

    private void OnFocusFirstCanExecuteChanged(object? sender, EventArgs e) => RefreshFocusFirstButton();

    private void RefreshFocusFirstButton()
    {
        if (!IsInsideTree() || !GodotObject.IsInstanceValid(_focusFirstBtn)) return;
        _focusFirstBtn.Disabled = _focusFirstCommand?.CanExecute(null) != true;
    }

    private void RefreshStatus()
    {
        if (_viewModel == null) return;

        string status = _viewModel.Status ?? string.Empty;
        if (!string.Equals(_statusLabel.TooltipText, status, StringComparison.Ordinal))
        {
            _statusLabel.TooltipText = status;
            _statusLabel.Text = Truncate(status, StatusMaxChars);
        }

        _workingSpinner.Visible = _viewModel.IsWorking;

        string phase = _viewModel.ActivePhaseLabel ?? string.Empty;
        _phaseLabel.Visible = _viewModel.IsWorking && phase.Length > 0;
        if (!string.Equals(_phaseLabel.Text, phase, StringComparison.Ordinal))
        {
            _phaseLabel.Text = phase;
        }

        bool isError = _viewModel.IsStatusError;
        if (_appliedStatusError == isError) return;

        _appliedStatusError = isError;
        _statusLabel.AddThemeColorOverride("font_color", isError ? WpfColors.AccentDanger : WpfColors.TextMuted);
        if (isError)
        {
            _statusLabel.AddThemeFontOverride("font", GodotFonts.SemiBold);
        }
        else
        {
            _statusLabel.RemoveThemeFontOverride("font");
        }
    }

    private void RefreshModeChrome()
    {
        if (_agentConfig == null) return;
        _askContextDirty = true;
        _planTaskStyleDirty = true;
        _craftStubDirty = true;

        PromptType mode = _agentConfig.SelectedPromptType;
        if (_appliedPromptType == mode) return;
        _appliedPromptType = mode;

        ApplySegment(_taskModeBtn, mode == PromptType.Task ? _segmentTaskStyle : null);
        ApplySegment(_bugModeBtn, mode == PromptType.Bug ? _segmentBugStyle : null);
        ApplySegment(_askModeBtn, mode == PromptType.Ask ? _segmentAskStyle : null);
        ApplySegment(_planModeBtn, mode == PromptType.Plan ? _segmentPlanStyle : null);

        _promptTextEdit.PlaceholderText = mode switch
        {
            PromptType.Ask => "Ask a question about the architecture, logic, or codebase... (Enter to send, Shift+Enter for newline)",
            PromptType.Bug => "Describe the bug: what happens, what you expected, steps, and paste any stack trace or log... (Enter to send, Shift+Enter for newline)",
            PromptType.Plan => "Describe a bigger goal to break into small tasks... (Enter to send, Shift+Enter for newline)",
            _ => "Describe coding task or changes to implement... (Enter to send, Shift+Enter for newline)"
        };
    }

    public override void _Process(double delta)
    {
        if (_dictationControlsDirty)
        {
            _dictationControlsDirty = false;
            RefreshDictationControls();
        }

        if (_askContextDirty)
        {
            _askContextDirty = false;
            ApplyAskContextState();
        }

        if (_craftStubDirty)
        {
            _craftStubDirty = false;
            ApplyCraftStubState();
        }

        if (_planTaskStyleDirty)
        {
            _planTaskStyleDirty = false;
            ApplyPlanTaskStyleState();
        }
    }

    /// <summary>"Tasks: Direction | Exact": shown in Plan only.</summary>
    private void ApplyPlanTaskStyleState()
    {
        if (_agentConfig == null || _viewModel == null)
        {
            _planTaskStyleChip.Visible = false;
            return;
        }

        IReadOnlyList<PlanTaskPromptStyleOption> options = _agentConfig.PlanTaskPromptStyleOptions;
        if (_planTaskStyleOption.ItemCount != options.Count)
        {
            _planTaskStyleOption.Clear();
            for (int i = 0; i < options.Count; i++)
            {
                _planTaskStyleOption.AddItem(options[i].Title, (int)options[i].Style);
                _planTaskStyleOption.SetItemTooltip(i, options[i].Description);
            }
        }

        int selected = _planTaskStyleOption.GetItemIndex((int)_agentConfig.SelectedPlanTaskPromptStyle);
        if (_planTaskStyleOption.Selected != selected) _planTaskStyleOption.Select(selected);

        _planTaskStyleChip.Visible = _agentConfig.SelectedPromptType == PromptType.Plan;
        _planTaskStyleOption.Disabled = !_viewModel.CanConfigurePrompt;
        _planTaskStyleOption.TooltipText = _agentConfig.PlanTaskPromptStyleToolTip;
        _planTaskStyleLabel.TooltipText = _agentConfig.PlanTaskPromptStyleToolTip;
    }

    private void OnPlanTaskStyleItemSelected(long index)
    {
        if (_agentConfig == null || _viewModel is not { CanConfigurePrompt: true })
        {
            _planTaskStyleDirty = true;
            return;
        }

        _agentConfig.SelectedPlanTaskPromptStyle = (PlanTaskPromptStyle)_planTaskStyleOption.GetItemId((int)index);
    }

    private void ApplyCraftStubState()
    {
        if (_agentConfig == null || _viewModel == null)
        {
            _craftStubChip.Visible = false;
            return;
        }

        _craftStubChip.Visible = _agentConfig.ShowCraftStubToggle;
        _craftStubCheckBox.Disabled = !_viewModel.CanConfigurePrompt;
        _craftStubCheckBox.SetPressedNoSignal(_agentConfig.IsCraftStubEnabled);
    }

    private void OnCraftStubToggled(bool toggledOn)
    {
        if (_agentConfig == null || _viewModel is not { CanConfigurePrompt: true })
        {
            _craftStubDirty = true;
            return;
        }

        _agentConfig.IsCraftStubEnabled = toggledOn;
    }

    /// <summary>The dropdown: shown in Ask only, a mode that cannot run disabled with its reason, the chosen one kept (AC-7).</summary>
    private void ApplyAskContextState()
    {
        if (_agentConfig == null || _viewModel == null)
        {
            _askContextOption.Visible = false;
            return;
        }

        IReadOnlyList<AskContextModeOption> options = _agentConfig.AskContextModeOptions;
        if (_askContextOption.ItemCount != options.Count)
        {
            _askContextOption.Clear();
            for (int i = 0; i < options.Count; i++)
            {
                _askContextOption.AddItem(options[i].Title, (int)options[i].Mode);
            }
        }

        for (int i = 0; i < options.Count; i++)
        {
            _askContextOption.SetItemDisabled(i, !options[i].IsAvailable);
            _askContextOption.SetItemTooltip(i, options[i].ToolTip);
        }

        int selected = _askContextOption.GetItemIndex((int)_agentConfig.SelectedAskContextMode);
        if (_askContextOption.Selected != selected) _askContextOption.Select(selected);

        _askContextOption.Visible = _agentConfig.SelectedPromptType == PromptType.Ask;
        _askContextOption.Disabled = !_viewModel.CanConfigurePrompt;
        _askContextOption.TooltipText = _agentConfig.AskContextChipToolTip;
        _askContextOption.AddThemeColorOverride("font_color", _agentConfig.IsAskContextModeUnavailable ? WpfColors.AccentWarning : WpfColors.TextBright);
    }

    private void OnAskContextItemSelected(long index)
    {
        if (_agentConfig == null || _viewModel is not { CanConfigurePrompt: true })
        {
            _askContextDirty = true;
            _planTaskStyleDirty = true;
            return;
        }

        _agentConfig.SelectedAskContextMode = (AskContextMode)_askContextOption.GetItemId((int)index);
    }

    private void ApplySegment(Button segment, StyleBoxFlat? activeStyle)
    {
        if (activeStyle != null)
        {
            GodotStyleFactory.ApplyButtonStates(segment, activeStyle, activeStyle, activeStyle, activeStyle, Colors.White, Colors.White, Colors.White);
            segment.AddThemeFontOverride("font", GodotFonts.SemiBold);
            return;
        }

        GodotStyleFactory.ApplyButtonStates(
            segment,
            _segmentIdleStyle,
            _segmentHoverStyle,
            _segmentHoverStyle,
            _segmentIdleStyle,
            WpfColors.TextMuted,
            WpfColors.TextBright,
            WpfColors.TextMuted);
        segment.RemoveThemeFontOverride("font");
    }

    private void RefreshScopeText()
    {
        if (_agentConfig == null) return;

        // One chip for folder scopes and pinned map nodes; the tooltip says what the next run will read.
        string display = _agentConfig.ScopeChipText ?? string.Empty;
        // Quick mode changes how the run behaves, so it is named in words (amber) rather than by a sign; "Scope:" says the rest.
        _scopeButtonContent.SetLeadText(_agentConfig.IsQuickMode ? QuickChipLead : string.Empty);
        _scopeButtonContent.SetText($"{Truncate(display, ScopeMaxChars)} ▾");
        _scopeMenuButton.TooltipText = display + "\n" + _agentConfig.RunScopeToolTip;
        _scopeMenuButton.AccessibilityName = _agentConfig.IsQuickMode ? $"{display}, Quick mode on" : display;
    }

    private void RefreshTrayState()
    {
        if (_attachmentTray == null) return;

        _attachmentTrayRow.Visible = _attachmentTray.HasAttachments;
        _phase0CheckBox.SetPressedNoSignal(_attachmentTray.PassAttachmentsToDiscovery);
        _phase2CheckBox.SetPressedNoSignal(_attachmentTray.PassAttachmentsToCodeGen);
    }

    private void RefreshContextRing()
    {
        if (_tokenBudget == null) return;

        _contextRing.SetUsage(
            ParseRingFraction(_tokenBudget.RingDashArray),
            GodotStyleFactory.ParseHex(_tokenBudget.ContextUsageColor, WpfColors.AccentSuccess));
    }

    private static float ParseRingFraction(string? dashArray)
    {
        if (string.IsNullOrWhiteSpace(dashArray)) return 0.0f;

        ReadOnlySpan<char> span = dashArray.AsSpan().Trim();
        int space = span.IndexOf(' ');
        ReadOnlySpan<char> head = space > 0 ? span[..space] : span;
        if (!double.TryParse(head, NumberStyles.Float, CultureInfo.InvariantCulture, out double dash))
        {
            throw new FormatException($"TokenBudget.RingDashArray '{dashArray}' is not a valid dash array.");
        }

        return (float)Math.Clamp(dash / TokenBudgetViewModel.RingCircumferenceInThicknessUnits, 0.0, 1.0);
    }
}
