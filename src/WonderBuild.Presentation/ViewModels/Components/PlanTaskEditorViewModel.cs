using System;
using System.Linq;
using WonderBuild.Core.Attributes;
using WonderBuild.Presentation.Abstractions;
using WonderBuild.Presentation.Common;

namespace WonderBuild.Presentation.ViewModels.Components;

/// <summary>
/// The planned-task editor (docs/plan-feature.md, decision 30): a Spotlight-style modal over the graph with every field
/// of one task (title, prompt, expected files, needs, profile, re-plan note, keep-as-is) and its run actions, with
/// Previous/Next through the plan's tasks. It edits the task's own view model, so edits save as they do anywhere else.
/// </summary>
[GenViewModel]
public sealed partial class PlanTaskEditorViewModel : ViewModelBase
{
    private readonly PlanViewModel _plan;

    internal PlanTaskEditorViewModel(PlanViewModel plan)
    {
        _plan = plan ?? throw new ArgumentNullException(nameof(plan));
    }

    /// <summary>The plan the task belongs to (its profiles, its state).</summary>
    public PlanViewModel Plan => _plan;

    /// <summary>The task being edited; null when the editor is closed.</summary>
    [GenProp(isPrivateSet: true)]
    [AlsoNotify(nameof(IsOpen))]
    [AlsoNotify(nameof(PositionText))]
    private PlanTaskItemViewModel? _task;

    public bool IsOpen => Task != null;

    // The planner's id (t1, t2, …) too: task prompts name other tasks by it, and it stays when tasks move.
    public string PositionText => Task == null ? string.Empty
        : string.IsNullOrWhiteSpace(Task.DraftId) ? $"Task {Task.Number} of {_plan.Tasks.Count}"
        : $"Task {Task.Number} of {_plan.Tasks.Count} · {Task.DraftId.Trim()}";

    public bool CanGoPrevious => Index > 0;
    public bool CanGoNext => Index >= 0 && Index < _plan.Tasks.Count - 1;

    private int Index => Task == null ? -1 : _plan.Tasks.IndexOf(Task);

    /// <summary>Opens the editor on the plan's task <paramref name="node"/>; a node of another plan is ignored.</summary>
    public void Open(IPlanTaskNode node)
    {
        ArgumentNullException.ThrowIfNull(node);
        var task = _plan.Tasks.FirstOrDefault(t => t.Id == node.Id);
        if (task != null) Show(task);
    }

    [GenCommand(nameof(CanGoPrevious), Name = "PreviousCommand")]
    public void Previous()
    {
        if (CanGoPrevious) Show(_plan.Tasks[Index - 1]);
    }

    [GenCommand(nameof(CanGoNext), Name = "NextCommand")]
    public void Next()
    {
        if (CanGoNext) Show(_plan.Tasks[Index + 1]);
    }

    [GenCommand(Name = "CloseCommand")]
    public void Close() => Show(null);

    /// <summary>The plan was reloaded or its tasks changed: a task that is no longer in it closes the editor.</summary>
    internal void Revalidate()
    {
        if (Task != null && !_plan.Tasks.Contains(Task)) Show(null);
        else Refresh();
    }

    private void Show(PlanTaskItemViewModel? task)
    {
        Task = task;
        Refresh();
    }

    // The position as last announced. Every draft edit refreshes the editor, and a view that rebuilds its fields on a
    // position change would lose focus on each keystroke, so the position is announced only when it differs.
    private string _announcedPosition = string.Empty;

    private void Refresh()
    {
        string position = PositionText;
        if (position != _announcedPosition)
        {
            _announcedPosition = position;
            OnPropertyChanged(nameof(PositionText));
        }

        OnPropertyChanged(nameof(CanGoPrevious));
        OnPropertyChanged(nameof(CanGoNext));
        RaiseCommandStates();
    }
}
