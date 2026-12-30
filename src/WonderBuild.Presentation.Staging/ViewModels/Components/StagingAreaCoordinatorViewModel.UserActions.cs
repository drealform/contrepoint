#nullable enable
using WonderBuild.Presentation.Segments;
using WonderBuild.Core.Configuration;
using WonderBuild.Core.History;
using WonderBuild.Core.Ipc;
using WonderBuild.Core.Ipc.Contracts;
using WonderBuild.Core.Llm;
using WonderBuild.Core.Llm.Schemas;
using WonderBuild.Core.Orchestration.Pipelines;
using WonderBuild.Core.Orchestration.Schemas;
using WonderBuild.Presentation.Common.Abstractions;
using WonderBuild.Presentation.Staging.Common;
using WonderBuild.Presentation.Staging.Coordination;
using WonderBuild.Presentation.Staging.Services;

namespace WonderBuild.Presentation.Staging.ViewModels.Components;

/// <summary>User actions and focus navigation of the staging area coordinator.</summary>
public sealed partial class StagingAreaCoordinatorViewModel
{
    // ================= USER ACTIONS =================

    public bool CanFocusFirstMutation() => FindFirstFocusable() != null;

    public async Task<IMutationVertexProjection?> PrepareFirstAvailableMutationAsync(CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        if (FindFirstFocusable() is not { } pick) return null;
        if (IsSelected(pick.Session)) return pick.Change;
        if (!await TryShowAsync(pick.Session)) return null;

        ct.ThrowIfCancellationRequested();
        return FindFocusableInSession(Session)
            ?? (Session.ActiveQueue.Contains(pick.Change) && IsFocusable(pick.Change) ? pick.Change : null);
    }

    private (TaskStagingSession Session, MutationVertex Change)? FindFirstFocusable()
    {
        if (Session.Engine.CurrentlyArmedItem is { } engineArmed
            && Session.Queue.Find(engineArmed.Id) is { IsLoaded: true } armedVertex)
        {
            return (Session, armedVertex);
        }

        if (FindMatching(Session.ActiveQueue, IsArmedLoaded) is { } armed) return (Session, armed);

        if (_planOverlay.Plan is { } plan)
        {
            var activeSessions = ActivePlanSessions(plan);
            if (FindInSessions(activeSessions, requireUnblocked: true, IsOpenLoaded) is { } unblockedOpen) return unblockedOpen;
            if (FindInSessions(activeSessions, requireUnblocked: false, IsOpenLoaded) is { } open) return open;
            if (FindInSessions(activeSessions, requireUnblocked: false, IsFocusable) is { } focusable) return focusable;
        }
        else if (FindFromCursor(Session, IsOpenLoaded) is { } open)
        {
            return (Session, open);
        }

        return FindFromCursor(Session, IsFocusable) is { } fallback ? (Session, fallback) : null;
    }

    private List<TaskStagingSession> ActivePlanSessions(IPlanGraphSource plan)
    {
        var sessions = new List<TaskStagingSession>();
        foreach (var task in plan.TaskNodes)
        {
            if (!task.IsActive) continue;
            if (SessionOf(task) is { } session && !sessions.Contains(session)) sessions.Add(session);
        }
        return sessions;
    }

    private (TaskStagingSession Session, MutationVertex Change)? FindInSessions(
        IReadOnlyList<TaskStagingSession> sessions,
        bool requireUnblocked,
        Func<MutationVertex, bool> predicate)
    {
        if (sessions.Contains(Session) && (!requireUnblocked || Session.ApplyBlockedReason == null))
        {
            if (FindFromCursor(Session, predicate) is { } selectedMatch) return (Session, selectedMatch);
        }

        foreach (var session in sessions)
        {
            if (ReferenceEquals(session, Session)) continue;
            if (requireUnblocked && session.ApplyBlockedReason != null) continue;
            if (FindFromCursor(session, predicate) is { } match) return (session, match);
        }

        return null;
    }

    private static MutationVertex? FindFocusableInSession(TaskStagingSession session) =>
        FindMatching(session.ActiveQueue, IsArmedLoaded)
        ?? FindFromCursor(session, IsOpenLoaded)
        ?? FindFromCursor(session, IsFocusable);

    // Inspection Focus starts where Arm next does: the first change after the one armed or applied last, wrapping around.
    private static MutationVertex? FindFromCursor(TaskStagingSession session, Func<MutationVertex, bool> predicate) =>
        ApplyCursor.Next(session.ActiveQueue, ApplyCursor.IndexOf(session.ActiveQueue, session.ApplyCursorAfter), predicate);

