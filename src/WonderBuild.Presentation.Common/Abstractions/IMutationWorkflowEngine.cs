using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using WonderBuild.Core.Ipc;
using WonderBuild.Core.Models;

namespace WonderBuild.Presentation.Abstractions;

public interface IMutationWorkflowEngine
{
    /// <summary>
    /// The mutation currently armed and tracked in the IDE, or null if none.
    /// Exactly one mutation can be armed at any time.
    /// </summary>
    MutationItemState? CurrentlyArmedItem { get; }

    /// <summary>A locate is in the editor: its change is about to be the armed one, but is not yet.</summary>
    bool IsArming => false;

    /// <summary>A direct apply is in the editor and its outcome is not recorded yet; false again before that outcome is announced.</summary>
    bool IsApplying => false;

    /// <summary>
    /// Ordered list of all staged mutations in the active task/plan.
    /// </summary>
    IReadOnlyList<MutationItemState> Items { get; }

    /// <summary>
    /// Triggered whenever an item's lifecycle state or payload updates.
    /// </summary>
    event Action<MutationItemState>? ItemStateChanged;

    /// <summary>
    /// Triggered when the active armed target changes (or becomes null).
    /// </summary>
    event Action<MutationItemState?>? ArmedItemChanged;

    /// <summary>
    /// Arms the target mutation: cancels any prior arming session, writes code to clipboard,
    /// sets armSessionToken, and instructs VS Code Hands to navigate and decorate.
    /// </summary>
    Task<bool> ArmAsync(ScopedMutationId id, CancellationToken ct = default);

    /// <summary>Arms as <see cref="ArmAsync(ScopedMutationId, CancellationToken)"/>; false for <paramref name="bringEditorForward"/> leaves the editor behind the app.</summary>
    Task<bool> ArmAsync(ScopedMutationId id, bool bringEditorForward, CancellationToken ct = default) => ArmAsync(id, ct);

    /// <summary>
    /// Why the last Arm &amp; Locate of <paramref name="id"/> found nothing in the editor (the editor's reason, e.g. the
    /// anchor is gone), or null when it did not fail that way. Cleared by the next arm.
    /// </summary>
    string? LocateFailureReason(ScopedMutationId id) => null;

    /// <summary>
    /// Directly applies the target mutation into the IDE file and saves it without the copy-paste flow.
    /// </summary>
    Task<bool> DirectApplyAsync(ScopedMutationId id, CancellationToken ct = default);

    /// <summary>
    /// Disarms the currently armed mutation gracefully and informs VS Code Hands.
    /// </summary>
    Task<bool> DisarmAsync(CancellationToken ct = default);

    /// <summary>
    /// Disarms the currently armed mutation with an explicit state transition reason (e.g. host disconnect).
    /// </summary>
    Task<bool> DisarmAsync(string? reason, CancellationToken ct = default);

    /// <summary>
    /// Immediately clears the currently armed mutation and dispatches peripheral disarm without awaiting it.
    /// </summary>
    void DisarmImmediately(string? reason = null) => _ = DisarmAsync(reason);

    /// <summary>
    /// Manually marks a mutation as Applied (Done), releasing any active editor locks
    /// and unlocking downstream dependent items.
    /// </summary>
    Task MarkDoneAsync(ScopedMutationId id, CancellationToken ct = default);

    /// <summary>
    /// Discards a mutation, marking it skipped and notifying downstream dependencies.
    /// </summary>
    Task DiscardAsync(ScopedMutationId id, CancellationToken ct = default);

    /// <summary>
    /// Re-focuses the IDE and re-copies the snippet to clipboard if the user clicked away.
    /// </summary>
    Task LocateAgainAsync(CancellationToken ct = default);

    /// <summary>
    /// Loads a set of mutations into the workflow engine from a materialized plan.
    /// </summary>
    void InitializeChangeSet(IEnumerable<MutationItemState> items);

    /// <summary>
    /// Another run takes the engine over: the outcome of a direct apply still in the editor, or unconfirmed, is no longer
    /// written here. Change ids recur across runs, so the new run's change of the same id would get it.
    /// </summary>
    void ForgetApplies() { }

    /// <summary>
    /// Processes incoming passive status/disarm events from the IDE peripheral.
    /// </summary>
    void HandleStatusEvent(MutationStatusEventPayload statusEvent);
    void HandleDisarmEvent(MutationDisarmedEventPayload disarmEvent);
}
