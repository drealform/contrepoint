using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using WonderBuild.Core.History;
using WonderBuild.Core.Models;
using WonderBuild.Core.Orchestration.Tasks;
using WonderBuild.Core.Plans;

namespace WonderBuild.Presentation.Services;

/// <summary>Plan-level changes: warnings, view preferences, retiring, discarding, deleting tabs, starting and resuming.</summary>
public sealed partial class PlanCoordinator
{
    // --- Starting and resuming ---

    /// <summary>
    /// Whether <paramref name="plan"/> may become the active plan: it is not corrected or discarded, and no other plan still has
    /// work (one plan runs at a time in phase 1; replacing a running plan would strand its generating task).
    /// </summary>
    public bool CanStart(PlanRecord plan)
    {
        ArgumentNullException.ThrowIfNull(plan);
        var active = ActivePlan;
        return !PlanRunState.IsRetired(plan.State) && (active == null || active.Id == plan.Id || !PlanRunState.IsResumable(active));
    }

    /// <summary>
    /// Adds a warning to the planned task whose run is <paramref name="taskRecordId"/> (e.g. new errors found after its
    /// changes were applied, possibly after the plan moved on). The plan is saved; the active plan also raises
    /// <see cref="PlanChanged"/>.
    /// </summary>
    public Task AddTaskWarningAsync(Guid planId, Guid taskRecordId, string warning, CancellationToken ct = default) =>
        WithGateAsync(async () =>
        {
            bool isActive = ActivePlan?.Id == planId;
            var plan = isActive ? ActivePlan : await _plans.GetPlanAsync(planId, ct);
            if (plan == null || plan.Tasks.FirstOrDefault(t => t.TaskRecordId == taskRecordId) is not { } task) return;

            var updated = Replace(plan, task with { Warnings = WithWarning(task, warning) });
            if (isActive) await SaveAsync(updated);
            else await _plans.SavePlanAsync(updated with { UpdatedAtUtc = DateTime.UtcNow }, ct);
        });

    /// <summary>
    /// Stores the graph direction the user picked on a saved plan (any state; a draft carries it in its own saves). Only
    /// that field is changed on the plan as saved now, under the gate, so task states saved meanwhile are kept. It is
    /// a view preference: the change is not announced through <see cref="PlanChanged"/>, and the active plan's live
    /// copy takes it so its later saves keep it.
    /// </summary>
    public Task SetGraphLayoutOrientationAsync(Guid planId, string? orientation, CancellationToken ct = default) =>
        WithGateAsync(async () =>
        {
            bool isActive = ActivePlan?.Id == planId;
            var plan = isActive ? ActivePlan : await _plans.GetPlanAsync(planId, ct);
            if (plan == null || plan.GraphLayoutOrientation == orientation) return;

            var updated = plan with { GraphLayoutOrientation = orientation };
            await _plans.SavePlanAsync(updated, ct);
            if (isActive) ActivePlan = updated;
        });

    /// <summary>
    /// Stores the change the user bookmarked on a saved plan (null clears it), the way
    /// <see cref="SetGraphLayoutOrientationAsync"/> stores the graph direction: only that field, under the gate, not announced.
    /// </summary>
    public Task SetBookmarkedChangeAsync(Guid planId, PlanChangeBookmark? bookmark, CancellationToken ct = default) =>
        WithGateAsync(async () =>
        {
            bool isActive = ActivePlan?.Id == planId;
            var plan = isActive ? ActivePlan : await _plans.GetPlanAsync(planId, ct);
            if (plan == null || plan.BookmarkedChange == bookmark) return;

            var updated = plan with { BookmarkedChange = bookmark };
            await _plans.SavePlanAsync(updated, ct);
            if (isActive) ActivePlan = updated;
        });

