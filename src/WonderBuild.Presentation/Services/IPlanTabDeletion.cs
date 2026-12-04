using System;
using System.Threading;
using System.Threading.Tasks;

namespace WonderBuild.Presentation.Services;

/// <summary>
/// What deleting a task tab means for its plan (docs/plan-feature.md, decision 48), asked by the task strip. Implemented
/// by <see cref="PlanCoordinator"/>, which holds the live copy of the running plan.
/// INVARIANT: a plan is deleted only with its Plan tab, its session or Delete all tasks; otherwise it is kept with its state.
/// </summary>
public interface IPlanTabDeletion
{
    /// <summary>
    /// Why the tab may not be deleted now (a task has live work); null when it may. <paramref name="run"/> is the task
    /// tab's run, or null for the plan's own tab.
    /// </summary>
    Task<string?> DeleteBlockedReasonAsync(Guid planId, Guid? run, CancellationToken ct = default);

    /// <summary>
    /// The plan's own tab is being deleted: the plan is deleted first (its task runs stay in history as ordinary tasks).
    /// Re-checked under the plan's gate, since a task may have started meanwhile: returns why it was refused, or null.
    /// </summary>
    Task<string?> DeletePlanWithTabAsync(Guid planId, CancellationToken ct = default);

    /// <summary>
    /// A task tab of the plan is being deleted: the planned task first stops pointing at that run. Re-checked under the
    /// plan's gate like <see cref="DeletePlanWithTabAsync"/>: returns why it was refused, or null.
    /// </summary>
    Task<string?> DetachTaskTabAsync(Guid planId, Guid run, CancellationToken ct = default);

    /// <summary>
    /// Delete all tasks is deleting the session's tasks: its plans go first (a view showing one closes, the coordinator
    /// forgets it), refused like <see cref="DeletePlanWithTabAsync"/> while any of them has a task with live work.
    /// Returns why it was refused, or null.
    /// </summary>
    Task<string?> DeleteSessionPlansAsync(Guid sessionId, CancellationToken ct = default);
}
