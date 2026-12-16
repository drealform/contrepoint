using System.Collections.Generic;
using System.Collections.Specialized;
using System.ComponentModel;
using System.Globalization;
using System.Windows.Input;
using Godot;
using Serilog;
using WonderBuild.Brain.Godot.Effects;
using WonderBuild.Brain.Godot.Themes;
using WonderBuild.Core.Llm;
using WonderBuild.Presentation.ViewModels;
using WonderBuild.Presentation.ViewModels.Components;

namespace WonderBuild.Brain.Godot.Views;

/// <summary>Prompt text input, height and collapse handling, mode buttons and send/stop actions of the prompt bar.</summary>
public partial class PromptBarViewNode
{
    /// <summary>
    /// Grows the prompt with its text up to <see cref="PromptMaxHeight"/>, or to 2 lines while collapsed. The collapse
    /// button shows from 4 wrapped lines (as WPF); below that the prompt expands again.
    /// </summary>
    private void UpdatePromptHeight()
    {
        int lines = _promptTextEdit.GetTotalVisibleLineCount();
        // INVARIANT: showing the button narrows the text (more lines) and hiding it widens it (fewer), so it cannot flicker.
        bool canCollapse = lines >= PromptCollapseFromLines;
        if (!canCollapse) _promptCollapsed = false;
        if (_promptCollapseBtn.Visible != canCollapse) _promptCollapseBtn.Visible = canCollapse;
        RefreshPromptCollapseButton();

        float lineHeight = _promptTextEdit.GetLineHeight();
        float contentHeight = (lines * lineHeight) + (PromptPadding * 2);
        float cap = _promptCollapsed ? (PromptCollapsedLines * lineHeight) + (PromptPadding * 2) : PromptMaxHeight;
        bool overflow = contentHeight > cap;
        var minimum = new Vector2(0, overflow ? cap : PromptMinHeight);
        if (_promptTextEdit.ScrollFitContentHeight == !overflow && _promptTextEdit.CustomMinimumSize == minimum) return;

        _promptTextEdit.ScrollFitContentHeight = !overflow;
        _promptTextEdit.CustomMinimumSize = minimum;
    }

    private void OnPromptCollapsePressed()
    {
        _promptCollapsed = !_promptCollapsed;
        UpdatePromptHeight();
        if (!_promptCollapsed) return;
        _promptTextEdit.AdjustViewportToCaret();
    }

    private void RefreshPromptCollapseButton()
    {
        _promptCollapseBtn.Text = _promptCollapsed ? "▾" : "▴";
        _promptCollapseBtn.TooltipText = _promptCollapsed ? "Expand the prompt" : "Collapse the prompt to 2 lines";
    }

    private void OnPromptTextChanged()
    {
        UpdatePromptHeight();
        if (_suppressTextCallback || _viewModel == null) return;

        _suppressTextCallback = true;
        _viewModel.UserPrompt = _promptTextEdit.Text;
        _suppressTextCallback = false;
    }

    private void OnPromptResized()
    {
        UpdatePromptHeight();
    }

    private void OnPromptFocusEntered()
    {
        _promptContainer.AddThemeStyleboxOverride("panel", _containerFocusStyle);
    }

    private void OnPromptFocusExited()
    {
        _promptContainer.AddThemeStyleboxOverride("panel", _containerIdleStyle);
    }