    /// <summary>
    /// Toggles Craftsman's Stub on a pending task of an approved plan before it starts generating, under the gate so
    /// concurrent task starts either see the updated flag or reject the toggle once the task leaves Pending.
    /// </summary>
    public Task SetTaskUseCraftStubAsync(Guid planId, Guid taskId, bool useCraftStub, CancellationToken ct = default) =>
        WithGateAsync(async () =>
        {
            bool isActive = ActivePlan?.Id == planId;
            var plan = isActive ? ActivePlan : await _plans.GetPlanAsync(planId, ct);
            if (plan == null || plan.State != PlanState.Approved) return;
            if (Find(plan, taskId) is not { Status: PlanTaskStatus.Pending } task || task.UseCraftStub == useCraftStub) return;

            var updated = Replace(plan, task with { UseCraftStub = useCraftStub });
            await _plans.SavePlanAsync(updated, ct);
            if (isActive) ActivePlan = updated;
        });

    /// <summary>
    /// Marks <paramref name="plan"/> Corrected (a revision replaced it); if it was the active plan, it stops running. The
    /// live sessions of its runs are no longer needed.
    /// </summary>
    public Task RetireAsync(PlanRecord plan, CancellationToken ct = default) => RetireAsync(plan, replacement: null, ct);

    /// <summary>
    /// As <see cref="RetireAsync(PlanRecord, CancellationToken)"/>, saving <paramref name="replacement"/> (the revision
    /// that replaces the plan) in the same write: both or neither, so a failure cannot leave the old plan runnable
    /// beside its revision.
    /// </summary>
    public async Task RetireAsync(PlanRecord plan, PlanRecord? replacement, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(plan);
        var runs = await WithGateAsync(async () =>
        {
            // The active plan's own copy: task states saved since the caller read its copy are kept.
            var current = ActivePlan?.Id == plan.Id ? ActivePlan : plan;
            var retired = current with { State = PlanState.Corrected, UpdatedAtUtc = DateTime.UtcNow };
            if (replacement != null) await _plans.SavePlansAsync(new[] { replacement, retired }, ct);
            else await _plans.SavePlanAsync(retired, ct);

            if (ActivePlan?.Id == plan.Id)
            {
                ActivePlan = null;
                _held = null; // a retired plan no longer waits for anything
            }

            _unannounced.Enqueue(retired); // its tab in the task strip stops showing it as a finished plan
            return Runs(current.Tasks);
        });
        RemoveSessions(runs);
    }

    /// <summary>
    /// The user discards a draft: it stays in history as Discarded, read-only, never approved or resumed. The draft check
    /// reads the stored plan under the gate, as <see cref="StartAsync"/> does: the plan may have been approved after the
    /// caller read its copy. The caller's copy is saved: it carries the user's last edits.
    /// </summary>
    public Task DiscardDraftAsync(PlanRecord draft, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(draft);

        return WithGateAsync(async () =>
        {
            var stored = await _plans.GetPlanAsync(draft.Id, ct) ?? draft;
            if (stored.State != PlanState.Draft || ActivePlan?.Id == draft.Id)
            {
                throw new InvalidOperationException($"Plan {draft.Id} is {stored.State}; only a draft can be discarded.");
            }

            var discarded = draft with { State = PlanState.Discarded, UpdatedAtUtc = DateTime.UtcNow };
            await _plans.SavePlanAsync(discarded, ct);
            _unannounced.Enqueue(discarded); // its Plan tab shows it discarded
        });
    }

    // --- Deleting a plan's tabs (decision 48) ---

    /// <summary>Raised after a plan was deleted with its Plan tab: a view showing it closes, so nothing saves it back.</summary>
    public event Action<Guid>? PlanDeleted;

    public async Task<string?> DeleteBlockedReasonAsync(Guid planId, Guid? run, CancellationToken ct = default)
    {
        var plan = await WithGateAsync(async () => ActivePlan?.Id == planId ? ActivePlan : await _plans.GetPlanAsync(planId, ct));
        return plan == null ? null : PlanRunState.TabDeleteBlockedReason(plan, run);
    }

    /// <summary>
    /// The plan's own tab is being deleted: the plan goes first, its task runs stay in history as ordinary tasks. It stops
    /// being the active plan, and the live sessions of its runs are no longer needed. Refused (nothing changed) when a
    /// task has live work by now: the check that ran before the confirmation may be stale.
    /// </summary>
    public async Task<string?> DeletePlanWithTabAsync(Guid planId, CancellationToken ct = default)
    {
        var (refused, runs) = await WithGateAsync(async () =>
        {
            var plan = ActivePlan?.Id == planId ? ActivePlan : await _plans.GetPlanAsync(planId, ct);
            if (plan != null && PlanRunState.TabDeleteBlockedReason(plan, null) is { } reason) return (reason, Array.Empty<Guid>());
            await ForgetAndDeleteAsync(planId, ct);
            return ((string?)null, plan == null ? Array.Empty<Guid>() : Runs(plan.Tasks));
        });
        if (refused != null) return refused;

        RemoveSessions(runs);
        PlanDeleted?.Invoke(planId);
        return null;
    }

