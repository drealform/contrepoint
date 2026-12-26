using Serilog;
using WonderBuild.Core.Llm.PromptCache;

namespace WonderBuild.Core.History;

/// <summary>Save, park, load and flush helpers of the session history service.</summary>
public sealed partial class SessionHistoryService
{
    // --- Private Helpers ---

    private static TaskGraphSnapshot? SafeDeserializeGraph(string? json, int schemaVersion)
    {
        if (string.IsNullOrWhiteSpace(json)) return null;
        try
        {
            return TaskSnapshotSerializer.Deserialize(json, schemaVersion);
        }
        catch (Exception ex)
        {
            Log.Warning(ex, "[SessionHistoryService] Failed to parse TaskGraphSnapshot JSON.");
            return null;
        }
    }

    private async Task FlushDirtyStateAsync(WriteQueueFlushReason reason, CancellationToken ct)
    {
        if (Volatile.Read(ref _dirtyFlags) == 0 && _parkedCount == 0) return;

        await _stateLock.WaitAsync(ct);
        try
        {
            await SaveParkedLockedAsync(ct);
            await FlushActiveLockedAsync(ct);
        }
        finally
        {
            _stateLock.Release();
        }
    }

    /// <summary>
    /// Before the active task or session is replaced (the caller holds _stateLock): their unsaved changes are saved,
    /// or, when that fails, parked by id for the next flush. Cancellation leaves everything as it was and throws.
    /// </summary>
    private async Task SaveOrParkActiveLockedAsync(CancellationToken ct)
    {
        try
        {
            await FlushActiveLockedAsync(ct);
        }
        catch (Exception ex) when (!ct.IsCancellationRequested)
        {
            Log.Warning(ex, "[SessionHistoryService] Saving the outgoing task failed; it is kept for the next save.");
        }

        var unsaved = (TaskDirtyFlags)Interlocked.Exchange(ref _dirtyFlags, 0);
        if (unsaved == TaskDirtyFlags.None) return;

        if ((unsaved & (TaskDirtyFlags.TaskRecord | TaskDirtyFlags.GraphSnapshot)) != 0 && _activeTask != null)
        {
            var record = _activeTask;
            if (unsaved.HasFlag(TaskDirtyFlags.GraphSnapshot) && _activeGraphSnapshot != null)
            {
                try
                {
                    record = record with
                    {
                        GraphJson = TaskSnapshotSerializer.Serialize(_activeGraphSnapshot),
                        GraphSchemaVersion = TaskSnapshotSerializer.CurrentSchemaVersion,
                        MutationSummary = CalculateMutationSummary(_activeGraphSnapshot)
                    };
                }
                catch (Exception ex)
                {
                    Log.Warning(ex, "[SessionHistoryService] Failed to serialize the outgoing task's GraphSnapshot; its record is kept without it.");
                }
            }

            _parkedTasks[record.Id] = record;
        }

        if (unsaved.HasFlag(TaskDirtyFlags.SessionTotals) && _activeSession != null)
        {
            _parkedSessions[_activeSession.Id] = _activeSession;
        }

        UpdateParkedCount();
    }

    /// <summary>Retries the parked records (the caller holds _stateLock); each one saved leaves the park.</summary>
    private async Task SaveParkedLockedAsync(CancellationToken ct)
    {
        if (_parkedCount == 0) return;

        foreach (var task in _parkedTasks.Values.ToList())
        {
            try { await SaveTaskLockedAsync(task, ct); }
            catch (Exception ex) when (!ct.IsCancellationRequested) { Log.Warning(ex, "[SessionHistoryService] Parked task {TaskId} still not saved.", task.Id); }
        }

        foreach (var session in _parkedSessions.Values.ToList())
        {
            try { await SaveSessionLockedAsync(session, ct); }
            catch (Exception ex) when (!ct.IsCancellationRequested) { Log.Warning(ex, "[SessionHistoryService] Parked session {SessionId} still not saved.", session.Id); }
        }
    }

