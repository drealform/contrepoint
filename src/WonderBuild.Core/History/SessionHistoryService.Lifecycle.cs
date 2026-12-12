using Serilog;
using WonderBuild.Core.Llm.PromptCache;

namespace WonderBuild.Core.History;

/// <summary>State updaters and the task lifecycle (begin, complete) of the session history service.</summary>
public sealed partial class SessionHistoryService
{
    // --- State Updaters for ViewModels / Engine ---

    /// <summary>Writes <paramref name="snapshot"/> to the active task (see <see cref="UpdateGraphSnapshotAsync"/>).</summary>
    public void UpdateGraphSnapshot(TaskGraphSnapshot snapshot)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        if (_activeTask is not { } task) return;
        _ = ObserveAsync(UpdateGraphSnapshotAsync(task.Id, snapshot), "graph snapshot");
    }

    /// <summary>
    /// Writes <paramref name="snapshot"/> to task <paramref name="taskId"/>: the active task's is kept in memory and saved
    /// by the debounced flush; any other task's record is read, changed and saved at once. A missing record is skipped.
    /// </summary>
    public async Task UpdateGraphSnapshotAsync(Guid taskId, TaskGraphSnapshot snapshot, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(snapshot);

        bool active;
        TaskRecord? saved = null;
        await _stateLock.WaitAsync(ct);
        try
        {
            // INVARIANT: the active-task check and the write happen under one lock, so a task switch cannot land a
            // snapshot on the wrong record.
            active = _activeTask?.Id == taskId;
            if (active)
            {
                _activeGraphSnapshot = snapshot;
                // Flagged under the lock: set after it, a task switch in between would neither save nor park this snapshot.
                Interlocked.Or(ref _dirtyFlags, (int)TaskDirtyFlags.GraphSnapshot);
            }
            else if (await LoadTaskLockedAsync(taskId, ct) is { } task)
            {
                saved = task with
                {
                    GraphJson = TaskSnapshotSerializer.Serialize(snapshot),
                    GraphSchemaVersion = TaskSnapshotSerializer.CurrentSchemaVersion,
                    MutationSummary = CalculateMutationSummary(snapshot)
                };
                await SaveTaskLockedAsync(saved, ct);
            }
        }
        finally
        {
            _stateLock.Release();
        }

        if (active) _writeQueue.RequestDebouncedFlush();
        else if (saved != null) TaskRecordUpdated?.Invoke(saved);
    }

    /// <summary>Sets task <paramref name="taskId"/>'s challenge level: the active task's in memory, saved by the debounced flush; any other's at once.</summary>
    public async Task UpdateTaskChallengeLevelAsync(Guid taskId, string challengeLevel, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(challengeLevel)) return;

        TaskRecord? activeUpdated = null;
        TaskRecord? saved = null;
        await _stateLock.WaitAsync(ct);
        try
        {
            // INVARIANT: checked and changed under one lock, as in UpdateGraphSnapshotAsync.
            if (_activeTask?.Id == taskId)
            {
                activeUpdated = _activeTask = _activeTask with { ChallengeLevel = challengeLevel };
                Interlocked.Or(ref _dirtyFlags, (int)TaskDirtyFlags.TaskRecord);
            }
            else if (await LoadTaskLockedAsync(taskId, ct) is { } task)
            {
                saved = task with { ChallengeLevel = challengeLevel };
                await SaveTaskLockedAsync(saved, ct);
            }
        }
        finally
        {
            _stateLock.Release();
        }

        if (activeUpdated != null)
        {
            _writeQueue.RequestDebouncedFlush();
            ActiveTaskChanged?.Invoke(activeUpdated);
        }
        else if (saved != null) TaskRecordUpdated?.Invoke(saved);
    }

    private static async Task ObserveAsync(Task write, string what)
    {
        try
        {
            await write;
        }
        catch (Exception ex)
        {
            Log.Warning(ex, "[SessionHistoryService] Failed to write the {What}.", what);
        }
    }

    // --- Task Lifecycle Operations ---

    public Task<TaskRecord> BeginTaskAsync(TaskStartInfo startInfo, CancellationToken ct = default) =>
        BeginTaskAsync(startInfo, makeActive: true, ct);

    /// <summary>
    /// Creates the task's record as the session's latest task. With <paramref name="makeActive"/> false the active task
    /// stays as it is (a run kept in its own staging session); the record is announced through <see cref="TaskRecordUpdated"/>.
    /// </summary>
    public async Task<TaskRecord> BeginTaskAsync(TaskStartInfo startInfo, bool makeActive, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(startInfo);

        await _stateLock.WaitAsync(ct);
        try
        {
            if (makeActive) await SaveOrParkActiveLockedAsync(ct);

            if (_activeSession == null)
            {
                _activeSession = await CreateDefaultSessionAsync(null, null, null, ct);
                await SaveSessionLockedAsync(_activeSession, ct);
            }

            int sequence = _activeSession.NextSequence;
            string title = TruncateTitle(startInfo.UserPrompt);

            IReadOnlyList<TaskAttachmentRecord>? attachmentRecords = null;
            if (startInfo.Attachments is { Count: > 0 })
            {
                var records = new List<TaskAttachmentRecord>(startInfo.Attachments.Count);
                foreach (var att in startInfo.Attachments)
                {
                    string base64 = Convert.ToBase64String(att.Data.Span);
                    string blobHash = await _repository.SaveBlobAsync(base64, ct);
                    int estimatedTokens = att.ExplicitTokenCount ?? (att.Kind == AttachmentKind.Image 
                        ? 300 
                        : (int)Math.Ceiling(att.Data.Length / 3.8));

                    records.Add(new TaskAttachmentRecord(
                        att.FileName,
                        att.MimeType,
                        att.Kind,
                        att.ByteLength,
                        blobHash,
                        estimatedTokens
                    ));
                }
                attachmentRecords = records;
            }

            var task = TaskLifecycleMapper.ToTaskRecord(startInfo, _activeSession.Id, sequence, title, attachmentRecords);
            var session = _activeSession with
            {
                TaskCount = _activeSession.TaskCount + 1,
                LatestTaskId = task.Id,
                NextSequence = sequence + 1,
                UpdatedAtUtc = DateTime.UtcNow
            };

            // INVARIANT: the task and the session's count, latest task and next sequence are written together, and only
            // then become the state in memory: a failed write leaves no task the store lacks and no count it does not have.
            await SaveTaskAndSessionLockedAsync(task, session, ct);

            _activeSession = session;
            if (makeActive)
            {
                _activeTask = task;
                _activeGraphSnapshot = null;
                _activeLogDoc = null;
                _activeContextSnapshot = null;
            }

            ActiveSessionChanged?.Invoke(_activeSession);
            if (makeActive) ActiveTaskChanged?.Invoke(_activeTask);
            else TaskRecordUpdated?.Invoke(task);

            return task;
        }
        finally
        {
            _stateLock.Release();
        }
    }

    /// <summary>
    /// Completes task <paramref name="completionInfo"/>.TaskId with what its run captured (each null keeps what is
    /// there): the active task through its in-memory state, any other task's record at once (a run kept in its own
    /// staging session, or one that ended after another task became active). A run's content is only ever written by
    /// its id, never to "the active task".
    /// </summary>
    public async Task CompleteTaskAsync(
        TaskCompletionInfo completionInfo,
        TaskGraphSnapshot? graphSnapshot,
        TaskLogDocument? logDoc,
        TaskContextSnapshot? contextSnapshot,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(completionInfo);

        await _stateLock.WaitAsync(ct);
        try
        {
            if (_activeTask?.Id == completionInfo.TaskId)
            {
                _activeGraphSnapshot = graphSnapshot ?? _activeGraphSnapshot;
                _activeLogDoc = logDoc ?? _activeLogDoc;
                _activeContextSnapshot = contextSnapshot ?? _activeContextSnapshot;
                await CompleteActiveTaskLockedAsync(completionInfo, ct);
                return;
            }

            await CompleteOtherTaskLockedAsync(completionInfo, graphSnapshot, logDoc, contextSnapshot, ct);
        }
        finally
        {
            _stateLock.Release();
        }
    }

    private async Task CompleteOtherTaskLockedAsync(
        TaskCompletionInfo completionInfo,
        TaskGraphSnapshot? graphSnapshot,
        TaskLogDocument? logDoc,
        TaskContextSnapshot? contextSnapshot,
        CancellationToken ct)
    {
        var task = await LoadTaskLockedAsync(completionInfo.TaskId, ct);
        if (task == null)
        {
            Log.Warning("[SessionHistoryService] Task {TaskId} to complete was not found.", completionInfo.TaskId);
            return;
        }

        var snapshot = graphSnapshot ?? SafeDeserializeGraph(task.GraphJson, task.GraphSchemaVersion);
        string? graphJson = task.GraphJson;
        int schemaVersion = task.GraphSchemaVersion;
        if (graphSnapshot != null)
        {
            try
            {
                graphJson = TaskSnapshotSerializer.Serialize(graphSnapshot);
                schemaVersion = TaskSnapshotSerializer.CurrentSchemaVersion;
            }
            catch (Exception ex)
            {
                Log.Warning(ex, "[SessionHistoryService] Failed to serialize final TaskGraphSnapshot of task {TaskId}.", task.Id);
            }
        }

        if (logDoc == null && !string.IsNullOrWhiteSpace(completionInfo.FinalAgentResponse))
        {
            logDoc = new TaskLogDocument(
                Id: Guid.NewGuid(),
                TaskId: task.Id,
                Lines: completionInfo.FinalAgentResponse.Split(new[] { "\r\n", "\r", "\n" }, StringSplitOptions.None).ToList(),
                Truncated: false,
                CompositionRecords: Array.Empty<PromptCompositionRecord>());
        }

        var taskUsage = TaskLifecycleMapper.ResolveTaskUsage(completionInfo, task.Usage);
        task = TaskLifecycleMapper.CompleteTask(task, completionInfo, taskUsage, CalculateMutationSummary(snapshot), graphJson,
            contextSnapshot?.Id, logDoc?.Id) with { GraphSchemaVersion = schemaVersion };

        if (logDoc != null)
        {
            try { await _repository.SaveTaskLogAsync(logDoc, ct); }
            catch (Exception ex) { Log.Warning(ex, "[SessionHistoryService] Failed to persist TaskLogDoc {LogId}. Task record will still be saved.", logDoc.Id); }
        }

        if (contextSnapshot != null)
        {
            try { await _repository.SaveTaskContextAsync(contextSnapshot, ct); }
            catch (Exception ex) { Log.Warning(ex, "[SessionHistoryService] Failed to persist TaskContext {ContextId}. Task record will still be saved.", contextSnapshot.Id); }
        }

        await SaveTaskOrParkLockedAsync(task, ct);

        bool inActiveSession = _activeSession?.Id == task.SessionId;
        var session = inActiveSession ? _activeSession : await LoadSessionLockedAsync(task.SessionId, ct);
        if (session != null)
        {
            session = session with
            {
                Tokens = session.Tokens.Add(taskUsage.InputTokens, taskUsage.OutputTokens, taskUsage.CachedTokens),
                UpdatedAtUtc = DateTime.UtcNow
            };
            if (inActiveSession)
            {
                _activeSession = session;
                await SaveActiveOrFlagLockedAsync(() => SaveSessionLockedAsync(session, ct), TaskDirtyFlags.SessionTotals, ct);
                ActiveSessionChanged?.Invoke(_activeSession);
            }
            else
            {
                await SaveSessionOrParkLockedAsync(session, ct);
            }

            try
            {
                await _contextPruner.PruneSessionContextsAsync(session.Id, ct);
            }
            catch (Exception ex)
            {
                Log.Warning(ex, "[SessionHistoryService] Non-critical error during context pruning.");
            }
        }

        TaskRecordUpdated?.Invoke(task);
    }

    // The caller holds _stateLock and has checked that the completed task is the active one.
    private async Task CompleteActiveTaskLockedAsync(TaskCompletionInfo completionInfo, CancellationToken ct)
    {
        if (_activeTask == null) throw new InvalidOperationException("There is no active task to complete.");

        string? graphJson = null;
        if (_activeGraphSnapshot != null)
        {
            try
            {
                graphJson = TaskSnapshotSerializer.Serialize(_activeGraphSnapshot);
            }
            catch (Exception ex)
            {
                Log.Warning(ex, "[SessionHistoryService] Failed to serialize final TaskGraphSnapshot.");
                graphJson = _activeTask.GraphJson;
            }
        }
        else
        {
            graphJson = _activeTask.GraphJson;
        }

        var taskUsage = TaskLifecycleMapper.ResolveTaskUsage(completionInfo, _activeTask.Usage);

        var mutSummary = CalculateMutationSummary(_activeGraphSnapshot);

        // If this was a free-text consultation (Ask, Architecture, Bug) without an explicit log doc,
        // persist the final response text so the session journal and history viewer can render it.
        if (_activeLogDoc == null && !string.IsNullOrWhiteSpace(completionInfo.FinalAgentResponse))
        {
            var responseLines = completionInfo.FinalAgentResponse
                .Split(new[] { "\r\n", "\r", "\n" }, StringSplitOptions.None)
                .ToList();

            _activeLogDoc = new TaskLogDocument(
                Id: Guid.NewGuid(),
                TaskId: _activeTask.Id,
                Lines: responseLines,
                Truncated: false,
                CompositionRecords: Array.Empty<PromptCompositionRecord>()
            );
        }

        _activeTask = TaskLifecycleMapper.CompleteTask(
            _activeTask,
            completionInfo,
            taskUsage,
            mutSummary,
            graphJson,
            _activeContextSnapshot?.Id,
            _activeLogDoc?.Id);

        // Safely save auxiliary blobs without aborting task record persistence
        if (_activeLogDoc != null)
        {
            try
            {
                await _repository.SaveTaskLogAsync(_activeLogDoc, ct);
            }
            catch (Exception ex)
            {
                Log.Warning(ex, "[SessionHistoryService] Failed to persist TaskLogDoc {LogId}. Task record will still be saved.", _activeLogDoc.Id);
            }
        }

        if (_activeContextSnapshot != null)
        {
            try
            {
                await _repository.SaveTaskContextAsync(_activeContextSnapshot, ct);
            }
            catch (Exception ex)
            {
                Log.Warning(ex, "[SessionHistoryService] Failed to persist TaskContext {ContextId}. Task record will still be saved.", _activeContextSnapshot.Id);
            }
        }

        // A failed save leaves its flag set: the next flush saves the completed record, or a task switch parks it.
        var completed = _activeTask;
        await SaveActiveOrFlagLockedAsync(() => SaveTaskLockedAsync(completed, ct), TaskDirtyFlags.TaskRecord, ct);

        // Update session cumulative tokens
        if (_activeSession != null)
        {
            var newTotals = _activeSession.Tokens.Add(
                taskUsage.InputTokens,
                taskUsage.OutputTokens,
                taskUsage.CachedTokens);

            _activeSession = _activeSession with
            {
                Tokens = newTotals,
                UpdatedAtUtc = DateTime.UtcNow
            };

            var totals = _activeSession;
            await SaveActiveOrFlagLockedAsync(() => SaveSessionLockedAsync(totals, ct), TaskDirtyFlags.SessionTotals, ct);
            ActiveSessionChanged?.Invoke(_activeSession);
        }

        ActiveTaskChanged?.Invoke(_activeTask);

        // Trigger rolling context pruning
        if (_activeSession != null)
        {
            try
            {
                await _contextPruner.PruneSessionContextsAsync(_activeSession.Id, ct);
            }
            catch (Exception ex)
            {
                Log.Warning(ex, "[SessionHistoryService] Non-critical error during context pruning.");
            }
        }
    }
}
