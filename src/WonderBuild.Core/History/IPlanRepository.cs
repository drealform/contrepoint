using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace WonderBuild.Core.History;

/// <summary>Plans in history. Implemented by the same store as <see cref="ISessionRepository"/>.</summary>
public interface IPlanRepository
{
    Task<PlanRecord?> GetPlanAsync(Guid id, CancellationToken ct = default);

    /// <summary>The session's plans, newest first.</summary>
    Task<IReadOnlyList<PlanRecord>> ListPlansAsync(Guid sessionId, CancellationToken ct = default);

    Task SavePlanAsync(PlanRecord plan, CancellationToken ct = default);

    /// <summary>Saves <paramref name="plans"/> together: all of them or none (a revision and the plan it retires).</summary>
    Task SavePlansAsync(IReadOnlyList<PlanRecord> plans, CancellationToken ct = default);

    /// <summary>Deletes the plan; its tasks stay in history as standalone tasks (their PlanId is cleared).</summary>
    Task DeletePlanAsync(Guid planId, CancellationToken ct = default);

    /// <summary>
    /// The task records that ran as part of the plan, in run order. The planning call also carries the plan id but is
    /// not one of its tasks; it is <see cref="PlanRecord.PlanningTaskId"/>.
    /// </summary>
    Task<IReadOnlyList<TaskRecord>> ListPlanTasksAsync(Guid planId, CancellationToken ct = default);
}
