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

/// <summary>
/// Runs the active plan (docs/plan-feature.md). Which task starts when is the start policy's call
/// (<see cref="IPlanStartPolicySource"/>): one after another, each once the tasks it needs are applied, or chained
/// (decision 41). A staged task settles when each of its changes in its own staging session is applied or discarded;
/// the plan records the result and asks the policy again. The plan is saved after every change, so it can be resumed
/// after a restart.
/// </summary>
public sealed partial class PlanCoordinator : IPlanTabDeletion, IDisposable
{
    private readonly IPlanRepository _plans;
    private readonly IPlanTaskExecutor _executor;
    private readonly IPlanRunSessions _sessions;
    private readonly PredecessorBaselines _predecessorBaselines;
    private readonly IStagedRunSource _stagedRun;
    private readonly IPredecessorDelta _predecessorDelta;
    private readonly IPlanStartPolicySource _startPolicy;
    private readonly IPlanCompletionCheck _completionCheck;
    private readonly SemaphoreSlim _gate = new(1, 1);

    // Saved changes not yet announced through PlanChanged, and the lock of whoever is announcing them.
    private readonly System.Collections.Concurrent.ConcurrentQueue<PlanRecord> _unannounced = new();
    private readonly object _announcing = new();

    public PlanCoordinator(
        IPlanRepository plans,
        IPlanTaskExecutor executor,
        IPlanRunSessions sessions,
        IStagedRunSource stagedRun,
        IPredecessorDelta predecessorDelta,
        IPlanStartPolicySource startPolicy,
        IPlanCompletionCheck completionCheck)
    {
        _predecessorDelta = predecessorDelta ?? throw new ArgumentNullException(nameof(predecessorDelta));
        _completionCheck = completionCheck ?? throw new ArgumentNullException(nameof(completionCheck));
        _stagedRun = stagedRun ?? throw new ArgumentNullException(nameof(stagedRun));
        _plans = plans ?? throw new ArgumentNullException(nameof(plans));
        _executor = executor ?? throw new ArgumentNullException(nameof(executor));
        _sessions = sessions ?? throw new ArgumentNullException(nameof(sessions));
        _predecessorBaselines = new PredecessorBaselines(sessions);
        _startPolicy = startPolicy ?? throw new ArgumentNullException(nameof(startPolicy));
        _sessions.RunChanged += OnRunChanged;
        _stagedRun.StagedRunChanged += OnStagedRunChanged;
        _startHold = executor;
        if (_startHold != null) _startHold.HoldReleased += OnHoldReleased;
    }

    /// <summary>The plan being run; null when none is.</summary>
    public PlanRecord? ActivePlan { get; private set; }

    // INVARIANT: set only by RunNextAsync, from choosing a task until its run returns; Stop acts only on this task.
    private volatile RunningTask? _running;

    private sealed class RunningTask : IDisposable
    {
        private readonly object _gate = new();
        private CancellationTokenSource? _source;

        public Guid PlanId { get; }
        public Guid TaskId { get; }
        public CancellationToken Token { get; }

        public RunningTask(Guid planId, Guid taskId)
        {
            PlanId = planId;
            TaskId = taskId;
            _source = new CancellationTokenSource();
            Token = _source.Token;
        }

        public void Cancel()
        {
            lock (_gate) _source?.Cancel();
        }

        public void Dispose()
        {
            lock (_gate)
            {
                _source?.Dispose();
                _source = null;
            }
        }
    }

    // A generating task whose run was stopped to start again on a needed task's final changes (decision 39). Under the gate.
    private Guid? _restartRequested;

    /// <summary>Whether the executor is running this plan's task now (a Generating task left by a crash is not).</summary>
    public bool IsRunning(Guid planId, Guid taskId) => _running is { } r && r.PlanId == planId && r.TaskId == taskId;

    // Applied tasks (task id → plan id) whose error check the plan waits for. INVARIANT: added under the gate in the
    // step that saves the task Applied, removed under the gate when the wait ends, so each change is announced.
    private readonly System.Collections.Concurrent.ConcurrentDictionary<Guid, Guid> _checkingForErrors = new();

    /// <summary>
    /// The plan waits for the error check of a task it just applied (<see cref="ErrorCheck"/>, up to its timeout): it is
    /// not idle, so Continue is not offered until the check ends (it then holds, or goes on).
    /// </summary>
    public bool IsCheckingForErrors(Guid planId) => _checkingForErrors.Any(c => c.Value == planId);

