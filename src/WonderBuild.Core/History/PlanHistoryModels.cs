using System;
using System.Collections.Generic;
using WonderBuild.Core.Models;

namespace WonderBuild.Core.History;

/// <summary>Where a planned task stands. Stale arrives with phase 2 (chaining before apply).</summary>
public enum PlanTaskStatus
{
    Pending,
    Generating,
    Staged,
    Applied,
    Rejected,
    Failed,
    Cancelled,

    // Waiting on the user: a task it depends on was rejected (regenerate against the original files, or drop).
    Paused,

    // The user dropped it after a task it needed was rejected: nothing of it reaches the files. Appended: persisted by name.
    Dropped,

    // Staged, and the user declared its change set final (decision 42); it still settles as Applied or Rejected. Appended.
    Completed
}

/// <summary>Where a plan stands as a whole (docs/plan-feature.md, decision 19).</summary>
public enum PlanState
{
    // From the planning call, being edited; it never runs or resumes until approved.
    Draft,

    // Approved by the user: its tasks run.
    Approved,

    // Replaced by a revision (a newer plan whose RevisedFromPlanId names this one); read-only, never resumed.
    Corrected,

    // A draft the user discarded: kept in history, read-only, never approved or resumed. Appended: persisted by name.
    Discarded
}

/// <summary>
/// A challenge on the plan root, shaped as a task's challenge (category, description, severity). <see cref="PassToTasks"/>
/// is the user's choice to have it handled by the tasks: it is added to every task's prompt when the task runs.
/// </summary>
public sealed record PlanRootChallenge(string Category, string Description, string Severity, bool PassToTasks = false)
{
    public PlanRootChallenge() : this(string.Empty, string.Empty, string.Empty)
    {
    }
}

/// <summary>
/// A goal broken into contained tasks. The plan is saved when it is created and after every task state change, so it
/// can be resumed (see docs/plan-feature.md).
/// </summary>
public sealed record PlanRecord(
    Guid Id,
    Guid SessionId,
    string Goal,
    DateTime CreatedAtUtc,
    DateTime UpdatedAtUtc,
    string? DefaultProfileName,
    string? DefaultReasoningLevel,

    // The large-outline (AST) confirmation, asked once per plan rather than once per task.
    bool LargeOutlineConfirmed,
    IReadOnlyList<PlannedTask> Tasks,

    // The plan root: difficulty, approach (how the goal is sliced and why) and challenges.
    string? ChallengeLevel = null,
    string? Approach = null,
    IReadOnlyList<PlanRootChallenge>? Challenges = null,
    PlanState State = PlanState.Draft,

    // The plan this one revises (that one is marked Corrected), and the history record of the planning call.
    Guid? RevisedFromPlanId = null,
    Guid? PlanningTaskId = null,

    // The direction the user picked for the plan's graph ("LeftToRight" / "TopDown"); null lets the view choose.
    string? GraphLayoutOrientation = null,

    // The one change bookmarked across all of the plan's tasks; null when none is.
    PlanChangeBookmark? BookmarkedChange = null,

    // How the planner wrote the task prompts (a PlanTaskPromptStyle name); a re-plan uses it. Null: a plan from before
    // the choice existed, re-planned with the prompt bar's current choice.
    string? TaskPromptStyle = null
)
{
    public PlanRecord() : this(Guid.Empty, Guid.Empty, string.Empty, DateTime.UtcNow, DateTime.UtcNow, null, null, false, Array.Empty<PlannedTask>())
    {
    }
}

/// <summary>
/// The change the user bookmarked in a plan: <see cref="TaskId"/> is the planned task (<see cref="PlannedTask.Id"/>)
/// whose change set holds it, <see cref="ScopeId"/> and <see cref="MutationId"/> its <see cref="ScopedMutationId"/>.
/// </summary>
public sealed record PlanChangeBookmark(Guid TaskId, string ScopeId, string MutationId)
{
    public PlanChangeBookmark() : this(Guid.Empty, string.Empty, string.Empty)
    {
    }

    public static PlanChangeBookmark For(Guid taskId, ScopedMutationId change) => new(taskId, change.ScopeId, change.MutationId);

    /// <summary>True when it marks <paramref name="change"/> of task <paramref name="taskId"/>; false when it is incomplete.</summary>
    public bool Marks(Guid taskId, ScopedMutationId change) =>
        taskId == TaskId && !string.IsNullOrWhiteSpace(MutationId) && new ScopedMutationId(ScopeId, MutationId) == change;
}

