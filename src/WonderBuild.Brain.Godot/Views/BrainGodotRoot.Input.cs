using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Godot;
using Microsoft.Extensions.DependencyInjection;
using Serilog;
using WonderBuild.Brain.Godot.Adapters;
using WonderBuild.Brain.Godot.Common;
using WonderBuild.Brain.Godot.Effects;
using WonderBuild.Brain.Godot.Themes;
using WonderBuild.Brain.Godot.Views.Components;
using WonderBuild.Core.Audio;
using WonderBuild.Core.Configuration;
using WonderBuild.Core.Ipc;
using WonderBuild.Core.Logging;
using WonderBuild.Persistence.LiteDb;
using WonderBuild.Presentation;
using WonderBuild.Presentation.Abstractions;
using WonderBuild.Presentation.Common.Abstractions;
using WonderBuild.Presentation.Common.Interop;
using WonderBuild.Presentation.Services;
using WonderBuild.Presentation.Architecture;
using WonderBuild.Presentation.Staging;
using WonderBuild.Presentation.Staging.ViewModels.Components;
using WonderBuild.Presentation.Staging.ViewModels.Manuscript;
using WonderBuild.Presentation.ViewModels;
using WonderBuild.Presentation.ViewModels.Components;

namespace WonderBuild.Brain.Godot.Views;

/// <summary>
/// Shell keyboard shortcuts and input routing.
/// </summary>
public partial class BrainGodotRoot
{
    public override void _Input(InputEvent @event)
    {
        if (_closing && !_promptDialog.Visible)
        {
            GetViewport().SetInputAsHandled();
            return;
        }

        if (OperatingSystem.IsLinux() && _viewModel != null && _hostDocking != null &&
            @event is InputEventMouseButton { ButtonIndex: MouseButton.Left or MouseButton.Right } or InputEventKey { Pressed: true, Echo: false })
        {
            _hostDocking.RecordActivationGesture();
        }

        if (_viewModel == null || @event is not InputEventKey { Pressed: true } keyEvent || AreShellShortcutsBlocked())
        {
            return;
        }

        if (_promptBarView.TryHandleDictationKey(keyEvent))
        {
            GetViewport().SetInputAsHandled();
            return;
        }

        // Ctrl+Space (Inspection Focus) and Ctrl+Shift+Space (Arm next) go first: a text field would take them as completion.
        // So do the graph's Inspect keys while a change is armed (Space, D, M, X...): a focused button would take Space.
        // A text field keeps its typing (the router leaves a typing key to it).
        bool isCtrlSpaceShortcut = keyEvent.Keycode == Key.Space && keyEvent.CtrlPressed && !keyEvent.AltPressed;
        var typed = GodotInputMapper.ToShortcut(keyEvent);
        bool isTypingKey = typed is { IsTypingKey: true };
        if (!keyEvent.Echo && (_viewModel.IsFocusModeActive || isCtrlSpaceShortcut || isTypingKey))
        {
            bool textFieldFocused = IsTextFieldFocused();
            if (typed != null && _viewModel.Intents.TryExecuteShortcut(typed.Value, textFieldFocused: textFieldFocused))
            {
                GetViewport().SetInputAsHandled();
            }
        }
    }

    private bool AreShellShortcutsBlocked() =>
        _settingsModal?.Visible == true || _hydrationModal.Visible || (_logAnalysisModal?.Visible == true) ||
        (_benchmarkModal?.Visible == true) ||
        _commitDialogModal?.Visible == true || _sessionManagerModal?.Visible == true ||
        _quickAddModal?.Visible == true ||
        _planEditor?.Visible == true || _promptDialog.Visible ||
        _quickAskPanel?.HasFocusInside() == true || _focusSpotlightModal.IsMoreActionsOpen;

    public override void _UnhandledKeyInput(InputEvent @event)
    {
        if (_viewModel == null || @event is not InputEventKey { Pressed: true, Echo: false } keyEvent)
        {
            return;
        }

        if (AreShellShortcutsBlocked())
        {
            return;
        }

        // Ctrl+Shift+Q: Quick Ask on nothing in particular (as in WPF)
        if (keyEvent.Keycode == Key.Q && keyEvent.CtrlPressed && keyEvent.ShiftPressed)
        {
            if (_viewModel.OpenQuickAskCommand.CanExecute(null)) _viewModel.OpenQuickAskCommand.Execute(null);
            GetViewport().SetInputAsHandled();
            return;
        }

        // Ctrl+Tab workspace tab cycling when not in Focus mode (skips hidden/disabled tabs such as disabled Architecture)
        if (!_viewModel.IsFocusModeActive && keyEvent.Keycode == Key.Tab && keyEvent.CtrlPressed)
        {
            int count = _workspaceTabs.GetTabCount();
            if (count > 0)
            {
                int delta = keyEvent.ShiftPressed ? -1 : 1;
                int next = _workspaceTabs.CurrentTab;
                for (int i = 0; i < count; i++)
                {
                    next = (next + delta + count) % count;
                    if (!_workspaceTabs.IsTabHidden(next) && !_workspaceTabs.IsTabDisabled(next))
                    {
                        _workspaceTabs.CurrentTab = next;
                        break;
                    }
                }
                GetViewport().SetInputAsHandled();
                return;
            }
        }

        var shortcut = GodotInputMapper.ToShortcut(keyEvent);
        if (shortcut != null && _viewModel.Intents.TryExecuteShortcut(shortcut.Value, textFieldFocused: IsTextFieldFocused()))
        {
            GetViewport().SetInputAsHandled();
        }
    }

    private bool IsTextFieldFocused() => GetViewport().GuiGetFocusOwner() is LineEdit { Editable: true } or TextEdit { Editable: true };
}
