using System.ComponentModel;
using System.Windows.Input;

namespace WonderBuild.Presentation.Abstractions;

public interface IInspectionFocusModal : INotifyPropertyChanged
{
    bool IsFocusModeActive { get; set; }
    object? InspectionFocusMutation { get; }
    bool IsAllDone { get; }

    /// <summary>What the done banner says ("✓ Task 2/5: every change is applied").</summary>
    string AllDoneText { get; }

    /// <summary>The completion card's counts: "5 applied · 1 rejected · 3 files".</summary>
    string AllDoneSummary { get; }

    /// <summary>The plan's next task ("Next: 3. Use it"); empty without a plan or once it is done.</summary>
    string AllDoneNextText { get; }

    bool HasAllDoneNext { get; }

    /// <summary>What to try now that the plan task is applied ("Check: run the app…"); empty when it has none.</summary>
    string AllDoneCheckText { get; }

    bool HasAllDoneCheck { get; }

    /// <summary>The Continue button's text ("Continue with Task 3  (Ctrl+Space)"); empty when there is no next task.</summary>
    string AllDoneContinueText { get; }

    /// <summary>The completion card closes the plan's last open task: the whole plan is done.</summary>
    bool IsPlanDone { get; }

    /// <summary>Before/After: the anchor beside the new code, their differences coloured as in a diff tool.</summary>
    bool IsBeforeShown { get; }

    /// <summary>Shows or hides Before/After (B); only for a change whose anchor is the code it replaces or deletes.</summary>
    ICommand ToggleBeforeCommand { get; }

    /// <summary>
    /// Copies the change's new code (C), armed or not: for a change the editor could not place (an anchor found in several
    /// places), pasted by hand and then marked done.
    /// </summary>
    ICommand CopyCodeCommand { get; }

    /// <summary>The shown change has code to copy (the button's visibility; unlike the command, true while a copy runs).</summary>
    bool CanCopyCode { get; }

    /// <summary>What Copy code did ("Copied: paste it where it goes, then Mark Done"), until another change is shown.</summary>
    string? CopyCodeHint { get; }

    /// <summary>Copies the task's whole notes, which Context shows cut at 15 lines.</summary>
    ICommand CopyArchitectureDescriptionCommand { get; }
    bool CanNavigatePrevious { get; }
    bool CanNavigateNext { get; }

    ICommand FocusFirstMutationCommand { get; }
    ICommand ExitFocusModeCommand { get; }
    ICommand LocateAndCopyCommand { get; }
    ICommand DirectApplyCommand { get; }

    /// <summary>Apply &amp; see: a direct apply that then brings the editor forward on the applied code.</summary>
    ICommand DirectApplyAndShowCommand { get; }

    /// <summary>Brings the editor forward on the change a direct apply wrote last (open or closed Inspect alike).</summary>
    ICommand ShowLastAppliedCommand { get; }

    /// <summary>The symbol of the change a direct apply wrote last, or null.</summary>
    string? LastAppliedSymbol { get; }
    ICommand ReArmCommand { get; }
    ICommand ReDirectApplyCommand { get; }
    ICommand SkipMutationCommand { get; }
    ICommand DisarmCommand { get; }
    ICommand MarkDoneCommand { get; }

    /// <summary>Marks the step of the shown Manual change given as parameter (an int from 1), or removes the mark (1-9).</summary>
    ICommand ToggleResumeStepCommand { get; }
    ICommand DiscardCommand { get; }
    ICommand LocateAgainCommand { get; }
    ICommand PeekInEditorCommand { get; }
    ICommand NavigatePreviousCommand { get; }
    ICommand NavigateNextCommand { get; }
    ICommand RetryCommand { get; }

    /// <summary>Quick Ask about the change shown (docs/quick-ask.md).</summary>
    ICommand AskAboutThisCommand { get; }

    void EnterFocusModeFor(IMutationVertexProjection mutation);
    void Unbind();
}
