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

/// <summary>The user's decisions on tasks: settle, complete, reject, reopen, revise, retry, cancel.</summary>
public sealed partial class PlanCoordinator
{
    // --- The user's decisions ---

    /// <summary>Records how a staged task ended when the plan cannot see it settle (e.g. after a restart).</summary>
    public async Task SettleTaskAsync(Guid taskId, bool applied)
    {
        var settled = await WithGateAsync<(PlanRecord Plan, PlannedTask Task, Guid[] StoppedRuns)?>(async () =>
        {
            if (ActivePlan is not { } plan || Find(plan, taskId) is not { } task || !PlanRunState.IsGeneratedNotSettled(task.Status)) return null;
            if (applied && PlanRunState.ApplyBlockedReason(plan, task) is { } blocked) throw new InvalidOperationException(blocked);
            var ended = task with { Status = applied ? PlanTaskStatus.Applied : PlanTaskStatus.Rejected };
            var stopped = PauseTasksUsing(Replace(plan, ended), applied ? Array.Empty<Guid>() : new[] { taskId });
            ExpectErrorCheck(plan, ended);
            try
            {
                await SaveAsync(await WithDriftAsync(stopped.Plan, ended)); // while its session still holds its final changes
            }
            catch
            {
                ForgetErrorChecks(new[] { ended });
                throw;
            }
            return (ActivePlan!, ended, stopped.Runs);
        });
        if (settled is not { } done) return;
        if (done.Task.TaskRecordId is { } run) _sessions.Remove(run);
        RemoveSessions(done.StoppedRuns);
        if (applied) await HoldForNewErrorsAsync(taskId);
        await CheckSettledAsync(runNextAnyway: true); // the tasks waiting to apply after it are released too
    }

    /// <summary>
    /// The user's Complete on a staged task (decision 42): its change set is final. Applying goes on in its session, in
    /// the same order, and it settles as Applied or Rejected by the usual rule.
    /// </summary>
    public async Task CompleteTaskAsync(Guid taskId)
    {
        await WithGateAsync(async () =>
        {
            if (ActivePlan is not { } plan || Find(plan, taskId) is not { Status: PlanTaskStatus.Staged } task) return;
            var final = task with { Status = PlanTaskStatus.Completed };
            await SaveAsync(await WithDriftAsync(Replace(plan, final), final));
        });
    }

    /// <summary>
    /// Rejects a staged task as a whole: every change not applied yet is rejected in the task's own staging session (its
    /// run is put back in the staging area first when no live session holds it), and the task settles by the usual
    /// rule, so changes already applied make it Applied. A run with no changes to show is recorded as Rejected.
    /// </summary>
    public async Task RejectTaskAsync(Guid taskId)
    {
        var target = await WithGateAsync<(Guid PlanId, Guid Run)?>(() =>
            Task.FromResult(ActivePlan is { } plan && Find(plan, taskId) is { TaskRecordId: { } run } task && PlanRunState.IsGeneratedNotSettled(task.Status)
                ? (plan.Id, run)
                : ((Guid, Guid)?)null));
        if (target is not { } staged) return;

        if (_sessions.ItemsOf(staged.Run) == null) await _stagedRun.StagePlanRunAsync(staged.PlanId, staged.Run);
        if (_sessions.ItemsOf(staged.Run) is not { Count: > 0 })
        {
            await SettleTaskAsync(taskId, applied: false);
            return;
        }

        _sessions.RejectOpen(staged.Run);
        await CheckSettledAsync();
    }

    /// <summary>
    /// Reopens a rejected task (<see cref="PlanRunState.CanReopen"/>): its rejected changes are restored in its live
    /// session, or its run is put back in the staging area first; it is Staged again, and the tasks paused on it wait
    /// for it once more.
    /// </summary>
    public async Task ReopenTaskAsync(Guid taskId)
    {
        var target = await WithGateAsync(() => Task.FromResult(ReopenableRun(taskId)));

        // The run is restored while the task is still Rejected, so restoring its changes cannot settle it on the way.
        if (!_sessions.RestoreRejected(target.Run))
        {
            await _stagedRun.StagePlanRunAsync(target.PlanId, target.Run);
            if (!_sessions.RestoreRejected(target.Run))
            {
                throw new InvalidOperationException($"The run of task {taskId} could not be put back in the staging area.");
            }
        }

        await WithGateAsync(async () =>
        {
            ReopenableRun(taskId); // nothing else started meanwhile
            var plan = ActivePlan!;
            var resumed = PausedOnlyBecauseOf(plan, taskId);
            await SaveAsync(Map(plan, t =>
                t.Id == taskId ? t with { Status = PlanTaskStatus.Staged }
                : resumed.Contains(t.Id) ? t with { Status = PlanTaskStatus.Pending }
                : t));
        });
        await CheckSettledAsync(); // every change may already be final (all of them were applied before)
    }

