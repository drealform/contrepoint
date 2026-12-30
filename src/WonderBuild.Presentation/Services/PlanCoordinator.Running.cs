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

/// <summary>Running the next task and settling staged runs.</summary>
public sealed partial class PlanCoordinator
{
    // --- Running ---

    /// <summary>
    /// Runs the tasks the start policy lets start, one at a time; after a task ends staged, the policy is asked again
    /// (a chained task may start then). <paramref name="first"/>, when it can run, goes first. A task starts with what a
    /// revise or regenerate asked of it (<see cref="PlannedTask.StartRequest"/>), whichever loop starts it.
    /// </summary>
    private async Task RunNextAsync(Guid? first = null)
    {
        while (true)
        {
            var next = await WithGateAsync<NextRun?>(async () =>
            {
                if (ActivePlan is not { } plan || _running != null) return null; // a run of a stopped task is still ending: its loop goes on
                if (IsCheckingForErrors(plan.Id)) return null; // new errors may hold the plan (decision 34): the check's end runs the next task
                var policy = _startPolicy.Current;
                if (!policy.MayStart(plan))
                {
                    ClearHold();
                    return null;
                }

                plan = PauseTasksAfterRejection(plan);
                // A revision asked for while another run was going is still owed: it goes first once it may start.
                var preferred = first ?? plan.Tasks.OrderBy(t => t.Order)
                    .FirstOrDefault(t => t.Status == PlanTaskStatus.Pending && t.StartRequest != null)?.Id;
                if (policy.Next(plan, preferred) is not { } start)
                {
                    ClearHold();
                    await SaveAsync(plan);
                    return null;
                }

                var asked = start.Task.StartRequest;
                // A revised change set that is shown takes its own session over, so the user sees the new run.
                bool inOwnSession = start.InOwnSession && !(asked?.RevisedRunId is { } shown && _stagedRun.StagedRunId == shown);

                // Decision 36: a task that takes the selected session over waits while a change is armed there; the plan
                // shows why and goes on by itself once the change is applied, discarded or disarmed (OnHoldReleased).
                if (_startHold != null && await _startHold.HeldReasonAsync(inOwnSession) is { } held)
                {
                    _held = new Hold(plan.Id, held);
                    await SaveAsync(plan); // announced: the plan's view shows the reason
                    return null;
                }

                ClearHold();
                // INVARIANT: the request stays on the task until the write that ends its run, so a run cut off by a restart
                // (Continue puts it back to Pending) starts again with it. What an earlier run received goes: until this
                // run records its own, a needed task that completes is not compared with the wrong changes (step 2.7).
                var generating = start.Task with { Status = PlanTaskStatus.Generating, StaleReason = null, ReceivedPredecessors = null };
                await SaveAsync(Replace(plan, generating));
                var running = new RunningTask(plan.Id, generating.Id);
                _running = running; // the gate announces Generating after this
                _restartRequested = null; // only ever meant for a run that has ended since
                return new NextRun(ActivePlan!, generating, inOwnSession, start.Task.TaskRecordId, running, asked);
            });
            if (next is not { } current) return;

            TaskOutcome? outcome = null;
            Exception? broke = null;
            var ct = current.Running.Token;
            int releasesBefore = Volatile.Read(ref _holdReleases);
            try
            {
                ct.ThrowIfCancellationRequested();
                if (current.PreviousRun is { } previous) _sessions.Remove(previous); // a retried or revised task's old run
                string prompt = PlanTaskPrompt.Compose(current.Task.Prompt, current.Plan.Challenges,
                    hasLaterTasks: current.Plan.Tasks.Any(t => t.Order > current.Task.Order), goal: current.Plan.Goal);
                if (current.Asked?.RevisionNote is { } revisionNote) prompt = ChangeSetRevisionPrompt.Compose(prompt, revisionNote);
                // INVARIANT: the predecessor section comes last; the journal cuts a prompt from its heading on.
                // Regenerate without earlier changes: this one run is written against the files as they are.
                var delta = current.Asked?.WithoutEarlierChanges == true
                    ? PredecessorDeltaResult.None
                    : await _predecessorDelta.ComposeAsync(current.Plan, current.Task, ct);
                if (delta.Section is { } section) prompt = $"{prompt.TrimEnd()}\n\n{section}";
                await RecordReceivedAsync(current, delta.Received, ct);
                first = null; // only the first run is preferred

                ct.ThrowIfCancellationRequested();
                outcome = await _executor.RunPlanTaskAsync(new PlanTaskRun(
                    current.Plan.Id,
                    current.Task.Id,
                    prompt,
                    current.Task.ProfileName ?? current.Plan.DefaultProfileName,
                    current.Task.ReasoningLevel ?? current.Plan.DefaultReasoningLevel,
                    ConfirmLargeOutlineOncePerPlanAsync,
                    current.InOwnSession,
                    PlanRunState.ApplyBlockedReason(current.Plan, current.Task),
                    delta.ProvidedSymbols,
                    PlanRunState.Number(current.Plan, current.Task),
                    current.Task.UseCraftStub), ct);
                if (ct.IsCancellationRequested && outcome != null) outcome = outcome with { Status = TaskRunStatus.Cancelled };
            }
            catch (Exception ex)
            {
                broke = ex; // recorded below: a task left Generating would hold the plan until it is resumed
            }
            finally
            {
                _running = null;
                current.Running.Dispose();
            }

            bool restarted = false;
            bool heldThenReleased = false;
            var recorded = await WithGateAsync<(PlanRecord Plan, PlannedTask Task)?>(async () =>
            {
                // The plan may have been cancelled while the task ran, or the task stopped because a task it used was
                // rejected or dropped (Paused, decision 45).
                if (ActivePlan is not { } plan || plan.Id != current.Plan.Id || Find(plan, current.Task.Id) is not { } task) return null;
                if (task.Status == PlanTaskStatus.Paused) return (plan, task);
                if (task.Status != PlanTaskStatus.Generating) return null;
                if (_restartRequested == task.Id)
                {
                    _restartRequested = null;
                    restarted = true;
                    // Started again with what was asked of the stopped run (a revision note is not dropped).
                    var again = task with { Status = PlanTaskStatus.Pending, StartRequest = current.Asked };
                    await SaveAsync(Replace(plan, again));
                    return (ActivePlan!, again);
                }

                var ended = broke == null ? Ended(task, outcome) : Broken(task, broke);
                // Not run after all (another task was running): what was asked of it waits for its next start. Otherwise
                // the run took it.
                ended = ended with { StartRequest = ended.Status == PlanTaskStatus.Pending ? ended.StartRequest ?? current.Asked : null };
                // Refused because a change was armed after the start was decided (decision 36): the plan holds as if it
                // had seen the change then, and goes on when the change ends.
                if (ended.Status == PlanTaskStatus.Pending && _startHold != null)
                {
                    if (await _startHold.HeldReasonAsync(current.InOwnSession) is { } held) _held = new Hold(plan.Id, held);
                    // INVARIANT: a change armed and ended while this start was refused released no waiting plan (none
                    // was held yet); the refused start is tried again, or the plan would wait for a release that came.
                    else heldThenReleased = Volatile.Read(ref _holdReleases) != releasesBefore;
                }

                var updated = Replace(plan, ended);
                if (ended.Status == PlanTaskStatus.Applied) updated = await WithDriftAsync(updated, ended);
                await SaveAsync(updated);
                return (ActivePlan!, ended);
            });

            if (heldThenReleased) continue;

            if (restarted)
            {
                if (outcome != null) _sessions.Remove(outcome.TaskId);
                continue; // decision 39: it starts again on the final changes of the task it needs
            }

            if (broke is not null and not OperationCanceledException)
            {
                Serilog.Log.Error(broke, "[Plan] The run of task {Task} threw; it is recorded as failed.", current.Task.Id);
                Faulted?.Invoke(broke);
            }

            switch (recorded?.Task.Status)
            {
                case PlanTaskStatus.Applied:
                    if (outcome != null) _sessions.Remove(outcome.TaskId);
                    continue; // nothing to apply: go straight on
                case PlanTaskStatus.Staged:
                    await SettleReadyAsync(); // in case every change is already final
                    continue; // the policy may start the next task before this one is settled
                case PlanTaskStatus.Paused:
                    if (outcome != null) _sessions.Remove(outcome.TaskId);
                    continue; // the tasks that did not use it go on
                case PlanTaskStatus.Cancelled or null:
                    if (outcome != null) _sessions.Remove(outcome.TaskId); // stopped, or its plan was cancelled meanwhile
                    return;
                default:
                    return; // failed or busy: the plan waits for the user
            }
        }
    }

