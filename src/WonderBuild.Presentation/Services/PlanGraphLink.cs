using System;
using System.Threading;
using System.Threading.Tasks;
using WonderBuild.Core.History;
using WonderBuild.Core.Llm;
using WonderBuild.Core.Models;
using WonderBuild.Presentation.Abstractions;
using WonderBuild.Presentation.ViewModels.Components;

namespace WonderBuild.Presentation.Services;

/// <summary>
/// Decides when the plan is shown in the staging graph and the Linear Codex (docs/plan-feature.md, step 1.9): when it is
/// put in front (a new draft, its Plan tab opened, a resume) and while its tasks run; not while a typed prompt runs or
/// another history tab is open, when the staging area shows that task as usual.
/// </summary>
public sealed class PlanGraphLink : IDisposable
{
    private readonly PlanViewModel _plan;
    private readonly IStagingAreaCoordinator _staging;
    private readonly PromptPipelineCoordinator _pipeline;
    private readonly TaskSnapshotCoordinator _history;

    public PlanGraphLink(PlanViewModel plan, IStagingAreaCoordinator staging, PromptPipelineCoordinator pipeline, TaskSnapshotCoordinator history)
    {
        _plan = plan ?? throw new ArgumentNullException(nameof(plan));
        _staging = staging ?? throw new ArgumentNullException(nameof(staging));
        _pipeline = pipeline ?? throw new ArgumentNullException(nameof(pipeline));
        _history = history ?? throw new ArgumentNullException(nameof(history));

        _plan.PlanOpened += OnPlanOpened;
        _plan.PlanClosed += OnPlanClosed;
        _pipeline.TaskStarting += OnTaskStarting;
        _history.TaskOpened += OnTaskOpened;
        _staging.SetLiveRunSelector(ShowLiveRunAsync);
    }

    /// <summary>
    /// A plan graph node needs its task's live session shown: the run is staged under the plan's own tab, as a task
    /// action does, so the plan stays in front and history names the same run.
    /// </summary>
    private Task ShowLiveRunAsync(Guid runId)
    {
        var planId = _staging.ShownPlan?.PlanId ?? _plan.PlanId
                     ?? throw new InvalidOperationException("No plan is shown to stage the task's run under.");
        return ((IStagedRunSource)_history).StagePlanRunAsync(planId, runId);
    }

    public void Dispose()
    {
        _plan.PlanOpened -= OnPlanOpened;
        _plan.PlanClosed -= OnPlanClosed;
        _pipeline.TaskStarting -= OnTaskStarting;
        _history.TaskOpened -= OnTaskOpened;
    }

    private void OnPlanOpened() => _staging.ShowPlan(_plan.HasPlan ? _plan : null);

    private void OnPlanClosed() => _staging.ShowPlan(null);

    /// <summary>A task of the shown plan keeps the plan in view (its change set nests under its node); anything else hides it.</summary>
    private void OnTaskStarting(TaskStartInfo info)
    {
        // A run filling its own, unselected session leaves the shown graph as it is.
        if (_staging.ForRun(info.TaskId) is { IsSelected: false }) return;

        bool isTaskOfShownPlan = info.PromptType == PromptType.Task && info.PlanId != null && info.PlanId == _plan.PlanId;
        _staging.ShowPlan(isTaskOfShownPlan && _plan.HasPlan ? _plan : null);
    }

    /// <summary>Another tab than a plan's own shows its task; a plan's tab opens the plan (<see cref="PlanViewModel.PlanOpened"/>).</summary>
    private void OnTaskOpened(TaskRecord task) => _staging.ShowPlan(null);
}

/// <summary>Reads a settled plan task's saved change set from history.</summary>
public sealed class PlanTaskSnapshots : IPlanTaskSnapshotSource
{
    private readonly ISessionRepository _repository;

    public PlanTaskSnapshots(ISessionRepository repository)
    {
        _repository = repository ?? throw new ArgumentNullException(nameof(repository));
    }

    public async Task<TaskGraphSnapshot?> LoadAsync(Guid taskRecordId, CancellationToken ct = default)
    {
        var task = await _repository.GetTaskAsync(taskRecordId, ct);
        return string.IsNullOrWhiteSpace(task?.GraphJson) ? null : TaskSnapshotSerializer.Deserialize(task.GraphJson, task.GraphSchemaVersion);
    }
}
