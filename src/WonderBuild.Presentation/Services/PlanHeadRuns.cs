using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using WonderBuild.Core.History;
using WonderBuild.Core.Plans;
using WonderBuild.Presentation.Abstractions;

namespace WonderBuild.Presentation.Services;

/// <summary>A plan's own tab: the plan it shows, and the run the staging area holds under it.</summary>
public sealed record PlanHeadRun(Guid PlanId, Guid StagedRunId);

/// <summary>
/// What a plan's own tab (its planning call) puts in the staging area. The tab shows the plan; the staging area holds a
/// run of the plan's tasks, so its changes can be applied and settle the task: the selected session's run when it is a
/// staged task's of the plan (the tab stays on what the user looks at), else the staged task first in plan order, else
/// the planning call's own record.
/// </summary>
public interface IPlanHeadRuns
{
    /// <summary>For a plan's own tab, its plan and the run to stage; null for any other tab.</summary>
    Task<PlanHeadRun?> FindAsync(Guid taskRecordId, CancellationToken ct = default);

    /// <summary>
    /// The planned task whose current run <paramref name="run"/> is (its <c>TaskRecordId</c>); null for a standalone
    /// task, a planning call, or an earlier run of a task that ran again.
    /// </summary>
    Task<Guid?> FindPlanTaskAsync(TaskRecord run, CancellationToken ct = default);
}

/// <inheritdoc />
public sealed class PlanHeadRuns : IPlanHeadRuns
{
    private readonly ISessionRepository _tasks;
    private readonly IPlanRepository _plans;
    private readonly IStagingAreaCoordinator _staging;

    public PlanHeadRuns(ISessionRepository tasks, IPlanRepository plans, IStagingAreaCoordinator staging)
    {
        _tasks = tasks ?? throw new ArgumentNullException(nameof(tasks));
        _plans = plans ?? throw new ArgumentNullException(nameof(plans));
        _staging = staging ?? throw new ArgumentNullException(nameof(staging));
    }

    public async Task<PlanHeadRun?> FindAsync(Guid taskRecordId, CancellationToken ct = default)
    {
        var record = await _tasks.GetTaskAsync(taskRecordId, ct);
        if (record?.PlanId is not { } planId || !PlanTaskRecords.IsPlanningCall(record)) return null;

        // The plan record is saved before each status change is announced, so it names the tasks staged now.
        var plan = await _plans.GetPlanAsync(planId, ct);
        var selected = _staging.SelectedRunId;
        var shown = selected is { } run && plan?.Tasks.Any(t => t.TaskRecordId == run && PlanRunState.IsGeneratedNotSettled(t.Status)) == true ? selected : null;
        var staged = plan?.Tasks.Where(t => PlanRunState.IsGeneratedNotSettled(t.Status)).OrderBy(t => t.Order).FirstOrDefault()?.TaskRecordId;
        return new PlanHeadRun(planId, shown ?? staged ?? taskRecordId);
    }

    public async Task<Guid?> FindPlanTaskAsync(TaskRecord run, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(run);
        if (run.PlanId is not { } planId || PlanTaskRecords.IsPlanningCall(run)) return null;

        var plan = await _plans.GetPlanAsync(planId, ct);
        return plan?.Tasks.FirstOrDefault(t => t.TaskRecordId == run.Id)?.Id;
    }
}
