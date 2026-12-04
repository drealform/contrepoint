using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using WonderBuild.Core.History;
using WonderBuild.Core.Plans;
using WonderBuild.Presentation.Common.Abstractions;

namespace WonderBuild.Presentation.Services;

/// <summary>
/// The section of a plan task's prompt with the changes of the tasks it needs directly that are not settled yet
/// (decisions 38, 41; docs/plan-feature.md, step 2.3). The runner calls only this, so the format can change here.
/// </summary>
public interface IPredecessorDelta
{
    /// <summary>
    /// The section to add to <paramref name="task"/>'s prompt (null when there is nothing to add) and the fingerprint of
    /// the changes it carries, saved on the task when it starts (decision 41, step 2.7's drift check).
    /// </summary>
    Task<PredecessorDeltaResult> ComposeAsync(PlanRecord plan, PlannedTask task, CancellationToken ct = default);
}

/// <summary>A plan task's change set by its run id, as it is now: the delta and the drift check (step 2.7) read it the same way.</summary>
public interface IPredecessorSnapshots
{
    Task<TaskGraphSnapshot?> LoadAsync(Guid run, CancellationToken ct = default);
}

/// <summary>
/// Reads each needed task's change set by its run id, so it works for a task that is not shown: from the run's live
/// staging session first (it holds the user's latest apply and discard actions), from history only when no live session
/// holds it. The history's active task is saved with a debounce, so its in-memory snapshot is read then.
/// </summary>
public sealed class PredecessorDelta : IPredecessorDelta, IPredecessorSnapshots
{
    private readonly IPlanTaskSnapshotSource _snapshots;
    private readonly SessionHistoryService _history;
    private readonly IPlanRunSessions _sessions;

    public PredecessorDelta(IPlanTaskSnapshotSource snapshots, SessionHistoryService history, IPlanRunSessions sessions)
    {
        _snapshots = snapshots ?? throw new ArgumentNullException(nameof(snapshots));
        _history = history ?? throw new ArgumentNullException(nameof(history));
        _sessions = sessions ?? throw new ArgumentNullException(nameof(sessions));
    }

    public async Task<PredecessorDeltaResult> ComposeAsync(PlanRecord plan, PlannedTask task, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(plan);
        ArgumentNullException.ThrowIfNull(task);

        var needs = PlanRunState.NeedsNotOnDisk(plan, task);
        if (needs.Count == 0) return PredecessorDeltaResult.None;

        var needed = new List<PredecessorChangeSet>(needs.Count);
        foreach (var need in needs)
        {
            ct.ThrowIfCancellationRequested();
            var snapshot = need.TaskRecordId is { } run ? await LoadAsync(run, ct) : null;
            if (snapshot == null)
            {
                Serilog.Log.Warning("[Plan] The change set of task {NeededTask}, needed by {Task}, could not be read; its prompt says so.", need.Id, task.Id);
            }

            needed.Add(new PredecessorChangeSet(need, snapshot));
        }

        return PredecessorDeltaPrompt.ComposeWithFingerprint(plan, needed);
    }

    public async Task<TaskGraphSnapshot?> LoadAsync(Guid run, CancellationToken ct = default)
    {
        if (await _sessions.SnapshotOfAsync(run) is { } live) return live;

        // The two are not read atomically: a history switch landing between them could pair them wrongly (not guarded).
        if (_history.ActiveTask?.Id == run && _history.ActiveGraphSnapshot is { } snapshot) return snapshot;
        return await _snapshots.LoadAsync(run, ct);
    }
}
