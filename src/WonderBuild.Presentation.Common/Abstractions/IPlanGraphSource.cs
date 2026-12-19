using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Threading;
using System.Threading.Tasks;
using WonderBuild.Core.History;
using WonderBuild.Core.Models;

namespace WonderBuild.Presentation.Abstractions;

/// <summary>
/// One task of the plan shown in the staging graph (docs/plan-feature.md, step 1.9). The graph node wraps it; its
/// other members (title, prompt, status, commands) are read by the shells' templates from the concrete view model.
/// </summary>
public interface IPlanTaskNode : INotifyPropertyChanged
{
    Guid Id { get; }
    int Number { get; }
    string Title { get; }

    /// <summary>The earlier tasks this one builds on (drawn as edges).</summary>
    IReadOnlyList<Guid> NeedIds { get; }

    /// <summary>The run's history record, once the task ran.</summary>
    Guid? TaskRecordId { get; }

    /// <summary>Generating or staged: its change set is the one in the staging area, nested under its node.</summary>
    bool IsActive { get; }

    /// <summary>It ran and was settled: its saved change set can be shown, read-only, under its node.</summary>
    bool HasSettledRun { get; }

    /// <summary>What to try once the task is applied (the planner's one sentence); null when it has none.</summary>
    string? Check => null;
}

/// <summary>A plan shown in the staging graph and the Linear Codex instead of a task's change set.</summary>
public interface IPlanGraphSource : INotifyPropertyChanged
{
    Guid? PlanId { get; }

    IReadOnlyList<IPlanTaskNode> TaskNodes { get; }

    /// <summary>The plan root's challenges; category Alternative marks a different approach.</summary>
    IReadOnlyList<PlanChallenge> RootChallenges { get; }

    /// <summary>The user acted on a challenge: an Alternative re-plans with it, any other one starts a re-plan note.</summary>
    void OnChallengeChosen(PlanChallenge challenge);

    /// <summary>The user may choose which challenges the tasks are told to handle (an editable draft).</summary>
    bool CanPassChallengesToTasks => false;

    /// <summary>The challenge is added to every task's prompt when the task runs.</summary>
    bool IsPassedToTasks(PlanChallenge challenge) => false;

    /// <summary>Passes the challenge to the tasks, or stops passing it; ignored when it cannot be changed.</summary>
    void SetPassedToTasks(PlanChallenge challenge, bool pass)
    {
    }

    /// <summary>
    /// The graph direction the user picked for this plan ("LeftToRight" / "TopDown", the staging layout's names); null
    /// when none was picked. It belongs to the plan, so it holds across all of its tasks.
    /// </summary>
    string? GraphLayoutOrientation => null;

    /// <summary>Stores the picked direction on the plan (null clears it); saved in any plan state.</summary>
    void SetGraphLayoutOrientation(string? orientation)
    {
    }

    /// <summary>The one change bookmarked across the plan's tasks; null when none is.</summary>
    PlanChangeBookmark? BookmarkedChange => null;

    /// <summary>Stores the bookmark on the plan, replacing any other (null clears it); saved in any plan state.</summary>
    void SetBookmarkedChange(PlanChangeBookmark? bookmark)
    {
    }

    /// <summary>Tasks were added, removed, reordered, re-linked or changed state: the graph is rebuilt.</summary>
    event Action? StructureChanged;

    /// <summary>
    /// The user is removing the task with this id (Remove task), raised before <see cref="StructureChanged"/> rebuilds the
    /// graph without it: its card may disintegrate.
    /// </summary>
    event Action<Guid>? TaskRemovedByUser
    {
        add { }
        remove { }
    }
}

/// <summary>The saved change set of a task's run, for showing it read-only under its plan task.</summary>
public interface IPlanTaskSnapshotSource
{
    Task<TaskGraphSnapshot?> LoadAsync(Guid taskRecordId, CancellationToken ct = default);
}
