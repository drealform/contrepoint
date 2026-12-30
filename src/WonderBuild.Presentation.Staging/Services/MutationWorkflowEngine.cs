using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Serilog;
using WonderBuild.Core.Ipc;
using WonderBuild.Core.Ipc.Contracts;
using WonderBuild.Core.Models;
using WonderBuild.Presentation.Abstractions;

namespace WonderBuild.Presentation.Staging.Services;

public sealed class MutationWorkflowEngine : IMutationWorkflowEngine
{
    private readonly IMutationStagingDispatcher _stagingDispatcher;
    private readonly IDiagnosticsLogSink? _logSink;
    private readonly Func<string?>? _applyBlockedReason;
    private readonly Func<string?, string?>? _conflictHint;
    private readonly FileBaselineStore? _baselines;
    private readonly object _gate = new();

    // INVARIANT: one transition at a time per engine (arm, direct apply, disarm, mark done, discard). Each checks the
    // armed change, waits on the editor, then updates it; two run together would both see nothing armed and both arm.
    // The editor's events do not wait here: they arrive while a transition waits on the editor and only take _gate.
    private readonly SemaphoreSlim _transitions = new(1, 1);

    // The arm whose locate is in the editor now (under _gate), and whether an editor event already settled it: the
    // editor completes an empty new file, or a delete whose file is gone, before it answers the locate.
    private Guid? _armInFlightToken;
    private bool _armInFlightSettled;
    private Guid? _disarmInFlightToken;

    // The direct apply in the editor now, and how often another run took the engine over (both under _gate).
    private Guid? _applyInFlightToken;
    private int _takeovers;

    // Why the last Arm & Locate found nothing in the editor (the editor's reason), for the status line; under _gate.
    private (ScopedMutationId Id, string Reason)? _lastLocateFailure;

    private readonly List<MutationItemState> _items = new();

    // INVARIANT: only the armed change's id is kept; its state and token are read from _items, so there is no second
    // copy to go stale (a token swapped by a locate again, a state an editor event set).
    private ScopedMutationId? _currentlyArmedId;

    public MutationItemState? CurrentlyArmedItem
    {
        get
        {
            lock (_gate) return ArmedItemLocked();
        }
        private set
        {
            lock (_gate) _currentlyArmedId = value?.Id;
            ArmedItemChanged?.Invoke(value);
        }
    }

    /// <summary>The armed change as _items holds it now, or null (the caller holds _gate).</summary>
    private MutationItemState? ArmedItemLocked() =>
        _currentlyArmedId is { } id ? _items.FirstOrDefault(i => i.Id.Equals(id)) : null;

    public IReadOnlyList<MutationItemState> Items
    {
        get
        {
            lock (_gate) return _items.ToList();
        }
    }

    public event Action<MutationItemState>? ItemStateChanged;
    public event Action<MutationItemState?>? ArmedItemChanged;

    /// <param name="applyBlockedReason">
    /// Why no change of this engine may be applied now (its task needs another task applied first, decision 37), or null.
    /// Checked where every apply starts: arming (applied on save) and direct apply.
    /// </param>
    /// <param name="baselines">The task's change baselines, sent with each change and refreshed when one is applied.</param>
    public MutationWorkflowEngine(
        IMutationStagingDispatcher stagingDispatcher,
        IDiagnosticsLogSink? logSink = null,
        Func<string?>? applyBlockedReason = null,
        Func<string?, string?>? conflictHint = null,
        FileBaselineStore? baselines = null)
    {
        _stagingDispatcher = stagingDispatcher ?? throw new ArgumentNullException(nameof(stagingDispatcher));
        _logSink = logSink;
        _applyBlockedReason = applyBlockedReason;
        _conflictHint = conflictHint;
        _baselines = baselines;
    }

    /// <summary>A conflict's reason with the hint for its file (a plan task's predecessor changes there, step 2.7), if any.</summary>
    private string? WithConflictHint(string? reason, MutationItemState target) =>
        _conflictHint?.Invoke(target.FilePath) is not { } hint ? reason
        : string.IsNullOrWhiteSpace(reason) ? hint
        : $"{reason} {hint}";

    /// <summary>True, with the reason logged, when applying is blocked now.</summary>
    private bool IsApplyBlocked(MutationItemState target)
    {
        if (_applyBlockedReason?.Invoke() is not { } blocked) return false;
        _logSink?.AppendLog($"[Workflow] '{target.TargetSymbol}' not applied: {blocked}");
        return true;
    }

