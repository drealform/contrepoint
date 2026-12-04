using System;
using System.Collections.Generic;
using System.Linq;
using WonderBuild.Core.History;

namespace WonderBuild.Core.Plans;

/// <summary>The task a plan starts now, and whether its run fills a new staging session of its own.</summary>
public sealed record PlanStart(PlannedTask Task, bool InOwnSession);

/// <summary>
/// When a plan's next task may start (docs/plan-feature.md, step 2.4). Pure: it reads only the plan. The coordinator
/// asks it before every start and after every run, so a change of policy takes effect at the next start.
/// </summary>
public interface IPlanStartPolicy
{
    /// <summary>Whether any task may start now (nothing in the way: a generating task, an error hold, ...).</summary>
    bool MayStart(PlanRecord plan);

    /// <summary>
    /// The task to start now, or null. <paramref name="preferred"/> goes first when it may start (a staged task's change
    /// set revised by the user).
    /// </summary>
    PlanStart? Next(PlanRecord plan, Guid? preferred = null);
}

/// <summary>
/// One task after another: a task starts when nothing of the plan is generating or staged, no task holds the plan for
/// new errors, and every task it needs is applied. Its run always uses the selected staging session.
/// </summary>
public sealed class SequentialStartPolicy : IPlanStartPolicy
{
    public bool MayStart(PlanRecord plan) => PlanRunState.MayStartNextTask(plan);

    public PlanStart? Next(PlanRecord plan, Guid? preferred = null)
    {
        ArgumentNullException.ThrowIfNull(plan);
        if (!MayStart(plan)) return null;

        var task = plan.Tasks.FirstOrDefault(t => t.Id == preferred && CanStart(plan, t))
                   ?? plan.Tasks.OrderBy(t => t.Order).FirstOrDefault(t => CanStart(plan, t));
        return task == null ? null : new PlanStart(task, InOwnSession: false);
    }

    private static bool CanStart(PlanRecord plan, PlannedTask task) =>
        task.Status == PlanTaskStatus.Pending && PlanStartRules.Needs(plan, task).All(PlanStartRules.IsApplied);
}

/// <summary>Rules both policies read.</summary>
public static class PlanStartRules
{
    /// <summary>The tasks <paramref name="task"/> needs that are in the plan (a need no longer in it never blocks).</summary>
    public static IEnumerable<PlannedTask> Needs(PlanRecord plan, PlannedTask task) =>
        (task.DependsOn ?? Array.Empty<Guid>()).Select(d => plan.Tasks.FirstOrDefault(t => t.Id == d)).OfType<PlannedTask>();

    public static bool IsApplied(PlannedTask task) => task.Status == PlanTaskStatus.Applied;
}