    /// <summary>
    /// Raised after every saved change of the active plan, when a plan is retired (replaced by a revision) or discarded,
    /// and when a task tab of a saved plan is deleted, in the
    /// order the changes were saved and after the
    /// coordinator's gate is released, so a handler may call back into the coordinator.
    /// A handler that changes the plan is called again for that change: it must not answer its own change with another.
    /// </summary>
    public event Action<PlanRecord>? PlanChanged;

    /// <summary>Raised when a fire-and-forget step (settling, the next run) fails, or a task's run throws (the task is then Failed).</summary>
    public event Action<Exception>? Faulted;

    /// <summary>
    /// Checks an applied task's changes for new errors before the plan moves on. Set by the error check itself
    /// (<see cref="CorrectionPassService"/>), which depends on this coordinator; without one the plan never waits.
    /// </summary>
    public IPlanErrorCheck? ErrorCheck { get; set; }

    // --- Plan helpers ---

    /// <summary>The task's warnings with <paramref name="warning"/> added once (a late check and a waiting plan may both report it).</summary>
    private static IReadOnlyList<string> WithWarning(PlannedTask task, string warning)
    {
        var warnings = task.Warnings ?? Array.Empty<string>();
        return warnings.Contains(warning) ? warnings : warnings.Append(warning).ToList();
    }

    /// <summary>Decision 10: a task that depends on a rejected task pauses until the user decides.</summary>
    private static PlanRecord PauseTasksAfterRejection(PlanRecord plan) =>
        Map(plan, t => t.Status == PlanTaskStatus.Pending
                       && (t.DependsOn ?? Array.Empty<Guid>()).Any(d => Find(plan, d)?.Status == PlanTaskStatus.Rejected)
            ? t with { Status = PlanTaskStatus.Paused }
            : t);

    /// <summary>
    /// Decisions 10, 45: every task that needs one of <paramref name="notApplied"/> (rejected or dropped), directly or not,
    /// and is pending or has started (generating, staged, completed) is Paused: Regenerate against the original files, or
    /// Drop. A generating one's run is cancelled here, under the gate, so only that run is hit; its loop removes its
    /// session. The runs returned are the staged and completed ones, whose sessions the caller removes.
    /// </summary>
    private StoppedTasks PauseTasksUsing(PlanRecord plan, IReadOnlyCollection<Guid> notApplied)
    {
        if (notApplied.Count == 0) return new StoppedTasks(plan, Array.Empty<Guid>());

        var paused = PlanRunState.TasksUsing(plan, notApplied)
            .Where(t => t.Status is PlanTaskStatus.Pending or PlanTaskStatus.Generating || PlanRunState.IsGeneratedNotSettled(t.Status))
            .ToList();
        foreach (var generating in paused.Where(t => t.Status == PlanTaskStatus.Generating)) CancelRunningTask(plan.Id, generating.Id);

        var ids = paused.Select(t => t.Id).ToHashSet();
        return new StoppedTasks(
            Map(plan, t => ids.Contains(t.Id) ? t with { Status = PlanTaskStatus.Paused } : t),
            Runs(paused.Where(t => PlanRunState.IsGeneratedNotSettled(t.Status))));
    }

    private sealed record StoppedTasks(PlanRecord Plan, Guid[] Runs);

    /// <summary>
    /// The "completed" trigger of decision 39 (decision 42): <paramref name="task"/> enters Completed, Applied or Rejected
    /// in <paramref name="plan"/>, which the caller saves next. What the check finds on the tasks that used its changes
    /// (decisions 39, 43, 44): a stale cause restarts a generating task and marks a staged or completed one stale; a
    /// warning is added to the task's warnings. A check that throws leaves a warning on the task instead.
    /// INVARIANT: called under the gate before the new status is saved, so no start decision sees the status without its stale marks.
    /// </summary>
    private async Task<PlanRecord> WithDriftAsync(PlanRecord plan, PlannedTask task)
    {
        IReadOnlyList<DependentDrift> drifts;
        try
        {
            drifts = await _completionCheck.TaskCompletedAsync(plan, task);
        }
        catch (Exception ex)
        {
            Serilog.Log.Error(ex, "[Plan] The tasks that used the changes of task {Task} could not be checked.", task.Id);
            var current = Find(plan, task.Id) ?? task;
            return Replace(plan, current with { Warnings = WithWarning(current, $"The tasks that used its changes could not be checked: {ex.Message}") });
        }

        var updated = plan;
        foreach (var drift in drifts)
        {
            if (Find(updated, drift.TaskId) is not { } dependent) continue;
            var marked = drift.Causes.Where(c => !c.IsStale).Aggregate(dependent, (t, c) => t with { Warnings = WithWarning(t, c.Text) });
            var stale = drift.Causes.Where(c => c.IsStale).Select(c => c.Text).ToList();
            if (stale.Count > 0 && dependent.Status == PlanTaskStatus.Generating)
            {
                _restartRequested = dependent.Id; // its run's loop records it Pending and starts it again
                CancelRunningTask(plan.Id, dependent.Id);
            }
            else if (stale.Count > 0 && PlanRunState.IsGeneratedNotSettled(dependent.Status))
            {
                // A task stale for one needed task may turn stale for another: every cause stays named.
                var causes = (marked.StaleReason?.Split('\n') ?? Array.Empty<string>()).Concat(stale).Distinct(StringComparer.Ordinal);
                marked = marked with { StaleReason = string.Join("\n", causes) };
            }

            updated = Replace(updated, marked);
        }

        return updated;
    }