    /// <summary>
    /// INVARIANT: a Manual change is never armed or applied, whoever asks: the user does it, and only Mark Done or Reject
    /// settles it. True, with the reason logged, for such a change.
    /// </summary>
    private bool IsDoneByHand(MutationItemState target)
    {
        if (!target.Action.IsManual()) return false;
        _logSink?.AppendLog($"[Workflow] '{target.TargetSymbol}' not armed or applied: a Manual change is done by the user.");
        return true;
    }

    public void InitializeChangeSet(IEnumerable<MutationItemState> items)
    {
        ArgumentNullException.ThrowIfNull(items);

        MutationItemState? armedToNotify;
        (string MutationId, Guid Token)? droppedPeripheralArm = null;
        lock (_gate)
        {
            var previousArmedId = _currentlyArmedId;
            var previousToken = ArmedItemLocked()?.CurrentArmSessionToken;
            // INVARIANT: a held arm token survives a sync. The projection never carries one, and an arm or apply in
            // flight holds it on its item so an early editor event finds the change (see FindEventTarget).
            var heldTokens = new Dictionary<ScopedMutationId, Guid?>();
            foreach (var held in _items.Where(i => i.CurrentArmSessionToken.HasValue)) heldTokens[held.Id] = held.CurrentArmSessionToken;
            _items.Clear();
            _items.AddRange(items.Select(i =>
                i.CurrentArmSessionToken == null && heldTokens.TryGetValue(i.Id, out var held) ? i with { CurrentArmSessionToken = held } : i));

            if (previousArmedId.HasValue)
            {
                var matchingItem = _items.FirstOrDefault(i => i.Id.Equals(previousArmedId.Value));
                if (matchingItem != null && (matchingItem.State == MutationLifecycleState.Armed || previousToken.HasValue))
                {
                    int idx = _items.FindIndex(i => i.Id.Equals(matchingItem.Id));
                    _items[idx] = matchingItem with
                    {
                        State = MutationLifecycleState.Armed,
                        CurrentArmSessionToken = previousToken
                    };
                }
                else
                {
                    _currentlyArmedId = null;
                    if (previousToken.HasValue && _disarmInFlightToken != previousToken)
                    {
                        droppedPeripheralArm = (previousArmedId.Value.MutationId, previousToken.Value);
                    }
                }
            }

            armedToNotify = ArmedItemLocked();
        }

        ArmedItemChanged?.Invoke(armedToNotify);

        if (droppedPeripheralArm is { } dropped)
        {
            _ = DisarmPeripheralBackgroundAsync(dropped.MutationId, dropped.Token);
        }
    }

    /// <summary>Runs <paramref name="transition"/> once no other transition of this engine is running.</summary>
    private async Task<T> OneTransitionAsync<T>(Func<Task<T>> transition, CancellationToken ct)
    {
        await _transitions.WaitAsync(ct);
        try
        {
            return await transition();
        }
        finally
        {
            _transitions.Release();
        }
    }

    private Task OneTransitionAsync(Func<Task> transition, CancellationToken ct) =>
        OneTransitionAsync(async () => { await transition(); return true; }, ct);

    public bool IsArming
    {
        get { lock (_gate) return _armInFlightToken != null; }
    }

    // INVARIANT: the change releases the token when its outcome is recorded, so this is false before that is announced:
    // what follows an apply by itself (the next plan task, a waiting switch) is not held up.
    public bool IsApplying
    {
        get { lock (_gate) return _applyInFlightToken is { } token && _items.Any(i => i.CurrentArmSessionToken == token); }
    }

    public void ForgetApplies()
    {
        lock (_gate)
        {
            _takeovers++;
            for (int i = 0; i < _items.Count; i++)
            {
                bool isArm = _items[i].Id.Equals(_currentlyArmedId) || (_armInFlightToken != null && _items[i].CurrentArmSessionToken == _armInFlightToken);
                if (!isArm) _items[i] = _items[i] with { CurrentArmSessionToken = null };
            }
        }
    }

    public Task<bool> ArmAsync(ScopedMutationId id, CancellationToken ct = default) => ArmAsync(id, bringEditorForward: true, ct);

    public Task<bool> ArmAsync(ScopedMutationId id, bool bringEditorForward, CancellationToken ct = default) =>
        OneTransitionAsync(() => ArmCoreAsync(id, bringEditorForward, ct), ct);

    /// <inheritdoc/>
    public string? LocateFailureReason(ScopedMutationId id)
    {
        lock (_gate) return _lastLocateFailure is { } failure && failure.Id.Equals(id) ? failure.Reason : null;
    }

