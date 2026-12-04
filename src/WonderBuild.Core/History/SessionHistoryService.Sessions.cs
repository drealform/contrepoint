using Serilog;
using WonderBuild.Core.Llm.PromptCache;

namespace WonderBuild.Core.History;

/// <summary>Session create, rename, switch and delete operations of the session history service.</summary>
public sealed partial class SessionHistoryService
{
    // --- Session CRUD & Switching ---

    public async Task<SessionRecord> CreateNewSessionAsync(string? title = null, string? workspaceKey = null, string? workspaceRoot = null, CancellationToken ct = default)
    {
        await _stateLock.WaitAsync(ct);
        try
        {
            await SaveOrParkActiveLockedAsync(ct);

            var session = await CreateDefaultSessionAsync(workspaceKey, workspaceRoot, title, ct);
            await SaveSessionLockedAsync(session, ct);
            await _repository.SetCurrentSessionIdAsync(session.Id, ct);

            _activeSession = session;
            _activeTask = null;
            _activeGraphSnapshot = null;
            _activeLogDoc = null;
            _activeContextSnapshot = null;

            ActiveSessionChanged?.Invoke(_activeSession);
            ActiveTaskChanged?.Invoke(null);

            return session;
        }
        finally
        {
            _stateLock.Release();
        }
    }

    /// <summary>Stores the session's journal compaction (null clears it).</summary>
    public async Task SetJournalCompactionAsync(Guid sessionId, JournalCompaction? compaction, CancellationToken ct = default)
    {
        await _writeQueue.FlushImmediatelyAsync(ct);

        await _stateLock.WaitAsync(ct);
        try
        {
            var session = await LoadSessionLockedAsync(sessionId, ct)
                ?? throw new InvalidOperationException($"Session {sessionId} was not found.");

            var updated = session with { JournalCompaction = compaction, UpdatedAtUtc = DateTime.UtcNow };
            await SaveSessionLockedAsync(updated, ct);

            if (_activeSession?.Id == sessionId)
            {
                _activeSession = updated;
                ActiveSessionChanged?.Invoke(_activeSession);
            }
        }
        finally
        {
            _stateLock.Release();
        }
    }

    public async Task<SessionRecord> RenameSessionAsync(Guid sessionId, string newTitle, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(newTitle))
        {
            throw new ArgumentException("Session title cannot be empty.", nameof(newTitle));
        }

        await _writeQueue.FlushImmediatelyAsync(ct);

