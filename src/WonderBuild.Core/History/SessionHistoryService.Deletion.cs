using Serilog;
using WonderBuild.Core.Llm.PromptCache;

namespace WonderBuild.Core.History;

/// <summary>Task deletion operations of the session history service.</summary>
public sealed partial class SessionHistoryService
{
    public async Task DeleteTaskAsync(Guid taskId, CancellationToken ct = default)
    {
        if (_activeTask?.Id != taskId)
        {
            await _writeQueue.FlushImmediatelyAsync(ct);
        }
        else
        {
            Interlocked.Exchange(ref _dirtyFlags, 0);
        }

        await _stateLock.WaitAsync(ct);
        try
        {
            var taskToDelete = await LoadTaskLockedAsync(taskId, ct);
            if (taskToDelete == null) return;

            var sessionId = taskToDelete.SessionId;
            await _repository.DeleteTaskAsync(taskId, ct);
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
                await SaveSessionLockedAsync(session, ct);

                if (_activeSession?.Id == sessionId)
                {
                    _activeSession = session;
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
        if (_activeSession?.Id == sessionId)
        {
            Interlocked.Exchange(ref _dirtyFlags, 0);
        }
        else
        {
            await _writeQueue.FlushImmediatelyAsync(ct);
        }

        await _stateLock.WaitAsync(ct);
        try
        {
            await _repository.DeleteAllTasksAsync(sessionId, ct);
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
}
