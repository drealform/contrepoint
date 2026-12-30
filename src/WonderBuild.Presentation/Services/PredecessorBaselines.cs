using System;
using System.Collections.Generic;
using System.Linq;
using WonderBuild.Core.History;
using WonderBuild.Core.Models;
using WonderBuild.Core.Plans;

namespace WonderBuild.Presentation.Services;

/// <summary>
/// Moves the change baselines of a plan's tasks forward when a task they need is applied (docs/plan-feature.md, decision
/// 50). A task generated ahead was written against the code as it will be, but its baselines are the files as they were:
/// without this, the editor takes the needed task's change to the same member for an edit of the user's and refuses.
/// INVARIANT: only a change the task was shown, with the content it was shown, moves its baselines; anything else it
/// never saw, and applying over that must stay refused.
/// </summary>
internal sealed class PredecessorBaselines
{
    private readonly IPlanRunSessions _sessions;

    // Per run, kept after its session is gone: a dependent task may still be generating when the run settles.
    private readonly Dictionary<Guid, List<Applied>> _applied = new();

    public PredecessorBaselines(IPlanRunSessions sessions) => _sessions = sessions ?? throw new ArgumentNullException(nameof(sessions));

    /// <summary>Called under the plan's gate, before a task is allowed to apply.</summary>
    public void Carry(PlanRecord plan)
    {
        ArgumentNullException.ThrowIfNull(plan);
        foreach (var task in plan.Tasks) Collect(task);

        foreach (var task in plan.Tasks.Where(t => PlanRunState.IsGeneratedNotSettled(t.Status)))
        {
            if (task.TaskRecordId is not { } run || task.ReceivedPredecessors is not { } received) continue;
            var edits = EditsShownTo(plan, received);
            if (edits.Count > 0) _sessions.FollowAppliedEdits(run, edits);
        }

        foreach (var done in plan.Tasks.Where(t => !HasLiveDependent(plan, t)))
        {
            if (done.TaskRecordId is { } run) _applied.Remove(run);
        }
    }

    private void Collect(PlannedTask task)
    {
        if (task.TaskRecordId is not { } run || _sessions.AppliedEditsOf(run) is not { Count: > 0 } edits) return;

        var known = _applied.TryGetValue(run, out var list) ? list : _applied[run] = new List<Applied>();
        var items = _sessions.ItemsOf(run) ?? Array.Empty<MutationItemState>();
        // Added to what is known, not replacing it: a session restored from history starts with none.
        foreach (var edit in edits.Where(e => known.All(k => k.Edit != e)))
        {
            if (items.FirstOrDefault(i => i.Id.Equals(edit.ChangeId)) is { } change) known.Add(new Applied(edit, PredecessorDeltaPrompt.ContentHash(change)));
        }
    }

    private List<AppliedEdit> EditsShownTo(PlanRecord plan, PredecessorFingerprint received) =>
        plan.Tasks.OrderBy(t => t.Order)
            .Where(t => t.TaskRecordId is { } run && _applied.ContainsKey(run))
            .SelectMany(t => _applied[t.TaskRecordId!.Value].Where(a => received.Changes.Any(c =>
                c.NeededTaskId == t.Id && a.Edit.ChangeId.Equals(new ScopedMutationId(c.ScopeId, c.MutationId)) && c.ContentHash == a.ContentHash)))
            .Select(a => a.Edit)
            .ToList();

    private static bool HasLiveDependent(PlanRecord plan, PlannedTask task) =>
        plan.Tasks.Any(t => (t.DependsOn ?? Array.Empty<Guid>()).Contains(task.Id)
                            && (t.Status == PlanTaskStatus.Generating || PlanRunState.IsGeneratedNotSettled(t.Status)));

    private sealed record Applied(AppliedEdit Edit, string ContentHash);
}