    private async Task<bool> ArmCoreAsync(ScopedMutationId id, bool bringEditorForward, CancellationToken ct)
    {
        lock (_gate) _lastLocateFailure = null;
        var target = FindItem(id);
        if (target == null)
        {
            _logSink?.AppendLog($"[Workflow] Mutation '{id}' not found in active plan.");
            return false;
        }

        if (IsDoneByHand(target) || IsApplyBlocked(target)) return false;

        // Checked before the current arm is let go: a refused arm leaves the armed change armed.
        if (HasUnappliedFileCreationPrerequisite(target))
        {
            return false;
        }

        if (CurrentlyArmedItem != null && !CurrentlyArmedItem.Id.Equals(id))
        {
            await DisarmCoreAsync(reason: null, ct);
        }

        if (target.IsBlockedByDiscardedPrerequisite)
        {
            _logSink?.AppendLog($"[Workflow] [WARN] Arming '{target.TargetSymbol}' with discarded prerequisite: {target.StateReason}");
        }

        // The change holds the new token before the locate is sent: the editor's status event is matched by token
        // alone (see FindEventTarget) and can arrive before the locate's answer. Locate again replaces the old token.
        var armToken = Guid.NewGuid();
        var previousToken = target.CurrentArmSessionToken;
        BeginArmInFlight(id, previousToken, armToken);

        bool staged;
        string? replacedText;
        string? failureReason;
        try
        {
            var located = await _stagingDispatcher.StageAndLocateAsync(target, armToken, _baselines, ct, bringEditorForward);
            staged = located.Success;
            replacedText = located.ReplacedText;
            failureReason = located.Reason;
        }
        catch (MutationConflictException ex)
        {
            var (settledByEvent, current) = EndArmInFlight(id, armToken, restoreToken: previousToken, restore: true);
            if (!settledByEvent) MarkConflict(current ?? target, ex.Message, "Locate refused");
            return false;
        }
        catch
        {
            EndArmInFlight(id, armToken, restoreToken: previousToken, restore: true);
            throw;
        }

        if (!staged)
        {
            EndArmInFlight(id, armToken, restoreToken: previousToken, restore: true);
            string reason = string.IsNullOrWhiteSpace(failureReason) ? "The editor did not say why." : failureReason.Trim();
            lock (_gate) _lastLocateFailure = (id, reason);
            _logSink?.AppendLog($"[Workflow] Dispatcher failed to locate target '{target.TargetSymbol}': {reason}");
            return false;
        }

        var (settled, latest) = EndArmInFlight(id, armToken, restoreToken: null, restore: false);
        if (latest == null)
        {
            _logSink?.AppendLog($"[Workflow] '{target.TargetSymbol}' left the plan while it was being located.");
            return false;
        }

        if (settled)
        {
            // The editor already finished (or refused, or released) the change; that event's state stands.
            _logSink?.AppendLog($"[Workflow] '{target.TargetSymbol}' was settled by the editor while it was located: {latest.State}.");
            return latest.State == MutationLifecycleState.Applied;
        }

        var updated = latest with
        {
            State = MutationLifecycleState.Armed,
            CurrentArmSessionToken = armToken,
            StateReason = latest.IsBlockedByDiscardedPrerequisite ? latest.StateReason : null,
            ReplacedText = replacedText ?? latest.ReplacedText
        };

        UpdateItemInternal(updated);
        CurrentlyArmedItem = updated;

        // If target was previously discarded and now re-armed, unblock downstream dependents
        ReevaluateDiscardedPrerequisites(target.Id);

        _logSink?.AppendLog($"[Workflow] Armed '{target.TargetSymbol}' (Session: {armToken.ToString()[..8]}...)");
        return true;
    }

    /// <summary>Change <paramref name="id"/> takes <paramref name="armToken"/> (in place of <paramref name="previousToken"/>) for the locate now sent.</summary>
    private void BeginArmInFlight(ScopedMutationId id, Guid? previousToken, Guid armToken)
    {
        lock (_gate)
        {
            HoldArmSessionToken(id, previousToken, armToken);
            _armInFlightToken = armToken;
            _armInFlightSettled = false;
        }
    }

    /// <summary>
    /// Ends the locate begun with <paramref name="armToken"/>: whether an editor event settled the change meanwhile, and
    /// the change as it is now. <paramref name="restore"/> gives an unsettled change <paramref name="restoreToken"/> back.
    /// </summary>
    private (bool Settled, MutationItemState? Current) EndArmInFlight(ScopedMutationId id, Guid armToken, Guid? restoreToken, bool restore)
    {
        lock (_gate)
        {
            bool settled = _armInFlightToken == armToken && _armInFlightSettled;
            _armInFlightToken = null;
            _armInFlightSettled = false;
            if (restore && !settled) HoldArmSessionToken(id, armToken, restoreToken);
            return (settled, _items.FirstOrDefault(i => i.Id.Equals(id)));
        }
    }

