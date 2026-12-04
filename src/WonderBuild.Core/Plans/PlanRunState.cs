using System;
using System.Collections.Generic;
using System.Linq;
using WonderBuild.Core.History;

namespace WonderBuild.Core.Plans;

/// <summary>
/// What a plan's task states say about the plan as a whole: whether it still has work, whether something of it is
/// running, and what the user may do next. One place for these rules, read by <see cref="PlanCoordinator"/> (which
/// runs the plan) and by the plan view (which offers the actions), so the two never disagree.
/// </summary>
public static class PlanRunState
{
    /// <summary>A task in one of these states still has to be run, settled or decided by the user.</summary>
    public static bool IsOpen(PlannedTask task) => IsOpen(task.Status);

    public static bool IsOpen(PlanTaskStatus status) =>
        status is PlanTaskStatus.Pending or PlanTaskStatus.Generating or PlanTaskStatus.Staged or PlanTaskStatus.Completed or PlanTaskStatus.Paused or PlanTaskStatus.Failed;

    /// <summary>Only an approved plan with open tasks resumes: drafts wait for approval, corrected plans were replaced.</summary>
    public static bool IsResumable(PlanRecord plan) => plan.State == PlanState.Approved && plan.Tasks.Any(IsOpen);

    /// <summary>A task is generating, or staged and waiting to be settled.</summary>
    public static bool IsBusy(PlanRecord plan) => IsGenerating(plan) || HasStaged(plan);

    /// <summary>A task of the plan is generating (one executor: at most one at a time).</summary>
    public static bool IsGenerating(PlanRecord plan) => plan.Tasks.Any(t => t.Status == PlanTaskStatus.Generating);

    /// <summary>A task of the plan generated its changes and waits to be settled (staged or completed).</summary>
    public static bool HasStaged(PlanRecord plan) => plan.Tasks.Any(t => IsGeneratedNotSettled(t.Status));

    /// <summary>An applied task left new errors, so the plan waits before its next task.</summary>
    public static bool HoldsForErrors(PlanRecord plan) => plan.Tasks.Any(t => t.HoldsForErrors);

    /// <summary>The next task may start one after another: nothing is running or staged, and no task holds the plan for new errors.</summary>
    public static bool MayStartNextTask(PlanRecord plan) => !IsBusy(plan) && !HoldsForErrors(plan);

    /// <summary>
    /// A pending task that can still run, and nothing running: the plan sits idle (a typed prompt held its task back, or
    /// it waits on errors). Pending tasks that all wait on a task the user has to act on first leave nothing to continue.
    /// </summary>
    public static bool IsIdleWithWork(PlanRecord plan) => HasPendingNotWaitingOnUser(plan) && !IsBusy(plan);

    /// <summary>
    /// A pending task needs, directly or through other tasks, none that waits for the user: failed or stopped (Retry),
    /// paused (Regenerate or Drop), rejected or dropped. Only the user's action on that task lets it start.
    /// </summary>
    private static bool HasPendingNotWaitingOnUser(PlanRecord plan)
    {
        var waiting = TasksUsing(plan, plan.Tasks.Where(t => WaitsForUser(t.Status)).Select(t => t.Id)).Select(t => t.Id).ToHashSet();
        return plan.Tasks.Any(t => t.Status == PlanTaskStatus.Pending && !waiting.Contains(t.Id));
    }

    private static bool WaitsForUser(PlanTaskStatus status) =>
        status is PlanTaskStatus.Failed or PlanTaskStatus.Cancelled or PlanTaskStatus.Paused or PlanTaskStatus.Rejected or PlanTaskStatus.Dropped;

    /// <summary>
    /// Continue is offered for an approved plan with work left: one that is not the running plan (after a restart,
    /// opened from history), or the running one when it sits idle with pending tasks and is not waiting for the error
    /// check of a task it just applied (<paramref name="checkingForErrors"/>).
    /// </summary>
    public static bool CanContinue(PlanRecord plan, bool isActivePlan, bool checkingForErrors = false) =>
        plan.State == PlanState.Approved && (isActivePlan ? IsIdleWithWork(plan) && !checkingForErrors : IsResumable(plan));

    /// <summary>
    /// A rejected task can be reopened while its plan is approved and nothing else is generating or staged: its run
    /// takes the one staging area back. A task that needs it is still paused or pending (a dependent never runs on a
    /// rejected task); one regenerated without it no longer needs it, and its changes are checked when applied.
    /// </summary>
    public static bool CanReopen(PlanRecord plan, PlannedTask task) =>
        plan.State == PlanState.Approved && task.Status == PlanTaskStatus.Rejected && task.TaskRecordId != null && !IsBusy(plan);

    /// <summary>
    /// The task generated its change set but it is not settled, so some of its changes may not be on disk yet
    /// (decision 41). Completed is Staged with its change set declared final (decision 42); a stale task stays Staged (decision 43).
    /// </summary>
    public static bool IsGeneratedNotSettled(PlanTaskStatus status) => status is PlanTaskStatus.Staged or PlanTaskStatus.Completed;

    /// <summary>A task with live work: generating, or generated and not settled.</summary>
    public static bool HasLiveWork(PlanTaskStatus status) => status == PlanTaskStatus.Generating || IsGeneratedNotSettled(status);

