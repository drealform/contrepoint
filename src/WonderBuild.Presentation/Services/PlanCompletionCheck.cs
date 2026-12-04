using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using WonderBuild.Core.History;
using WonderBuild.Core.Plans;

namespace WonderBuild.Presentation.Services;

/// <summary>
/// What happens when a plan task's change set becomes final: it entered Completed, Applied or Rejected (decisions 39,
/// 42). The check returns, for each task that used its changes, how they differ (decision 44);
/// <see cref="PlanCoordinator"/> saves the result with the task's new status (restart, stale mark, warning). Called under
/// the coordinator's gate, with the plan about to be saved, so it must not call back into the coordinator.
/// </summary>
public interface IPlanCompletionCheck
{
    Task<IReadOnlyList<DependentDrift>> TaskCompletedAsync(PlanRecord plan, PlannedTask task, CancellationToken ct = default);
}

/// <summary>Nothing to check: no task receives another's changes before they are applied (chaining off or removed).</summary>
public sealed class NoPlanCompletionCheck : IPlanCompletionCheck
{
    public Task<IReadOnlyList<DependentDrift>> TaskCompletedAsync(PlanRecord plan, PlannedTask task, CancellationToken ct = default) =>
        Task.FromResult<IReadOnlyList<DependentDrift>>(Array.Empty<DependentDrift>());
}