    /// <summary>An editor event settled <paramref name="target"/>; if its locate is still in the editor, the arm must not overwrite that.</summary>
    private void NoteSettledByEditor(MutationItemState target)
    {
        lock (_gate)
        {
            if (_armInFlightToken is { } token && target.CurrentArmSessionToken == token) _armInFlightSettled = true;
        }
    }

    public Task<bool> DirectApplyAsync(ScopedMutationId id, CancellationToken ct = default) =>
        OneTransitionAsync(() => DirectApplyCoreAsync(id, ct), ct);

    private async Task<bool> DirectApplyCoreAsync(ScopedMutationId id, CancellationToken ct)
    {
        var target = FindItem(id);
        if (target == null)
        {
            _logSink?.AppendLog($"[Workflow] Mutation '{id}' not found in active plan.");
            return false;
        }

        if (IsDoneByHand(target) || IsApplyBlocked(target)) return false;

        if (HasUnappliedFileCreationPrerequisite(target))
        {
            return false;
        }

        if (CurrentlyArmedItem != null && !CurrentlyArmedItem.Id.Equals(id))
        {
            await DisarmCoreAsync(reason: null, ct);
        }

        // The editor also reports the apply as a status event carrying this token, which is matched by token alone
        // (see FindEventTarget), so the change holds the token while the apply runs.
        bool tokenIsNew = !target.CurrentArmSessionToken.HasValue;
        var sessionToken = target.CurrentArmSessionToken ?? Guid.NewGuid();
        int takeovers;
        lock (_gate)
        {
            if (tokenIsNew) HoldArmSessionToken(id, null, sessionToken);
            _applyInFlightToken = sessionToken;
            takeovers = _takeovers;
        }

        try
        {
            return await ApplyInEditorAsync(id, target, sessionToken, tokenIsNew, takeovers, ct);
        }
        finally
        {
            lock (_gate) _applyInFlightToken = null;
        }
    }

    private async Task<bool> ApplyInEditorAsync(ScopedMutationId id, MutationItemState target, Guid sessionToken, bool tokenIsNew, int takeovers, CancellationToken ct)
    {
        ApplyMutationResultPayload applyResult;
        try
        {
            applyResult = await _stagingDispatcher.DirectApplyAsync(target, sessionToken, _baselines, ct);
        }
        catch
        {
            if (tokenIsNew) HoldArmSessionToken(id, sessionToken, null);
            throw;
        }

        bool takenOver;
        lock (_gate) takenOver = _takeovers != takeovers;
        if (!takenOver && CurrentlyArmedItem?.Id.Equals(id) == true)
        {
            CurrentlyArmedItem = null;
        }

        // A sync during the apply may have dropped the change (another alternative chosen, a new result), or another run may
        // have taken the session over: its outcome is reported, but it is not written back into a set that no longer holds it.
        var current = FindItem(id);
        if (takenOver || current == null)
        {
            _logSink?.AppendLog($"[Workflow] '{target.TargetSymbol}' left the plan while it was being applied ({(applyResult.Success ? "applied" : "not applied")}).");
            return applyResult.Success;
        }
        // The same sync may have brought a newer copy, which the one read before the apply must not overwrite.
        target = current;

        if (!applyResult.Success)
        {
            string failureReason = !string.IsNullOrWhiteSpace(applyResult.Reason)
                ? applyResult.Reason
                : "Direct apply failed verification.";
            if (applyResult.FailureStage == ApplyFailureStages.Unconfirmed)
            {
                // The change keeps its token for a late event, but the apply is over (see IsApplying).
                lock (_gate) _applyInFlightToken = null;
                return MarkUnconfirmed(id, target, sessionToken, failureReason);
            }

            MarkConflict(target, failureReason, "Direct apply aborted");
            return false;
        }

        var updated = target with
        {
            State = MutationLifecycleState.Applied,
            CurrentArmSessionToken = null,
            StateReason = applyResult.Reason ?? "Applied directly",
            ReplacedText = applyResult.ReplacedText ?? target.ReplacedText
        };

        // The editor's status event for this apply usually arrives before this response. It has then recorded the next
        // baseline, with the file it names, and released the arm token; a second record would find nothing sent for
        // the change and only log a warning.
        bool recordedByStatusEvent = target.State == MutationLifecycleState.Applied && target.CurrentArmSessionToken != sessionToken;
        if (!recordedByStatusEvent)
        {
            _baselines?.RecordApplied(target.Id, reportedFilePath: null, applyResult.NextBaselineText, ItemsWith(updated));
        }

        UpdateItemInternal(updated);
        ReevaluateDiscardedPrerequisites(target.Id);

        _logSink?.AppendLog($"[Workflow] Directly applied '{target.TargetSymbol}'.");
        return true;
    }

