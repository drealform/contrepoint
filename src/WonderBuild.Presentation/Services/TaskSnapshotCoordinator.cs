using Serilog;
using WonderBuild.Core.Attributes;
using WonderBuild.Core.Configuration;
using WonderBuild.Core.History;
using WonderBuild.Core.Llm;
using WonderBuild.Core.Llm.PromptCache;
using WonderBuild.Presentation.Segments;
using WonderBuild.Presentation.ViewModels;

namespace WonderBuild.Presentation.Services;

[GenViewModel]
public sealed partial class TaskSnapshotCoordinator : ViewModelBase, IStagedRunSource, IRunHistorySaves, IAsyncDisposable
{
    private readonly SessionHistoryService _historyService;
    private readonly ISessionInteractionGate _interactionGate;
    private readonly PromptExecutionViewModel _promptExecution;
    private readonly IStagingAreaCoordinator _staging;
    private readonly DiagnosticConsoleViewModel _diagnostics;
    private readonly IPeripheralSyncCoordinator _peripheralSync;
    private readonly IUiDispatcher _dispatcher;
    private readonly IPlanHeadRuns _planHeads;

    /// <summary>A Plan tab (the planning call) was opened from history; carries its plan's id.</summary>
    public event Action<Guid>? PlanTaskOpened;

    /// <summary>A history tab other than a plan's own was opened and its task restored on screen.</summary>
    public event Action<TaskRecord>? TaskOpened;
    private readonly PromptCacheLedger? _promptLedger;
    private readonly ICodeHighlightingService _codeHighlighter;
    private readonly IClipboardService _clipboard;    

    // The diagnostics log tail kept with each task snapshot; older lines are dropped first.
    private const int MaxLogBytesPerTask = 2 * 1024 * 1024;
    private readonly SemaphoreSlim _lifecycleLock = new(1, 1);
    private readonly SessionSnapshotWriter _snapshotWriter;
    private bool _isRestoring;
    private Guid? _ephemeralCancelledTaskId;

    // Each started run's prompt type until it finishes: TaskCompletionInfo does not carry it.
    private readonly System.Collections.Concurrent.ConcurrentDictionary<Guid, PromptType> _runPromptTypes = new();

    // Each finished run's history write while it runs, by run id (see IRunHistorySaves): the pipeline reports the run
    // ended before its record is written, so whoever reads the record next (shutdown, automation) waits on this.
    private readonly System.Collections.Concurrent.ConcurrentDictionary<Guid, Task> _runSaves = new();
    private readonly System.Collections.Concurrent.ConcurrentDictionary<Guid, Task> _runStarts = new();

    [GenProp(isPrivateSet: true)]
    private bool _isViewingHistoricalTask;

    /// <summary>The history tab selected.</summary>
    [GenProp(isPrivateSet: true)]
    private Guid? _currentViewingTaskId;

    // INVARIANT: the selected staging session, the history's active task and this id name the same run. It is the
    // selected tab's run, except on a plan's own tab, which holds its staged task's run (IPlanHeadRuns). A run that fills
    // its own, unselected session changes none of them.
    private Guid? _stagedRunId;

    /// <summary>The run whose change set the staging area holds.</summary>
    Guid? IStagedRunSource.StagedRunId => _stagedRunId;

    /// <inheritdoc cref="IStagedRunSource.StagedRunChanged"/>
    public event Action? StagedRunChanged;

    public ISessionInteractionGate Gate => _interactionGate;
    public SessionHistoryService Service => _historyService;

    public TaskSnapshotCoordinator(
        SessionHistoryService historyService,
        ISessionInteractionGate interactionGate,
        PromptExecutionViewModel promptExecution,
        IStagingAreaCoordinator staging,
        DiagnosticConsoleViewModel diagnostics,
        IPeripheralSyncCoordinator peripheralSync,
        IUiDispatcher dispatcher,
        ICodeHighlightingService codeHighlighter,
        IClipboardService clipboard,
        IPlanHeadRuns planHeads,
        PromptCacheLedger? promptLedger = null)
    {
        _historyService = historyService ?? throw new ArgumentNullException(nameof(historyService));
        _interactionGate = interactionGate ?? throw new ArgumentNullException(nameof(interactionGate));
        _promptExecution = promptExecution ?? throw new ArgumentNullException(nameof(promptExecution));
        _staging = staging ?? throw new ArgumentNullException(nameof(staging));
        _diagnostics = diagnostics ?? throw new ArgumentNullException(nameof(diagnostics));
        _peripheralSync = peripheralSync ?? throw new ArgumentNullException(nameof(peripheralSync));
        _dispatcher = dispatcher ?? throw new ArgumentNullException(nameof(dispatcher));
        _codeHighlighter = codeHighlighter ?? throw new ArgumentNullException(nameof(codeHighlighter));
        _clipboard = clipboard ?? throw new ArgumentNullException(nameof(clipboard));
        _planHeads = planHeads ?? throw new ArgumentNullException(nameof(planHeads));
        _promptLedger = promptLedger;

        _snapshotWriter = new SessionSnapshotWriter(_staging, _historyService, _promptExecution, () => _isRestoring);
        HookEngineEvents();
    }