    /// <summary>The plan and run of a task that may be reopened now; throws why not otherwise.</summary>
    private (Guid PlanId, Guid Run) ReopenableRun(Guid taskId)
    {
        if (ActivePlan is not { } plan || Find(plan, taskId) is not { } task)
        {
            throw new InvalidOperationException($"Task {taskId} is not in the running plan.");
        }

        if (!PlanRunState.CanReopen(plan, task))
        {
            throw new InvalidOperationException(PlanRunState.IsBusy(plan)
                ? "Another task of the plan is generating or staged: settle it first, then reopen this one."
                : $"Only a rejected task that ran can be reopened; this one is {task.Status}.");
        }

        return (plan.Id, task.TaskRecordId!.Value);
    }

    /// <summary>
    /// The paused tasks that need <paramref name="reopened"/>, directly or through other tasks, as they were paused
    /// (<see cref="PauseTasksUsing"/>), and wait on nothing else: each of their needs is the reopened task, one of them, or
    /// neither paused nor rejected nor dropped. In plan order, so a need is decided before the tasks that need it.
    /// </summary>
    private static HashSet<Guid> PausedOnlyBecauseOf(PlanRecord plan, Guid reopened)
    {
        var resumed = new HashSet<Guid>();
        foreach (var paused in PlanRunState.TasksUsing(plan, new[] { reopened }).Where(t => t.Status == PlanTaskStatus.Paused).OrderBy(t => t.Order))
        {
            bool waitsOnNothingElse = (paused.DependsOn ?? Array.Empty<Guid>()).All(d =>
                d == reopened || resumed.Contains(d) || Find(plan, d) is not { } needed || (!WillNotBeApplied(needed) && needed.Status != PlanTaskStatus.Paused));
            if (waitsOnNothingElse) resumed.Add(paused.Id);
        }

        return resumed;
    }

    /// <summary>
    /// The change set of a staged task of the plan, revised: when <paramref name="runId"/> is that task's run, the task
    /// runs again at once with the user's note after its prompt (the change set not applied is replaced; shown, its
    /// session takes the new run). False when the run is not a staged task of the active plan (a typed prompt's run,
    /// say): the caller revises it as a typed task.
    /// </summary>
    public async Task<bool> ReviseStagedRunAsync(Guid runId, string note)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(note);
        var taskId = await WithGateAsync<Guid?>(async () =>
        {
            if (ActivePlan is not { } plan
                || plan.Tasks.FirstOrDefault(t => PlanRunState.IsGeneratedNotSettled(t.Status) && t.TaskRecordId == runId) is not { } task)
            {
                return null;
            }

            // Saved with the task until its run starts: another task may be generating now, or the app may close first.
            await SaveAsync(Replace(plan, task with
            {
                Status = PlanTaskStatus.Pending,
                StartRequest = new PlanTaskStartRequest(note, runId, WithoutEarlierChanges: false)
            }));
            return task.Id;
        });
        if (taskId is not { } revised) return false;

