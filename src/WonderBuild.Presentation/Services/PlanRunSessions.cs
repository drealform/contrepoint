using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using WonderBuild.Core.History;
using WonderBuild.Core.Models;
using WonderBuild.Presentation.Abstractions;
using WonderBuild.Presentation.Common.Abstractions;

namespace WonderBuild.Presentation.Services;

/// <summary>
/// The live staging sessions of a plan's runs, addressed by run id (docs/plan-feature.md, step 2.4): each staged task is
/// settled, rejected, reopened and blocked from applying on its own session, shown or not. A run with no live session
/// (its session was taken over or removed) has to be restored from history first.
/// </summary>
public interface IPlanRunSessions
{
    /// <summary>The changes of the live session of <paramref name="runId"/>; null when no live session holds it.</summary>
    IReadOnlyList<MutationItemState>? ItemsOf(Guid runId);

    /// <summary>The live session's snapshot of <paramref name="runId"/> (its latest apply and discard actions); null when none holds it.</summary>
    Task<TaskGraphSnapshot?> SnapshotOfAsync(Guid runId);

    /// <summary>Rejects the run's open changes in its live session; false when no live session holds it.</summary>
    bool RejectOpen(Guid runId);

    /// <summary>Brings the run's rejected changes back in its live session; false when no live session holds it.</summary>
    bool RestoreRejected(Guid runId);

    /// <summary>Sets why the run's changes may not be applied now (null: they may); nothing when no live session holds it.</summary>
    void SetApplyBlockedReason(Guid runId, string? reason);

    /// <summary>Per file (forward slashes), the hint a failed apply in the run's session adds (step 2.7); nothing when no live session holds it.</summary>
    void SetConflictHints(Guid runId, IReadOnlyDictionary<string, string>? hints);

    /// <summary>The changes applied in the live session of <paramref name="runId"/> (see <see cref="IStagingRunTarget.AppliedEdits"/>); empty when none holds it.</summary>
    IReadOnlyList<AppliedEdit> AppliedEditsOf(Guid runId);

    /// <summary>The run's change baselines move with <paramref name="edits"/> of the tasks it needs; nothing when no live session holds it.</summary>
    void FollowAppliedEdits(Guid runId, IReadOnlyList<AppliedEdit> edits);

    /// <summary>What to check on the run's changes that replace code an earlier task changed too; nothing when no live session holds it.</summary>
    void SetEarlierTaskNotes(Guid runId, IReadOnlyDictionary<ScopedMutationId, string> notes);

    /// <summary>The run's session is no longer needed (see <see cref="IStagingAreaCoordinator.RemoveRun"/>).</summary>
    void Remove(Guid runId);

    /// <summary>A live session's changes, queue or graph changed, shown or not, with the run it holds.</summary>
    event Action<Guid>? RunChanged;
}

/// <inheritdoc />
public sealed class StagingPlanRunSessions : IPlanRunSessions, IDisposable
{
    private readonly IStagingAreaCoordinator _staging;
    private readonly IUiDispatcher _dispatcher;

    public StagingPlanRunSessions(IStagingAreaCoordinator staging, IUiDispatcher dispatcher)
    {
        _staging = staging ?? throw new ArgumentNullException(nameof(staging));
        _dispatcher = dispatcher ?? throw new ArgumentNullException(nameof(dispatcher));
        _staging.SessionStateChanged += OnSessionStateChanged;
    }

    public event Action<Guid>? RunChanged;

    public IReadOnlyList<MutationItemState>? ItemsOf(Guid runId) => _staging.ForRun(runId)?.Items;

    public Task<TaskGraphSnapshot?> SnapshotOfAsync(Guid runId) =>
        _dispatcher.InvokeAsync(() => _staging.ForRun(runId)?.CaptureGraphSnapshot());

    public bool RejectOpen(Guid runId)
    {
        if (_staging.ForRun(runId) is not { } session) return false;
        session.RejectOpen();
        return true;
    }

    public bool RestoreRejected(Guid runId)
    {
        if (_staging.ForRun(runId) is not { } session) return false;
        session.RestoreRejected();
        return true;
    }

    public void SetApplyBlockedReason(Guid runId, string? reason)
    {
        if (_staging.ForRun(runId) is { } session && session.ApplyBlockedReason != reason) session.ApplyBlockedReason = reason;
    }

    public void SetConflictHints(Guid runId, IReadOnlyDictionary<string, string>? hints)
    {
        if (_staging.ForRun(runId) is { } session) session.ConflictHints = hints;
    }

    public IReadOnlyList<AppliedEdit> AppliedEditsOf(Guid runId) => _staging.ForRun(runId)?.AppliedEdits ?? Array.Empty<AppliedEdit>();

    public void FollowAppliedEdits(Guid runId, IReadOnlyList<AppliedEdit> edits) => _staging.ForRun(runId)?.FollowAppliedEdits(edits);

    public void SetEarlierTaskNotes(Guid runId, IReadOnlyDictionary<ScopedMutationId, string> notes) => _staging.ForRun(runId)?.SetEarlierTaskNotes(notes);

    public void Remove(Guid runId) => _dispatcher.Invoke(() => _staging.RemoveRun(runId));

    private void OnSessionStateChanged(IStagingRunTarget session)
    {
        if (session.RunId is { } run) RunChanged?.Invoke(run);
    }

    public void Dispose() => _staging.SessionStateChanged -= OnSessionStateChanged;
}
