// ================= MANUAL CHANGE =================
using System.Windows.Input;
using WonderBuild.Core.Attributes;
using WonderBuild.Core.Models;
using WonderBuild.Presentation.Common;

namespace WonderBuild.Presentation.Staging.ViewModels.Graph;

public sealed partial class MutationVertex
{
    private ManualStepsViewModel? _steps;

    /// <summary>Work the user does by hand: it shows <see cref="Steps"/> instead of code and is never armed or applied.</summary>
    public bool IsManual => Action.IsManual();

    /// <summary>What the change is grouped under: its file, or Manual.</summary>
    public ChangeLane Lane => ChangeLane.Of(Action, FilePath);

    /// <summary>The steps of a Manual change; null for any other.</summary>
    public ManualStepsViewModel? Steps => IsManual ? _steps ??= CreateSteps() : null;

    /// <summary>The card has code to show; a Manual change shows its steps instead.</summary>
    public bool ShowsCode => HasDisplayCode && !IsManual;

    public bool ShowsArmAndApply => !CanRetry && !IsManual;

    /// <summary>Arm &amp; Locate is the card's main button (not armed yet, and not done by hand).</summary>
    public bool ShowsArm => !IsArmed && !IsManual;

    public string MarkDoneToolTip => IsManual ? MutationHints.MarkDoneByHand : MutationHints.MarkDone;

    public string NextChipToolTip => IsManual
        ? "The next change: do it by hand, then mark it done"
        : "The next change to apply: Arm next (Ctrl+Shift+Space) arms it";

    /// <summary>Copies the steps of a Manual change, for the commands and names in them.</summary>
    public ICommand? CopyStepsCommand { get; set; }

    /// <summary>The 1-based step the user marked to continue from; null when none is.</summary>
    [GenProp]
    private int? _resumeStep;

    /// <summary>
    /// Marks the step given as its parameter, or removes the mark from it. Set by the builder, since the task is saved
    /// with it; the steps' own commands go through it.
    /// </summary>
    public ICommand? ToggleResumeStepCommand { get; set; }

    /// <summary>Which Manual change this one needs is still to be done; null when none is. A hint: nothing is locked.</summary>
    [GenProp]
    [AlsoNotify(nameof(ApplyHint))]
    [AlsoNotify(nameof(HasApplyHint))]
    private string? _manualNeedHint;

    /// <summary>Marks <paramref name="step"/>, or removes the mark when it is there. False when there is no such open step.</summary>
    public bool ToggleResumeStep(int step)
    {
        if (!CanToggleResumeStep(step)) return false;
        ResumeStep = ResumeStep == step ? null : step;
        return true;
    }

    public bool CanToggleResumeStep(int step) =>
        !IsReadOnly && !IsApplied && Steps is { } steps && step >= 1 && step <= steps.Lines.Count;

    partial void OnResumeStepChanged(int? value) => RefreshSteps();

    private ManualStepsViewModel CreateSteps()
    {
        var steps = new ManualStepsViewModel(step => ToggleResumeStepCommand?.Execute(step));
        steps.Show(ReplacementCode, ShownResumeStep);
        return steps;
    }

    private void RefreshSteps() => _steps?.Show(ReplacementCode, ShownResumeStep);

    // Once the change is done there is nothing to continue; the mark is kept for when it is brought back.
    private int? ShownResumeStep => IsApplied ? null : ResumeStep;

    /// <summary>The status badge's hover text where a Manual change differs from one with code; null where it does not.</summary>
    private string? ManualStatusToolTip => !IsManual ? null : State switch
    {
        MutationState.Applied => "Done: you did this change by hand; the tool did not check it.",
        MutationState.Pending when IsLoaded => "Ready: follow the steps, then mark it done (M).",
        MutationState.Pending when IsSynthesizing => "Synthesizing: the model is writing the steps of this change.",
        MutationState.Pending => "Pending: the steps of this change are not written yet (Load Mutation).",
        _ => null
    };
}