    public Task<bool> DisarmAsync(CancellationToken ct = default) =>
        DisarmAsync(reason: null, ct);

    public Task<bool> DisarmAsync(string? reason, CancellationToken ct = default) =>
        OneTransitionAsync(() => DisarmCoreAsync(reason, ct), ct);

    /// <summary>
    /// Immediately clears the currently armed change and dispatches the peripheral disarm in the background.
    /// Use on synchronous queue switches where awaiting <see cref="DisarmAsync(string?, CancellationToken)"/> is not possible.
    /// </summary>
    public void DisarmImmediately(string? reason = null)
    {
        MutationItemState? reverted;
        (string MutationId, Guid Token)? peripheral = null;
        string effectiveReason = reason ?? "Disarmed";

        lock (_gate)
        {
            var armed = ArmedItemLocked();
            if (armed == null) return;

            if (armed.CurrentArmSessionToken is { } token && _disarmInFlightToken != token)
            {
                peripheral = (armed.Id.MutationId, token);
            }

            reverted = armed with
            {
                State = MutationLifecycleState.Ready,
                CurrentArmSessionToken = null,
                StateReason = effectiveReason
            };
            ReplaceItemLocked(reverted);
            _currentlyArmedId = null;
        }

        RaiseItemStateChanged([reverted]);
        ArmedItemChanged?.Invoke(null);
        _logSink?.AppendLog($"[Workflow] Disarmed '{reverted.TargetSymbol}' ({effectiveReason}).");

        if (peripheral is { } p)
        {
            _ = DisarmPeripheralBackgroundAsync(p.MutationId, p.Token);
        }
    }

    private async Task DispatchPeripheralDisarmAsync(string mutationId, Guid armToken, CancellationToken ct)
    {
        lock (_gate) _disarmInFlightToken = armToken;
        try
        {
            await _stagingDispatcher.DisarmPeripheralAsync(mutationId, armToken, ct);
        }
        finally
        {
            lock (_gate)
            {
                if (_disarmInFlightToken == armToken) _disarmInFlightToken = null;
            }
        }
    }

    private async Task DisarmPeripheralBackgroundAsync(string mutationId, Guid token)
    {
        try
        {
            await DispatchPeripheralDisarmAsync(mutationId, token, CancellationToken.None);
        }
        catch (Exception ex)
        {
            Log.Warning(ex, "[Workflow] Peripheral disarm dispatch ignored: peripheral may already be disconnected.");
        }
    }

    private async Task<bool> DisarmCoreAsync(string? reason, CancellationToken ct)
    {
        var armed = CurrentlyArmedItem;
        if (armed == null)
        {
            MutationItemState? clean = null;
            lock (_gate)
            {
                var orphan = _items.FirstOrDefault(i => i.State == MutationLifecycleState.Armed);
                if (orphan != null)
                {
                    clean = orphan with
                    {
                        State = MutationLifecycleState.Ready,
                        CurrentArmSessionToken = null,
                        StateReason = reason ?? "Disarmed"
                    };
                    ReplaceItemLocked(clean);
                }
            }
            if (clean != null) RaiseItemStateChanged([clean]);
            return true;
        }

        if (armed.CurrentArmSessionToken.HasValue)
        {
            try
            {
                await DispatchPeripheralDisarmAsync(armed.Id.MutationId, armed.CurrentArmSessionToken.Value, ct);
            }
            catch (Exception ex)
            {
                Log.Warning(ex, "[Workflow] Peripheral disarm dispatch ignored: peripheral may already be disconnected.");
            }
        }

        if (AfterTheEditor(armed, "disarmed") is not { } current) return true;
        string effectiveReason = reason ?? "Disarmed by user";

        var reverted = current with
        {
            State = MutationLifecycleState.Ready,
            CurrentArmSessionToken = null,
            StateReason = effectiveReason
        };

        UpdateItemInternal(reverted);
        CurrentlyArmedItem = null;

        _logSink?.AppendLog($"[Workflow] Disarmed '{armed.TargetSymbol}' ({effectiveReason}).");
        return true;
    }

