using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Windows.Input;
using WonderBuild.Core.Attributes;
using WonderBuild.Presentation.Abstractions;

namespace WonderBuild.Presentation.Staging.ViewModels.Graph;

/// <summary>
/// The root of a plan in the staging graph (docs/plan-feature.md, step 1.9): goal, difficulty, approach and the plan's
/// actions. <see cref="Plan"/> is the plan view model; the shells' templates bind its members directly.
/// </summary>
public sealed class PlanGoalVertex : StagingVertexBase, IArchImpactCard
{
    private readonly ArchImpactLineState _impact = new();

    public PlanGoalVertex(IPlanGraphSource plan)
    {
        Plan = plan ?? throw new ArgumentNullException(nameof(plan));
    }

    public override string DisplayTitle => "Plan";

    public IPlanGraphSource Plan { get; }

    /// <summary>
    /// One line naming the parts of the map the plan's tasks touch ("Touches ▣ Core (3 tasks) · ▣ Ui (1 task) · 1
    /// hint"); null while the Architecture DAG is off or nothing maps, so the card looks as before.
    /// </summary>
    public string? ArchImpactText => _impact.Text;

    public bool HasArchImpact => !string.IsNullOrEmpty(ArchImpactText);

    /// <summary>
    /// The impact line as chips, one per named subsystem ("▣ Core (3)"): hovering one dims the tasks that do not touch
    /// it, clicking opens the map on it. <see cref="ArchImpactTail"/> is the rest of the line ("+1 more · 1 hint").
    /// </summary>
    public IReadOnlyList<ArchImpactChipViewModel> ArchImpactChips => _impact.Chips;

    public string? ArchImpactTail => _impact.Tail;

    public bool HasArchImpactTail => !string.IsNullOrEmpty(ArchImpactTail);

    public void SetArchImpact(string? text, IReadOnlyList<ArchImpactChipViewModel>? chips = null, string? tail = null)
    {
        if (!_impact.Set(text, chips, tail)) return;
        foreach (string name in ArchImpactLineState.PropertyNames) OnPropertyChanged(name);
    }
}

/// <summary>
/// One planned task in the staging graph. <see cref="Task"/> is the task's view model (bound by the templates). The
/// task's change set hangs under this node: the running task's live one, or a settled task's saved one, read-only,
/// shown when expanded.
/// </summary>
[GenViewModel]
public sealed partial class PlanTaskVertex : StagingVertexBase, IArchDimmable
{
    public PlanTaskVertex(IPlanTaskNode task)
    {
        Task = task ?? throw new ArgumentNullException(nameof(task));
        Task.PropertyChanged += OnTaskPropertyChanged;
    }

    public IPlanTaskNode Task { get; }

    public override string DisplayTitle => $"{Task.Number}. {Task.Title}";

    /// <summary>What to try once the task is applied; raised when it is edited, so a card built from it is redrawn.</summary>
    public string? Check => Task.Check;

    /// <summary>Whether the task's change set is shown under it.</summary>
    [GenProp]
    [AlsoNotify(nameof(ToggleChangesText))]
    private bool _isExpanded;

    /// <summary>There is a change set to show: the live one of the running task, or a settled run's saved one.</summary>
    public bool HasChanges => Task.IsActive || Task.HasSettledRun;

    public string ToggleChangesText => IsExpanded ? "Hide changes" : "Show changes";

    /// <summary>
    /// The task's change set whether or not it is shown under the node: the running task's live one, or a settled run's
    /// saved one once loaded. The Linear Codex counts it always; both views show it only while expanded.
    /// </summary>
    public StagingGraph? ChangeSet { get; set; }

    public ICommand? ToggleChangesCommand { get; set; }

    /// <summary>Opens the task's editor (every field, its needs and its actions).</summary>
    public ICommand? OpenCommand { get; set; }

    /// <summary>
    /// The card is pointed at (<c>true</c>) or no longer (<c>false</c>): its implied and folded needs show while it is
    /// (<see cref="StagingEdge.IsHoverOnlyNeed"/>). Shells that track the hover themselves draw them without it.
    /// </summary>
    public ICommand? HoverCommand { get; set; }

    /// <summary>How many need lines into this card are folded into its "depends on N more" chip; set when the plan graph is built.</summary>
    public int FoldedNeedCount { get; set; }

    public bool HasFoldedNeeds => FoldedNeedCount > 0;

    /// <summary>The chip's text, "depends on 4 more"; null when nothing is folded.</summary>
    public string? FoldedNeedsText => WonderBuild.Presentation.Staging.Services.NeedLines.FoldedText(FoldedNeedCount);