    private void HookEngineEvents()
    {
        _promptExecution.TaskStarting += OnTaskStarting;
        _promptExecution.ChangeSetMaterialized += OnChangeSetMaterialized;
        _promptExecution.GraphSnapshotUpdated += OnGraphSnapshotUpdated;
        _promptExecution.TaskFinished += OnTaskFinished;
    }

    private void UnhookEngineEvents()
    {
        _promptExecution.TaskStarting -= OnTaskStarting;
        _promptExecution.ChangeSetMaterialized -= OnChangeSetMaterialized;
        _promptExecution.GraphSnapshotUpdated -= OnGraphSnapshotUpdated;
        _promptExecution.TaskFinished -= OnTaskFinished;
    }

    // --- Lifecycle Event Handlers ---

    private void OnTaskStarting(TaskStartInfo startInfo)
    {
        _runPromptTypes[startInfo.TaskId] = startInfo.PromptType;

        // A run filling its own, unselected session keeps the shown tab, the staged run and the history's active task;
        // its record is created all the same, so history lists it.
        bool inOwnSession = IsInOwnSession(startInfo.TaskId);
        if (!inOwnSession)
        {
            IsViewingHistoricalTask = false;
            ShowRun(startInfo.TaskId, startInfo.TaskId);
        }

        // Registered before this handler returns, like the run's save (OnTaskFinished).
        var start = BeginRunRecordAsync(startInfo, inOwnSession);
        _runStarts[startInfo.TaskId] = start;
        _ = start.ContinueWith(
            done => _runStarts.TryRemove(new KeyValuePair<Guid, Task>(startInfo.TaskId, done)),
            CancellationToken.None, TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
    }

    /// <inheritdoc/>
    public Task WhenRunStartedAsync(Guid runId) =>
        _runStarts.TryGetValue(runId, out var start) ? start : Task.CompletedTask;

    /// <summary>Creates started run <paramref name="startInfo"/>'s history record. Never throws: a failure is logged.</summary>
    private async Task BeginRunRecordAsync(TaskStartInfo startInfo, bool inOwnSession)
    {
        await _lifecycleLock.WaitAsync();
        try
        {
            if (!inOwnSession && _ephemeralCancelledTaskId.HasValue)
            {
                var ephemeralId = _ephemeralCancelledTaskId.Value;
                _ephemeralCancelledTaskId = null;
                await _historyService.DeleteTaskAsync(ephemeralId);
            }

            await _historyService.BeginTaskAsync(startInfo, makeActive: !inOwnSession);
        }
        catch (Exception ex)
        {
            Log.Error(ex, "[TaskSnapshotCoordinator] Error handling TaskStarting for {TaskId}", startInfo.TaskId);
        }
        finally
        {
            _lifecycleLock.Release();
        }
    }

    private void OnChangeSetMaterialized(ChangeSet plan, string rawResponse)
    {
        try
        {
            if (GeneratingRun() is not { } run)
            {
                var snapshot = _staging.CaptureGraphSnapshot(_promptExecution.AgentResponse);
                if (snapshot != null)
                {
                    _historyService.UpdateGraphSnapshot(snapshot);
                }

                if (plan != null && !string.IsNullOrWhiteSpace(plan.ChallengeLevel))
                {
                    _historyService.UpdateTaskChallengeLevel(plan.ChallengeLevel);
                }
                return;
            }

            if (run.Session.CaptureGraphSnapshot(run.Session.Display.AgentResponse) is { } runSnapshot)
            {
                _ = ObserveAsync(_historyService.UpdateGraphSnapshotAsync(run.Id, runSnapshot), run.Id);
            }

            if (plan != null && !string.IsNullOrWhiteSpace(plan.ChallengeLevel))
            {
                _ = ObserveAsync(_historyService.UpdateTaskChallengeLevelAsync(run.Id, plan.ChallengeLevel), run.Id);
            }
        }
        catch (Exception ex)
        {
            Log.Warning(ex, "[TaskSnapshotCoordinator] Error capturing materialized plan snapshot.");
        }
    }

    private void OnGraphSnapshotUpdated(TaskGraphSnapshot snapshot)
    {
        try
        {
            if (_promptExecution.CurrentTaskId is { } runId)
            {
                _ = ObserveAsync(_historyService.UpdateGraphSnapshotAsync(runId, snapshot), runId);
            }
            else
            {
                _historyService.UpdateGraphSnapshot(snapshot);
            }
        }
        catch (Exception ex)
        {
            Log.Warning(ex, "[TaskSnapshotCoordinator] Error persisting finalized Phase 2 graph snapshot.");
        }
    }    


    private void OnTaskFinished(TaskCompletionInfo completionInfo)
    {
        // Registered before this handler returns, so a listener raised after it already finds the write.
        var save = SaveFinishedRunAsync(completionInfo);
        _runSaves[completionInfo.TaskId] = save;
        _ = save.ContinueWith(
            done => _runSaves.TryRemove(new KeyValuePair<Guid, Task>(completionInfo.TaskId, done)),
            CancellationToken.None, TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
    }

    /// <inheritdoc/>
    public Task WhenRunSavedAsync(Guid runId) =>
        _runSaves.TryGetValue(runId, out var save) ? save : Task.CompletedTask;

    /// <summary>Writes finished run <paramref name="completionInfo"/> to history. Never throws: a failure is logged.</summary>
    private async Task SaveFinishedRunAsync(TaskCompletionInfo completionInfo)
    {
        // Read before waiting: once its plan sees the run end, the run's session may be removed or take another run.
        RunPanels runPanels;
        bool isTaskRun;
        try
        {
            runPanels = RunPanels.Of(_staging.ForRun(completionInfo.TaskId), _staging.CurrentChangeSet, _diagnostics, _promptExecution);
            isTaskRun = _runPromptTypes.TryRemove(completionInfo.TaskId, out var promptType) && PromptTypes.IsTaskLike(promptType);
        }
        catch (Exception ex)
        {
            Log.Error(ex, "[TaskSnapshotCoordinator] Error reading the panels of finished task {TaskId}", completionInfo.TaskId);
            return;
        }

        await _lifecycleLock.WaitAsync();
        try
        {
            // One run generates at a time, so the log and the context captured now are this run's.
            var session = _staging.ForRun(completionInfo.TaskId);
            var graphSnapshot = session != null
                ? session.CaptureGraphSnapshot(completionInfo.FinalAgentResponse)
                : _staging.CaptureGraphSnapshot(completionInfo.FinalAgentResponse);
            var logDoc = CaptureLogDocument(completionInfo.TaskId, runPanels.Compositions);
            // The ledger's active run context is the last Task run's (docs/ask-context-modes.md, "Context rule").
            var ctxSnapshot = isTaskRun ? await CaptureContextSnapshotAsync(completionInfo.TaskId, runPanels) : null;

            // A run in its own, unselected session leaves the shown task as it is.
            bool inOwnSession = _historyService.ActiveTask?.Id != completionInfo.TaskId && session is { IsSelected: false };
            if (!inOwnSession && completionInfo.Status == TaskRunStatus.Cancelled && !completionInfo.HasLoadedChangeSet)
            {
                _ephemeralCancelledTaskId = completionInfo.TaskId;
            }

            // INVARIANT: the run's graph, log and context are written by its id. The capture above waited, and the
            // active task may be another one by now (a history task opened meanwhile): writing to the active task
            // would put this run's content on that record and leave this run's record unfinished.
            await _historyService.CompleteTaskAsync(completionInfo, graphSnapshot, logDoc, ctxSnapshot);

            _dispatcher.Invoke(() =>
            {
                _diagnostics.EnsureSelectionAndSegments();
            });
        }
        catch (Exception ex)
        {
            Log.Error(ex, "[TaskSnapshotCoordinator] Error completing task {TaskId}", completionInfo.TaskId);
        }
        finally
        {
            _lifecycleLock.Release();
        }
    }

    /// <summary>Whether run <paramref name="runId"/> fills a live session that is not the shown one.</summary>
    private bool IsInOwnSession(Guid runId) => _staging.ForRun(runId) is { IsSelected: false };

    /// <summary>The generating run and its own session; null when none runs or no live session holds it.</summary>
    private (Guid Id, IStagingRunTarget Session)? GeneratingRun() =>
        _promptExecution.CurrentTaskId is { } id && _staging.ForRun(id) is { } session ? (id, session) : null;

    private static async Task ObserveAsync(Task write, Guid runId)
    {
        try
        {
            await write;
        }
        catch (Exception ex)
        {
            Log.Warning(ex, "[TaskSnapshotCoordinator] Could not save the history of run {RunId}.", runId);
        }
    }

    private TaskLogDocument CaptureLogDocument(Guid taskId, IReadOnlyList<PromptCompositionRecord> compositions)
    {
        // Each UTF-16 code unit costs at least one UTF-8 byte. Read only the potentially retainable suffix.
        var rawLog = _diagnostics.GetTaskLogTail(MaxLogBytesPerTask, out bool truncated);
        var logTail = LimitLogBytes(rawLog, MaxLogBytesPerTask);
        truncated |= logTail.Length < rawLog.Length;

        var lines = logTail.Split(new[] { "\r\n", "\r", "\n" }, StringSplitOptions.None).ToList();
        var compositionRecords = compositions.ToList();

        return new TaskLogDocument(
            Id: Guid.NewGuid(),
            TaskId: taskId,
            Lines: lines,
            Truncated: truncated,
            CompositionRecords: compositionRecords
        );
    }

    private static string LimitLogBytes(string log, int byteLimit)
    {
        var encoding = System.Text.Encoding.UTF8;
        if (encoding.GetByteCount(log) <= byteLimit) return log;

        int remainingBytes = byteLimit;
        int start = log.Length;
        while (start > 0)
        {
            int width = start >= 2 && char.IsSurrogatePair(log[start - 2], log[start - 1]) ? 2 : 1;
            int size = encoding.GetByteCount(log.AsSpan(start - width, width));
            if (size > remainingBytes) break;
            remainingBytes -= size;
            start -= width;
        }
        return log[start..];
    }

    private async Task<TaskContextSnapshot?> CaptureContextSnapshotAsync(Guid taskId, RunPanels panels, CancellationToken ct = default)
    {
        // Only the context this run stored: a run that failed before reading any (e.g. its client could not be set up)
        // has none, and must not save the previous run's as its own.
        if (_promptLedger == null || !_promptLedger.TryGetRunContext(taskId, out var ledger, out var run) || ledger == null || run == null)
        {
            return null;
        }

        string l0Ref = await _historyService.SaveBlobAsync(ledger.L0_SystemInstruction, ct);
        string l1Ref = await _historyService.SaveBlobAsync(ledger.L1_WorkspaceKnowledge, ct);
        string r0Ref = await _historyService.SaveBlobAsync(run.R0_BaseContext, ct);
        string? r1Ref = !string.IsNullOrEmpty(run.R1_ReboundContext)
            ? await _historyService.SaveBlobAsync(run.R1_ReboundContext, ct)
            : null;

        var comp = panels.CachePhase;

        return new TaskContextSnapshot(
                    Id: Guid.NewGuid(),
                    TaskId: taskId,
                    L0Ref: l0Ref,
                    L1Ref: l1Ref,
                    R0Ref: r0Ref,
                    R1Ref: r1Ref,
                    SessionPrefixHash: ledger.SessionPrefixHash,
                    CacheVerdict: comp?.CacheVerdict ?? "Awaiting Execution",
                    ActualCachedTokens: comp?.ActualCachedTokens ?? 0,
                    ExpectedCacheableTokens: comp?.ExpectedCacheableTokens ?? 0,
                    HydratedFiles: (panels.HydrationFiles is { Count: > 0 }
                        ? panels.HydrationFiles
                        : panels.ChangeSetHydratedFiles) ?? Array.Empty<string>()
                );
    }

    // --- Session CRUD Operations ---

    public async Task<SessionRecord> CreateSessionAsync(string? title = null, string? workspaceKey = null, string? workspaceRoot = null, CancellationToken ct = default)
    {
        if (!_interactionGate.CanCreateSession)
        {
            throw new InvalidOperationException($"Cannot create session: {_interactionGate.LockReason}");
        }

        _ephemeralCancelledTaskId = null;
        var session = await _historyService.CreateNewSessionAsync(title, workspaceKey, workspaceRoot, ct);
        await RestoreOrClearActiveTaskAsync(ct);
        return session;
    }

    public async Task DeleteSessionAsync(Guid sessionId, CancellationToken ct = default)
    {
        if (!_interactionGate.CanDeleteSession)
        {
            throw new InvalidOperationException($"Cannot delete session: {_interactionGate.LockReason}");
        }

        _ephemeralCancelledTaskId = null;
        await _historyService.DeleteSessionAsync(sessionId, ct);
        await RestoreOrClearActiveTaskAsync(ct);
        return;
    }

    /// <summary>Deletes sessions other than the active one; the active task and view are untouched.</summary>
    public Task DeleteInactiveSessionsAsync(IReadOnlyCollection<Guid> sessionIds, CancellationToken ct = default)
    {
        if (!_interactionGate.CanDeleteSession)
        {
            throw new InvalidOperationException($"Cannot delete sessions: {_interactionGate.LockReason}");
        }

        return _historyService.DeleteInactiveSessionsAsync(sessionIds, ct);
    }

    public Task<SessionRecord> RenameSessionAsync(Guid sessionId, string newTitle, CancellationToken ct = default)
    {
        return _historyService.RenameSessionAsync(sessionId, newTitle, ct);
    }

    public Task<IReadOnlyList<SessionRecord>> ListSessionsAsync(string? workspaceKey = null, CancellationToken ct = default)
    {
        return _historyService.ListSessionsAsync(workspaceKey, ct);
    }

    public Task<IReadOnlyList<TaskHeaderRecord>> ListTaskHeadersAsync(Guid sessionId, CancellationToken ct = default)
    {
        return _historyService.ListTaskHeadersAsync(sessionId, ct);
    }

    // --- User Navigation & Switching ---

    public async Task RestoreInitialSessionStateAsync(CancellationToken ct = default)
    {
        await RestoreOrClearActiveTaskAsync(ct);
    }

    public async Task SwitchSessionAsync(Guid sessionId, CancellationToken ct = default)
    {
        if (!_interactionGate.CanSwitchSession)
        {
            throw new InvalidOperationException($"Cannot switch session: {_interactionGate.LockReason}");
        }

        _interactionGate.SetExecutingSwitch(true);
        try
        {
            await _historyService.SwitchSessionAsync(sessionId, ct);
            await RestoreOrClearActiveTaskAsync(ct);
        }
        finally
        {
            _interactionGate.SetExecutingSwitch(false);
        }
    }

    /// <summary>
    /// Follows the editor to another workspace: makes that workspace's last active session (else a new one) active.
    /// False when the active session already belongs to it; throws when the gate forbids a session switch.
    /// </summary>
    public async Task<bool> SwitchToWorkspaceAsync(string workspaceKey, string? workspaceRoot, CancellationToken ct = default)
    {
        if (!_interactionGate.CanSwitchSession)
        {
            throw new InvalidOperationException($"Cannot switch session: {_interactionGate.LockReason}");
        }

        _interactionGate.SetExecutingSwitch(true);
        try
        {
            if (!await _historyService.SwitchToWorkspaceAsync(workspaceKey, workspaceRoot, ct)) return false;

            _ephemeralCancelledTaskId = null;
            await RestoreOrClearActiveTaskAsync(ct);
            return true;
        }
        finally
        {
            _interactionGate.SetExecutingSwitch(false);
        }
    }

    private async Task RestoreOrClearActiveTaskAsync(CancellationToken ct)
    {
        var previousRun = _stagedRunId;
        var latestTask = _historyService.ActiveTask;
        if (latestTask != null)
        {
            if (latestTask.Status == TaskRunStatus.Cancelled && latestTask.MutationSummary.TotalMutations == 0)
            {
                _ephemeralCancelledTaskId = latestTask.Id;
            }
            else
            {
                _ephemeralCancelledTaskId = null;
            }

            // As a click on the latest tab: a plan's own tab shows the plan over its staged task's run, and so does the
            // current run of one of its tasks; any other tab shows its own task, with no plan in front.
            var planHead = await _planHeads.FindAsync(latestTask.Id, ct);
            Guid? planId = planHead?.PlanId
                           ?? (latestTask.PlanId is { } id && await _planHeads.FindPlanTaskAsync(latestTask, ct) != null ? id : null);
            var run = planHead?.StagedRunId ?? latestTask.Id;

            var task = latestTask;
            var snapshot = _historyService.ActiveGraphSnapshot;
            if (run != latestTask.Id)
            {
                await _historyService.SwitchTaskAsync(run, ct);
                task = _historyService.ActiveTask ?? latestTask;
                snapshot = _historyService.ActiveGraphSnapshot;
            }

            var liveSession = _staging.ForRun(task.Id);
            if (liveSession is { IsSelected: false }) _staging.SelectRun(task.Id);

            await RestoreTaskRecordToUiAsync(task, snapshot, ct, restoreGraph: liveSession == null);
            ShowRun(latestTask.Id, task.Id);
            IsViewingHistoricalTask = false;

            if (planId is { } shownPlan) PlanTaskOpened?.Invoke(shownPlan);
            else TaskOpened?.Invoke(task);
        }
        else
        {
            _ephemeralCancelledTaskId = null;
            _isRestoring = true;
            try
            {
                _dispatcher.Invoke(() =>
                {
                    _staging.ClearAndReleaseRun();
                    _diagnostics.SetLog(string.Empty);
                    ShowCompositions(null);
                    _diagnostics.UpdateRawPlan(string.Empty);
                    _promptExecution.AgentResponse = string.Empty;
                });
            }
            finally
            {
                _isRestoring = false;
            }
            ShowRun(null, null);
            IsViewingHistoricalTask = false;
        }

        AnnounceIfChanged(previousRun);
    }

    public async Task LoadTaskAsync(Guid taskId, CancellationToken ct = default)
    {
        // A plan's own tab shows the plan over its staged task's run; any other tab, its own run.
        var planHead = await _planHeads.FindAsync(taskId, ct);
        EnsureCanOpen(planHead?.StagedRunId ?? taskId);
        await OpenAsync(taskId, planHead, ct);
    }

    async Task IStagedRunSource.StagePlanRunAsync(Guid planId, Guid runId)
    {
        if (_stagedRunId == runId) return;
        EnsureCanOpen(runId);

        // Under the plan's own tab, so the plan stays in front while its task's changes are worked on.
        var headers = _historyService.ActiveSession is { } session
            ? await _historyService.ListTaskHeadersAsync(session.Id)
            : Array.Empty<TaskHeaderRecord>();
        var planTab = headers.FirstOrDefault(h => h.PlanId == planId && PlanTaskRecords.IsPlanningCall(h));
        await OpenAsync(planTab?.Id ?? runId, new PlanHeadRun(planId, runId), CancellationToken.None);
    }


    /// <summary>Showing a live session needs only the selection free; restoring a run from history also needs no run generating.</summary>
    private void EnsureCanOpen(Guid run)
    {
        bool allowed = _staging.ForRun(run) != null ? _interactionGate.CanSelectLiveSession : _interactionGate.CanSwitchTask;
        if (!allowed)
        {
            throw new InvalidOperationException($"Cannot switch task: {_interactionGate.LockReason}");
        }
    }

    /// <summary>Selects tab <paramref name="taskId"/>; for a plan's tab, <paramref name="planHead"/> names the run to stage.</summary>
    private async Task OpenAsync(Guid taskId, PlanHeadRun? planHead, CancellationToken ct)
    {
        _interactionGate.SetExecutingSwitch(true);
        var previousRun = _stagedRunId;
        try
        {
            var run = planHead?.StagedRunId ?? taskId;

            // A run whose staging session is still live is shown as it is (selected first when it is not shown), never
            // restored from history over it; any other run is restored from history.
            var liveSession = _staging.ForRun(run);
            bool live = liveSession != null;
            if (liveSession is { IsSelected: false } && !_staging.SelectRun(run))
            {
                throw new InvalidOperationException("Cannot switch task: a change is armed.");
            }

            ShowRun(taskId, run);

            // A plan shows its own state (draft, approved, corrected), so its tab is never a historical task.
            var latestId = _historyService.ActiveSession?.LatestTaskId;
            IsViewingHistoricalTask = planHead == null && latestId.HasValue && latestId.Value != taskId;

            await _historyService.SwitchTaskAsync(run, ct);
            var task = _historyService.ActiveTask;

            if (task != null)
            {
                await RestoreTaskRecordToUiAsync(task, _historyService.ActiveGraphSnapshot, ct, restoreGraph: !live);
                if (planHead != null) PlanTaskOpened?.Invoke(planHead.PlanId);
                else TaskOpened?.Invoke(task);
            }
        }
        finally
        {
            _interactionGate.SetExecutingSwitch(false);
        }

        AnnounceIfChanged(previousRun); // INVARIANT: only after the restore, so the engine holds this run's states
    }

    /// <summary>
    /// Shows <paramref name="task"/>: its graph in the selected session (bound to the task first, unless
    /// <paramref name="restoreGraph"/> is false for a live session already holding it), and its prompt, answer, log and
    /// attachments, except while a run generates: those on screen are then the running task's.
    /// </summary>
    private async Task RestoreTaskRecordToUiAsync(TaskRecord task, TaskGraphSnapshot? snapshot, CancellationToken ct, bool restoreGraph = true)
    {
        bool restoreText = !_promptExecution.IsGenerating;
        if (restoreGraph && _staging.SelectedRunId != task.Id)
        {
            // Bound to its plan task too, so the plan graph finds the restored run's session by its task (step 2.4).
            _staging.BeginRun(task.Id, await _planHeads.FindPlanTaskAsync(task, ct), inOwnSession: false);
        }

        var logDoc = _historyService.ActiveTask?.Id == task.Id && _historyService.ActiveLogDoc != null
            ? _historyService.ActiveLogDoc
            : (task.LogId.HasValue ? await _historyService.GetTaskLogAsync(task.LogId.Value, ct) : null);

        var logLines = logDoc?.Lines ?? Array.Empty<string>();

        var compositionRecords = logDoc?.CompositionRecords;
        var attachedFileNames = task.Attachments?.Select(a => a.FileName).ToList();
        _isRestoring = true;
        try
        {
            if (restoreText)
            {
                _dispatcher.Invoke(() =>
                {
                    ct.ThrowIfCancellationRequested();
                    _promptExecution.AttachmentTray.RestoreAttachments(task.Id, task.Attachments, _historyService);
                });
            }

            // Task and Bug runs restore their change set; a legacy Bug consultation (and Ask, Plan) its answer.
            bool isAsk = !PromptTypes.IsTaskLike(RecordedPromptType.Of(task));

            if (isAsk)
            {
                // 1. Try snapshot, then fallback to logDoc recovery for historical runs
                string responseText = snapshot?.RawAgentResponse ?? string.Empty;

                if (string.IsNullOrWhiteSpace(responseText) && logDoc != null)
                {
                    responseText = ExtractResponseFromLog(logDoc.Lines);
                }

                // If snapshot not yet flushed to storage, read from active PromptExecution response
                if (string.IsNullOrWhiteSpace(responseText) && _promptExecution.CurrentTaskId == task.Id)
                {
                    responseText = _promptExecution.AgentResponse;
                }

                if (string.IsNullOrWhiteSpace(responseText))
                {
                    responseText = task.ErrorMessage ?? string.Empty;
                }

                bool isError = task.Status == TaskRunStatus.Failed 
                    || responseText.Contains("didn't respond", StringComparison.OrdinalIgnoreCase)
                    || responseText.StartsWith("Execution Error:", StringComparison.OrdinalIgnoreCase);

                var segments = ResponseTextSegmenter.Segment(
                    responseText,
                    _clipboard,
                    _codeHighlighter,
                    isError: isError);

                string latency = task.DurationMs > 0 ? $"{task.DurationMs:N0} ms" : string.Empty;
                string tokens = task.Usage != null ? $"{task.Usage.TotalTokens:N0} tokens" : string.Empty;

                if (restoreGraph)
                {
                    // An Ask has no change set: drop the one the session showed before, or the Ask would offer its files and chat.
                    _dispatcher.Invoke(_staging.Clear);
                    _staging.MountAskResponse(
                        task.UserPrompt,
                        segments,
                        task.ModelName ?? string.Empty,
                        latency,
                        tokens,
                        isError: isError,
                        attachedFiles: attachedFileNames);
                }

                if (restoreText)
                {
                    _dispatcher.Invoke(() =>
                    {
                        _promptExecution.SetUserPromptFromHistory(task.UserPrompt);
                        _promptExecution.AgentResponse = responseText;
                        _diagnostics.RestoreLog(logLines);
                        ShowCompositions(compositionRecords);
                        _diagnostics.UpdateRawPlan(responseText);
                    });
                }
            }
            else if (snapshot != null)
            {
                if (restoreGraph) _staging.RestoreGraphSnapshot(snapshot);
                if (restoreText)
                {
                    _dispatcher.Invoke(() =>
                    {
                        _promptExecution.SetUserPromptFromHistory(task.UserPrompt);
                        _promptExecution.AgentResponse = snapshot.RawAgentResponse;
                        _diagnostics.RestoreLog(logLines);
                        ShowCompositions(compositionRecords);
                        _diagnostics.UpdateRawPlan(snapshot.RawAgentResponse);
                    });
                }
            }
            else
            {
                _dispatcher.Invoke(() =>
                {
                    if (restoreGraph) _staging.Clear();
                    if (!restoreText) return;

                    _promptExecution.SetUserPromptFromHistory(task.UserPrompt);
                    _promptExecution.AgentResponse = task.ErrorMessage ?? string.Empty;
                    _diagnostics.RestoreLog(logLines);
                    ShowCompositions(compositionRecords);
                    _diagnostics.UpdateRawPlan(string.Empty);
                });
            }
        }
        finally
        {
            _isRestoring = false;
        }
    }

    /// <summary>Selects <paramref name="tab"/> with <paramref name="run"/> in the staging area; the run is set first,
    /// so whoever follows the selection sees the run already staged.</summary>
    private void ShowRun(Guid? tab, Guid? run)
    {
        _stagedRunId = run;
        CurrentViewingTaskId = tab;
    }

    private void AnnounceIfChanged(Guid? previousRun)
    {
        if (_stagedRunId != previousRun) StagedRunChanged?.Invoke();
    }

    public async Task ReturnToLatestTaskAsync(CancellationToken ct = default)
    {
        var latestId = _historyService.ActiveSession?.LatestTaskId;
        if (latestId.HasValue && latestId.Value != CurrentViewingTaskId)
        {
            await LoadTaskAsync(latestId.Value, ct);
        }
    }

    public async Task DeleteTaskAsync(Guid taskId, CancellationToken ct = default)
    {
        if (_ephemeralCancelledTaskId == taskId)
        {
            _ephemeralCancelledTaskId = null;
        }

        await _historyService.DeleteTaskAsync(taskId, ct);
        if (CurrentViewingTaskId == taskId || _stagedRunId == taskId || CurrentViewingTaskId == null)
        {
            await RestoreOrClearActiveTaskAsync(ct);
        }
    }

    public async Task DeleteAllTasksAsync(Guid sessionId, CancellationToken ct = default)
    {
        _ephemeralCancelledTaskId = null;
        await _historyService.DeleteAllTasksAsync(sessionId, ct);
        var previousRun = _stagedRunId;
        ShowRun(null, null);
        // On the UI thread, like every other clear here: the caller runs this on a worker (Delete All Tasks), and the
        // staging area's change events reach views bound to it.
        _dispatcher.Invoke(_staging.ClearAndReleaseRun);
        AnnounceIfChanged(previousRun);
        _dispatcher.Invoke(() =>
        {
            _promptExecution.UserPrompt = string.Empty;
            _promptExecution.AgentResponse = string.Empty;
            _diagnostics.ClearDiagnosticsLogCommand.Execute(null);
            _diagnostics.UpdateRawPlan(string.Empty);
            _diagnostics.Composition.Clear();
            _staging.SelectedDisplay.SetCompositions(null);
        });
    }    

    /// <summary>
    /// The whole drain below, both waits together. INVARIANT: it and history's own close fit in the app's 3 s exit
    /// teardown (App.OnExit, BrainGodotRoot): 1.5 s here, then at most 0.5 s for the shutdown flush (HistoryWriteQueue),
    /// 0.5 s for SessionHistoryService's lock and 0.25 s for LiteDbSessionRepository's. A longer drain is cut off by the
    /// process exit, and its timeouts never apply.
    /// </summary>
    internal static readonly TimeSpan DefaultLifecycleDrainBudget = TimeSpan.FromSeconds(1.5);

    internal TimeSpan LifecycleDrainBudget { get; set; } = DefaultLifecycleDrainBudget;

    public async ValueTask DisposeAsync()
    {
        UnhookEngineEvents();
        var drain = System.Diagnostics.Stopwatch.StartNew();
        TimeSpan Remaining() => LifecycleDrainBudget - drain.Elapsed is var left && left > TimeSpan.Zero ? left : TimeSpan.Zero;

        // A run that ended just before the app closes is still being written (its start or finish holds the lock):
        // history is closed only after it, or the run would stay recorded as running and be marked interrupted. A
        // finish is awaited by its own write, which may not have reached the lock yet.
        var pendingSaves = _runSaves.Values.ToArray();
        if (pendingSaves.Length > 0)
        {
            try
            {
                await Task.WhenAll(pendingSaves).WaitAsync(Remaining());
            }
            catch (TimeoutException)
            {
                Log.Warning("[TaskSnapshotCoordinator] {Count} finished run(s) were still being written after {Timeout}; closing anyway.", pendingSaves.Length, LifecycleDrainBudget);
            }
        }

        if (await _lifecycleLock.WaitAsync(Remaining()))
        {
            _lifecycleLock.Release();
        }
        else
        {
            Log.Warning("[TaskSnapshotCoordinator] A task start or finish was still being written after {Timeout}; closing anyway.", LifecycleDrainBudget);
        }

        _snapshotWriter.Dispose();
        await _historyService.DisposeAsync();
    }

    /// <summary>
    /// A finished run's compositions, the composition its cache verdict is read from, and its hydrated files: its own
    /// session's when that session is not shown, otherwise the panels' (the same run; the phase picked there is kept).
    /// </summary>
    private sealed record RunPanels(
        IReadOnlyList<PromptCompositionRecord> Compositions,
        PromptCompositionRecord? CachePhase,
        IReadOnlyList<string> HydrationFiles,
        IReadOnlyList<string>? ChangeSetHydratedFiles)
    {
        // The change set's files are the fallback when no hydration streamed; a background run reads its own session's.
        public static RunPanels Of(IStagingRunTarget? session, ChangeSet? shownChangeSet, DiagnosticConsoleViewModel diagnostics, PromptExecutionViewModel prompt) =>
            session is { IsSelected: false }
                ? new RunPanels(session.Display.Compositions, session.Display.Compositions.LastOrDefault(), session.Display.HydrationFiles,
                    session.CurrentChangeSet?.HydratedFiles)
                : new RunPanels(diagnostics.Composition.PhaseCompositions.ToList(), diagnostics.Composition.SelectedPhaseComposition, prompt.HydrationFiles,
                    shownChangeSet?.HydratedFiles);
    }

    /// <summary>Shows restored compositions and keeps them as the selected session's, so selecting it again shows them.</summary>
    private void ShowCompositions(IReadOnlyList<PromptCompositionRecord>? records)
    {
        _diagnostics.SetCompositions(records);
        _staging.SelectedDisplay.SetCompositions(records);
    }

    private static string ExtractResponseFromLog(IReadOnlyList<string>? lines)
    {
        if (lines == null || lines.Count == 0) return string.Empty;

        int start = -1;
        int end = -1;

        for (int i = 0; i < lines.Count; i++)
        {
            var line = lines[i];
            if (line.Contains("--- RESPONSE ---", StringComparison.Ordinal))
            {
                start = i + 1;
            }
            else if (start != -1 && (line.StartsWith("========================", StringComparison.Ordinal)
                                  || line.Contains("=== PROMPT EXECUTION COMPLETED", StringComparison.Ordinal)))
            {
                end = i;
                break;
            }
        }

        if (start != -1)
        {
            if (end == -1) end = lines.Count;
            return string.Join(Environment.NewLine, lines.Skip(start).Take(end - start)).Trim();
        }

        return string.Empty;
    }    
}
