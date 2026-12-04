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

    AppendProblemsToPrompt
}