        await RunNextAsync(revised); // cannot start while another run is going: the note waits with the task
        return true;
    }

    /// <summary>
    /// Regenerate on a stale task (decision 43), or on a staged one whose change set the user wants made again (e.g. code
    /// generated without its files): the stale mark is cleared and it runs again on the current state of the files and of
    /// the tasks it needs, with a fresh delta; its old run's session goes when the new run starts.
    /// <paramref name="withoutEarlierChanges"/>: this one run leaves the delta out (the changes of the tasks it needs that
    /// are not on disk yet), so it is written against the files as they are; its code may then clash with those changes
    /// when they are applied. Nothing is received, so the drift check has nothing to compare for it.
    /// </summary>
    public async Task RegenerateRunAsync(Guid taskId, bool withoutEarlierChanges = false)
    {
        bool reset = await WithGateAsync(async () =>
        {
            if (ActivePlan is not { } plan || Find(plan, taskId) is not { } task ||
                !(PlanRunState.IsStale(task) || task.Status == PlanTaskStatus.Staged)) return false;
            // Saved with the task until its run starts (another task may be generating now, or the app may close first); a
            // plain regenerate replaces an older request.
            await SaveAsync(Replace(plan, task with
            {
                Status = PlanTaskStatus.Pending,
                StaleReason = null,
                StartRequest = withoutEarlierChanges ? new PlanTaskStartRequest(null, null, WithoutEarlierChanges: true) : null
            }));
            return true;
        });
        if (reset) await RunNextAsync(taskId);
    }

    /// <summary>
    /// Regenerate from a change set's own card: when <paramref name="runId"/> is the run of a staged or stale task of the
    /// active plan, that task is regenerated (<see cref="RegenerateRunAsync"/>). False when it is not (a typed prompt's
    /// run, say): the caller runs its prompt again.
    /// </summary>
    public async Task<bool> RegenerateStagedRunAsync(Guid runId, bool withoutEarlierChanges)
    {
        var taskId = await WithGateAsync<Guid?>(() => Task.FromResult(
            ActivePlan is { } plan && plan.Tasks.FirstOrDefault(t => t.TaskRecordId == runId &&
                (t.Status == PlanTaskStatus.Staged || PlanRunState.IsStale(t))) is { } task
                ? task.Id
                : (Guid?)null));
        if (taskId is not { } regenerated) return false;

        await RegenerateRunAsync(regenerated, withoutEarlierChanges);
        return true;
    }

    /// <summary>Runs a failed or stopped task again.</summary>
    public Task RetryTaskAsync(Guid taskId) =>
        ReopenAsync(taskId, t => t.Status is PlanTaskStatus.Failed or PlanTaskStatus.Cancelled or PlanTaskStatus.Dropped, t => t);

    /// <summary>
    /// A task paused because a task it depends on was rejected or dropped: regenerate it against the original files
    /// (its needs on tasks that will not be applied are removed) or drop the task. Dropping it pauses the tasks that
    /// need it in turn (<see cref="PauseTasksUsing"/>), so the user decides for each and none is left waiting for a task
    /// that never runs.
    /// </summary>
    public async Task ResolvePausedAsync(Guid taskId, bool regenerate)
    {
        if (regenerate)
        {
            await ReopenAsync(taskId, t => t.Status == PlanTaskStatus.Paused, t => t with
            {
                DependsOn = t.DependsOn?.Where(d => Find(ActivePlan!, d) is not { } needed || !WillNotBeApplied(needed)).ToList()
            });
            return;
        }

        var dropped = await WithGateAsync<Guid[]?>(async () =>
        {
            if (ActivePlan is { } plan && Find(plan, taskId) is { Status: PlanTaskStatus.Paused } task)
            {
                var stopped = PauseTasksUsing(Replace(plan, task with { Status = PlanTaskStatus.Dropped }), new[] { taskId });
                await SaveAsync(stopped.Plan);
                return Runs(new[] { task }).Concat(stopped.Runs).ToArray();
            }

            return null;
        });
        if (dropped is { } runs) RemoveSessions(runs);
        await RunNextAsync();
    }

    /// <summary>
    /// Stops the task being generated when it is this plan's running task; anything else the executor runs (a typed
    /// prompt, another plan's task) is left alone. The plan waits (retry it, or cancel the plan).
    /// </summary>
    public void CancelRunningTask(Guid planId, Guid taskId)
    {
        if (_running is { } running && running.PlanId == planId && running.TaskId == taskId) running.Cancel();
    }

    /// <summary>
    /// Stops the plan: the running task is stopped and every unfinished task is cancelled; the live sessions of its
    /// unfinished runs are no longer needed.
    /// </summary>
    public async Task CancelPlanAsync()
    {
        var runs = await WithGateAsync(async () =>
        {
            if (ActivePlan is not { } plan) return Array.Empty<Guid>();
            if (_running is { } running && running.PlanId == plan.Id) running.Cancel();
            _held = null; // nothing is left to start
            await SaveAsync(Map(plan, t => PlanRunState.IsOpen(t) ? t with { Status = PlanTaskStatus.Cancelled } : t));
            ActivePlan = null;
            return Runs(plan.Tasks.Where(PlanRunState.IsOpen));
        });
        RemoveSessions(runs);
    }
}
