using System;
using System.Collections.Generic;

namespace WonderBuild.Core.Plans;

/// <summary>How a change of a needed task differs from what the task that used it received (decision 44).</summary>
public enum PredecessorDriftKind
{
    /// <summary>Discarded (or gone from its change set) after the task used it: stale.</summary>
    Discarded,

    /// <summary>Its content (action, file, anchor, code) changed after the task used it: stale.</summary>
    Changed,

    /// <summary>Not among the changes the task received: stale.</summary>
    Unseen,

    /// <summary>Received as not applied, ended marked done without being applied: a warning only, the code is the same.</summary>
    MarkedDone
}

/// <summary>One difference, with a one-line text naming the change (task number, symbol, file).</summary>
public sealed record PredecessorDriftCause(PredecessorDriftKind Kind, string Text)
{
    /// <summary>Makes the task stale (or restarts it while it generates); otherwise it is only a warning on it.</summary>
    public bool IsStale => Kind != PredecessorDriftKind.MarkedDone;
}

/// <summary>A task that used the changes of a task whose change set became final, and how they differ.</summary>
public sealed record DependentDrift(Guid TaskId, IReadOnlyList<PredecessorDriftCause> Causes);