    public Task MarkDoneAsync(ScopedMutationId id, CancellationToken ct = default) =>
        OneTransitionAsync(() => MarkDoneCoreAsync(id, ct), ct);

    private async Task MarkDoneCoreAsync(ScopedMutationId id, CancellationToken ct)
    {
        var target = FindItem(id);
        if (target == null) return;
        if (IsApplyBlocked(target)) return; // marked done counts as applied, so it keeps the apply order too

        if (CurrentlyArmedItem is { } armed && armed.Id.Equals(id))
        {
            if (armed.CurrentArmSessionToken is { } armToken)
            {
                await DispatchPeripheralDisarmAsync(target.Id.MutationId, armToken, ct);
            }
            CurrentlyArmedItem = null;
        }

        if (AfterTheEditor(target, "marked done") is not { } current) return;
        var applied = current with
        {
            State = MutationLifecycleState.Applied,
            IsManuallyOverridden = true,
            CurrentArmSessionToken = null,
            StateReason = "Marked done manually"
        };

        UpdateItemInternal(applied);
        _logSink?.AppendLog($"[Workflow] Mutation '{target.TargetSymbol}' marked as Applied (Manual Done).");
    }

    public Task DiscardAsync(ScopedMutationId id, CancellationToken ct = default) =>
        OneTransitionAsync(() => DiscardCoreAsync(id, ct), ct);

    private async Task DiscardCoreAsync(ScopedMutationId id, CancellationToken ct)
    {
        var target = FindItem(id);
        if (target == null) return;

        if (CurrentlyArmedItem is { } armed && armed.Id.Equals(id))
        {
            if (armed.CurrentArmSessionToken is { } armToken)
            {
                await DispatchPeripheralDisarmAsync(target.Id.MutationId, armToken, ct);
            }
            CurrentlyArmedItem = null;
        }

        if (AfterTheEditor(target, "discarded") is not { } current) return;
        var discarded = current with
        {
            State = MutationLifecycleState.Discarded,
            IsManuallyOverridden = true,
            CurrentArmSessionToken = null,
            StateReason = "Discarded by user"
        };

        UpdateItemInternal(discarded);
        CascadeDiscardPrerequisites(current);
        _logSink?.AppendLog($"[Workflow] Mutation '{target.TargetSymbol}' Discarded.");
    }

    public async Task LocateAgainAsync(CancellationToken ct = default)
    {
        var armed = CurrentlyArmedItem;
        if (armed != null)
        {
            await ArmAsync(armed.Id, ct);
        }
    }

    public void HandleStatusEvent(MutationStatusEventPayload statusEvent)
    {
        ArgumentNullException.ThrowIfNull(statusEvent);

        var target = FindEventTarget(statusEvent.MutationId, statusEvent.ArmSessionToken);
        if (target == null)
        {
            Log.Warning("[Workflow] Ignored status event {State} for '{MutationId}': no change here holds arm token {Token}.",
                statusEvent.State, statusEvent.MutationId, statusEvent.ArmSessionToken);
            return;
        }

        var newState = statusEvent.State switch
        {
            MutationState.Applied => MutationLifecycleState.Applied,
            MutationState.Conflict => MutationLifecycleState.Conflict,
            MutationState.Skipped => MutationLifecycleState.Discarded,
            _ => target.State
        };

        if (statusEvent.State is MutationState.Applied or MutationState.Conflict or MutationState.Skipped) NoteSettledByEditor(target);

        var updated = target with
        {
            State = newState,
            CurrentArmSessionToken = newState == MutationLifecycleState.Applied ? null : target.CurrentArmSessionToken,
            StateReason = newState == MutationLifecycleState.Conflict ? WithConflictHint(statusEvent.Reason, target) : statusEvent.Reason
        };

        if (newState == MutationLifecycleState.Applied)
        {
            _baselines?.RecordApplied(target.Id, statusEvent.FilePath, statusEvent.NextBaselineText, ItemsWith(updated));
        }
        UpdateItemInternal(updated);

        if (newState == MutationLifecycleState.Applied && CurrentlyArmedItem?.Id.Equals(target.Id) == true)
        {
            CurrentlyArmedItem = null;
        }

        _logSink?.AppendLog($"[Workflow] IDE reported '{target.TargetSymbol}': {newState} ({statusEvent.Reason ?? "Saved"})");
    }

