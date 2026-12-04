using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using WonderBuild.Core.History;
using WonderBuild.Core.Models;

namespace WonderBuild.Presentation.Abstractions;

public interface IStagingAreaCoordinator
{
    event Action? OnMutationQueueStateChanged;
    /// <summary>The shown change set's Revise: the same task again, changed as the note says.</summary>
    event Action<string>? RevisionRequested;

    /// <summary>Quick Ask about a change (its id), or about the change set as a whole (null): docs/quick-ask.md.</summary>
    event Action<ScopedMutationId?>? QuickAskRequested;

    /// <summary>Asks Quick Ask to open on <paramref name="change"/>, or on the change set when null.</summary>
    void RequestQuickAsk(ScopedMutationId? change);
    event Action<string>? StatusReported;
    event Action<IMutationVertexProjection>? MutationFocusRequested;
    event Action<MutationItemState>? ItemStateChanged;
    event Action<MutationItemState?>? ArmedItemChanged;
    event Action<IReadOnlyList<string>>? HydrationFilesRequested;

    /// <summary>
    /// Raised each time the loaded plan becomes settled: nothing is left to apply (every mutation is applied, skipped,
    /// rejected, conflicted or failed) and at least one was applied.
    /// </summary>
    event Action? ChangeSetSettled;

    /// <summary>Raised when the user asks to fix the errors shown by <see cref="ShowCorrection"/>.</summary>
    event Action? FixErrorsRequested;

    /// <summary>A plan task's node was opened (double-click): the shell shows the task's editor.</summary>
    event Action<IPlanTaskNode>? PlanTaskFocusRequested;

    /// <summary>
    /// Shows <paramref name="plan"/> in the graph (null shows the staging area's own graph again): the plan root, its
    /// tasks, and under the running task its change set (docs/plan-feature.md, step 1.9).
    /// </summary>
    void ShowPlan(IPlanGraphSource? plan);

    /// <summary>The plan shown in the graph, if any.</summary>
    IPlanGraphSource? ShownPlan { get; }

    /// <summary>
    /// How a live run's session is put on screen the way opening its task does (history and staging then name the same
    /// run). The plan graph uses it when the user opens a task, or acts on a change that needs its session shown (arming,
    /// the editor, Quick Ask, Revise). Throws when the run cannot be shown now (e.g. a change is armed). Set once by the app.
    /// </summary>
    void SetLiveRunSelector(Func<Guid, Task> showRun);

    ChangeSet? CurrentChangeSet { get; }
    bool HasArmedMutations { get; }
    object? StagingGraph { get; }

    /// <summary>The current change set's own graph, without a plan shown around it.</summary>
    object? ChangeSetGraph { get; }
    IReadOnlyList<IMutationVertexProjection> OrderedMutationQueue { get; }
    MutationItemState? CurrentlyArmedItem { get; }

    IMutationVertexProjection? GetNextPendingMutation();

    /// <summary>Whether any loaded change is available to open in Inspection Focus (in the selected session, or in an active live task of the shown plan).</summary>
    bool CanFocusFirstMutation();

    /// <summary>
    /// Resolves the first change to open in Inspection Focus. When a plan is shown, prefers an armed change in the
    /// selected session, then pending/conflicted changes in active live plan tasks (unblocked first, selected session
    /// first, then plan order), then any focusable change in active tasks, then fallback in the selected session.
    /// Selects the target's live session first when it is not currently selected; returns null if none is available or
    /// switching fails.
    /// </summary>
    Task<IMutationVertexProjection?> PrepareFirstAvailableMutationAsync(CancellationToken ct = default);

    /// <summary>
    /// Raised when any session's changes, queue or graph state changed (shown or not), with that session; a selection
    /// switch alone does not raise it. History keeps each session's snapshot in its run's record from it.
    /// </summary>
    event Action<IStagingRunTarget>? SessionStateChanged;

    /// <summary>The run the selected session is bound to; null when none was started or restored in it.</summary>
    Guid? SelectedRunId { get; }

    /// <summary>The selected session's run display (what the answer, phase and token panels show).</summary>
    RunDisplayState SelectedDisplay { get; }

    /// <summary>Another session was selected; raised on the UI dispatcher once the staging view shows it.</summary>
    event Action? SelectedSessionChanged;

    /// <summary>
    /// The session a run fills. Not <paramref name="inOwnSession"/>: the selected session, bound to the run (a later
    /// run replaces the binding). <paramref name="inOwnSession"/>: a new session, not selected, bound to the run.
    /// </summary>
    IStagingRunTarget BeginRun(Guid runId, Guid? planTaskId, bool inOwnSession);

    /// <summary>The live session bound to <paramref name="runId"/>, or null.</summary>
    IStagingRunTarget? ForRun(Guid runId);

    /// <summary>
    /// Shows the live session bound to <paramref name="runId"/>. False, with nothing changed, while the selection is
    /// locked (a change is armed). Throws when no live session is bound to the run.
    /// </summary>
    bool SelectRun(Guid runId);

    /// <summary>
    /// The run's session is no longer needed (its task settled, was dropped or cancelled): it is removed now, or, when it
    /// is the selected one, once another session is selected while it still holds that run. Nothing when no live session
    /// holds the run.
    /// </summary>
    void RemoveRun(Guid runId);

    void Clear();
    void ShowLoadingGraph();
    ChangeSet? AcceptPayload(object payload, IReadOnlyList<string>? hydratedFiles = null, IReadOnlyList<WonderBuild.Core.Llm.KeptChatHandle>? keptChats = null, Func<string, bool>? isOutsideScope = null);
    void RequestHydrationFiles(IReadOnlyList<string> files);
    void FinalizeExecution();
    void ShowCorrection(CorrectionStatus status);

    Task RetryMutationAsync(ScopedMutationId targetId);
    Task<bool> ArmMutationAsync(ScopedMutationId scopedId);
    Task<bool> DirectApplyMutationAsync(ScopedMutationId scopedId);
    Task DisarmMutationAsync(string? reason = null);
    Task MarkDoneMutationAsync(ScopedMutationId scopedId);
    Task DiscardMutationAsync(ScopedMutationId scopedId);
    Task LocateAgainMutationAsync();
    Task<bool> PeekInEditorAsync(IMutationVertexProjection mutation, CancellationToken ct = default);
    object? FindChangeSetGraphFor(IMutationVertexProjection mutation);

    /// <summary>Rejects every change of the shown task not applied or left out yet (a whole task rejected at once).</summary>
    void RejectOpenMutations();

    /// <summary>Brings every rejected change of the shown task back, ready to apply (a rejected task reopened).</summary>
    void RestoreRejectedMutations();

    TaskGraphSnapshot? CaptureGraphSnapshot(string? rawAgentResponse = null);
    void RestoreGraphSnapshot(TaskGraphSnapshot snapshot);

    /// <summary>Shows an Ask answer while it streams in.</summary>
    void StreamAskResponse(string userPrompt, string partialResponse, string modelName = "", IReadOnlyList<string>? attachedFiles = null);

    /// <summary>Shows a finished Ask answer.</summary>
    void MountAskResponse(
        string userPrompt,
        IReadOnlyList<IResponseSegment> segments,
        string modelName = "",
        string latencyDisplay = "",
        string tokensDisplay = "",
        bool isError = false,
        IReadOnlyList<string>? attachedFiles = null,
        bool isTaskOutcome = false);
}