    /// <summary>Replaced by a revision or discarded as a draft: read-only, never approved, resumed or revised again.</summary>
    public static bool IsRetired(PlanState state) => state is PlanState.Corrected or PlanState.Discarded;

    /// <summary>
    /// Decision 48: why a tab of the plan may not be deleted now; null when it may. The plan's own tab
    /// (<paramref name="run"/> null) waits for every task with live work; a task's tab only for the task whose current run it is.
    /// </summary>
    public static string? TabDeleteBlockedReason(PlanRecord plan, Guid? run)
    {
        if (plan.State != PlanState.Approved) return null;
        var live = plan.Tasks
            .Where(t => HasLiveWork(t.Status) && (run == null || t.TaskRecordId == run))
            .OrderBy(t => t.Order)
            .FirstOrDefault();
        if (live == null) return null;

        string tab = run == null ? "the plan's tab" : "this task's tab";
        string why = live.Status == PlanTaskStatus.Generating
            ? "is generating; stop it first"
            : "has changes not settled; apply, reject or stop it first";
        return $"Cannot delete {tab}: task {Number(plan, live)} {why}.";
    }

    /// <summary>
    /// Decision 43: generated, not settled, and a task it needs changed after it used it. It may still be applied, but no
    /// task builds on it until it is regenerated or applied.
    /// </summary>
    public static bool IsStale(PlannedTask task) => task.StaleReason != null && IsGeneratedNotSettled(task.Status);

    /// <summary>
    /// The tasks <paramref name="task"/> needs directly whose changes may not be on disk yet, in plan order: their
    /// changes go into its prompt. Tasks further up are settled before it starts (decision 41), so they never count.
    /// </summary>
    public static IReadOnlyList<PlannedTask> NeedsNotOnDisk(PlanRecord plan, PlannedTask task)
    {
        var needs = task.DependsOn ?? Array.Empty<Guid>();
        return plan.Tasks
            .Where(t => t.Id != task.Id && needs.Contains(t.Id) && IsGeneratedNotSettled(t.Status))
            .OrderBy(t => t.Order)
            .ToList();
    }

    /// <summary>
    /// Decision 37: the tasks <paramref name="task"/> needs directly that are not applied yet, in plan order. While there
    /// is one, the task's changes may not be applied: its anchors match the code after those tasks' changes. A need that
    /// will never be applied (rejected, dropped) or is no longer in the plan does not block.
    /// </summary>
    public static IReadOnlyList<PlannedTask> NeedsNotApplied(PlanRecord plan, PlannedTask task)
    {
        var needs = task.DependsOn ?? Array.Empty<Guid>();
        return plan.Tasks
            .Where(t => t.Id != task.Id && needs.Contains(t.Id) && t.Status is not (PlanTaskStatus.Applied or PlanTaskStatus.Rejected or PlanTaskStatus.Dropped))
            .OrderBy(t => t.Order)
            .ToList();
    }

    /// <summary>Why <paramref name="task"/>'s changes may not be applied now ("Apply task 2 first ..."); null when they may.</summary>
    public static string? ApplyBlockedReason(PlanRecord plan, PlannedTask task)
    {
        var first = NeedsNotApplied(plan, task);
        if (first.Count == 0) return null;

        var numbers = first.Select(t => $"{Number(plan, t)}").ToList();
        string which = numbers.Count == 1 ? $"task {numbers[0]}" : $"tasks {string.Join(", ", numbers.Take(numbers.Count - 1))} and {numbers[^1]}";
        return $"Apply {which} first: this task's changes are written against {(numbers.Count == 1 ? "its" : "their")} changes.";
    }

    /// <summary>The task's number as the plan shows it (1-based, in plan order).</summary>
    public static int Number(PlanRecord plan, PlannedTask task) =>
        plan.Tasks.OrderBy(t => t.Order).Select((t, i) => (t.Id, i)).First(x => x.Id == task.Id).i + 1;

    /// <summary>The tasks that need any of <paramref name="taskIds"/>, directly or through other tasks' <c>needs</c> (decisions 35, 45).</summary>
    public static IReadOnlyList<PlannedTask> TasksUsing(PlanRecord plan, IEnumerable<Guid> taskIds)
    {
        var reached = new HashSet<Guid>(taskIds);
        var dependents = new List<PlannedTask>();
        for (bool grew = true; grew;)
        {
            grew = false;
            foreach (var task in plan.Tasks)
            {
                if (reached.Contains(task.Id) || !(task.DependsOn ?? Array.Empty<Guid>()).Any(reached.Contains)) continue;
                reached.Add(task.Id);
                dependents.Add(task);
                grew = true;
            }
        }

        return dependents;
    }

    /// <summary>Cancel plan is offered while an approved plan still has open tasks.</summary>
    public static bool CanCancel(PlanRecord plan) => IsResumable(plan);

    /// <summary>A re-plan is allowed for a draft, and for an approved plan with nothing running or staged; never for a corrected or discarded one.</summary>
    public static bool CanRevise(PlanRecord plan) => !IsRetired(plan.State) && !IsBusy(plan);
}