    private static MutationVertex? FindMatching(IReadOnlyList<MutationVertex> queue, Func<MutationVertex, bool> predicate)
    {
        for (int i = 0; i < queue.Count; i++)
        {
            if (predicate(queue[i])) return queue[i];
        }
        return null;
    }

    private static bool IsArmedLoaded(MutationVertex m) => m.IsLoaded && m.State is MutationState.Active or MutationState.Copied;
    private static bool IsOpenLoaded(MutationVertex m) => m.IsLoaded && ApplyCursor.IsOpen(m);
    private static bool IsFocusable(MutationVertex m) => m.IsLoaded && !m.IsRejected && m.State != MutationState.Error;

    public void InspectMutation(MutationVertex change) => ActivateVertex(change);

    public void ActivateVertex(IStagingVertex vertex)
    {
        ArgumentNullException.ThrowIfNull(vertex);
        if (vertex is MutationVertex { IsLoaded: true } change)
        {
            if (change.IsReadOnly)
            {
                MutationFocusRequested?.Invoke(change);
                return;
            }

            // The editor follows the shown session: a change of another live task's session shows that session first.
            var owner = _sessions.All.FirstOrDefault(s => ReferenceEquals(s.Queue.Find(change.ScopedId), change)) ?? Session;
            _ = RunShownAsync(owner, () =>
            {
                MutationFocusRequested?.Invoke(change);
                return Task.CompletedTask;
            });
            return;
        }

        if (vertex is PlanTaskVertex planTask)
        {
            OpenPlanTask(planTask.Task);
            return;
        }

        vertex.IsRead = !vertex.IsRead;
    }

    /// <summary>
    /// Opens a plan task's editor; a generating or staged task with a live session not shown has that session shown
    /// (the plan stays in front), so its changes are the ones the editor, Quick Ask and Revise act on.
    /// </summary>
    public void OpenPlanTask(IPlanTaskNode task)
    {
        if (task.IsActive && SessionOf(task) is { } session && !IsSelected(session)) _ = TryShowAsync(session);
        PlanTaskFocusRequested?.Invoke(task);
    }

    /// <summary>A generating or staged plan task's live session: by its run when known, else the newest bound to the task.</summary>
    private TaskStagingSession? SessionOf(IPlanTaskNode task) =>
        (task.TaskRecordId is { } run ? _sessions.Find(run) : null) ?? _sessions.FindByPlanTask(task.Id);

    /// <summary>Runs <paramref name="action"/> once <paramref name="session"/> is the shown one; nothing when it cannot be shown.</summary>
    private async Task RunShownAsync(TaskStagingSession session, Func<Task> action)
    {
        if (!await TryShowAsync(session)) return;
        await action();
    }

    /// <summary>
    /// Shows <paramref name="session"/> through the app's run selector (history and staging then agree). False, with the
    /// reason on the status line, when it cannot be shown now (a change is armed, a restore is running, ...).
    /// </summary>
    private async Task<bool> TryShowAsync(TaskStagingSession session)
    {
        if (IsSelected(session)) return true;
        try
        {
            if (_sessions.SelectionLockReason is { } locked) throw new InvalidOperationException(locked);
            if (session.RunId is not { } run) throw new InvalidOperationException("Its session holds no run.");
            var show = _showLiveRun ?? throw new InvalidOperationException("No live run selector is set (SetLiveRunSelector).");
            await show(run);
        }
        catch (Exception ex)
        {
            Services.Status.Report("WARN", $"Cannot show that task's changes: {ex.Message}");
            return false;
        }

        return IsSelected(session);
    }

    public bool IsReadOnly => false;

    public void RequestRevision(string note) => RevisionRequested?.Invoke(note);

    public void RequestRegenerate(bool withoutEarlierChanges) => RegenerateRequested?.Invoke(withoutEarlierChanges);

    public void RequestQuickAsk(ScopedMutationId? change) => QuickAskRequested?.Invoke(change);

    public Task ApplyMutationAsync(string targetId) => ApplyMutationAsync(ScopedMutationId.Direct(targetId));
    public Task ApplyMutationAsync(ScopedMutationId targetId) => ArmMutationAsync(targetId);
    public Task<bool> ArmMutationAsync(ScopedMutationId scopedId) => Services.Actions.ArmAsync(scopedId);

    public IMutationVertexProjection? NextToApply => Session.NextToApply;

    public Task<bool> ArmNextAsync(bool bringEditorForward = true) => ArmNextAsync(Session, bringEditorForward);

    Task IMutationGraphActionHandler.ArmNextAsync() => ArmNextAsync();

