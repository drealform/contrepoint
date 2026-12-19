using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using WonderBuild.Core.Llm;
using WonderBuild.Core.Orchestration.Tasks;

namespace WonderBuild.Presentation.Services;

/// <summary>One planned task to run: its planned prompt plus the plan's choices for it.</summary>
public sealed record PlanTaskRun(
    Guid PlanId,
    Guid PlannedTaskId,
    string Prompt,

    // The task's own profile and reasoning level; null uses the ones selected in the UI.
    string? ProfileName,
    string? ReasoningLevel,

    // The plan's large-outline answer (asked once per plan).
    LargeOutlinePolicy ConfirmLargeOutline,

    // Fill a new, unselected staging session instead of the selected one (the selected session and the history tab
    // shown stay as they are).
    bool InOwnSession = false,

    // Why the run's changes may not be applied yet (a task it needs is not applied, decision 37); set on its session
    // from the start, so no change can be armed before the plan sees the run end.
    string? ApplyBlockedReason = null,

    // Symbols the predecessor changes in its prompt provide (not on disk yet); soft validation counts them as known.
    IReadOnlyList<string>? PredecessorSymbols = null,

    // The task's number in its plan, named by the prompt bar while the run generates in a session not shown.
    int? TaskNumber = null,

    // Craftsman's Stub: scaffold types and wiring while stubbing the core algorithmic body (gated on EnableCraftMode).
    bool UseCraftStub = false);

/// <summary>
/// Runs a plan's tasks the way a typed prompt runs: progress on screen, the plan staged, the task in history (linked
/// to the plan). <see cref="PromptPipelineCoordinator"/> implements it.
/// </summary>
public interface IPlanTaskExecutor
{
    /// <summary>Runs the task; null when another task is already running.</summary>
    Task<TaskOutcome?> RunPlanTaskAsync(PlanTaskRun run, CancellationToken ct);

    /// <summary>Asks the user whether to send an outline larger than the threshold.</summary>
    Task<bool> ConfirmLargeOutlineAsync(int tokens, int threshold, CancellationToken ct);

    /// <summary>How many changes the live staging session of run <paramref name="runId"/> holds; 0 when no live session holds it.</summary>
    int StagedItemCount(Guid runId);

    /// <summary>
    /// Why a task may not start now (in its own session when <paramref name="inOwnSession"/>); null when it may. A task
    /// that does not run in its own session takes the selected session over and clears it, so it must not start while a
    /// change is armed there (decision 36). By default nothing holds a task.
    /// </summary>
    Task<string?> HeldReasonAsync(bool inOwnSession) => Task.FromResult<string?>(null);

    /// <summary>Raised when what held a task back has ended (the armed change was applied, discarded or disarmed).</summary>
    event Action? HoldReleased { add { } remove { } }
}

/// <summary>
/// Runs a prompt as a task-like run (Task or Bug: a change set), whatever mode the prompt toggle shows; nothing when a
/// task is running.
/// </summary>
public interface ITaskPromptRunner
{
    Task RunTaskAsync(string prompt, PromptType promptType, bool useCraftStub = false);
}

/// <summary>
/// Which run's change set the staging area holds now (one live staging session in phase 1): a run that starts, or a
/// history tab that is opened, takes the staging area over. A plan's task actions put their task's run back there and
/// act on its changes. <see cref="TaskSnapshotCoordinator"/> implements it.
/// </summary>
public interface IStagedRunSource
{
    /// <summary>The history record of the run whose changes are in the staging area; null when it is empty.</summary>
    Guid? StagedRunId { get; }

    /// <summary>
    /// Puts <paramref name="runId"/>, a run of plan <paramref name="planId"/>, in the staging area with the plan in
    /// front (its own tab selected). Throws when the staging area cannot change now (e.g. a change is armed).
    /// </summary>
    Task StagePlanRunAsync(Guid planId, Guid runId);

    /// <summary>
    /// Raised when <see cref="StagedRunId"/> changes by a history restore (a tab opened, a run put back, the session
    /// switched or cleared), only after the staging area holds that run with its restored states, so a handler may read
    /// the engine's changes as that run's. A run that starts is not announced: its changes are not there yet.
    /// </summary>
    event Action? StagedRunChanged;
}
