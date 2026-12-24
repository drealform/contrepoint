using Serilog;
using WonderBuild.Core.Llm.PromptCache;

namespace WonderBuild.Core.History;

public sealed partial class SessionHistoryService : IAsyncDisposable
{
    private readonly ISessionRepository _repository;
    private readonly RollingContextPruner _contextPruner;
    private readonly SessionRetentionPruner? _retentionPruner;
    private readonly HistoryWriteQueue _writeQueue;
    private readonly SemaphoreSlim _stateLock = new(1, 1);

    // Active session & task memory pointers
    private SessionRecord? _activeSession;
    private TaskRecord? _activeTask;
    private TaskGraphSnapshot? _activeGraphSnapshot;
    private TaskLogDocument? _activeLogDoc;
    private TaskContextSnapshot? _activeContextSnapshot;

    private int _dirtyFlags;

    // INVARIANT: an active task or session is replaced only after its unsaved changes are saved or parked here, by id
    // (under _stateLock). A parked record is newer than the stored one: loads read it first, any save of the same id
    // supersedes it, and every flush retries it. A dirty flag alone would follow the active pointer to the next task.
    private readonly Dictionary<Guid, TaskRecord> _parkedTasks = new();
    private readonly Dictionary<Guid, SessionRecord> _parkedSessions = new();
    private volatile int _parkedCount;

    public bool IsEphemeralFallback => _repository.IsEphemeralFallback;
    public string? FallbackReason => _repository.FallbackReason;
    public bool IsUnreadable => _repository.IsUnreadable;

    public SessionRecord? ActiveSession => _activeSession;
    public TaskRecord? ActiveTask => _activeTask;
    public TaskGraphSnapshot? ActiveGraphSnapshot => _activeGraphSnapshot;
    public TaskLogDocument? ActiveLogDoc => _activeLogDoc;
    public TaskContextSnapshot? ActiveContextSnapshot => _activeContextSnapshot;

    // INVARIANT: these events are raised while _stateLock is held, so their order follows the changes. A handler
    // must not wait on this service (call it and await), or it deadlocks; post the work instead.
    /// <summary>The active session changed in any way: another session became active, or the active one's record was
    /// updated (a task started, token totals, rename, compaction, a task deleted).</summary>
    public event Action<SessionRecord?>? ActiveSessionChanged;

    /// <summary>
    /// Another session became active (startup, create, switch, workspace switch, the active one deleted), raised right
    /// after <see cref="ActiveSessionChanged"/>. INVARIANT: never raised for an update of the active session's own record,
    /// so a listener that brings things to the front (the plan to resume) does not do it again on every task start.
    /// </summary>
    public event Action<SessionRecord?>? ActiveSessionSwitched;

    public event Action<TaskRecord?>? ActiveTaskChanged;
    public event Action<Guid>? TaskDeleted;

    /// <summary>A task record other than the active one was created or saved (a run kept in its own staging session).</summary>
    public event Action<TaskRecord>? TaskRecordUpdated;

    /// <summary>
    /// A task or session could not be saved. Raised for the first failure of a run only: after a file error LiteDB refuses
    /// every later call until the app is restarted, so one notice covers them all.
    /// </summary>
    public event Action<Exception>? SaveFailed;
    private bool _saveFailedRaised;

    public SessionHistoryService(
        ISessionRepository repository,
        int retainedFullContextTaskCount = 2,
        SessionRetentionPruner? retentionPruner = null)
        : this(repository, retainedFullContextTaskCount, retentionPruner, debounceMs: 750)
    {
    }

    /// <param name="debounceMs">How long a change waits for its debounced save; a test passes a long one, so that save
    /// never runs between its steps.</param>
    internal SessionHistoryService(
        ISessionRepository repository,
        int retainedFullContextTaskCount,
        SessionRetentionPruner? retentionPruner,
        int debounceMs)
    {
        _repository = repository ?? throw new ArgumentNullException(nameof(repository));
        _contextPruner = new RollingContextPruner(_repository, retainedFullContextTaskCount);
        _retentionPruner = retentionPruner;
        _writeQueue = new HistoryWriteQueue(FlushDirtyStateAsync, debounceMs);
    }

    /// <summary>Another session is now active: <see cref="ActiveSessionChanged"/>, then <see cref="ActiveSessionSwitched"/>.</summary>
    private void RaiseActiveSessionSwitchedLocked()
    {
        ActiveSessionChanged?.Invoke(_activeSession);
        ActiveSessionSwitched?.Invoke(_activeSession);
    }

    public async Task InitializeAsync(string? workspaceKey = null, string? workspaceRoot = null, CancellationToken ct = default)
    {
        await _stateLock.WaitAsync(ct);
        try
        {
            await _repository.MarkRunningTasksInterruptedAsync(ct);

            var currentSessionId = await _repository.GetCurrentSessionIdAsync(ct);
            await ApplySessionRetentionAsync(currentSessionId, ct);

            if (currentSessionId.HasValue
                && await LoadSessionLockedAsync(currentSessionId.Value, ct) is { } saved
                && BelongsToWorkspace(saved, workspaceKey))
            {
                _activeSession = saved;
            }
            else
            {
                _activeSession = await LatestOrNewWorkspaceSessionLockedAsync(workspaceKey, workspaceRoot, ct);
                await _repository.SetCurrentSessionIdAsync(_activeSession.Id, ct);
            }

            if (_activeSession.LatestTaskId.HasValue)
            {
                try
                {
                    _activeTask = await LoadTaskLockedAsync(_activeSession.LatestTaskId.Value, ct);
                    if (_activeTask != null)
                    {
                        _activeGraphSnapshot = SafeDeserializeGraph(_activeTask.GraphJson, _activeTask.GraphSchemaVersion);

                        if (_activeTask.LogId.HasValue)
                        {
                            try { _activeLogDoc = await _repository.GetTaskLogAsync(_activeTask.LogId.Value, ct); }
                            catch (Exception ex) { Log.Warning(ex, "[SessionHistoryService] Could not restore TaskLogDoc {LogId}", _activeTask.LogId.Value); }
                        }

                        if (_activeTask.ContextId.HasValue)
                        {
                            try { _activeContextSnapshot = await _repository.GetTaskContextAsync(_activeTask.ContextId.Value, ct); }
                            catch (Exception ex) { Log.Warning(ex, "[SessionHistoryService] Could not restore TaskContext {ContextId}", _activeTask.ContextId.Value); }
                        }
                    }
                }
                catch (Exception ex)
                {
                    Log.Warning(ex, "[SessionHistoryService] Failed restoring latest task on startup. Resetting task state.");
                    _activeTask = null;
                    _activeGraphSnapshot = null;
                }
            }

            RaiseActiveSessionSwitchedLocked();
            ActiveTaskChanged?.Invoke(_activeTask);
        }
        finally
        {
            _stateLock.Release();
        }
    }

    // Retention failure must not block startup: the history stays as it was and the next start retries.
    private async Task ApplySessionRetentionAsync(Guid? currentSessionId, CancellationToken ct)
    {
        if (_retentionPruner is not { IsEnabled: true }) return;

        try
        {
            var deleted = await _retentionPruner.PruneAsync(currentSessionId, DateTime.UtcNow, ct);
            if (deleted.Count > 0)
            {
                Log.Information("[SessionHistoryService] Retention removed {Count} session(s).", deleted.Count);
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            Log.Warning(ex, "[SessionHistoryService] Session retention failed; history left unchanged for this run.");
        }
    }

}
