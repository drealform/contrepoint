#nullable enable
using WonderBuild.Core.Ipc;
using WonderBuild.Presentation.Common.Interop;
using WonderBuild.Core.Configuration;
using WonderBuild.Presentation.Common.Abstractions;
using WonderBuild.Presentation.Staging.Services;

namespace WonderBuild.Presentation.Staging.Coordination;

/// <summary>
/// What the user does with a change: Arm &amp; Locate, direct Apply, disarm, mark done and reject. Each action checks the
/// change is ready first (one guard for all) and reports the outcome on the status line.
/// </summary>
public sealed class StagingActions
{
    private readonly TaskStagingSession _session;
    private readonly StagingStatus _status;
    private readonly DirectApplyLimitDecorator _directApplyLimit;
    private readonly IUiDispatcher _dispatcher;
    private readonly ICueSoundPlayer? _cueSounds;
    private readonly Action<MutationVertex>? _directlyApplied;
    private readonly IUserSettingsSource _settings;
    private readonly Func<EditorKeys?>? _editorKeys;

    /// <param name="directlyApplied">Hears each change a direct apply wrote (what "Show last applied" shows).</param>
    /// <param name="editorKeys">The attached editor's keys for the hints; null, or keys it does not name, mean the OS's usual keys.</param>
    public StagingActions(
        TaskStagingSession session,
        StagingStatus status,
        DirectApplyLimitDecorator directApplyLimit,
        IUiDispatcher dispatcher,
        IUserSettingsSource settings,
        ICueSoundPlayer? cueSounds,
        Action<MutationVertex>? directlyApplied = null,
        Func<EditorKeys?>? editorKeys = null)
    {
        _editorKeys = editorKeys;
        _settings = settings ?? throw new ArgumentNullException(nameof(settings));
        _session = session;
        _status = status;
        _directApplyLimit = directApplyLimit;
        _dispatcher = dispatcher;
        _cueSounds = cueSounds;
        _directlyApplied = directlyApplied;
    }

    /// <summary>Arm &amp; Locate: the editor selects the target and the user pastes (or deletes) and saves.</summary>
    /// <param name="bringEditorForward">False leaves the editor behind the app (the Arm Chain's next change).</param>
    public async Task<bool> ArmAsync(ScopedMutationId id, bool bringEditorForward = true)
    {
        if (FindReady(id) is not { } node || IsDoneByHand(node) || IsApplyBlocked(node)) return false;

        if (!await _session.Engine.ArmAsync(id, bringEditorForward))
        {
            // INVARIANT: this arm's own reason comes first; a Conflict state may be left from an earlier refusal.
            if (_session.Engine.LocateFailureReason(id) is { } notFound)
            {
                // The editor found nothing to arm (the anchor is gone): said where Peek says it, with the editor's reason.
                string message = $"Could not locate '{node.TargetSymbol}' in {Path.GetFileName(node.FilePath)}: {notFound}";
                _status.Report("WARN", message);
                ShowRefusal(node, message);
            }
            else if (_session.Engine.Items.FirstOrDefault(i => i.Id.Equals(id)) is { State: MutationLifecycleState.Conflict, StateReason: { } reason })
            {
                // The editor refused because the code changed since: the engine holds its reason on the conflict.
                _status.Report($"[CONFLICT] '{node.TargetSymbol}': {reason}");
            }
            else
            {
                _status.Report($"Failed to arm {node.TargetSymbol}.");
                ShowRefusal(node, "Could not arm this change. The Diagnostics tab has the details.");
            }
            return false;
        }

        _status.Report($"[{node.Action}] {WhatToDoNext(node)}");
        PlayArmCue(node);
        return true;
    }

    // A deletion has nothing to paste, so it keeps its own distinct cue.
    private void PlayArmCue(MutationVertex node) =>
        _cueSounds.PlayIfEnabled(_settings.Current, node.Action.IsDeletion() ? CueSound.Delete : CueSound.Locate);

    /// <summary>Applies the change in the editor and saves it, unless the "Limit Direct Apply" setting holds the task back.</summary>
    public async Task<bool> DirectApplyAsync(ScopedMutationId id)
    {
        if (FindReady(id) is not { } node || IsDoneByHand(node) || IsApplyBlocked(node)) return false;

        if (_directApplyLimit.BlockReason(_session) is { } blocked)
        {
            node.DirectApplyBlockedReason = blocked;
            _status.Report($"[WARN] {blocked}");
            ShowRefusal(node, blocked);
            return false;
        }

        bool applied = await _session.Engine.DirectApplyAsync(id);
        if (applied) _directlyApplied?.Invoke(node);
        _status.Report(applied
            ? $"[{node.Action}] Applied '{node.TargetSymbol}' directly and saved."
            : $"[CONFLICT] '{node.TargetSymbol}': {FailureReason(node)}");
        if (!applied && node.State != MutationState.Conflict) ShowRefusal(node, FailureReason(node));
        return applied;
    }