    public void HandleDisarmEvent(MutationDisarmedEventPayload disarmEvent)
    {
        ArgumentNullException.ThrowIfNull(disarmEvent);

        var target = FindEventTarget(disarmEvent.MutationId, disarmEvent.ArmSessionToken);
        if (target == null) return;
        NoteSettledByEditor(target);

        var updated = target with
        {
            State = MutationLifecycleState.Ready,
            CurrentArmSessionToken = null,
            StateReason = $"Editor released: {disarmEvent.Reason}"
        };

        UpdateItemInternal(updated);

        if (CurrentlyArmedItem?.Id.Equals(target.Id) == true)
        {
            CurrentlyArmedItem = null;
        }

        _logSink?.AppendLog($"[Workflow] Editor passively disarmed '{target.TargetSymbol}' (Reason: {disarmEvent.Reason}).");
    }

    /// <summary>The editor refused <paramref name="target"/>: it becomes a conflict with the reason (and its file's hint).</summary>
    /// <summary>
    /// The editor did not answer the apply in time: it may still have applied it. The change is a conflict until the
    /// editor says otherwise, and keeps the apply's arm token so the editor's late status event settles it. One that
    /// event already settled as applied stays applied.
    /// </summary>
    /// <returns>Whether the change is applied.</returns>
    private bool MarkUnconfirmed(ScopedMutationId id, MutationItemState target, Guid sessionToken, string reason)
    {
        if (FindItem(id) is { State: MutationLifecycleState.Applied } current && current.CurrentArmSessionToken != sessionToken)
        {
            return true;
        }

        UpdateItemInternal(target with
        {
            State = MutationLifecycleState.Conflict,
            CurrentArmSessionToken = sessionToken,
            StateReason = WithConflictHint(reason, target)
        });
        _logSink?.AppendLog($"[Workflow] [UNCONFIRMED] Direct apply of '{target.TargetSymbol}' not confirmed by the editor: {reason}");
        return false;
    }

    private void MarkConflict(MutationItemState target, string reason, string what)
    {
        UpdateItemInternal(target with
        {
            State = MutationLifecycleState.Conflict,
            CurrentArmSessionToken = null,
            StateReason = WithConflictHint(reason, target)
        });
        _logSink?.AppendLog($"[Workflow] [CONFLICT] {what} for '{target.TargetSymbol}': {reason}");
    }

    /// <summary>The items as they are once <paramref name="updated"/> replaces its current state.</summary>
    private IReadOnlyList<MutationItemState> ItemsWith(MutationItemState updated)
    {
        lock (_gate) return _items.Select(i => i.Id.Equals(updated.Id) ? updated : i).ToList();
    }

    /// <summary>
    /// <paramref name="before"/> as the set holds it now, after the editor was asked about it, or null, logged, when a
    /// sync dropped it meanwhile (another alternative chosen, a new result): its outcome is not written back into a
    /// set that no longer holds it, and a sync's newer copy is not overwritten with the one read before.
    /// </summary>
    private MutationItemState? AfterTheEditor(MutationItemState before, string what)
    {
        if (FindItem(before.Id) is { } current) return current;
        _logSink?.AppendLog($"[Workflow] '{before.TargetSymbol}' left the plan while it was being {what}.");
        return null;
    }

    private MutationItemState? FindItem(ScopedMutationId id)
    {
        lock (_gate) return _items.FirstOrDefault(i => i.Id.Equals(id));
    }

    /// <summary>
    /// The change an editor event is about, or null. An event that names an arm token is about the change holding that
    /// token and no other: mutation ids recur across tasks and alternatives, so an id alone must not pick a change. A
    /// token no change holds is another session's or a stale one. An event without a token can only be about the armed
    /// change.
    /// </summary>
    private MutationItemState? FindEventTarget(string mutationId, Guid? armSessionToken)
    {
        lock (_gate)
        {
            if (armSessionToken is { } token && token != Guid.Empty)
            {
                return _items.FirstOrDefault(i => i.CurrentArmSessionToken == token);
            }

            return ArmedItemLocked() is { } armed &&
                   string.Equals(armed.Id.MutationId, mutationId, StringComparison.OrdinalIgnoreCase)
                ? armed
                : null;
        }
    }

    /// <summary>
    /// Swaps the arm token of change <paramref name="id"/> from <paramref name="expected"/> to <paramref name="token"/>;
    /// nothing changes when it holds another. The token is not shown, so listeners are not told.
    /// </summary>
    private void HoldArmSessionToken(ScopedMutationId id, Guid? expected, Guid? token)
    {
        lock (_gate)
        {
            int index = _items.FindIndex(i => i.Id.Equals(id));
            if (index >= 0 && _items[index].CurrentArmSessionToken == expected)
            {
                _items[index] = _items[index] with { CurrentArmSessionToken = token };
            }
        }
    }