    // The caller holds _stateLock for all of these.
    private async Task<TaskRecord?> LoadTaskLockedAsync(Guid taskId, CancellationToken ct) =>
        _parkedTasks.TryGetValue(taskId, out var parked) ? parked : await _repository.GetTaskAsync(taskId, ct);

    /// <summary>
    /// A task's log and context (the caller holds _stateLock). They only add detail to the task, so one that cannot be
    /// read is left out and logged; cancellation throws.
    /// </summary>
    private async Task<(TaskLogDocument? Log, TaskContextSnapshot? Context)> LoadTaskBlobsLockedAsync(TaskRecord? task, CancellationToken ct)
    {
        if (task == null) return (null, null);

        TaskLogDocument? logDoc = null;
        TaskContextSnapshot? context = null;
        try { logDoc = task.LogId is { } logId ? await _repository.GetTaskLogAsync(logId, ct) : null; }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            Log.Warning(ex, "[SessionHistoryService] The log of task {TaskId} could not be read; it is shown without it.", task.Id);
        }

        try { context = task.ContextId is { } contextId ? await _repository.GetTaskContextAsync(contextId, ct) : null; }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            Log.Warning(ex, "[SessionHistoryService] The context of task {TaskId} could not be read; it is shown without it.", task.Id);
        }

        return (logDoc, context);
    }

    /// <summary>Makes <paramref name="task"/> the active task with what was read for it (the caller holds _stateLock).</summary>
    private void SetActiveTaskLocked(TaskRecord? task, TaskLogDocument? logDoc, TaskContextSnapshot? context)
    {
        _activeTask = task;
        _activeGraphSnapshot = task != null ? SafeDeserializeGraph(task.GraphJson, task.GraphSchemaVersion) : null;
        _activeLogDoc = logDoc;
        _activeContextSnapshot = context;
    }

    /// <summary>
    /// Saves a part of the active task or session; when that fails, its flag is set so the next flush retries it (a
    /// task switch parks it instead). Cancellation throws and sets nothing.
    /// </summary>
    private async Task SaveActiveOrFlagLockedAsync(Func<Task> save, TaskDirtyFlags flag, CancellationToken ct)
    {
        try
        {
            await save();
        }
        catch (Exception ex) when (!ct.IsCancellationRequested)
        {
            Log.Warning(ex, "[SessionHistoryService] Saving the active {Flag} failed; it is kept for the next save.", flag);
            Interlocked.Or(ref _dirtyFlags, (int)flag);
            _writeQueue.RequestDebouncedFlush();
        }
    }

    /// <summary>Saves a task that is not the active one; when that fails, it is parked by id for the next flush.</summary>
    private async Task SaveTaskOrParkLockedAsync(TaskRecord task, CancellationToken ct)
    {
        try
        {
            await SaveTaskLockedAsync(task, ct);
        }
        catch (Exception ex) when (!ct.IsCancellationRequested)
        {
            Log.Warning(ex, "[SessionHistoryService] Saving task {TaskId} failed; it is kept for the next save.", task.Id);
            _parkedTasks[task.Id] = task;
            UpdateParkedCount();
            _writeQueue.RequestDebouncedFlush();
        }
    }

    /// <summary>Saves a session that is not the active one; when that fails, it is parked by id for the next flush.</summary>
    private async Task SaveSessionOrParkLockedAsync(SessionRecord session, CancellationToken ct)
    {
        try
        {
            await SaveSessionLockedAsync(session, ct);
        }
        catch (Exception ex) when (!ct.IsCancellationRequested)
        {
            Log.Warning(ex, "[SessionHistoryService] Saving session {SessionId} failed; it is kept for the next save.", session.Id);
            _parkedSessions[session.Id] = session;
            UpdateParkedCount();
            _writeQueue.RequestDebouncedFlush();
        }
    }

    /// <summary>Every save of a task or session goes through here, so the first one that fails is told to the user.</summary>
    private async Task SaveLockedAsync(Func<Task> save)
    {
        try
        {
            await save();
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            if (!_saveFailedRaised)
            {
                _saveFailedRaised = true;
                SaveFailed?.Invoke(ex);
            }
            throw;
        }
    }

    private async Task SaveTaskLockedAsync(TaskRecord task, CancellationToken ct)
    {
        await SaveLockedAsync(() => _repository.SaveTaskAsync(task, ct));
        if (_parkedTasks.Remove(task.Id)) UpdateParkedCount();
    }

    /// <summary>Saves a task and its session as one write (<see cref="ISessionRepository.SaveTaskAndSessionAsync"/>).</summary>
    private async Task SaveTaskAndSessionLockedAsync(TaskRecord task, SessionRecord session, CancellationToken ct)
    {
        await SaveLockedAsync(() => _repository.SaveTaskAndSessionAsync(task, session, ct));
        bool unparked = _parkedTasks.Remove(task.Id);
        unparked |= _parkedSessions.Remove(session.Id);
        if (unparked) UpdateParkedCount();
    }

    /// <summary>The active session in memory is newer than any copy, then a parked one, then the stored one.</summary>
    private async Task<SessionRecord?> LoadSessionLockedAsync(Guid sessionId, CancellationToken ct) =>
        _activeSession?.Id == sessionId ? _activeSession
        : _parkedSessions.TryGetValue(sessionId, out var parked) ? parked
        : await _repository.GetSessionAsync(sessionId, ct);

    private async Task SaveSessionLockedAsync(SessionRecord session, CancellationToken ct)
    {
        await SaveLockedAsync(() => _repository.SaveSessionAsync(session, ct));
        if (_parkedSessions.Remove(session.Id)) UpdateParkedCount();
    }

    /// <summary>Forgets the parked records of the sessions <paramref name="sessionMatches"/> picks (they were deleted).</summary>
    private void DropParked(Func<Guid, bool> sessionMatches)
    {
        foreach (var id in _parkedTasks.Where(p => sessionMatches(p.Value.SessionId)).Select(p => p.Key).ToList()) _parkedTasks.Remove(id);
        foreach (var id in _parkedSessions.Keys.Where(sessionMatches).ToList()) _parkedSessions.Remove(id);
        UpdateParkedCount();
    }

    private void UpdateParkedCount() => _parkedCount = _parkedTasks.Count + _parkedSessions.Count;

    /// <summary>
    /// Saves the active task's and session's dirty parts (the caller holds _stateLock).
    /// INVARIANT: the flags are taken under the state lock, and a flag whose save did not happen (it failed or was
    /// cancelled) is put back. They describe the active task, which only changes under this lock; taken outside it, a
    /// task switch could slip in and the flush would save the wrong task. A flag that is put back is saved by the next
    /// flush, or parked by id when the active task is replaced first (see SaveOrParkActiveLockedAsync).
    /// </summary>
    private async Task FlushActiveLockedAsync(CancellationToken ct)
    {
        var unsaved = TaskDirtyFlags.None;
        try
        {
            var dirty = (TaskDirtyFlags)Interlocked.Exchange(ref _dirtyFlags, 0);
            if (dirty == TaskDirtyFlags.None) return;
            unsaved = dirty;

            const TaskDirtyFlags taskFlags = TaskDirtyFlags.TaskRecord | TaskDirtyFlags.GraphSnapshot;
            if (_activeTask == null)
            {
                unsaved &= ~taskFlags; // nothing they could be saved to
            }
            else
            {
                if (dirty.HasFlag(TaskDirtyFlags.GraphSnapshot) && _activeGraphSnapshot != null)
                {
                    try
                    {
                        _activeTask = _activeTask with
                        {
                            GraphJson = TaskSnapshotSerializer.Serialize(_activeGraphSnapshot),
                            GraphSchemaVersion = TaskSnapshotSerializer.CurrentSchemaVersion,
                            MutationSummary = CalculateMutationSummary(_activeGraphSnapshot)
                        };
                        await SaveTaskLockedAsync(_activeTask, ct);
                        unsaved &= ~(TaskDirtyFlags.GraphSnapshot | TaskDirtyFlags.TaskRecord);
                        ActiveTaskChanged?.Invoke(_activeTask);
                    }
                    catch (Exception ex)
                    {
                        Log.Warning(ex, "[SessionHistoryService] Failed to save debounced GraphSnapshot.");
                    }
                }
                else
                {
                    unsaved &= ~TaskDirtyFlags.GraphSnapshot; // no snapshot to save
                    if (dirty.HasFlag(TaskDirtyFlags.TaskRecord))
                    {
                        await SaveTaskLockedAsync(_activeTask, ct);
                        unsaved &= ~TaskDirtyFlags.TaskRecord;
                    }
                }
            }

            if (dirty.HasFlag(TaskDirtyFlags.SessionTotals))
            {
                if (_activeSession != null) await SaveSessionLockedAsync(_activeSession, ct);
                unsaved &= ~TaskDirtyFlags.SessionTotals;
            }
        }
        finally
        {
            if (unsaved != TaskDirtyFlags.None) Interlocked.Or(ref _dirtyFlags, (int)unsaved);
        }
    }

    private async Task<SessionRecord> CreateDefaultSessionAsync(string? workspaceKey, string? workspaceRoot, string? title, CancellationToken ct)
    {
        string resolvedTitle;
        if (!string.IsNullOrWhiteSpace(title))
        {
            resolvedTitle = title.Trim();
        }
        else
        {
            var allSessions = await _repository.ListSessionsAsync(null, ct);
            int maxIndex = 0;
            foreach (var s in allSessions)
            {
                if (TryExtractSessionIndex(s.Title, out int idx) && idx > maxIndex)
                {
                    maxIndex = idx;
                }
            }
            int nextIndex = Math.Max(maxIndex + 1, allSessions.Count + 1);
            resolvedTitle = $"Session #{nextIndex} ({DateTime.Now:yyyy-MM-dd HH:mm})";
        }

        return new SessionRecord(
            Id: Guid.NewGuid(),
            Title: resolvedTitle,
            WorkspaceKey: workspaceKey,
            WorkspaceRootPath: workspaceRoot,
            CreatedAtUtc: DateTime.UtcNow,
            UpdatedAtUtc: DateTime.UtcNow,
            TaskCount: 0,
            LatestTaskId: null,
            NextSequence: 1,
            Tokens: SessionTokenTotals.Empty,
            Context: SessionContextState.Empty
        );
    }

    private static bool TryExtractSessionIndex(string? title, out int index)
    {
        index = 0;
        if (string.IsNullOrWhiteSpace(title)) return false;

        int hashIdx = title.IndexOf('#');
        if (hashIdx < 0 || hashIdx + 1 >= title.Length) return false;

        int endIdx = hashIdx + 1;
        while (endIdx < title.Length && char.IsDigit(title[endIdx]))
        {
            endIdx++;
        }

        return endIdx > hashIdx + 1 && int.TryParse(title[(hashIdx + 1)..endIdx], out index);
    }

    /// <summary>The prompt's first line. Every view cuts it to its own width, so this only bounds what is stored.</summary>
    private static string TruncateTitle(string prompt, int maxLength = 80)
    {
        if (string.IsNullOrWhiteSpace(prompt)) return "New Task";
        var firstLine = prompt.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries)[0].Trim();
        return firstLine.Length <= maxLength ? firstLine : firstLine[..maxLength] + "...";
    }

    internal static TaskMutationSummary CalculateMutationSummary(TaskGraphSnapshot? snapshot)
    {
        if (snapshot?.Mutations == null || snapshot.Mutations.Count == 0)
        {
            return TaskMutationSummary.Empty;
        }

        int total = 0, applied = 0, skipped = 0, failed = 0;

        foreach (var m in snapshot.ChosenMutations())
        {
            total++;
            if (m.State == MutationState.Applied) applied++;
            else if (m.State == MutationState.Skipped) skipped++;
            else if (m.State == MutationState.Error || m.State == MutationState.Conflict) failed++;
        }

        return new TaskMutationSummary(total, applied, skipped, failed);
    }
}
