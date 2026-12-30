using System;
using System.Collections.Generic;
using WonderBuild.Core.History;
using WonderBuild.Core.Llm;
using WonderBuild.Core.Models;

namespace WonderBuild.Presentation.Abstractions;

/// <summary>
/// One staging session as a run sees it: the calls the prompt pipeline makes while a run fills its session. For the
/// selected session they behave exactly like the staging area's own members; for another session they build its graph
/// and engine without touching the view, the plan overlay, the status line or the queue-changed event.
/// </summary>
public interface IStagingRunTarget
{
    /// <summary>The run the session is bound to; null while no run was started or restored in it.</summary>
    Guid? RunId { get; }

    /// <summary>Whether the session is the one shown.</summary>
    bool IsSelected { get; }

    /// <summary>What the panels show for the session's run (answer, phase, token usage) whenever the session is selected.</summary>
    RunDisplayState Display { get; }

    /// <summary>How many changes the session's engine holds (what is staged for the run).</summary>
    int StagedItemCount { get; }

    ChangeSet? CurrentChangeSet { get; }

    /// <summary>The session's changes as its workflow engine holds them (what settles the run's plan task).</summary>
    IReadOnlyList<MutationItemState> Items { get; }

    /// <summary>
    /// Why the session's changes may not be applied now (its plan task needs another task applied first); null when they
    /// may. Arming and direct apply refuse while it is set; a new run bound to the session clears it.
    /// </summary>
    string? ApplyBlockedReason { get; set; }

    /// <summary>
    /// Per file (forward slashes), what a failed apply of one of its changes adds to the change's reason: the plan task
    /// received changes of the tasks it needs in that file (step 2.7). A new run bound to the session clears it.
    /// </summary>
    IReadOnlyDictionary<string, string>? ConflictHints { get; set; }

    /// <summary>The session's changes applied since it was loaded, as its files' change baselines saw them.</summary>
    IReadOnlyList<AppliedEdit> AppliedEdits { get; }

    /// <summary>
    /// Changes this session's changes were written on top of were applied: its change baselines move with them, so the
    /// editor does not take them for edits of the user's. Saved with the task.
    /// </summary>
    void FollowAppliedEdits(IReadOnlyList<AppliedEdit> edits);

    /// <summary>What to check on a change that replaces code an earlier plan task changed too; a change without an entry has no note.</summary>
    void SetEarlierTaskNotes(IReadOnlyDictionary<ScopedMutationId, string> notes);

    /// <summary>Rejects every change of the session not applied or left out yet (a whole task rejected at once).</summary>
    void RejectOpen();

    /// <summary>Brings every rejected change of the session back, ready to apply (a rejected task reopened).</summary>
    void RestoreRejected();

    void Clear();
    void ShowLoadingGraph();
    /// <summary>
    /// Stages <paramref name="payload"/>; a change set it builds lists <paramref name="hydratedFiles"/> and
    /// <paramref name="keptChats"/> (what the run reported before its change set arrived), and the target files
    /// <paramref name="isOutsideScope"/> flags (marked on the graph, never blocked).
    /// </summary>
    ChangeSet? AcceptPayload(
        object payload,
        IReadOnlyList<string>? hydratedFiles = null,
        IReadOnlyList<KeptChatHandle>? keptChats = null,
        Func<string, bool>? isOutsideScope = null);

    /// <summary>
    /// The run loaded more files after its change set arrived (Phase 2): the change set, and so its snapshot, lists
    /// <paramref name="files"/> (every file the run loaded so far). Nothing while the session holds no change set.
    /// </summary>
    void UpdateHydratedFiles(IReadOnlyList<string> files);

    /// <summary>
    /// The run kept another proxy chat after its change set arrived (a Phase 2 chat, a re-plan): the change set, and
    /// so its snapshot, lists <paramref name="chats"/> (every chat the run kept so far). Nothing while the session holds
    /// no change set.
    /// </summary>
    void UpdateKeptChats(IReadOnlyList<KeptChatHandle> chats);

    /// <summary>
    /// The run finished with <paramref name="baselines"/> for its target files: the session keeps each one it holds no
    /// newer copy of (an apply may already have refreshed it). Nothing while the session holds no change set.
    /// </summary>
    void UpdateFileBaselines(IReadOnlyList<FileBaseline> baselines);
    void StreamAskResponse(string userPrompt, string partialResponse, string modelName = "", IReadOnlyList<string>? attachedFiles = null);

    void MountAskResponse(
        string userPrompt,
        IReadOnlyList<IResponseSegment> segments,
        string modelName = "",
        string latencyDisplay = "",
        string tokensDisplay = "",
        bool isError = false,
        IReadOnlyList<string>? attachedFiles = null,
        bool isTaskOutcome = false);

    void FinalizeExecution();

    /// <summary>The session's snapshot; without <paramref name="rawAgentResponse"/> the run's last known answer is kept.</summary>
    TaskGraphSnapshot? CaptureGraphSnapshot(string? rawAgentResponse = null);
}