    public string? FoldedNeedsToolTip => WonderBuild.Presentation.Staging.Services.NeedLines.FoldedToolTip(FoldedNeedCount);

    /// <summary>Clickable <c>▣ Subsystem ▸ Step</c> chips populated only when Architecture DAG is enabled.</summary>
    public ObservableCollection<ArchContextChipViewModel> ArchContextChips { get; } = new();
    public bool HasArchContextChips => ArchContextChips.Count > 0;

    /// <summary>
    /// Left stripe in the subsystem colour of the first ▣ chip; null (no stripe, the card looks as before) while the
    /// Architecture DAG is off or nothing is mapped, since the chips are empty then.
    /// </summary>
    public string? ArchStripeColor => ArchContextChips.Count > 0 ? ArchContextChips[0].AccentColor : null;
    public bool HasArchStripe => ArchStripeColor != null;

    /// <summary>The plan-time architecture hint (outside the pinned scope, or both sides of an avoid rule; shown muted); null when none or the feature is off.</summary>
    public string? ArchCheckText { get; private set; }

    public bool HasArchCheck => !string.IsNullOrEmpty(ArchCheckText);

    private bool _isArchDimmed;

    /// <summary>
    /// True while a subsystem chip of the plan's impact line is hovered and this task does not touch that subsystem: the
    /// card fades so the tasks that do stand out. A view-only state, never saved.
    /// </summary>
    public bool IsArchDimmed
    {
        get => _isArchDimmed;
        set
        {
            if (_isArchDimmed == value) return;
            _isArchDimmed = value;
            OnPropertyChanged(nameof(IsArchDimmed));
        }
    }

    /// <summary>
    /// The invariant notes of the parts of the map this task touches, shortened for the card: "Keeps · Core: stays
    /// UI-free", or "Keeps (3) · Core: stays UI-free" when there are more (the count leads, so trimming the line never
    /// hides it); <see cref="ArchInvariantsToolTip"/> lists them all. Null when none or the feature is off.
    /// </summary>
    public string? ArchInvariantsText { get; private set; }

    public string? ArchInvariantsToolTip { get; private set; }

    public bool HasArchInvariants => !string.IsNullOrEmpty(ArchInvariantsText);

    public void SetArchInvariants(IReadOnlyList<string>? invariants)
    {
        string? text = invariants is { Count: > 0 }
            ? $"Keeps{(invariants.Count > 1 ? $" ({invariants.Count})" : string.Empty)} · {invariants[0]}"
            : null;
        string? tip = invariants is { Count: > 0 } ? string.Join(Environment.NewLine, invariants) : null;
        if (string.Equals(ArchInvariantsText, text, StringComparison.Ordinal) && string.Equals(ArchInvariantsToolTip, tip, StringComparison.Ordinal)) return;
        ArchInvariantsText = text;
        ArchInvariantsToolTip = tip;
        OnPropertyChanged(nameof(ArchInvariantsText));
        OnPropertyChanged(nameof(ArchInvariantsToolTip));
        OnPropertyChanged(nameof(HasArchInvariants));
    }

    public void SetArchCheck(string? text)
    {
        if (string.Equals(ArchCheckText, text, StringComparison.Ordinal)) return;
        ArchCheckText = text;
        OnPropertyChanged(nameof(ArchCheckText));
        OnPropertyChanged(nameof(HasArchCheck));
    }

    public void SetArchContextChips(IEnumerable<ArchContextChipViewModel> chips)
    {
        ArchContextChips.Clear();
        if (chips != null)
        {
            foreach (var chip in chips)
            {
                ArchContextChips.Add(chip);
            }
        }
        OnPropertyChanged(nameof(HasArchContextChips));
        OnPropertyChanged(nameof(ArchStripeColor));
        OnPropertyChanged(nameof(HasArchStripe));
    }

    /// <summary>Stops following the task's changes when the graph is rebuilt.</summary>
    public void Unbind() => Task.PropertyChanged -= OnTaskPropertyChanged;

    private void OnTaskPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(IPlanTaskNode.Title) or nameof(IPlanTaskNode.Number)) OnPropertyChanged(nameof(DisplayTitle));
        if (e.PropertyName is nameof(IPlanTaskNode.IsActive) or nameof(IPlanTaskNode.HasSettledRun)) OnPropertyChanged(nameof(HasChanges));
        if (e.PropertyName == nameof(IPlanTaskNode.Check)) OnPropertyChanged(nameof(Check));
    }
}
