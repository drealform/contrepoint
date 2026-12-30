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
        BuildResumeStepDefinitions();
    }

    public bool TryExecuteShortcut(IntentShortcut shortcut, object? parameter = null, bool textFieldFocused = false)
    {
        // The graph's Inspect keys (Space, D, M, X...) never take a letter typed into the prompt or another text field.
        if (textFieldFocused && shortcut.IsTypingKey && !_focusModal.IsFocusModeActive) return false;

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

    /// <summary>
    /// Inspect shows a change, not the completion card: over the card only Esc (Close), Ctrl+Space (Continue) and
    /// Shift+L (show the last apply) act, so a stray key does nothing to the change under it.
    /// </summary>
    private bool IsOnAChange() => _focusModal.IsFocusModeActive && !_focusModal.IsAllDone;

    // 1-9 on a Manual change: one definition per step, as each key names its own.
    private void BuildResumeStepDefinitions()
    {
        for (int number = 1; number <= 9; number++)
        {
            int step = number;
            _definitions.Add(new IntentDefinition
            {
                Action = UserIntentAction.ToggleResumeStepFocus,
                Command = new RelayCommand(
                    () => _focusModal.ToggleResumeStepCommand.Execute(step),
                    () => _focusModal.ToggleResumeStepCommand.CanExecute(step)),
                IsActive = IsOnAChange,
                Shortcuts = [new(AppKey.D0 + step)]
            });
        }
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
                IsActive = IsOnAChange,
                Shortcuts = [new(AppKey.Space)]
            },
            new()
            {
                Action = UserIntentAction.DisarmFocus,
                Command = _focusModal.DisarmCommand,
                IsActive = IsOnAChange,
                Shortcuts = [new(AppKey.D)]
            },
            new()
            {
                Action = UserIntentAction.MarkDoneFocus,
                Command = _focusModal.MarkDoneCommand,
                IsActive = IsOnAChange,
                Shortcuts = [new(AppKey.M)]
            },
            new()
            {
                Action = UserIntentAction.DiscardFocus,
                Command = _focusModal.DiscardCommand,
                IsActive = IsOnAChange,
                Shortcuts = [new(AppKey.Delete), new(AppKey.X)]
            },
            new()
            {
                Action = UserIntentAction.SkipMutation,
                Command = _focusModal.SkipMutationCommand,
                IsActive = IsOnAChange,
                Shortcuts = [new(AppKey.S)]
            },
            new()
            {
                Action = UserIntentAction.NavigatePreviousFocus,
                Command = _focusModal.NavigatePreviousCommand,
                IsActive = IsOnAChange,
                Shortcuts = [new(AppKey.Left), new(AppKey.A)]
            },
            new()
            {
                Action = UserIntentAction.NavigateNextFocus,
                Command = _focusModal.NavigateNextCommand,
                IsActive = IsOnAChange,
                Shortcuts = [new(AppKey.Right), new(AppKey.F)]
            },
            new()
            {
                Action = UserIntentAction.RetryFocus,
                Command = _focusModal.RetryCommand,
                IsActive = IsOnAChange,
                Shortcuts = [new(AppKey.R)]
            },
            new()
            {
                Action = UserIntentAction.ToggleBeforeFocus,
                Command = _focusModal.ToggleBeforeCommand,
                IsActive = IsOnAChange,
                Shortcuts = [new(AppKey.B)]
            },
            new()
            {
                Action = UserIntentAction.CopyCodeFocus,
                Command = _focusModal.CopyCodeCommand,
                IsActive = IsOnAChange,
                Shortcuts = [new(AppKey.C)]
            },
            new()
            {
                Action = UserIntentAction.PeekInEditorFocus,
                Command = _focusModal.PeekInEditorCommand,
                IsActive = IsOnAChange,
                Shortcuts = [new(AppKey.L)]
            },

            // A direct apply leaves the editor behind; this brings it forward on the applied code. Shift+L sits next to
            // Peek (L) in Inspect; outside it only Ctrl+Shift+L, since a bare Shift+L belongs to typing.
            new()
            {
                Action = UserIntentAction.ShowLastApplied,
                Command = _focusModal.ShowLastAppliedCommand,
                IsActive = () => _focusModal.IsFocusModeActive,
                Shortcuts = [new(AppKey.L, KeyModifier.Shift), new(AppKey.L, KeyModifier.Ctrl | KeyModifier.Shift)]
            },
            new()
            {
                Action = UserIntentAction.ShowLastApplied,
                Command = _focusModal.ShowLastAppliedCommand,
                IsActive = () => !_focusModal.IsFocusModeActive,
                Shortcuts = [new(AppKey.L, KeyModifier.Ctrl | KeyModifier.Shift)]
            },

            // Armed HUD Intents (Active when modal is closed but mutation is armed)
            new()
            {
                Action = UserIntentAction.DisarmArmed,
                Command = _armingHud.DisarmCommand,
                IsActive = () => !_focusModal.IsFocusModeActive && _armingHud.IsArmed,
                Shortcuts = [new(AppKey.Escape), new(AppKey.D)]
            },
            new()
            {
                Action = UserIntentAction.MarkDoneArmed,
                Command = _armingHud.MarkDoneCommand,
                IsActive = () => !_focusModal.IsFocusModeActive && _armingHud.IsArmed,
                Shortcuts = [new(AppKey.Enter, KeyModifier.Ctrl), new(AppKey.M)]
            },
            new()
            {
                Action = UserIntentAction.DiscardArmed,
                Command = _armingHud.DiscardCommand,
                IsActive = () => !_focusModal.IsFocusModeActive && _armingHud.IsArmed,
                Shortcuts = [new(AppKey.X), new(AppKey.Delete), new(AppKey.S)]
            },

            // The shown plan's next step, as the strip above the prompt offers it: Approve and run, or Continue
            new()
            {
                Action = UserIntentAction.RunPlanStep,
                Command = _armingHud.RunPlanStepCommand,
                IsActive = () => !_focusModal.IsFocusModeActive && _armingHud.HasPlanStep,
                Shortcuts = [new(AppKey.Space, KeyModifier.Ctrl | KeyModifier.Shift)]
            },

            // Arm & Locate without Inspection Focus: the shown task's next change (Inspect has Space for this)
            new()
            {
                Action = UserIntentAction.ArmNext,
                Command = _armingHud.ArmNextCommand,
                IsActive = () => !_focusModal.IsFocusModeActive && !_armingHud.HasPlanStep,
                Shortcuts = [new(AppKey.Space, KeyModifier.Ctrl | KeyModifier.Shift)]
            },
            // The graph's Space, as in Inspect: to the armed change in the editor, or arms the next one the HUD offers.
            new()
            {
                Action = UserIntentAction.ArmNext,
                Command = _armingHud.ArmNextCommand,
                IsActive = () => !_focusModal.IsFocusModeActive && (_armingHud.IsArmed || _armingHud.IsNextReady),
                Shortcuts = [new(AppKey.Space)]
            },
            new()
            {
                Action = UserIntentAction.DismissNextArmed,
                Command = _armingHud.DismissNextCommand,
                IsActive = () => !_focusModal.IsFocusModeActive && !_armingHud.IsArmed && _armingHud.IsNextReady,
                Shortcuts = [new(AppKey.Escape)]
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