using System;
using System.Linq;
using WonderBuild.Core.History;

namespace WonderBuild.Core.Plans;

/// <summary>
/// Decision 41, one layer ahead: a pending task starts once every task it needs directly is applied or has generated
/// its changes without being settled, and every task those need is applied, so whatever it gets no diff for is on
/// disk. Nothing starts while a task is generating or the plan holds for new errors. While another task is staged, the
/// run fills a staging session of its own; and only a task that builds on a staged task starts then: an unrelated one
/// waits as before (running unrelated tasks side by side is phase 3). A preferred task (a revision) is not held by that.
/// </summary>
/// <remarks>Chaining lives here, in the setting that picks it and in the predecessor delta: deleting them leaves <see cref="SequentialStartPolicy"/>.</remarks>
public sealed class ChainedStartPolicy : IPlanStartPolicy
{
    public bool MayStart(PlanRecord plan) => !PlanRunState.IsGenerating(plan) && !PlanRunState.HoldsForErrors(plan);

    public PlanStart? Next(PlanRecord plan, Guid? preferred = null)
    {
        ArgumentNullException.ThrowIfNull(plan);
        if (!MayStart(plan)) return null;

        bool anyStaged = PlanRunState.HasStaged(plan);
        var task = plan.Tasks.FirstOrDefault(t => t.Id == preferred && CanStart(plan, t))
                   ?? plan.Tasks.OrderBy(t => t.Order).FirstOrDefault(t => CanStart(plan, t) && (!anyStaged || BuildsOnStaged(plan, t)));
        return task == null ? null : new PlanStart(task, InOwnSession: anyStaged);
    }

    private static bool CanStart(PlanRecord plan, PlannedTask task) =>
        task.Status == PlanTaskStatus.Pending && PlanStartRules.Needs(plan, task).All(need => PlanStartRules.IsApplied(need) || IsOneLayerAhead(plan, need));

    /// <summary>
    /// The need generated its changes and is not settled, and everything it needs is applied (on disk). A stale need is
    /// no base (decision 43): its changes were built on code that changed.
    /// </summary>
    private static bool IsOneLayerAhead(PlanRecord plan, PlannedTask need) =>
        PlanRunState.IsGeneratedNotSettled(need.Status) && !PlanRunState.IsStale(need) && PlanStartRules.Needs(plan, need).All(PlanStartRules.IsApplied);

    private static bool BuildsOnStaged(PlanRecord plan, PlannedTask task) =>
        PlanStartRules.Needs(plan, task).Any(need => PlanRunState.IsGeneratedNotSettled(need.Status));
}