    private sealed record NextRun(PlanRecord Plan, PlannedTask Task, bool InOwnSession, Guid? PreviousRun, RunningTask Running, PlanTaskStartRequest? Asked);

    /// <summary>
    /// Saves what the starting task received of the tasks it needs (decision 41), for the drift check (step 2.7). The
    /// changes were read outside the gate: a needed task that settled, completed or was run again meanwhile was not
    /// compared with this task (it had received nothing yet), so the run starts again on what that task holds now, as
    /// the drift check restarts a generating task (decision 39). Nothing was sent to the model yet.
    /// </summary>
    private Task RecordReceivedAsync(NextRun current, PredecessorFingerprint? received, CancellationToken ct) =>
        WithGateAsync(async () =>
        {
            ct.ThrowIfCancellationRequested();
            var running = current.Running;
            if (ActivePlan is not { } plan || plan.Id != running.PlanId
                || Find(plan, running.TaskId) is not { Status: PlanTaskStatus.Generating } task) throw new OperationCanceledException();
            if (current.Asked?.WithoutEarlierChanges != true && NeedsChangedSince(current.Plan, plan, task) is { } changed)
            {
                Serilog.Log.Information("[Plan] Task {Needed}, needed by {Task}, changed while its prompt was written; the run starts again.", changed, task.Id);
                _restartRequested = task.Id; // its run's loop records it Pending and starts it again
                CancelRunningTask(plan.Id, task.Id);
                throw new OperationCanceledException();
            }

            if (task.ReceivedPredecessors == null && received == null) return;
            await SaveAsync(Replace(plan, task with { ReceivedPredecessors = received }));
        });