    /// <summary>
    /// Arm &amp; Locate on <paramref name="session"/>'s next change to apply (the one its graph marks Next), or on its
    /// armed change again: the Arm Chain arms the next change with the app in front, and Arm next then goes to it.
    /// A Manual change is only shown: the user does it, so nothing goes to the editor and the answer is false.
    /// </summary>
    private Task<bool> ArmNextAsync(TaskStagingSession session, bool bringEditorForward = true)
    {
        var services = _selected.ServicesFor(session);
        if (session.Engine.CurrentlyArmedItem is { } armed) return services.Actions.ArmAsync(armed.Id, bringEditorForward);
        if (session.NextToApply is not { } next)
        {
            services.Status.Report("Arm next: no change is left to apply in this task.");
            return Task.FromResult(false);
        }
        if (next.IsManual)
        {
            ShowManual(services, next);
            return Task.FromResult(false);
        }
        return bringEditorForward ? services.Actions.ArmAsync(next.ScopedId) : ArmInBackgroundAsync(services, next);
    }

    // The Arm Chain arms with the app in front: the graph brings the armed card into view, as Inspection Focus shows it.
    private async Task<bool> ArmInBackgroundAsync(StagingSessionServices services, MutationVertex next)
    {
        bool armed = await services.Actions.ArmAsync(next.ScopedId, bringEditorForward: false);
        if (armed)
        {
            // UI thread: the views move their camera on the request.
            _dispatcher.Invoke(() => BringIntoView(next));
        }
        return armed;
    }

    private void ShowManual(StagingSessionServices services, MutationVertex change)
    {
        services.Status.Report($"[{change.Action}] '{change.TargetSymbol}': {MutationHints.DoneByHand}");
        _dispatcher.Invoke(() =>
        {
            change.IsDetailExpanded = true;
            BringIntoView(change);
        });
    }

    private void BringIntoView(MutationVertex change)
    {
        if (StagingGraph is StagingGraph shown && shown.ContainsVertex(change)) shown.RequestLocate(new IStagingVertex[] { change });
    }

    // The change the strip offers now: kept, since the next change may have moved or its task may no longer be shown.
    private MutationVertex? _offered;

    public void OfferNext(bool isOffered)
    {
        var next = isOffered ? Session.NextToApply : null;
        if (ReferenceEquals(next, _offered)) return;

        if (_offered != null) _offered.IsOffered = false;
        _offered = next;
        if (next == null) return;

        next.IsOffered = true;
        BringIntoView(next);
    }

    public Task<bool> ExecuteDirectApplyMutationAsync(ScopedMutationId targetId) => Services.Actions.DirectApplyAsync(targetId);
    public Task<bool> DirectApplyMutationAsync(ScopedMutationId scopedId) => Services.Actions.DirectApplyAsync(scopedId);
    async Task IMutationGraphActionHandler.DirectApplyMutationAsync(ScopedMutationId targetId) => await Services.Actions.DirectApplyAsync(targetId);
    public Task DisarmMutationAsync(string? reason = null) => Services.Actions.DisarmAsync(reason: reason);
    public Task DisarmMutationAsync() => Services.Actions.DisarmAsync();
    public Task DisarmMutationAsync(ScopedMutationId targetId) => Services.Actions.DisarmAsync(targetId);
    public Task DiscardMutationAsync(ScopedMutationId scopedId) => Services.Actions.RejectAsync(scopedId, NotifyGraphChanged);
    public Task LocateAgainMutationAsync() => Session.Engine.LocateAgainAsync();

    public Task<string?> ReadReplacedTextAsync(IMutationVertexProjection mutation, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(mutation);
        if (mutation.Action.IsManual()) return Task.FromResult<string?>(null);
        if (_stagingDispatcher == null || string.IsNullOrWhiteSpace(mutation.FilePath)) return Task.FromResult<string?>(null);
        return _stagingDispatcher.ReadReplacedTextAsync(mutation.ToDomainItem(0), ct);
    }