    /// <summary>Releases the armed change; <paramref name="id"/> limits the reset to that change.</summary>
    public async Task DisarmAsync(ScopedMutationId? id = null, string? reason = null)
    {
        await (reason != null ? _session.Engine.DisarmAsync(reason) : _session.Engine.DisarmAsync());

        _dispatcher.Invoke(() =>
        {
            var active = id is { } one
                ? _session.Queue.Find(one) is { State: MutationState.Active or MutationState.Copied } armed ? new[] { armed } : Array.Empty<MutationVertex>()
                : _session.ActiveQueue.Where(m => m.State is MutationState.Active or MutationState.Copied).ToArray();
            foreach (var vertex in active) vertex.State = MutationState.Pending;

            _session.RefreshCompletion();
            _session.NotifyChanged();
        });
    }

    public Task MarkDoneAsync(ScopedMutationId id) => _session.Engine.MarkDoneAsync(id);

    /// <summary>Rejects a change and discards it in the workflow engine, moving its card to the rejected drawer.</summary>
    public async Task RejectAsync(ScopedMutationId id, Action onGraphChanged)
    {
        if (_session.Queue.Find(id) is { } vertex && !vertex.IsRejected)
        {
            _dispatcher.Invoke(() =>
            {
                AnnounceRejected(vertex);
                StagingGraphMutationManipulator.ToggleRejectMutation(_session.Graph, vertex, () =>
                {
                    _session.RefreshCompletion();
                    onGraphChanged();
                    _session.NotifyChanged();
                });
            });
        }

        await _session.Engine.DiscardAsync(id);
    }

    /// <summary>The user rejected <paramref name="vertex"/>: its card may disintegrate before it moves to the rejected list.</summary>
    private void AnnounceRejected(MutationVertex vertex)
    {
        if (_session.Graph is { } graph && graph.ContainsVertex(vertex)) graph.AnnounceRemovedByUser(new IStagingVertex[] { vertex });
    }

    /// <summary>Rejects a change, or brings a rejected one back.</summary>
    public void ToggleReject(ScopedMutationId id, Action onGraphChanged)
    {
        if (_session.Queue.Find(id) is not { } vertex) return;
        SetRejected(vertex, !vertex.IsRejected, onGraphChanged);
    }

    /// <summary>Rejects every change that is neither applied nor already left out (rejected or skipped).</summary>
    public void RejectOpen(Action onGraphChanged)
    {
        foreach (var vertex in _session.ActiveQueue.Where(m => !m.IsApplied && !m.IsRejected && m.State != MutationState.Skipped).ToList())
        {
            SetRejected(vertex, true, onGraphChanged);
        }
    }

    /// <summary>
    /// Brings every rejected change back, ready to apply. A change left out as Skipped counts too: history saved before
    /// rejections were recorded keeps a rejected change only as Skipped.
    /// </summary>
    public void RestoreRejected(Action onGraphChanged)
    {
        foreach (var vertex in _session.ActiveQueue.Where(m => m.IsRejected).ToList()) SetRejected(vertex, false, onGraphChanged);

        var skipped = _session.ActiveQueue.Where(m => m.State == MutationState.Skipped).ToList();
        if (skipped.Count == 0) return;
        foreach (var vertex in skipped)
        {
            vertex.State = MutationState.Pending;
            ClearBlocksOnRestored(vertex);
        }

        _session.SyncEngine();
        _session.RefreshCompletion();
        onGraphChanged();
        _session.NotifyChanged();
    }

    /// <summary>
    /// A rejected change is discarded by the engine (which marks it Skipped). Brought back, it is pending again and the
    /// changes that waited on it are no longer blocked, so the engine offers it to apply.
    /// </summary>
    private void SetRejected(MutationVertex vertex, bool rejected, Action onGraphChanged)
    {
        if (vertex.IsRejected == rejected) return;

        if (!rejected)
        {
            if (vertex.State == MutationState.Skipped) vertex.State = MutationState.Pending;
            ClearBlocksOnRestored(vertex);
        }
        else
        {
            AnnounceRejected(vertex);
        }

        StagingGraphMutationManipulator.ToggleRejectMutation(_session.Graph, vertex, () =>
        {
            _session.RefreshCompletion();
            onGraphChanged();
            _session.NotifyChanged();
        });

        if (rejected) _ = _session.Engine.DiscardAsync(vertex.ScopedId);
        else _session.SyncEngine();
    }

