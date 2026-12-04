using System.Collections.Generic;
using System.Linq;

namespace WonderBuild.Core.Models;

public enum TaskSettlementResult
{
    /// <summary>Some change still waits for the user (pending, ready, armed, or a failed apply in Conflict).</summary>
    NotSettled,

    /// <summary>Every change is applied or discarded, and at least one was applied (marked done counts as applied).</summary>
    Applied,

    /// <summary>Every change was discarded.</summary>
    Rejected
}

/// <summary>
/// Whether a staged task is finished: every change is in a final state. A plan moves to its next task only then.
/// A change blocked by a discarded prerequisite is not final: the user can still apply or discard it.
/// </summary>
public static class TaskSettlement
{
    public static TaskSettlementResult Evaluate(IReadOnlyCollection<MutationItemState> items)
    {
        if (items.Count == 0) return TaskSettlementResult.NotSettled;
        if (items.Any(i => i.State is not (MutationLifecycleState.Applied or MutationLifecycleState.Discarded)))
        {
            return TaskSettlementResult.NotSettled;
        }

        return items.Any(i => i.State == MutationLifecycleState.Applied)
            ? TaskSettlementResult.Applied
            : TaskSettlementResult.Rejected;
    }
}