    /// <summary>
    /// Delete all tasks: the session's plans go first, so none is written back by a view or by the active plan's next save.
    /// Refused (nothing changed) while any of them has a task with live work.
    /// </summary>
    public async Task<string?> DeleteSessionPlansAsync(Guid sessionId, CancellationToken ct = default)
    {
        var (refused, deleted) = await WithGateAsync(async () =>
        {
            var plans = (await _plans.ListPlansAsync(sessionId, ct))
                .Select(p => ActivePlan?.Id == p.Id ? ActivePlan : p)
                .ToList();
            foreach (var plan in plans)
            {
                if (PlanRunState.TabDeleteBlockedReason(plan, null) is { } reason) return (reason, new List<PlanRecord>());
            }

            foreach (var plan in plans) await ForgetAndDeleteAsync(plan.Id, ct);
            return ((string?)null, plans);
        });
        if (refused != null) return refused;

        foreach (var plan in deleted)
        {
            RemoveSessions(Runs(plan.Tasks));
            PlanDeleted?.Invoke(plan.Id);
        }

        return null;
    }

    // Under the gate: the plan stops being the active plan, its error-check holds go, and its record is deleted.
    private async Task ForgetAndDeleteAsync(Guid planId, CancellationToken ct)
    {
        if (ActivePlan?.Id == planId) ActivePlan = null;
        foreach (var check in _checkingForErrors.Where(c => c.Value == planId).ToList()) _checkingForErrors.TryRemove(check.Key, out _);
        await _plans.DeletePlanAsync(planId, ct);
    }

    /// <summary>
    /// A task's tab is being deleted: the planned task whose current run it is keeps its status and stops pointing at it.
    /// Refused (nothing changed) when that task has live work by now.
    /// </summary>
    public async Task<string?> DetachTaskTabAsync(Guid planId, Guid run, CancellationToken ct = default)
    {
        var refused = await WithGateAsync(async () =>
        {
            bool isActive = ActivePlan?.Id == planId;
            var plan = isActive ? ActivePlan : await _plans.GetPlanAsync(planId, ct);
            if (plan == null) return null;
            if (PlanRunState.TabDeleteBlockedReason(plan, run) is { } reason) return reason;
            if (plan.Tasks.FirstOrDefault(t => t.TaskRecordId == run) is not { } task) return null;

            var updated = Replace(plan, task with { TaskRecordId = null });
            if (isActive)
            {
                await SaveAsync(updated);
                return null;
            }

            var saved = updated with { UpdatedAtUtc = DateTime.UtcNow };
            await _plans.SavePlanAsync(saved, ct);
            _unannounced.Enqueue(saved); // a view showing it drops the run
            return (string?)null;
        });
        if (refused == null) _sessions.Remove(run);
        return refused;
    }

    /// <summary>
    /// Approves the draft <paramref name="plan"/>, makes it the active plan and runs its first task. Only a draft starts:
    /// an approved plan goes on with <see cref="ResumeAsync"/>, which keeps its task states.
    /// </summary>
    public async Task StartAsync(PlanRecord plan)
    {
        ArgumentNullException.ThrowIfNull(plan);

        // The check and the approval share the gate, and the check reads the stored plan: a revision may have retired
        // it, or another plan been approved, after the caller read its copy.
        await WithGateAsync(async () =>
        {
            var stored = await _plans.GetPlanAsync(plan.Id) ?? plan;
            if (stored.State != PlanState.Draft && !PlanRunState.IsRetired(stored.State))
            {
                throw new InvalidOperationException($"Plan {plan.Id} is {stored.State}; only a draft can be approved.");
            }

            if (!CanStart(stored))
            {
                throw new InvalidOperationException(PlanRunState.IsRetired(stored.State)
                    ? $"Plan {plan.Id} is {stored.State} and cannot run."
                    : $"Plan {ActivePlan?.Id} still has work; finish or cancel it before starting another plan.");
            }

            await SaveAsync(plan with { State = PlanState.Approved });
        });
        await RunNextAsync();
    }

