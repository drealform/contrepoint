using Serilog;
using WonderBuild.Core.Llm.PromptCache;

namespace WonderBuild.Core.History;

/// <summary>Task deletion operations of the session history service.</summary>
public sealed partial class SessionHistoryService
{
    /// <summary>The dirty flags that belong to the active task (the others belong to the active session).</summary>
    private const TaskDirtyFlags ActiveTaskFlags = TaskDirtyFlags.TaskRecord | TaskDirtyFlags.GraphSnapshot;

    public async Task DeleteTaskAsync(Guid taskId, CancellationToken ct = default)
    {
        await _stateLock.WaitAsync(ct);
        try
        {
            // INVARIANT: which task is active, and so whose dirty flags are set, is read under the lock (see
            // FlushActiveLockedAsync); read before it, a task switch in between would drop another task's changes.
            bool deletingActive = _activeTask?.Id == taskId;
            if (!deletingActive) await FlushBeforeDeleteLockedAsync(ct);

            var taskToDelete = await LoadTaskLockedAsync(taskId, ct);
            if (taskToDelete == null)
            {
                if (deletingActive) DropActiveTaskFlags();
                return;
            }

            var sessionId = taskToDelete.SessionId;
            await _repository.DeleteTaskAsync(taskId, ct);
            // The deleted task's unsaved changes go with it; the session's totals are not the task's and stay flagged.
            if (deletingActive) DropActiveTaskFlags();
            if (_parkedTasks.Remove(taskId)) UpdateParkedCount();

            var session = await LoadSessionLockedAsync(sessionId, ct);
            if (session != null)
            {
                var remainingTasks = await _repository.ListTasksAsync(sessionId, ct);
                var newLatest = remainingTasks.OrderBy(t => t.Sequence).LastOrDefault();

                session = session with
                {
                    TaskCount = remainingTasks.Count,
                    LatestTaskId = newLatest?.Id,
                    NextSequence = (newLatest?.Sequence ?? 0) + 1,
                    UpdatedAtUtc = DateTime.UtcNow
                };

                // INVARIANT: the task is gone from the repository, so the delete completes: a session save that fails
                // is kept for the next flush (flagged when active, parked otherwise), never thrown, and the active
                // session in memory is the new one either way.
                if (_activeSession?.Id == sessionId)
                {
                    _activeSession = session;
                    await SaveActiveOrFlagLockedAsync(() => SaveSessionLockedAsync(session, ct), TaskDirtyFlags.SessionTotals, ct);
                }
                else
                {
                    await SaveSessionOrParkLockedAsync(session, ct);
                }
            }

            if (_activeTask?.Id == taskId)
            {
                if (_activeSession?.LatestTaskId.HasValue == true)
                {
                    var latestTask = await LoadTaskLockedAsync(_activeSession.LatestTaskId.Value, ct);
                    _activeTask = latestTask;
                    _activeGraphSnapshot = latestTask != null
                        ? SafeDeserializeGraph(latestTask.GraphJson, latestTask.GraphSchemaVersion)
                        : null;

                    try { _activeLogDoc = latestTask?.LogId.HasValue == true ? await _repository.GetTaskLogAsync(latestTask.LogId.Value, ct) : null; }
                    catch (Exception ex) { _activeLogDoc = null; Log.Warning(ex, "[SessionHistoryService] After a delete, the next task's log could not be read; it is shown without it."); }

                    try { _activeContextSnapshot = latestTask?.ContextId.HasValue == true ? await _repository.GetTaskContextAsync(latestTask.ContextId.Value, ct) : null; }
                    catch (Exception ex) { _activeContextSnapshot = null; Log.Warning(ex, "[SessionHistoryService] After a delete, the next task's context could not be read; it is shown without it."); }
                }
                else
                {
                    _activeTask = null;
                    _activeGraphSnapshot = null;
                    _activeLogDoc = null;
                    _activeContextSnapshot = null;
                }

                ActiveTaskChanged?.Invoke(_activeTask);
            }

            ActiveSessionChanged?.Invoke(_activeSession);
            TaskDeleted?.Invoke(taskId);
        }
        finally
        {
            _stateLock.Release();
        }
    }

    public async Task DeleteAllTasksAsync(Guid sessionId, CancellationToken ct = default)
    {
        await _stateLock.WaitAsync(ct);
        try
        {
            // INVARIANT: read under the lock, as in DeleteTaskAsync.
            if (_activeSession?.Id != sessionId) await FlushBeforeDeleteLockedAsync(ct);

            await _repository.DeleteAllTasksAsync(sessionId, ct);
            // The active task's unsaved changes go with it when it was one of them. The session stays, so its unsaved
            // totals stay flagged (the next flush saves them with the reset below).
            if (_activeTask?.SessionId == sessionId) DropActiveTaskFlags();
            foreach (var parkedId in _parkedTasks.Where(p => p.Value.SessionId == sessionId).Select(p => p.Key).ToList())
            {
                _parkedTasks.Remove(parkedId);
            }
            // A parked copy of the session still counts the deleted tasks; saved as it is, it would undo the reset.
            if (_parkedSessions.TryGetValue(sessionId, out var parkedSession))
            {
                _parkedSessions[sessionId] = parkedSession with
                {
                    TaskCount = 0,
                    LatestTaskId = null,
                    NextSequence = 1,
                    JournalCompaction = null,
                    UpdatedAtUtc = DateTime.UtcNow
                };
            }
            UpdateParkedCount();

            if (_activeSession?.Id == sessionId)
            {
                _activeSession = _activeSession with
                {
                    TaskCount = 0,
                    LatestTaskId = null,
                    NextSequence = 1,
                    // The summary describes runs that are gone now.
                    JournalCompaction = null,
                    UpdatedAtUtc = DateTime.UtcNow
                };

                _activeTask = null;
                _activeGraphSnapshot = null;
                _activeLogDoc = null;
                _activeContextSnapshot = null;

                ActiveTaskChanged?.Invoke(null);
                ActiveSessionChanged?.Invoke(_activeSession);
            }
        }
        finally
        {
            _stateLock.Release();
        }
    }

    private void DropActiveTaskFlags() => Interlocked.And(ref _dirtyFlags, ~(int)ActiveTaskFlags);

    /// <summary>
    /// Saves the parked records and the active task's and session's unsaved changes before a delete (the caller holds
    /// _stateLock). As with a lifecycle flush, a failed save is logged and keeps its flag; cancellation throws.
    /// </summary>
    private async Task FlushBeforeDeleteLockedAsync(CancellationToken ct)
    {
        try
        {
            await SaveParkedLockedAsync(ct);
            await FlushActiveLockedAsync(ct);
        }
        catch (Exception ex) when (!ct.IsCancellationRequested)
        {
            Log.Warning(ex, "[SessionHistoryService] Saving before a delete failed; the changes are kept for the next save.");
        }
    }
}