    /// <summary>A task <paramref name="task"/> needs whose status or run differs from when its changes were read; null when none does.</summary>
    private static Guid? NeedsChangedSince(PlanRecord read, PlanRecord now, PlannedTask task)
    {
        foreach (var need in task.DependsOn ?? Array.Empty<Guid>())
        {
            var then = Find(read, need);
            var current = Find(now, need);
            if (then?.Status != current?.Status || then?.TaskRecordId != current?.TaskRecordId) return need;
        }

        return null;
    }

    /// <summary>How a run ended, as the planned task's new state.</summary>
    private PlannedTask Ended(PlannedTask task, TaskOutcome? outcome)
    {
        if (outcome == null) return task with { Status = PlanTaskStatus.Pending }; // another task was running

        var ran = task with { TaskRecordId = outcome.TaskId, ActualFiles = outcome.TouchedFiles };
        return outcome.Status switch
        {
            // A plan with no changes, or nothing staged in the run's own session, has nothing to wait for.
            TaskRunStatus.Completed when outcome.FinalChangeSet == null || _executor.StagedItemCount(outcome.TaskId) == 0 => ran with { Status = PlanTaskStatus.Applied },
            TaskRunStatus.Completed => ran with { Status = PlanTaskStatus.Staged },
            TaskRunStatus.Cancelled => ran with { Status = PlanTaskStatus.Cancelled },
            _ => ran with { Status = PlanTaskStatus.Failed }
        };
    }

    /// <summary>A run that threw instead of ending: stopped when it was cancelled, otherwise failed with the error as a warning.</summary>
    private static PlannedTask Broken(PlannedTask task, Exception error) => error is OperationCanceledException
        ? task with { Status = PlanTaskStatus.Cancelled }
        : task with { Status = PlanTaskStatus.Failed, Warnings = WithWarning(task, $"The run stopped with an error: {error.Message}") };

    private void OnRunChanged(Guid run) => _ = Guard(() => CheckSettledAsync());

    // A run brought back with every change already final raises no item event: settle it here. Its apply block is set
    // first: a session history restores starts without one (decision 37).
    private void OnStagedRunChanged() => _ = Guard(async () =>
    {
        await BlockRestoredRunAsync();
        await CheckSettledAsync();
    });