    /// <summary>
    /// The plan to show when its session becomes active: the newest that still has work (offered for resuming), else
    /// the newest draft (offered for editing), if any.
    /// </summary>
    public async Task<PlanRecord?> FindPlanToShowAsync(Guid sessionId, CancellationToken ct = default)
    {
        var plans = await _plans.ListPlansAsync(sessionId, ct);
        return plans.FirstOrDefault(PlanRunState.IsResumable) ?? plans.FirstOrDefault(p => p.State == PlanState.Draft);
    }

    /// <summary>
    /// The user's Continue on a saved plan: it becomes the active plan, goes on past new errors a task left, and runs
    /// its next task. A task that was generating when the app stopped starts again from scratch; a task left staged
    /// keeps waiting until its changes are settled.
    /// </summary>
    public async Task ResumeAsync(Guid planId)
    {
        await ActivateAsync(planId, continuePastErrors: true);
        await CheckSettledAsync(runNextAnyway: true); // a restored run's changes may all be final by now
    }

    /// <summary>
    /// Makes a saved plan the active one without running anything, so a task action (retry, settle, regenerate, drop)
    /// applies to it first; the action then starts whatever can run. An error hold stays: only Continue goes past it.
    /// A staged task whose restored run has every change final settles here, as its session's event would have made
    /// it; the next task still waits for the action.
    /// </summary>
    public async Task ActivateAsync(Guid planId)
    {
        await ActivateAsync(planId, continuePastErrors: false);
        await SettleReadyAsync();
    }

    /// <summary>
    /// The plan is read under the gate, so a change saved to it meanwhile (e.g. its graph direction) is kept. Its staged
    /// runs get their apply blocks (decision 37): a session restored before the plan was active may have none.
    /// </summary>
    private Task ActivateAsync(Guid planId, bool continuePastErrors) =>
        WithGateAsync(async () =>
        {
            var plan = await _plans.GetPlanAsync(planId) ?? throw new InvalidOperationException($"Plan {planId} not found.");
            if (plan.State != PlanState.Approved)
            {
                throw new InvalidOperationException($"Plan {planId} is {plan.State}; only an approved plan resumes.");
            }

            if (!CanStart(plan))
            {
                throw new InvalidOperationException($"Plan {ActivePlan?.Id} still has work; finish or cancel it before resuming another plan.");
            }

            // INVARIANT: only a plan that is not the active one has a Generating task left by a crash. The active plan's
            // Generating task is running now (e.g. started by ReleaseErrorHoldAsync just before Continue): put back to
            // Pending, its run would be thrown away when it ends. After a restart nothing is active, so crash leftovers
            // are still reset. (IsRunning is no guard: a run's loop clears it before it records how the run ended.)
            bool wasActive = ActivePlan?.Id == planId;
            if (!wasActive) _held = null; // a hold belonged to the plan active before
            await SaveAsync(Map(plan, t =>
            {
                var task = t.Status == PlanTaskStatus.Generating && !wasActive ? t with { Status = PlanTaskStatus.Pending } : t;
                return continuePastErrors ? task with { HoldsForErrors = false } : task;
            }));
            RefreshApplyBlocks(ActivePlan!);
        });

    /// <summary>A follow-up fixed the new errors <paramref name="taskRecordId"/> left: the plan goes on.</summary>
    public async Task ReleaseErrorHoldAsync(Guid planId, Guid taskRecordId)
    {
        bool released = await WithGateAsync(async () =>
        {
            if (ActivePlan is not { } plan || plan.Id != planId) return false;
            if (plan.Tasks.FirstOrDefault(t => t.TaskRecordId == taskRecordId) is not { HoldsForErrors: true } task) return false;
            await SaveAsync(Replace(plan, task with { HoldsForErrors = false }));
            return true;
        });
        if (released) await RunNextAsync();
    }
}
