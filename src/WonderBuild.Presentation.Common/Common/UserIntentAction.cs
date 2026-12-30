// Modified: UserIntentAction enum with modal control intents
namespace WonderBuild.Presentation.Common;

public enum UserIntentAction
{
    AdvanceOrLocate,
    SkipMutation,
    ExitFocus,
    FocusFirstAvailable,
    SubmitPrompt,
    InsertNewLine,
    ReturnToLatestTask,
    SelectPreviousTask,
    SelectNextTask,
    CreateNewSession,
    DisarmFocus,
    MarkDoneFocus,
    DiscardFocus,
    DisarmArmed,
    MarkDoneArmed,

    // Task 3.2 Focus Spotlight navigation & retry
    NavigatePreviousFocus,
    NavigateNextFocus,
    RetryFocus,
    PeekInEditorFocus,

    /// <summary>Brings the editor forward on the change a direct apply wrote last (⇧L in Inspect, Ctrl+Shift+L anywhere).</summary>
    ShowLastApplied,

    AppendProblemsToPrompt,

    /// <summary>Arm &amp; Locate on the shown task's next change, without Inspection Focus (Ctrl+Shift+Space).</summary>
    ArmNext,

    /// <summary>The shown plan's next step: Approve and run, or Continue (Ctrl+Shift+Space while no change is armed).</summary>
    RunPlanStep,

    /// <summary>Hides the next change the HUD offers after an apply (Esc).</summary>
    DismissNextArmed,

    /// <summary>Rejects the armed change outside Inspection Focus (X, Delete or S, as in Inspect); the chain arms the next.</summary>
    DiscardArmed,

    /// <summary>Inspection Focus's Before/After: the anchor beside the new code, as a diff (B).</summary>
    ToggleBeforeFocus,

    /// <summary>Inspection Focus on a Manual change: marks the step to continue from (1-9).</summary>
    ToggleResumeStepFocus,

    /// <summary>Inspection Focus's Copy code: the change's new code to the clipboard, armed or not (C).</summary>
    CopyCodeFocus
}