    /// <summary>
    /// The run history put back in the staging area gets its apply block from its plan as stored, when that plan is
    /// not the active one: after a restart nothing is active until Continue or a task action, yet the restored
    /// session's changes can be applied, and a dependent's must wait for the tasks it needs (decision 37). The active
    /// plan's runs are refreshed by <see cref="SettleReadyAsync"/>.
    /// </summary>
    private async Task BlockRestoredRunAsync()
    {
        if (_stagedRun.StagedRunId is not { } run) return;
        if (ActivePlan is { } active && active.Tasks.Any(t => t.TaskRecordId == run)) return;
        // The app's plan store is its history store, where a plan's run names its plan; a store without runs has none to restore.
        if (_plans is not ISessionRepository history || await history.GetTaskAsync(run) is not { PlanId: { } planId }) return;

        await WithGateAsync(async () =>
        {
            if (ActivePlan?.Id == planId) return; // activated meanwhile: settling refreshes it
            if (await _plans.GetPlanAsync(planId) is { State: PlanState.Approved } stored) RefreshApplyBlocks(stored);
        });
    }

    /// <summary>Settles every staged task whose changes are all final, then runs what may run next.</summary>
    private async Task CheckSettledAsync(bool runNextAnyway = false)
    {
        if (await SettleReadyAsync() || runNextAnyway) await RunNextAsync();
    }

    /// <summary>
    /// Each staged task is judged on its own run's live session: when every change there is final, it settles. A run
    /// with no live session (a typed prompt or another history tab took its session over) is not judged; opening the
    /// task's tab brings its changes back. The staged tasks' apply blocks (decision 37) are brought up to date too. True
    /// when a task settled; its session is then no longer needed, and an applied one is checked for new errors.
    /// </summary>
    private async Task<bool> SettleReadyAsync()
    {
        var settled = await WithGateAsync<(PlanRecord? Plan, List<PlannedTask> Tasks, Guid[] StoppedRuns)>(async () =>
        {
            var done = new List<PlannedTask>();
            if (ActivePlan is not { } plan) return (null, done, Array.Empty<Guid>());

            var updated = plan;
            foreach (var task in plan.Tasks.Where(t => PlanRunState.IsGeneratedNotSettled(t.Status)).OrderBy(t => t.Order))
            {
                if (task.TaskRecordId is not { } run || _sessions.ItemsOf(run) is not { } items) continue;

                var result = TaskSettlement.Evaluate(items.ToList());
                if (result == TaskSettlementResult.NotSettled) continue;

                var ended = task with { Status = result == TaskSettlementResult.Applied ? PlanTaskStatus.Applied : PlanTaskStatus.Rejected };
                updated = Replace(updated, ended);
                done.Add(ended);
            }

            var stopped = PauseTasksUsing(updated, done.Where(t => t.Status == PlanTaskStatus.Rejected).Select(t => t.Id).ToList());
            var final = stopped.Plan;
            try
            {
                foreach (var task in done)
                {
                    ExpectErrorCheck(plan, task);
                    final = await WithDriftAsync(final, task); // while their sessions hold their final changes
                }

                if (done.Count > 0) await SaveAsync(final);
            }
            catch
            {
                ForgetErrorChecks(done);
                throw;
            }
            RefreshApplyBlocks(final);
            return (ActivePlan, done, stopped.Runs);
        });

        foreach (var task in settled.Tasks) _sessions.Remove(task.TaskRecordId!.Value);
        RemoveSessions(settled.StoppedRuns);
        foreach (var task in settled.Tasks.Where(t => t.Status == PlanTaskStatus.Applied)) await HoldForNewErrorsAsync(task.Id);
        return settled.Tasks.Count > 0;
    }

    /// <summary>
    /// Decision 37: a staged or completed task's live session refuses to apply while a task it needs is not applied. It
    /// also learns which of its files received changes of those tasks, for the hint on a failed apply (step 2.7), and
    /// follows the ones applied since (decision 50).
    /// </summary>
    private void RefreshApplyBlocks(PlanRecord plan)
    {
        _predecessorBaselines.Carry(plan); // before a block goes: the task may be applied the moment it does
        foreach (var task in plan.Tasks.Where(t => PlanRunState.IsGeneratedNotSettled(t.Status)))
        {
            if (task.TaskRecordId is not { } run) continue;
            _sessions.SetApplyBlockedReason(run, PlanRunState.ApplyBlockedReason(plan, task));
            if (task.ReceivedPredecessors == null) continue;
            _sessions.SetConflictHints(run, PredecessorDrift.ConflictHints(plan, task));
            if (_sessions.ItemsOf(run) is { } changes) _sessions.SetEarlierTaskNotes(run, PredecessorDrift.SharedMemberNotes(plan, task, changes));
        }
    }

