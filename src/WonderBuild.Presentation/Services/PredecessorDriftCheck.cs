using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using WonderBuild.Core.History;
using WonderBuild.Core.Plans;

namespace WonderBuild.Presentation.Services;

/// <summary>
/// Step 2.7's completion check (decisions 39, 43, 44): when a task's change set becomes final (Completed or Applied),
/// each task that needs it directly, has started (generating, staged or completed) and received its changes is compared
/// with its final changes, read as the predecessor delta reads them. A Rejected task is skipped: its started dependents
/// were already paused (decision 45). Part of chaining: deleted with it.
/// </summary>
public sealed class PredecessorDriftCheck : IPlanCompletionCheck
{
    private readonly IPredecessorSnapshots _snapshots;

    public PredecessorDriftCheck(IPredecessorSnapshots snapshots)
    {
        _snapshots = snapshots ?? throw new ArgumentNullException(nameof(snapshots));
    }

    public async Task<IReadOnlyList<DependentDrift>> TaskCompletedAsync(PlanRecord plan, PlannedTask task, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(plan);
        ArgumentNullException.ThrowIfNull(task);
        if (task.Status is not (PlanTaskStatus.Completed or PlanTaskStatus.Applied)) return Array.Empty<DependentDrift>();

        var dependents = plan.Tasks
            .Where(t => (t.DependsOn ?? Array.Empty<Guid>()).Contains(task.Id)
                        && (t.Status == PlanTaskStatus.Generating || PlanRunState.IsGeneratedNotSettled(t.Status))
                        && t.ReceivedPredecessors?.Changes.Any(c => c.NeededTaskId == task.Id) == true)
            .ToList();
        if (dependents.Count == 0) return Array.Empty<DependentDrift>();

        if (task.TaskRecordId is not { } run || await _snapshots.LoadAsync(run, ct) is not { } final)
        {
            Serilog.Log.Warning("[Plan] The final change set of task {Task} could not be read; the tasks that used it are not checked.", task.Id);
            return Array.Empty<DependentDrift>();
        }

        int number = PlanRunState.Number(plan, task);
        return dependents
            .Select(d => new DependentDrift(d.Id, PredecessorDrift.Compare(d.ReceivedPredecessors!, task.Id, number, final)))
            .Where(d => d.Causes.Count > 0)
            .ToList();
    }
}