    /// <summary>Rejected or dropped: nothing of it reaches the files. A stopped (Cancelled) task may still be retried.</summary>
    private static bool WillNotBeApplied(PlannedTask task) => task.Status is PlanTaskStatus.Rejected or PlanTaskStatus.Dropped;


    private static PlannedTask? Find(PlanRecord plan, Guid taskId) => plan.Tasks.FirstOrDefault(t => t.Id == taskId);

    private static PlanRecord Replace(PlanRecord plan, PlannedTask task) => Map(plan, t => t.Id == task.Id ? task : t);

    private static PlanRecord Map(PlanRecord plan, Func<PlannedTask, PlannedTask> change) =>
        plan with { Tasks = plan.Tasks.Select(change).ToList() };

    /// <summary>
    /// Saves the plan and makes it the active one. Called with the gate held; the change is announced once the gate is
    /// released (<see cref="AnnounceChanges"/>).
    /// </summary>
    private async Task SaveAsync(PlanRecord plan)
    {
        var saved = plan with { UpdatedAtUtc = DateTime.UtcNow };
        await _plans.SavePlanAsync(saved);
        ActivePlan = saved;
        _unannounced.Enqueue(saved);
    }

    /// <summary>
    /// Raises <see cref="PlanChanged"/> for the changes saved under the gate, outside it. Changes are queued in the
    /// order they were saved and one caller at a time empties the queue, so handlers see them in that order whichever
    /// caller raises them.
    /// </summary>
    private void AnnounceChanges()
    {
        lock (_announcing)
        {
            while (_unannounced.TryDequeue(out var changed)) PlanChanged?.Invoke(changed);
        }
    }

    private async Task WithGateAsync(Func<Task> action) => await WithGateAsync(async () => { await action(); return true; });

    private async Task<T> WithGateAsync<T>(Func<Task<T>> action)
    {
        await _gate.WaitAsync();
        try
        {
            return await action();
        }
        finally
        {
            _gate.Release();
            AnnounceChanges();
        }
    }

    private async Task Guard(Func<Task> step)
    {
        // Counted before the first await, so a step started by another step's event keeps the coordinator busy.
        lock (_idleLock)
        {
            if (_inFlight++ == 0) _idle = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        }

        try
        {
            await step();
        }
        catch (Exception ex)
        {
            Serilog.Log.Error(ex, "[Plan] A plan step failed.");
            Faulted?.Invoke(ex);
        }
        finally
        {
            TaskCompletionSource? done = null;
            lock (_idleLock)
            {
                if (--_inFlight == 0) done = _idle;
            }
            done?.TrySetResult();
        }
    }

    private readonly object _idleLock = new();
    private int _inFlight;
    private TaskCompletionSource _idle = CompletedIdle();

    private static TaskCompletionSource CompletedIdle()
    {
        var idle = new TaskCompletionSource();
        idle.SetResult();
        return idle;
    }

    /// <summary>
    /// Completes when no background step (started by a run or staged-run event) is in flight, including the steps those
    /// steps started. For tests: work begun by the caller's own awaited calls is not counted.
    /// </summary>
    internal Task WhenIdleAsync()
    {
        lock (_idleLock) return _idle.Task;
    }

    public void Dispose()
    {
        _sessions.RunChanged -= OnRunChanged;
        _stagedRun.StagedRunChanged -= OnStagedRunChanged;
        if (_startHold != null) _startHold.HoldReleased -= OnHoldReleased;
        // The running task's loop still uses the gate to record how its run ended: it is stopped first, so it ends
        // (its gate step then fails on the disposed gate) instead of running on past the coordinator.
        _running?.Cancel();
        _gate.Dispose();
    }
}