    public async Task<bool> PeekInEditorAsync(IMutationVertexProjection mutation, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(mutation);
        if (mutation.Action.IsManual() || string.IsNullOrWhiteSpace(mutation.FilePath)) return false;

        // INVARIANT: an applied change is peeked where its code now is. Its anchor is gone from the file (the change
        // replaced it), and looking for it selected an unrelated near match (2026-12-19: an applied ActivityIndicator
        // change peeked a Button's VerticalOptions line).
        // An applied delete has nothing to show: "show applied" refuses it, where a peek could open a file of the same name.
        if (mutation.State == MutationState.Applied)
        {
            return await ShowAppliedInEditorAsync(mutation, ct);
        }

        if (_stagingDispatcher == null)
        {
            Services.Status.Report("WARN", "Cannot peek in editor: editor dispatcher is unavailable.");
            return false;
        }

        bool ok = await _stagingDispatcher.PeekInEditorAsync(
            mutation.FilePath,
            mutation.SearchAnchor,
            mutation.TargetSymbol,
            mutation.Action,
            ct);

        string fileName = Path.GetFileName(mutation.FilePath);
        if (ok)
        {
            Services.Status.Report($"Peeked '{mutation.TargetSymbol}' in {fileName} (read-only).");
        }
        else
        {
            Services.Status.Report("WARN", $"Could not locate '{mutation.TargetSymbol}' in {fileName}.");
        }
        if (mutation is MutationVertex change)
        {
            _dispatcher.Invoke(() => change.RefusalText = ok ? null : $"Could not locate '{mutation.TargetSymbol}' in {fileName}.");
        }

        return ok;
    }

    // ================= SHOW LAST APPLIED =================

    private MutationVertex? _lastDirectApplied;

    public IMutationVertexProjection? LastDirectApplied =>
        _lastDirectApplied is { State: MutationState.Applied, Action: not MutationAction.DeleteFile } change ? change : null;

    private void OnDirectlyApplied(MutationVertex change)
    {
        _lastDirectApplied = change;
        _dispatcher.Invoke(() => OnPropertyChanged(nameof(LastDirectApplied)));
    }

    public Task<bool> ShowLastAppliedInEditorAsync(CancellationToken ct = default) =>
        LastDirectApplied is { } change ? ShowAppliedInEditorAsync(change, ct) : Task.FromResult(false);

    public async Task<bool> ShowAppliedInEditorAsync(IMutationVertexProjection mutation, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(mutation);
        if (mutation.Action.IsManual() || string.IsNullOrWhiteSpace(mutation.FilePath)) return false;

        if (_stagingDispatcher == null)
        {
            Services.Status.Report("WARN", "Cannot show the change in the editor: editor dispatcher is unavailable.");
            return false;
        }

        bool ok = await _stagingDispatcher.ShowAppliedInEditorAsync(
            mutation.FilePath,
            mutation.ReplacementCode,
            mutation.SearchAnchor,
            mutation.TargetSymbol,
            mutation.Action,
            ct);

        string fileName = Path.GetFileName(mutation.FilePath);
        if (ok) Services.Status.Report($"Showing applied '{mutation.TargetSymbol}' in {fileName}.");
        else Services.Status.Report("WARN", $"Could not find applied '{mutation.TargetSymbol}' in {fileName}.");

        return ok;
    }

    public async Task<bool> DirectApplyAndShowAsync(ScopedMutationId scopedId)
    {
        if (!await Services.Actions.DirectApplyAsync(scopedId)) return false;
        return Session.Queue.Find(scopedId) is { } change && await ShowAppliedInEditorAsync(change);
    }

    public (IPlanTaskNode Task, int TaskCount)? PlanTaskOf(IMutationVertexProjection mutation) =>
        mutation is MutationVertex change && _planOverlay.Plan is { } plan && _planOverlay.TaskOf(change) is { } task
            ? (task, plan.TaskNodes.Count)
            : null;

    public IReadOnlyList<IPlanTaskNode> PlanTaskNodes => _planOverlay.Plan?.TaskNodes ?? Array.Empty<IPlanTaskNode>();

    public Task CopyTextAsync(string text) => _clipboard.SetTextAsync(text ?? string.Empty);

    public object? FindChangeSetGraphFor(IMutationVertexProjection mutation)
    {
        ArgumentNullException.ThrowIfNull(mutation);
        if (mutation is MutationVertex vertex)
        {
            return _planOverlay.GraphContaining(vertex)
                ?? _sessions.All.FirstOrDefault(s =>
                        ReferenceEquals(s.Queue.Find(vertex.ScopedId), vertex)
                        || s.Graph?.Vertices.OfType<FileGroupVertex>().Any(fg => fg.RejectedMutations.Contains(vertex)) == true)
                    ?.Graph
                ?? Session.Graph;
        }

        return Session.Graph;
    }
    public Task MarkDoneMutationAsync(ScopedMutationId targetId) => Services.Actions.MarkDoneAsync(targetId);
    public void RejectMutation(string targetId) => RejectMutation(ScopedMutationId.Direct(targetId));
    public void RejectMutation(ScopedMutationId targetId) => Services.Actions.ToggleReject(targetId, NotifyGraphChanged);
    public void RejectOpenMutations() => Services.Actions.RejectOpen(NotifyGraphChanged);
    public void RestoreRejectedMutations() => Services.Actions.RestoreRejected(NotifyGraphChanged);
}