    /// <summary>Changes blocked only by <paramref name="restored"/> (or other prerequisites that are back) are unblocked.</summary>
    private void ClearBlocksOnRestored(MutationVertex restored)
    {
        var leftOut = _session.ActiveQueue
            .Where(m => !ReferenceEquals(m, restored) && (m.IsRejected || m.State == MutationState.Skipped))
            .Select(m => m.Id)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        foreach (var blocked in _session.ActiveQueue.Where(m => m.IsBlockedByDiscardedPrerequisite))
        {
            if (blocked.DependsOn.Any(leftOut.Contains)) continue;
            blocked.IsBlockedByDiscardedPrerequisite = false;
            blocked.DiscardedPrerequisiteWarning = null;
        }
    }

    /// <summary>A Manual change has nothing for the editor: the status line and the change say what to do instead.</summary>
    private bool IsDoneByHand(MutationVertex node)
    {
        if (!node.IsManual) return false;
        _status.Report($"[{node.Action}] '{node.TargetSymbol}': {MutationHints.DoneByHand}");
        ShowRefusal(node, MutationHints.DoneByHand);
        return true;
    }

    /// <summary>The session's task needs another task applied first (decision 37): the status line says which.</summary>
    private bool IsApplyBlocked(MutationVertex node)
    {
        if (_session.ApplyBlockedReason is not { } blocked) return false;
        _status.Report($"[WARN] {blocked}");
        ShowRefusal(node, blocked);
        return true;
    }

    /// <summary>The reason on the change itself: Inspection Focus covers the status line.</summary>
    private void ShowRefusal(MutationVertex node, string? reason) => _dispatcher.Invoke(() => node.RefusalText = reason);

    /// <summary>The change, when it exists and its code has arrived; otherwise the reason goes to the status line and the change.</summary>
    private MutationVertex? FindReady(ScopedMutationId id)
    {
        if (string.IsNullOrWhiteSpace(id.MutationId))
        {
            _status.Report("ERROR", "Target ID is empty.");
            return null;
        }

        if (_session.Queue.Find(id) is not { } node)
        {
            _status.Report("ERROR", $"Target '{id}' not found.");
            return null;
        }

        // A delete needs no code: it waits only while its generation runs, which can still correct the anchor. After a task
        // that was cut off nothing arrives any more, and Load skips deletes, so waiting would refuse it for good.
        if (node.ReplacementCode == null && (node.IsSynthesizing || !node.IsDeleteAction))
        {
            _status.Report("WARN", $"Target '{id}' is still loading code...");
            ShowRefusal(node, "The code of this change is still being generated. Try again when it is there.");
            return null;
        }

        ShowRefusal(node, null); // a new try: the last one's reason goes

        return node;
    }

    /// <summary>What the user does next in the editor: the action in words, the editor's keys for it in brackets.</summary>
    private string WhatToDoNext(MutationVertex node) => WhatToDoNext(node.Action, node.ReplacementCode, EditorKeyHints.For(_editorKeys));

    internal static string WhatToDoNext(MutationAction action, string? replacementCode, EditorKeyHints keys) => action switch
    {
        MutationAction.DeleteFile => "DELETE FILE: confirm 'Move to Trash' in the prompt.",
        MutationAction.CreateFile when string.IsNullOrWhiteSpace(replacementCode) => "Empty file created; nothing to paste (clipboard unchanged).",
        MutationAction.CreateFile => $"New file initialized. Paste, then save ({keys.Paste}, then {keys.Save}).",
        MutationAction.ReplaceFile => $"Full file selected & armed. Paste to replace the whole file ({keys.Paste}).",
        MutationAction.DeleteBlock or MutationAction.DeleteSymbol => $"DELETE: delete the highlighted code, then save ({keys.Delete}, then {keys.Save}). Do not paste (clipboard unchanged).",
        MutationAction.InsertBefore => $"Insertion line selected & armed. Paste to insert before anchor ({keys.Paste}).",
        _ => $"Anchor focused & armed. Paste to apply ({keys.Paste})."
    };

    private static string FailureReason(MutationVertex node) =>
        !string.IsNullOrWhiteSpace(node.ErrorMessage)
            ? node.ErrorMessage
            : node.DiscardedPrerequisiteWarning ?? "Direct apply refused or reverted by AST guard.";
}