        await _stateLock.WaitAsync(ct);
        try
        {
            var session = await LoadSessionLockedAsync(sessionId, ct)
                ?? throw new InvalidOperationException($"Session {sessionId} was not found.");

            // INVARIANT: a rename is not activity; UpdatedAtUtc (last active) drives sorting, Select oldest and retention.
            var updated = session with { Title = newTitle.Trim() };

            await SaveSessionLockedAsync(updated, ct);

            if (_activeSession?.Id == sessionId)
            {
                _activeSession = updated;
                ActiveSessionChanged?.Invoke(_activeSession);
            }

            return updated;
        }
        finally
        {
            _stateLock.Release();
        }
    }

    public async Task SwitchSessionAsync(Guid sessionId, CancellationToken ct = default)
    {
        await _stateLock.WaitAsync(ct);
        try
        {
            await SaveOrParkActiveLockedAsync(ct);

            var session = await LoadSessionLockedAsync(sessionId, ct)
                ?? throw new InvalidOperationException($"Session {sessionId} was not found.");
            var task = session.LatestTaskId is { } latestId ? await LoadTaskLockedAsync(latestId, ct) : null;
            var (logDoc, context) = await LoadTaskBlobsLockedAsync(task, ct);

            // INVARIANT: everything is read and the switch stored before any of it becomes active: a failure or a
            // cancellation leaves the session and its task as they were, never a new session showing the old task.
            await _repository.SetCurrentSessionIdAsync(session.Id, ct);
            _activeSession = session;
            SetActiveTaskLocked(task, logDoc, context);

            ActiveSessionChanged?.Invoke(_activeSession);
            ActiveTaskChanged?.Invoke(_activeTask);
        }
        finally
        {
            _stateLock.Release();
        }
    }

    /// <summary>
    /// Makes a session of <paramref name="workspaceKey"/> active when the active one belongs to another workspace:
    /// that workspace's last active session, else a new one. False when the active session already belongs to it.
    /// </summary>
    public async Task<bool> SwitchToWorkspaceAsync(string workspaceKey, string? workspaceRoot, CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrEmpty(workspaceKey);

        await _stateLock.WaitAsync(ct);
        try
        {
            if (_activeSession != null && BelongsToWorkspace(_activeSession, workspaceKey)) return false;

            await SaveOrParkActiveLockedAsync(ct);

            var session = await LatestOrNewWorkspaceSessionLockedAsync(workspaceKey, workspaceRoot, ct);
            var task = session.LatestTaskId is { } latestId ? await LoadTaskLockedAsync(latestId, ct) : null;
            var (logDoc, context) = await LoadTaskBlobsLockedAsync(task, ct);

            await _repository.SetCurrentSessionIdAsync(session.Id, ct);
            _activeSession = session;
            SetActiveTaskLocked(task, logDoc, context);

            ActiveSessionChanged?.Invoke(_activeSession);
            ActiveTaskChanged?.Invoke(_activeTask);
            return true;
        }
        finally
        {
            _stateLock.Release();
        }
    }

    /// <summary>True when the session is <paramref name="workspaceKey"/>'s; a null key (no workspace filter) takes any session.</summary>
    public static bool BelongsToWorkspace(SessionRecord session, string? workspaceKey) =>
        string.IsNullOrEmpty(workspaceKey) || string.Equals(session.WorkspaceKey, workspaceKey, StringComparison.OrdinalIgnoreCase);

    private async Task<SessionRecord> LatestOrNewWorkspaceSessionLockedAsync(string? workspaceKey, string? workspaceRoot, CancellationToken ct)
    {
        var sessions = await _repository.ListSessionsAsync(workspaceKey, ct);
        if (sessions.Count > 0) return sessions[0];

        var created = await CreateDefaultSessionAsync(workspaceKey, workspaceRoot, null, ct);
        await SaveSessionLockedAsync(created, ct);
        return created;
    }

    public async Task SwitchTaskAsync(Guid taskId, CancellationToken ct = default)
    {
        await _stateLock.WaitAsync(ct);
        try
        {
            await SaveOrParkActiveLockedAsync(ct);

            var task = await LoadTaskLockedAsync(taskId, ct)
                ?? throw new InvalidOperationException($"Task {taskId} was not found.");
            var (logDoc, context) = await LoadTaskBlobsLockedAsync(task, ct);

            SetActiveTaskLocked(task, logDoc, context);
            ActiveTaskChanged?.Invoke(_activeTask);
        }
        finally
        {
            _stateLock.Release();
        }
    }

    public async Task DeleteSessionAsync(Guid sessionId, CancellationToken ct = default)
    {
        await _stateLock.WaitAsync(ct);
        try
        {
            await SaveOrParkActiveLockedAsync(ct);

            var deletedWorkspaceKey = _activeSession?.Id == sessionId ? _activeSession.WorkspaceKey : null;
            var deletedWorkspaceRoot = _activeSession?.Id == sessionId ? _activeSession.WorkspaceRootPath : null;

            await _repository.DeleteSessionAsync(sessionId, ct);
            DropParked(session => session == sessionId);

            if (_activeSession?.Id == sessionId)
            {
                var remaining = await _repository.ListSessionsAsync(deletedWorkspaceKey, ct);
                if (remaining.Count == 0 && !string.IsNullOrEmpty(deletedWorkspaceKey))
                {
                    remaining = await _repository.ListSessionsAsync(null, ct);
                }

                _activeSession = remaining.Count > 0
                    ? (_parkedSessions.TryGetValue(remaining[0].Id, out var parked) ? parked : remaining[0])
                    : await CreateDefaultSessionAsync(deletedWorkspaceKey, deletedWorkspaceRoot, null, ct);

                await SaveSessionLockedAsync(_activeSession, ct);
                await _repository.SetCurrentSessionIdAsync(_activeSession.Id, ct);

                if (_activeSession.LatestTaskId.HasValue)
                {
                    _activeTask = await LoadTaskLockedAsync(_activeSession.LatestTaskId.Value, ct);
                    _activeGraphSnapshot = _activeTask != null
                        ? SafeDeserializeGraph(_activeTask.GraphJson, _activeTask.GraphSchemaVersion)
                        : null;
                    try { _activeLogDoc = _activeTask?.LogId.HasValue == true ? await _repository.GetTaskLogAsync(_activeTask.LogId.Value, ct) : null; }
                    catch (Exception ex) { _activeLogDoc = null; Log.Warning(ex, "[SessionHistoryService] After a delete, the next task's log could not be read; it is shown without it."); }
                    try { _activeContextSnapshot = _activeTask?.ContextId.HasValue == true ? await _repository.GetTaskContextAsync(_activeTask.ContextId.Value, ct) : null; }
                    catch (Exception ex) { _activeContextSnapshot = null; Log.Warning(ex, "[SessionHistoryService] After a delete, the next task's context could not be read; it is shown without it."); }
                }
                else
                {
                    _activeTask = null;
                    _activeGraphSnapshot = null;
                    _activeLogDoc = null;
                    _activeContextSnapshot = null;
                }

                ActiveSessionChanged?.Invoke(_activeSession);
                ActiveTaskChanged?.Invoke(_activeTask);
            }
        }
        finally
        {
            _stateLock.Release();
        }
    }

    /// <summary>
    /// Deletes sessions other than the active one (the session manager), each in its own repository transaction.
    /// A failure stops the batch and is rethrown; the sessions deleted before it stay deleted.
    /// INVARIANT: the active session is never in the batch; deleting it goes through <see cref="DeleteSessionAsync"/>,
    /// which also picks the next active session.
    /// </summary>
    public async Task DeleteInactiveSessionsAsync(IReadOnlyCollection<Guid> sessionIds, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(sessionIds);

        await _stateLock.WaitAsync(ct);
        var deleted = new HashSet<Guid>();
        try
        {
            if (_activeSession != null && sessionIds.Contains(_activeSession.Id))
            {
                throw new InvalidOperationException("The active session cannot be deleted with other sessions.");
            }

            foreach (var sessionId in sessionIds)
            {
                ct.ThrowIfCancellationRequested();
                await _repository.DeleteSessionAsync(sessionId, ct);
                deleted.Add(sessionId);
            }
        }
        finally
        {
            DropParked(deleted.Contains);
            _stateLock.Release();
        }
    }
}