    private async void OnPromptGuiInput(InputEvent @event)
    {
        try
        {
            if (@event is not InputEventKey { Pressed: true } keyEvent) return;

            if (keyEvent.Keycode is Key.Enter or Key.KpEnter)
            {
                AcceptEvent();
                HandleEnterKey(keyEvent);
                return;
            }

            if (keyEvent.Echo) return;

            if (keyEvent.Keycode == Key.M && keyEvent.CtrlPressed)
            {
                AcceptEvent();
                TogglePromptMode();
            }
            else if (keyEvent.Keycode == Key.T && keyEvent.CtrlPressed)
            {
                AcceptEvent();
                CycleReasoningLevel();
            }
            else if (keyEvent.Keycode == Key.Escape && _viewModel is { CanCancelGeneration: true })
            {
                AcceptEvent();
                _viewModel.CancelGenerationCommand.Execute(null);
            }
            // A screenshot is attached; Excel, Word and OneNote put a picture next to the copied text, and then the text
            // is pasted (as in WPF).
            else if (keyEvent.Keycode == Key.V && keyEvent.CtrlPressed && _viewModel is { CanConfigurePrompt: true } &&
                     DisplayServer.ClipboardHasImage() && !DisplayServer.ClipboardHas())
            {
                AcceptEvent();
                await _viewModel.PromptExecution.PasteClipboardAttachmentAsync();
            }
        }
        catch (Exception ex)
        {
            Log.Warning(ex, "[PromptBarViewNode] Prompt key handling failed.");
        }
    }

    private void HandleEnterKey(InputEventKey keyEvent)
    {
        if (keyEvent.ShiftPressed || keyEvent.CtrlPressed)
        {
            _promptTextEdit.InsertTextAtCaret("\n");
            return;
        }

        if (!keyEvent.Echo)
        {
            OnSendPressed();
        }
    }

    private void OnRowGuiInput(InputEvent @event)
    {
        if (@event is InputEventMouseButton { ButtonIndex: MouseButton.Left, Pressed: true })
        {
            FocusPromptInput();
        }
    }

    private void OnTaskModePressed()
    {
        if (_agentConfig != null && _viewModel is { CanConfigurePrompt: true })
        {
            _agentConfig.SelectedPromptType = PromptType.Task;
        }
    }

    private void OnBugModePressed()
    {
        if (_agentConfig != null && _viewModel is { CanConfigurePrompt: true })
        {
            _agentConfig.SelectedPromptType = PromptType.Bug;
        }
    }

    private void OnAskModePressed()
    {
        if (_agentConfig != null && _viewModel is { CanConfigurePrompt: true })
        {
            _agentConfig.SelectedPromptType = PromptType.Ask;
        }
    }

    private void OnPlanModePressed()
    {
        if (_agentConfig != null && _viewModel is { CanConfigurePrompt: true })
        {
            _agentConfig.SelectedPromptType = PromptType.Plan;
        }
    }

    private void TogglePromptMode()
    {
        if (_agentConfig != null && _viewModel is { CanConfigurePrompt: true })
        {
            _agentConfig.CyclePromptType();
        }
    }

    private void CycleReasoningLevel() => _modelEffortPicker.CycleReasoningLevel();

    private void OnOpenFilePressed()
    {
        if (_viewModel?.AttachOpenFileCommand.CanExecute(null) == true)
        {
            _viewModel.AttachOpenFileCommand.Execute(null);
        }
    }

    private void OnHydrationFilesPressed()
    {
        if (_viewModel?.ShowHydrationFilesCommand.CanExecute(null) == true)
        {
            _viewModel.ShowHydrationFilesCommand.Execute(null);
        }
    }

    private void OnFocusFirstPressed()
    {
        if (_viewModel?.FocusFirstMutationCommand.CanExecute(null) == true)
        {
            _viewModel.FocusFirstMutationCommand.Execute(null);
        }
    }

    private void OnSendPressed()
    {
        if (_viewModel?.SendPromptCommand.CanExecute(null) == true)
        {
            GodotVfxHelper.SpawnParticleBurst(
                this,
                _sendBtn.GlobalPosition - GlobalPosition + (_sendBtn.Size / 2.0f),
                GodotStyleFactory.ParseHex("#38BDF8"),
                GodotStyleFactory.ParseHex("#D4AF37"),
                28,
                0.70f);
            _viewModel.SendPromptCommand.Execute(null);
        }
    }

    private void OnStopPressed()
    {
        if (_viewModel?.CancelGenerationCommand.CanExecute(null) == true)
        {
            _viewModel.CancelGenerationCommand.Execute(null);
        }
    }
}
