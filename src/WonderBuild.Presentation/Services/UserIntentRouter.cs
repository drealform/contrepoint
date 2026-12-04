using System;
using System.Collections.Generic;
using WonderBuild.Presentation.Abstractions;
using WonderBuild.Presentation.Common;
using WonderBuild.Presentation.ViewModels.Components;

namespace WonderBuild.Presentation.Services;

public sealed class UserIntentRouter : IUserIntentRouter
{
    private readonly IInspectionFocusModal _focusModal;
    private readonly ActiveArmingHudViewModel _armingHud;
    private readonly PromptExecutionViewModel _promptExecution;
    private readonly SessionHistoryViewModel _history;
    private readonly ProblemsPillViewModel _problemsPill;
    private readonly List<IntentDefinition> _definitions = new();

    public UserIntentRouter(
        IInspectionFocusModal focusModal,
        ActiveArmingHudViewModel armingHud,
        PromptExecutionViewModel promptExecution,
        SessionHistoryViewModel history,
        ProblemsPillViewModel problemsPill)
    {
        _focusModal = focusModal ?? throw new ArgumentNullException(nameof(focusModal));
        _armingHud = armingHud ?? throw new ArgumentNullException(nameof(armingHud));
        _promptExecution = promptExecution ?? throw new ArgumentNullException(nameof(promptExecution));
        _history = history ?? throw new ArgumentNullException(nameof(history));
        _problemsPill = problemsPill ?? throw new ArgumentNullException(nameof(problemsPill));

        BuildDefinitions();
    }

    public bool TryExecuteShortcut(IntentShortcut shortcut, object? parameter = null)
    {
        for (int i = 0; i < _definitions.Count; i++)
        {
            var def = _definitions[i];
            for (int s = 0; s < def.Shortcuts.Count; s++)
            {
                if (def.Shortcuts[s].Equals(shortcut) && def.CanExecute(parameter))
                {
                    return def.TryExecute(parameter);
                }
            }
        }
        return false;
    }

    public bool TryExecuteIntent(UserIntentAction action, object? parameter = null)
    {
        for (int i = 0; i < _definitions.Count; i++)
        {
            var def = _definitions[i];
            if (def.Action == action && def.CanExecute(parameter))
            {
                return def.TryExecute(parameter);
            }
        }
        return false;
    }

    private void BuildDefinitions()
    {
        _definitions.AddRange(new IntentDefinition[]
        {
            // Focus Spotlight Modal Intents (Active only when modal is open)
            new()
            {
                Action = UserIntentAction.ExitFocus,
                Command = _focusModal.ExitFocusModeCommand,
                IsActive = () => _focusModal.IsFocusModeActive,
                Shortcuts = [new(AppKey.Escape)]
            },
            new()
            {
                Action = UserIntentAction.AdvanceOrLocate,
                Command = _focusModal.LocateAndCopyCommand,
                IsActive = () => _focusModal.IsFocusModeActive,
                Shortcuts = [new(AppKey.Space)]
            },
            new()
            {
                Action = UserIntentAction.DisarmFocus,
                Command = _focusModal.DisarmCommand,
                IsActive = () => _focusModal.IsFocusModeActive,
                Shortcuts = [new(AppKey.D)]
            },
            new()
            {
                Action = UserIntentAction.MarkDoneFocus,
                Command = _focusModal.MarkDoneCommand,
                IsActive = () => _focusModal.IsFocusModeActive,
                Shortcuts = [new(AppKey.M)]
            },
            new()
            {
                Action = UserIntentAction.DiscardFocus,
                Command = _focusModal.DiscardCommand,
                IsActive = () => _focusModal.IsFocusModeActive,
                Shortcuts = [new(AppKey.Delete), new(AppKey.X)]
            },
            new()
            {
                Action = UserIntentAction.SkipMutation,
                Command = _focusModal.SkipMutationCommand,
                IsActive = () => _focusModal.IsFocusModeActive,
                Shortcuts = [new(AppKey.S)]
            },
            new()
            {
                Action = UserIntentAction.NavigatePreviousFocus,
                Command = _focusModal.NavigatePreviousCommand,
                IsActive = () => _focusModal.IsFocusModeActive,
                Shortcuts = [new(AppKey.Left), new(AppKey.A)]
            },
            new()
            {
                Action = UserIntentAction.NavigateNextFocus,
                Command = _focusModal.NavigateNextCommand,
                IsActive = () => _focusModal.IsFocusModeActive,
                Shortcuts = [new(AppKey.Right), new(AppKey.F)]
            },
            new()
            {
                Action = UserIntentAction.RetryFocus,
                Command = _focusModal.RetryCommand,
                IsActive = () => _focusModal.IsFocusModeActive,
                Shortcuts = [new(AppKey.R)]
            },
            new()
            {
                Action = UserIntentAction.PeekInEditorFocus,
                Command = _focusModal.PeekInEditorCommand,
                IsActive = () => _focusModal.IsFocusModeActive,
                Shortcuts = [new(AppKey.L)]
            },

            // Armed HUD Intents (Active when modal is closed but mutation is armed)
            new()
            {
                Action = UserIntentAction.DisarmArmed,
                Command = _armingHud.DisarmCommand,
                IsActive = () => !_focusModal.IsFocusModeActive && _armingHud.IsArmed,
                Shortcuts = [new(AppKey.Escape)]
            },
            new()
            {
                Action = UserIntentAction.MarkDoneArmed,
                Command = _armingHud.MarkDoneCommand,
                IsActive = () => !_focusModal.IsFocusModeActive && _armingHud.IsArmed,
                Shortcuts = [new(AppKey.Enter, KeyModifier.Ctrl)]
            },

            // Visual Graph / Spotlight Entry
            new()
            {
                Action = UserIntentAction.FocusFirstAvailable,
                Command = _focusModal.FocusFirstMutationCommand,
                IsActive = () => !_focusModal.IsFocusModeActive || _focusModal.IsAllDone,
                Shortcuts = [new(AppKey.Space, KeyModifier.Ctrl)]
            },

            // History & Session Navigation
            new()
            {
                Action = UserIntentAction.ReturnToLatestTask,
                Command = _history.ReturnToLatestTaskCommand
            },
            new()
            {
                Action = UserIntentAction.SelectPreviousTask,
                Command = _history.SelectPreviousTaskCommand
            },
            new()
            {
                Action = UserIntentAction.SelectNextTask,
                Command = _history.SelectNextTaskCommand
            },
            new()
            {
                Action = UserIntentAction.CreateNewSession,
                Command = _history.CreateNewSessionCommand
            },

            // Prompt Execution
            new()
            {
                Action = UserIntentAction.SubmitPrompt,
                Command = _promptExecution.SendPromptCommand,
                IsActive = () => _promptExecution.CanSendPrompt
            },

            // Errors pill: append the Problems list below the prompt
            new()
            {
                Action = UserIntentAction.AppendProblemsToPrompt,
                Command = _problemsPill.CopyToPromptCommand,
                IsActive = () => !_focusModal.IsFocusModeActive,
                Shortcuts = [new(AppKey.E, KeyModifier.Ctrl | KeyModifier.Shift)]
            }
        });
    }
}