/// <summary>
/// One task of a plan. <see cref="Prompt"/> is the planned, editable prompt; the prompt as sent lives on the
/// task's <see cref="TaskRecord"/>. <see cref="ExpectedFiles"/> is the plan's prediction, <see cref="ActualFiles"/>
/// what the run touched: a task's own discovery may pick other files, and overlap checks compare the real sets.
/// </summary>
public sealed record PlannedTask(
    Guid Id,
    int Order,
    string Prompt,

    // Overrides the plan's default profile; each task may use its own model.
    string? ProfileName,
    string? ReasoningLevel,
    IReadOnlyList<Guid>? DependsOn,

    // Kept so saved plans read; always false now: the model is not asked (plan-feature.md, decision 49).
    bool CanRunInParallel,
    IReadOnlyList<string>? ExpectedFiles,
    IReadOnlyList<string>? ActualFiles,
    PlanTaskStatus Status,

    // The run's history record, once the task ran.
    Guid? TaskRecordId,

    // Display label, the planner's difficulty (Trivial..Complex), and the validator's notes (e.g. an unknown path).
    string? Title = null,
    string? ChallengeLevel = null,
    IReadOnlyList<string>? Warnings = null,

    // The planner's own id (t1, t2, ...), so a re-plan can refer to the task.
    string? DraftId = null,

    // Kept as it is by a re-plan (restored in code, not left to the model). Tasks that already ran are always kept.
    bool IsPinned = false,

    // Its changes were applied but left new errors, so the plan waits before the next task: the user fixes them (a clean
    // follow-up releases the plan) or continues anyway. Set only while other tasks are left to run.
    bool HoldsForErrors = false,

    // The expected files the planner said the task creates (they are not in the workspace yet), so the view can mark
    // them as new rather than warn that they are missing.
    IReadOnlyList<string>? NewFiles = null,

    // What the run received of the tasks it needs that were not on disk yet (decision 41), saved when it starts, so a
    // later check can compare it with how those tasks settled (step 2.7). Null: nothing was received.
    PredecessorFingerprint? ReceivedPredecessors = null,

    // Stale (decision 43): a task it needs changed after this task used it; one cause per line. The task stays Staged or
    // Completed; it is no chaining base until it is regenerated or applied. Null: not stale.
    string? StaleReason = null,

    // Craft radar: the planner flagged this slice with [Craft] as having a self-contained core algorithm.
    bool IsCraftCandidate = false,

    // Craftsman's Stub: run this task with the stub-the-core prompts (scaffold types and wiring; stub the core body).
    bool UseCraftStub = false,

    // What a revise or regenerate asked of the task's next run, saved with the Pending state it set and cleared in the
    // write that starts the run, so neither a restart nor a failed start loses it. Null: a plain run.
    PlanTaskStartRequest? StartRequest = null,

    // The planner's one sentence on what to try once the task is applied, shown to the user (the task's card, its editor,
    // Inspection Focus's completion card); never sent to the task's run. Null: none (plans saved before it existed).
    string? Check = null
)
{
    public PlannedTask() : this(Guid.Empty, 0, string.Empty, null, null, null, false, null, null, PlanTaskStatus.Pending, null)
    {
    }
}

/// <summary>
/// A revised change set's note and the run it revises (<see cref="RevisedRunId"/>), or a run written without the changes
/// of the tasks it needs (<see cref="WithoutEarlierChanges"/>).
/// </summary>
public sealed record PlanTaskStartRequest(string? RevisionNote, Guid? RevisedRunId, bool WithoutEarlierChanges)
{
    public PlanTaskStartRequest() : this(null, null, false)
    {
    }
}

/// <summary>
/// The predecessor changes a plan task's prompt carried when it started: each change with its state then and a hash of
/// its content, plus <see cref="Hash"/> over all of them, so one comparison says whether anything differs.
/// </summary>
public sealed record PredecessorFingerprint(string Hash, IReadOnlyList<ReceivedPredecessorChange> Changes)
{
    public PredecessorFingerprint() : this(string.Empty, Array.Empty<ReceivedPredecessorChange>())
    {
    }
}

/// <summary>
/// One change of a needed task as it was sent: its task, its scoped id, its state then and a hash of its action, file,
/// anchor and code, plus its file and symbol to name it (null in records saved before step 2.7) and its action (null in
/// records saved before decision 50).
/// </summary>
public sealed record ReceivedPredecessorChange(Guid NeededTaskId, string ScopeId, string MutationId, string State, string ContentHash, string? FilePath = null, string? Symbol = null, string? Action = null)
{
    public ReceivedPredecessorChange() : this(Guid.Empty, string.Empty, string.Empty, string.Empty, string.Empty)
    {
    }
}