    /// <summary>The runs of <paramref name="tasks"/> (their live sessions, if any, are the ones to remove).</summary>
    private static Guid[] Runs(IEnumerable<PlannedTask> tasks) =>
        tasks.Select(t => t.TaskRecordId).OfType<Guid>().ToArray();

    private void RemoveSessions(IEnumerable<Guid> runs)
    {
        foreach (var run in runs) _sessions.Remove(run);
    }

    /// <summary>
    /// Waits for the error check of an applied task's changes. New errors hold the plan before its next task: later
    /// tasks would build on broken code, and the offer to fix them is shown only while that task is the current one.
    /// </summary>
    private async Task HoldForNewErrorsAsync(Guid taskId)
    {
        string? errors = null;
        try
        {
            if (ErrorCheck is { } check && ActivePlan is { } plan && Find(plan, taskId)?.TaskRecordId is { } run)
            {
                errors = await check.NewErrorsAfterApplyAsync(plan.Id, run);
            }
        }
        finally
        {
            await WithGateAsync(async () =>
            {
                bool waited = _checkingForErrors.TryRemove(taskId, out var checkedPlan);
                if (ActivePlan is not { } current) return;
                if (errors != null && Find(current, taskId) is { Status: PlanTaskStatus.Applied } task)
                {
                    bool workLeft = current.Tasks.Any(t => t.Id != taskId && t.Status == PlanTaskStatus.Pending);
                    await SaveAsync(Replace(current, task with { Warnings = WithWarning(task, errors), HoldsForErrors = workLeft }));
                }
                else if (waited && checkedPlan == current.Id)
                {
                    _unannounced.Enqueue(current); // the wait is over: Continue may be offered again
                }
            });
        }
    }

    /// <summary>Called under the gate in the step that saves <paramref name="task"/> Applied: the plan will wait for its error check.</summary>
    private void ExpectErrorCheck(PlanRecord plan, PlannedTask task)
    {
        if (ErrorCheck != null && task.Status == PlanTaskStatus.Applied && task.TaskRecordId != null) _checkingForErrors[task.Id] = plan.Id;
    }

    /// <summary>
    /// Takes back the error checks expected in a step whose save failed. INVARIANT: an expected check is always
    /// followed by HoldForNewErrorsAsync, which ends the wait; a step that throws before its save never reaches it,
    /// and a plan left waiting for a check runs no further task.
    /// </summary>
    private void ForgetErrorChecks(IEnumerable<PlannedTask> tasks)
    {
        foreach (var task in tasks) _checkingForErrors.TryRemove(task.Id, out _);
    }

    /// <summary>The large-outline question is asked once per plan; a yes is remembered on the plan.</summary>
    private async Task<bool> ConfirmLargeOutlineOncePerPlanAsync(int tokens, int threshold, CancellationToken ct)
    {
        if (ActivePlan?.LargeOutlineConfirmed == true) return true;

        bool confirmed = await _executor.ConfirmLargeOutlineAsync(tokens, threshold, ct);
        if (confirmed)
        {
            await WithGateAsync(async () =>
            {
                if (ActivePlan is { } plan) await SaveAsync(plan with { LargeOutlineConfirmed = true });
            });
        }

        return confirmed;
    }

    private async Task ReopenAsync(Guid taskId, Func<PlannedTask, bool> canReopen, Func<PlannedTask, PlannedTask> change)
    {
        bool reopened = await WithGateAsync(async () =>
        {
            if (ActivePlan is not { } plan || Find(plan, taskId) is not { } task || !canReopen(task)) return false;
            // Reopened as it is: an older revise or regenerate no longer applies.
            await SaveAsync(Replace(plan, change(task) with { Status = PlanTaskStatus.Pending, StartRequest = null }));
            return true;
        });
        if (reopened) await RunNextAsync();
    }
}
