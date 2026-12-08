namespace WonderBuild.Presentation.Staging.ViewModels.Graph;

/// <summary>What a staging-graph edge means.</summary>
public enum StagingEdgeKind
{
    /// <summary>Parent → child containment (root → hub, hub → item, parent → file, plan → task, task → change set).</summary>
    Structure,

    /// <summary>A file → its changes, chained in apply order.</summary>
    FileThread,

    /// <summary>A change in one file → a change in another file that needs it (prerequisite → dependent).</summary>
    Dependency,

    /// <summary>A plan task → a task that needs it.</summary>
    PlanNeed,

    /// <summary>Reflexion Divergence: a real code dependency or call site absent from the mapped architecture.</summary>
    Divergence,

    /// <summary>
    /// The Architecture map's hop out of a flow: a step → another project (or back in), a step ↔ the room it opens or is
    /// entered from, a flow → the flow it hands over to. A kind of its own, so restyling plan links never changes it.
    /// </summary>
    ArchHop
}