    private bool HasUnappliedFileCreationPrerequisite(MutationItemState target)
    {
        if (target.DependsOn.Count == 0) return false;

        lock (_gate)
        {
            var missingPrereq = PrerequisiteChain.FindBlockingFileCreation(
                target,
                i => i.Id.MutationId,
                id => _items.FirstOrDefault(i => string.Equals(i.Id.MutationId, id, StringComparison.OrdinalIgnoreCase)),
                i => i.DependsOn,
                i => i.Action == MutationAction.CreateFile && i.State != MutationLifecycleState.Applied);

            if (missingPrereq != null)
            {
                _logSink?.AppendLog($"[Workflow] Cannot arm '{target.TargetSymbol}': Prerequisite file creation '{missingPrereq.FilePath}' not yet applied.");
                return true;
            }
        }

        return false;
    }

    private void CascadeDiscardPrerequisites(MutationItemState discardedTarget)
    {
        var changed = new List<MutationItemState>();
        lock (_gate)
        {
            var visited = new HashSet<ScopedMutationId>();
            var queue = new Queue<MutationItemState>();
            queue.Enqueue(discardedTarget);

            while (queue.Count > 0)
            {
                var current = queue.Dequeue();

                var dependents = _items
                    .Where(i => i.DependsOn.Contains(current.Id.MutationId, StringComparer.OrdinalIgnoreCase) &&
                                !visited.Contains(i.Id) &&
                                i.State != MutationLifecycleState.Applied &&
                                i.State != MutationLifecycleState.Discarded)
                    .ToList();

                foreach (var child in dependents)
                {
                    visited.Add(child.Id);

                    var flagged = child with
                    {
                        IsBlockedByDiscardedPrerequisite = true,
                        StateReason = $"Prerequisite '{current.TargetSymbol}' was discarded."
                    };

                    ReplaceItemLocked(flagged);
                    changed.Add(flagged);
                    queue.Enqueue(flagged);
                }
            }
        }

        RaiseItemStateChanged(changed);
    }

    private void ReevaluateDiscardedPrerequisites(ScopedMutationId restoredId)
    {
        var changed = new List<MutationItemState>();
        lock (_gate)
        {
            var downstream = _items
                .Where(i => i.IsBlockedByDiscardedPrerequisite &&
                            i.DependsOn.Contains(restoredId.MutationId, StringComparer.OrdinalIgnoreCase))
                .ToList();

            foreach (var child in downstream)
            {
                bool stillHasDiscardedPrereq = _items.Any(p =>
                    child.DependsOn.Contains(p.Id.MutationId, StringComparer.OrdinalIgnoreCase) &&
                    p.State == MutationLifecycleState.Discarded);

                if (!stillHasDiscardedPrereq)
                {
                    var unblocked = child with
                    {
                        IsBlockedByDiscardedPrerequisite = false,
                        StateReason = null
                    };
                    ReplaceItemLocked(unblocked);
                    changed.Add(unblocked);
                }
            }
        }

        RaiseItemStateChanged(changed);
    }

    // INVARIANT: ItemStateChanged is never raised while _gate is held. Its listeners marshal to the UI thread and wait
    // (Dispatcher.Invoke), and the UI thread reads Items and CurrentlyArmedItem under _gate: an event raised under the
    // lock from any other thread would deadlock. A path that updates items under the lock collects them and raises the
    // events, in the same order, once it has released the lock (RaiseItemStateChanged).
    private void UpdateItemInternal(MutationItemState item)
    {
        lock (_gate) ReplaceItemLocked(item);
        RaiseItemStateChanged([item]);
    }

    /// <summary>Puts <paramref name="item"/> in place of its current state (the caller holds _gate and raises the event after).</summary>
    private void ReplaceItemLocked(MutationItemState item)
    {
        int index = _items.FindIndex(i => i.Id.Equals(item.Id));
        if (index >= 0) _items[index] = item;
        else _items.Add(item);
    }

    /// <summary>Tells the listeners about <paramref name="changed"/>, in order; never called with _gate held.</summary>
    private void RaiseItemStateChanged(IReadOnlyList<MutationItemState> changed)
    {
        System.Diagnostics.Debug.Assert(!Monitor.IsEntered(_gate), "ItemStateChanged must not be raised while _gate is held.");
        foreach (var item in changed) ItemStateChanged?.Invoke(item);
    }
}