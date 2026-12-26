using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using WonderBuild.Architecture;
using WonderBuild.Architecture.Anchors;
using WonderBuild.Architecture.Level0;
using WonderBuild.Architecture.Level1;
using WonderBuild.Architecture.Staleness;
using WonderBuild.Core.Ipc;
using WonderBuild.Core.Orchestration.PromptCache.Sources;
using WonderBuild.Core.Vcs;
using WonderBuild.Presentation.Abstractions;
using WonderBuild.Presentation.Common.Abstractions;
using WonderBuild.Presentation.Staging.ViewModels.Graph;

namespace WonderBuild.Presentation.Architecture;

/// <summary>
/// Loads and refreshes the Architecture tab's record: single-flight refreshes, the symbol-map fetch, git info, the
/// once-only Auto-group, staleness evaluation and applying its report, the busy flag, and the guarded entry that keeps
/// failures out of the shells (they end up in the status line and the log).
/// </summary>
internal sealed class ArchRefreshCoordinator : IDisposable
{
    /// <summary>How long one staleness pass waits for the editor's unsaved-file list before going on without it.</summary>
    private static readonly TimeSpan UnsavedFilesTimeout = TimeSpan.FromSeconds(2);

    private readonly ArchRefreshServices _services;
    private readonly IUiDispatcher _dispatcher;
    private readonly IArchTabView _view;
    private readonly ArchRecordStore _store;
    private readonly ArchExactCheckCoordinator _exact;
    private readonly DeterministicLevel0Builder _level0Builder;

    private long _reportSequence;
    private long _appliedReportSequence;
    private CancellationTokenSource? _loadCts;

    // Single-flight refresh: one run at a time; requests made while it runs coalesce into one follow-up run.
    private readonly object _refreshGate = new();
    private TaskCompletionSource? _activeRefresh;
    private TaskCompletionSource? _queuedRefresh;
    private volatile bool _hasLoadedOnce;
    private volatile bool _followsStoredMap;

    // The unsaved files (workspace-relative) the last staleness pass used; null before one asked the editor.
    private IReadOnlySet<string>? _lastUnsavedFiles;

    // Drops every cache of the workspace shown before (UI thread): set by the tab, which owns the caches.
    private readonly Action _onWorkspaceReplaced;

    // Drops the caches built from the symbol map a refresh replaced (UI thread): set by the tab, which owns the caches.
    private readonly Action _onSymbolMapReplaced;

    public ArchRefreshCoordinator(
        ArchRefreshServices services,
        IUiDispatcher dispatcher,
        IArchTabView view,
        ArchRecordStore store,
        ArchExactCheckCoordinator exact,
        DeterministicLevel0Builder level0Builder,
        Action onWorkspaceReplaced,
        Action onSymbolMapReplaced)
    {
        _onWorkspaceReplaced = onWorkspaceReplaced ?? throw new ArgumentNullException(nameof(onWorkspaceReplaced));
        _onSymbolMapReplaced = onSymbolMapReplaced ?? throw new ArgumentNullException(nameof(onSymbolMapReplaced));
        _services = services;
        _dispatcher = dispatcher;
        _view = view;
        _store = store;
        _exact = exact;
        _level0Builder = level0Builder;
    }

    /// <summary>
    /// Loads the map the first time the tab is opened, and again when the shown record is another workspace's (the
    /// editor switched). Concurrent callers share one load: while a refresh is running they await it instead of
    /// starting another. Otherwise opening the tab re-checks the shown Level 1 flow's exact call edges. Never throws.
    /// </summary>
    public Task EnsureLoadedAsync(CancellationToken ct)
    {
        if (!_view.IsLive) return Task.CompletedTask;
        if (_hasLoadedOnce && !ShowsAnotherWorkspace())
        {
            lock (_refreshGate)
            {
                if (_activeRefresh != null) return _activeRefresh.Task;
            }
            return RunGuardedAsync("tab open", _ => _dispatcher.InvokeAsync(StartExactCheckOfShownFlow), ct);
        }

        return RequestRefresh(joinInFlight: true, ct);
    }

    /// <summary>
    /// The editor linked another workspace: a tab that has loaded refreshes now, so it never shows the previous
    /// workspace's map (a tab never opened loads on open; until then only the stored map is read, for its pins, see
    /// <see cref="FollowStoredMapAsync"/>). Never throws.
    /// </summary>
    public Task OnWorkspaceChangedAsync()
    {
        if (!_view.IsLive) return Task.CompletedTask;
        if (!_hasLoadedOnce)
        {
            if (!IsRefreshing) return _followsStoredMap ? ReadStoredPinsAsync() : Task.CompletedTask;
            // INVARIANT: a switch is never dropped because the first load is still running. That load may already have
            // read the previous workspace's key and files and will show them, so one more refresh follows it.
            _refreshedForWrite.Reset();
            return RequestRefresh(joinInFlight: false, CancellationToken.None);
        }

        if (!ShowsAnotherWorkspace()) return Task.CompletedTask;
        _services.LogSink?.AppendLog("[Architecture] The editor linked another workspace; loading its map.");
        // The mark is the previous workspace's: a file there stamped in the future would hold back this one's refreshes.
        _refreshedForWrite.Reset();
        return RequestRefresh(joinInFlight: false, CancellationToken.None);
    }

    /// <summary>
    /// What is pinned on the stored map holds for runs before the tab is opened (never, in the terminal), now and after
    /// each switch of the workspace. Only the stored record is read: nothing is built, checked or saved. A map the tab
    /// has loaded, or is loading, stays. Never throws.
    /// </summary>
    public Task FollowStoredMapAsync()
    {
        _followsStoredMap = true;
        return !_view.IsLive || _hasLoadedOnce || IsRefreshing ? Task.CompletedTask : ReadStoredPinsAsync();
    }

    private bool IsRefreshing
    {
        get { lock (_refreshGate) return _activeRefresh != null; }
    }

    private Task ReadStoredPinsAsync() => RunGuardedAsync("stored map", LoadStoredAsync, CancellationToken.None);

    private async Task LoadStoredAsync(CancellationToken token)
    {
        string? key = _services.HostBridge.WorkspaceKey;
        if (_services.Repository == null || string.IsNullOrWhiteSpace(key)) return;
        var (stored, _) = await ReadStoredAsync(key, token).ConfigureAwait(false);
        await _dispatcher.InvokeAsync(() => _store.CommitOnUiThread(
            current =>
            {
                // Another switch meanwhile loads its own map, and a pin changed meanwhile stays changed.
                if (!string.Equals(_services.HostBridge.WorkspaceKey, key, StringComparison.OrdinalIgnoreCase)) return current;
                if (string.Equals(current?.WorkspaceKey, key, StringComparison.OrdinalIgnoreCase)) return current;
                // A workspace without a map takes the previous one's pins away.
                return stored ?? (current == null ? null : WorkspaceArchitectureRecord.Empty(key, _services.HostBridge.WorkspaceRootPath));
            },
            reproject: false,
            persist: false)).ConfigureAwait(false);
    }

    /// <summary>The workspace's stored map as this version reads it, and how many old intent nodes it lost by that.</summary>
    private async Task<(WorkspaceArchitectureRecord? Record, int StrippedNodes)> ReadStoredAsync(string workspaceKey, CancellationToken token)
    {
        var loaded = await _services.Repository!.GetArchitectureAsync(workspaceKey, token).ConfigureAwait(false);
        if (loaded == null) return (null, 0);
        // Intent nodes are gone: a stored map that still has some loses them here, before the merge, and is saved
        // through the normal commit; the status line says so once.
        (loaded, int strippedNodes) = ArchLegacyIntentStrip.Apply(loaded);
        // Maps saved before step ids carried their project: every id (and what names a step by it) is rewritten here.
        loaded = ArchStepIds.Migrate(loaded);
        // Maps saved before error branches had their own id: a pair's two branches get distinct ids here.
        return (ArchRecordQueries.WithUniqueEdgeIds(loaded), strippedNodes);
    }

    /// <summary>
    /// The shown record belongs to another workspace than the linked editor's. Unknown (no record, or no workspace
    /// linked, e.g. after a lost connection) is not another workspace.
    /// </summary>
    private bool ShowsAnotherWorkspace()
    {
        string? linked = _services.HostBridge.WorkspaceKey;
        string? shown = _store.Current?.WorkspaceKey;
        return !string.IsNullOrWhiteSpace(linked) && shown != null && !string.Equals(shown, linked, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// Fetches a fresh symbol map and rebuilds the record. Single-flight: a request made while a refresh runs is
    /// coalesced with any other such request into one follow-up run, which the returned task waits for. Never throws.
    /// </summary>
    public Task RefreshAsync(CancellationToken ct)
    {
        if (!_view.IsLive) return Task.CompletedTask;
        return RequestRefresh(joinInFlight: false, ct);
    }

    /// <summary>
    /// Reads the editor's files again before code is stamped (a paid map's anchors, Still correct): the held symbol map
    /// is the last refresh's, while the file text is read at the stamp, so lines an edit moved since would be hashed at
    /// their old places. Skipped when nothing was written since the held map was read (<see cref="ArchDiskChanges"/>):
    /// the held outline then matches the text on disk, and asking the editor again would only cost the wait. Nothing
    /// to read without a connected editor. Never throws.
    /// </summary>
    /// <param name="files">
    /// The workspace-relative files about to be stamped; null when any file of the map may be (a paid call anchors
    /// what the model names), which also checks for files the map does not list yet.
    /// </param>
    public async Task RefreshBeforeStampingAsync(IReadOnlyCollection<string>? files, CancellationToken ct)
    {
        if (!_view.IsLive || !_services.Peripheral.IsConnected) return;
        if (await HeldMapMatchesDiskAsync(files, ct).ConfigureAwait(false)) return;
        await RequestRefresh(joinInFlight: false, ct).ConfigureAwait(false);
    }

    /// <summary>
    /// The held map was read from the editor and none of <paramref name="files"/> was written since. A failed check is
    /// "not known", so the editor is asked. The times are read off the UI thread.
    /// </summary>
    private async Task<bool> HeldMapMatchesDiskAsync(IReadOnlyCollection<string>? files, CancellationToken ct)
    {
        try
        {
            var (map, readAtUtc) = await _dispatcher.InvokeAsync(() => (_store.SymbolMap, _store.SymbolMapReadAtUtc)).ConfigureAwait(false);
            if (map == null || readAtUtc is not { } readAt) return false;
            var lastWriteUtc = LastWriteUtc;
            return !await Task.Run(() => ArchDiskChanges.AnySince(map, files, readAt, lastWriteUtc), ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            Serilog.Log.Debug(ex, "[Architecture] Could not compare file times with the held map; reading the editor's files again.");
            return false;
        }
    }

    /// <summary>
    /// Evaluates staleness for what is shown (an exact check finished, a rule or a seen-file mark changed). When a file
    /// that holds some step's code was written since the held map was read, the editor's files are read again instead
    /// (a refresh, which evaluates and redraws): checked against the old outline, the new text would show steps Edited
    /// or Drifted that only moved. Never throws anything but a cancellation.
    /// </summary>
    public async Task ReevaluateOnFreshFilesAsync(CancellationToken ct)
    {
        if (await StepCodeWrittenSinceMapAsync(ct).ConfigureAwait(false))
        {
            // Not bound to the caller's token: the refresh starts the shown flow's call check anew, which cancels the
            // check that asked for this.
            await RequestRefresh(joinInFlight: false, CancellationToken.None).ConfigureAwait(false);
            return;
        }

        await EvaluateAndApplyReportAsync(workspaceRoot: null, ct).ConfigureAwait(false);
    }

    // INVARIANT: one state of the disk starts at most one refresh. Without it a file stamped later than this machine's
    // clock (a drive with another clock) would look newly written after every refresh, and refresh without end. It is
    // the linked workspace's: a switch resets it.
    private readonly WriteMark _refreshedForWrite = new();

    private async Task<bool> StepCodeWrittenSinceMapAsync(CancellationToken ct)
    {
        if (!_view.IsLive || !_services.Peripheral.IsConnected) return false;
        try
        {
            var (record, map, readAtUtc) = await _dispatcher
                .InvokeAsync(() => (_store.Current, _store.SymbolMap, _store.SymbolMapReadAtUtc)).ConfigureAwait(false);
            if (record == null || map == null || readAtUtc is not { } readAt) return false;

            var lastWriteUtc = LastWriteUtc;
            DateTime? latest = await Task.Run(() =>
            {
                var files = record.Subsystems
                    .SelectMany(s => s.Level1Graph?.Steps ?? Array.Empty<ArchStepNode>())
                    .SelectMany(s => s.SafeAnchors)
                    .Select(a => a.RelativeFilePath)
                    .Where(f => !string.IsNullOrWhiteSpace(f))
                    .Distinct(StringComparer.OrdinalIgnoreCase);
                return ArchDiskChanges.LatestWriteAfter(map, files, readAt, lastWriteUtc);
            }, ct).ConfigureAwait(false);

            return latest is { } written && _refreshedForWrite.TryAdvance(written);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            Serilog.Log.Debug(ex, "[Architecture] Could not compare file times with the held map; evaluating against it.");
            return false;
        }
    }

    /// <summary>When a file or folder was last written (UTC), null when it is not there; replaceable for tests.</summary>
    internal Func<string, DateTime?> LastWriteUtc { get; set; } = ArchDiskChanges.LastWriteOnDisk;

    /// <summary>The clock a read of the editor's files is timed with; replaceable for tests.</summary>
    internal Func<DateTime> UtcNow { get; set; } = () => DateTime.UtcNow;

    /// <summary>
    /// Rebuilds the record from <paramref name="symbolMap"/> (no fetch). The newest call wins: a refresh still
    /// running is cancelled. Never throws.
    /// </summary>
    public Task RefreshWithSymbolMapAsync(WorkspaceSymbolMapPayload? symbolMap, CancellationToken ct)
    {
        if (!_view.IsLive) return Task.CompletedTask;
        return RunGuardedAsync(
            "refresh",
            token => RefreshPipelineAsync(_ => Task.FromResult(symbolMap), readFromEditor: false, token),
            ct);
    }

    private Task RequestRefresh(bool joinInFlight, CancellationToken ct)
    {
        TaskCompletionSource run;
        lock (_refreshGate)
        {
            if (_activeRefresh != null)
            {
                if (joinInFlight) return _activeRefresh.Task;
                _queuedRefresh ??= new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                return _queuedRefresh.Task;
            }

            run = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            _activeRefresh = run;
        }

        _ = DrainRefreshesAsync(run, ct);
        return run.Task;
    }

    /// <summary>Runs the started refresh, then the coalesced follow-up (if any) until none is queued. Never throws.</summary>
    private async Task DrainRefreshesAsync(TaskCompletionSource run, CancellationToken ct)
    {
        while (true)
        {
            await RunGuardedAsync(
                "refresh",
                token => RefreshPipelineAsync(FetchSymbolMapAsync, readFromEditor: true, token),
                ct).ConfigureAwait(false);

            TaskCompletionSource? next;
            lock (_refreshGate)
            {
                next = _queuedRefresh;
                _queuedRefresh = null;
                _activeRefresh = next;
            }

            run.TrySetResult();
            if (next == null) return;

            // The follow-up serves several callers, so it is not bound to the first caller's token; disposal and
            // switching the feature off still cancel it through _loadCts.
            run = next;
            ct = CancellationToken.None;
        }
    }

    /// <summary>
    /// The one guarded entry for fire-and-forget and shell-triggered work: cancellation is silent, any other failure
    /// is logged (Serilog and the diagnostics sink) and shown in the status line; nothing escapes.
    /// </summary>
    public async Task RunGuardedAsync(string operation, Func<CancellationToken, Task> work, CancellationToken ct)
    {
        try
        {
            await work(ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex)
        {
            Serilog.Log.Warning(ex, "[Architecture] {Operation} failed.", operation);
            _services.LogSink?.AppendLog($"[Architecture] {operation} failed: {ex.Message}");
            try
            {
                await _dispatcher.InvokeAsync(() => _view.StatusMessage = $"Architecture {operation} failed: {ex.Message}").ConfigureAwait(false);
            }
            catch (Exception dispatchEx)
            {
                Serilog.Log.Debug(dispatchEx, "[Architecture] Could not show the {Operation} failure.", operation);
            }
        }
    }

    /// <summary>
    /// Gets the symbol map, rebuilds and commits the record, evaluates it and redraws. Cancellation and failures
    /// propagate (callers go through <see cref="RunGuardedAsync"/>); the busy flag is always cleared.
    /// </summary>
    /// <param name="readFromEditor">
    /// The map comes from the editor now, so the time it was asked for is kept with it; a map handed in has no known age.
    /// </param>
    private async Task RefreshPipelineAsync(
        Func<CancellationToken, Task<WorkspaceSymbolMapPayload?>> getSymbolMap,
        bool readFromEditor,
        CancellationToken ct)
    {
        if (!_view.IsLive) return;

        var linkedCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        var previous = Interlocked.Exchange(ref _loadCts, linkedCts);
        try { previous?.Cancel(); } catch (ObjectDisposedException) { }
        var token = linkedCts.Token;

        // Named, so "Working…" is never read as a model call: a refresh only reads the editor's file list (0 tok).
        await _dispatcher.InvokeAsync(() =>
        {
            _view.BeginBusy();
            _view.BusyText ??= RefreshBusyText;
        });
        try
        {
            // INVARIANT: taken before the editor is asked, so a file written while it answers counts as written after.
            DateTime? readAtUtc = readFromEditor ? UtcNow() : null;
            var received = await getSymbolMap(token).ConfigureAwait(false);
            token.ThrowIfCancellationRequested();

            // The editor switched workspaces while its files were read: the answer and the linked workspace disagree,
            // so saving under either key would put one workspace's files over the other's map and mapped flows. Save
            // nothing; the switch's own refresh, or this retry, reads the files again once both agree.
            if (AnswersForAnotherWorkspace(received))
            {
                _services.LogSink?.AppendLog("[Architecture] The editor switched workspaces while its files were read; reading them again.");
                ScheduleRetryAfterEmptyAnswer();
                return;
            }

            // An editor that is still starting (or has no folder open) answers with no files. That is "no data yet",
            // never "the workspace is empty": building from it would drop every project and its mapped flows and save
            // that over the stored map. Show the stored map instead, save nothing, and ask again shortly.
            // The exception: a folder is open and the editor found no source file in it (it counts files on disk, so
            // this is not one still loading). The workspace really is empty, so the map is built from it: projects
            // whose files are gone leave (the last one included), and mapped flows stay, as on any complete answer.
            bool confirmedEmpty = received is { Outlines.Count: 0, MatchedFileCount: 0 } &&
                                  !string.IsNullOrWhiteSpace(received.WorkspaceRoot);
            bool emptyAnswer = !confirmedEmpty && (received is null or { Outlines.Count: 0 });
            var symbolMap = emptyAnswer ? null : received;

            string wsKey = ResolveWorkspaceKey(received);
            string? wsRoot = received?.WorkspaceRoot ?? _services.HostBridge.WorkspaceRootPath;

            // Inputs are captured here; the record itself is re-read when the result is committed, so an edit made
            // while this refresh awaits is merged into the rebuilt record instead of being overwritten by it.
            // A record of another workspace (e.g. the "default" one shown before the editor said which workspace this
            // is) is never a basis: this workspace's stored record is loaded instead.
            bool SameWorkspace(WorkspaceArchitectureRecord? record) =>
                record != null && string.Equals(record.WorkspaceKey, wsKey, StringComparison.OrdinalIgnoreCase);
            WorkspaceArchitectureRecord? baseline = SameWorkspace(_store.Current) ? _store.Current : null;
            WorkspaceArchitectureRecord? loaded = null;
            int strippedNodes = 0;
            if (baseline == null && _services.Repository != null)
            {
                (loaded, strippedNodes) = await ReadStoredAsync(wsKey, token).ConfigureAwait(false);
            }

            token.ThrowIfCancellationRequested();

            string? headSha = null;
            string? branch = null;
            if (_services.Git != null && !string.IsNullOrWhiteSpace(wsRoot))
            {
                try
                {
                    headSha = await _services.Git.GetHeadShaAsync(wsRoot, token).ConfigureAwait(false);
                    branch = await _services.Git.GetCurrentBranchAsync(wsRoot, token).ConfigureAwait(false);
                }
                catch (Exception ex) when (ex is GitCommandException or DirectoryNotFoundException)
                {
                }
            }

            token.ThrowIfCancellationRequested();

            // Deterministic and keeps pins, positions and notes of the record it is given. The builder
            // makes a new record, so the tab's own once-only Auto-group flag is carried over here.
            WorkspaceArchitectureRecord Merge(WorkspaceArchitectureRecord? current)
            {
                if (symbolMap == null) return current ?? WorkspaceArchitectureRecord.Empty(wsKey, wsRoot);
                var built = _level0Builder.Build(
                    wsKey,
                    symbolMap,
                    current,
                    additionalFileReferences: null,
                    headCommitSha: headSha,
                    syncedBranch: branch);
                return current?.AutoGroupDone == true && !built.AutoGroupDone ? built with { AutoGroupDone = true } : built;
            }

            // Built off the UI thread against the captured record; rebuilt in the commit only if the record moved on.
            WorkspaceArchitectureRecord? start = baseline ?? loaded;
            WorkspaceArchitectureRecord precomputed = Merge(start);

            bool committed = false;
            string? autoGroupStatus = null;
            await _dispatcher.InvokeAsync(() =>
            {
                if (token.IsCancellationRequested) return;
                if (symbolMap != null)
                {
                    bool mapReplaced = _store.SymbolMap != null && !ReferenceEquals(symbolMap, _store.SymbolMap);
                    _store.SetSymbolMap(symbolMap, headSha, readAtUtc);
                    if (mapReplaced) _onSymbolMapReplaced();
                }

                WorkspaceArchitectureRecord? basisUsed = null;
                bool sameWorkspace = false;
                _store.CommitOnUiThread(
                    current =>
                    {
                        sameWorkspace = SameWorkspace(current);
                        var basis = sameWorkspace ? current : loaded;
                        basisUsed = basis;
                        return ReferenceEquals(basis, start) ? precomputed : Merge(basis);
                    },
                    reproject: false,
                    persist: symbolMap != null);
                committed = _store.Current != null;

                // Another workspace's entries and removed rules never carry over, even when this answer had no files.
                if (committed && !sameWorkspace)
                {
                    // The previous workspace's caches go now: nothing redraws from its record or map after this.
                    _onWorkspaceReplaced();
                    _store.NewDependencies = Array.Empty<ArchNewDependency>();
                    _store.ReleasedRuleKeys.Clear();
                    // No files yet: the held map is the previous workspace's; evaluating against it marks steps Broken.
                    if (symbolMap == null) _store.ClearSymbolMap();
                }

                // Dependencies this refresh added since the shown map (none on the first load or another workspace's).
                // A pair whose avoid rule was removed is drawn again; that is not a new dependency.
                if (committed && symbolMap != null)
                {
                    _store.NewDependencies = ArchNewDependencies.Track(
                        _store.NewDependencies,
                        sameWorkspace && _hasLoadedOnce ? basisUsed : null,
                        _store.Current!,
                        _store.ReleasedRuleKeys);
                    _store.ReleasedRuleKeys.Clear();
                }
                if (committed && symbolMap != null) autoGroupStatus = AutoGroupOnFirstLoad();
            });

            token.ThrowIfCancellationRequested();
            if (!committed) return;

            var report = await EvaluateAndApplyReportAsync(wsRoot, token).ConfigureAwait(false);
            token.ThrowIfCancellationRequested();

            await _dispatcher.InvokeAsync(() =>
            {
                if (token.IsCancellationRequested || _store.Current == null) return;
                _hasLoadedOnce = true;
                // Waiting while an empty answer left nothing to show and another ask is still to come.
                _view.IsWaitingForEditor = emptyAnswer && _store.Current.Subsystems.Count == 0 &&
                                           _emptyAnswerRetries < MaxEmptyAnswerRetries;
                var shownReport = report ?? _store.Report;
                _view.GitBaselineNotice = CombineToolbarNotices(shownReport);
                _view.CanResyncBaseline = !string.IsNullOrWhiteSpace(shownReport?.GitBaselineNotice);
                _view.RequestReproject();
                _view.StatusMessage = emptyAnswer
                    ? "Waiting for the editor's file list; showing the saved map."
                    : strippedNodes > 0 ? ArchLegacyIntentStrip.StatusText(strippedNodes)
                    : autoGroupStatus ?? ArchRecordQueries.BuildStatusSummary(_store.Current!, _store.Report);
                _view.PopulateStagingArchChips(_services.Staging.StagingGraph as StagingGraph);

                // A refresh is an explicit trigger (task settled, commit, Re-sync): the shown flow's exact edges
                // are fetched again even when its outline stamp did not move (see ComputeSubsystemStamp).
                StartExactCheckOfShownFlow();
            });

            if (emptyAnswer) ScheduleRetryAfterEmptyAnswer();
            else _emptyAnswerRetries = 0;
        }
        finally
        {
            Interlocked.CompareExchange(ref _loadCts, null, linkedCts);
            linkedCts.Dispose();
            // Each run releases its own hold: a newer refresh, or a paid call, keeps the flag while it runs.
            await _dispatcher.InvokeAsync(() =>
            {
                _view.EndBusy();
                // A paid call's own text, or a newer refresh still holding the flag, is left alone.
                if (!_view.IsBusy && _view.BusyText == RefreshBusyText) _view.BusyText = null;
            });
        }
    }

    /// <summary>The header's busy text while a refresh reads the editor's files and rebuilds the map (no model call).</summary>
    public const string RefreshBusyText = "Reading the editor's files · 0 tok";

    private const int MaxEmptyAnswerRetries = 5;
    private int _emptyAnswerRetries;

    /// <summary>The editor answered with no files (still starting): ask again after 2, 4, 8, 16 and 32 seconds.</summary>
    private void ScheduleRetryAfterEmptyAnswer()
    {
        if (_emptyAnswerRetries >= MaxEmptyAnswerRetries || !_view.IsLive) return;
        int delayMs = 2000 << _emptyAnswerRetries++;
        _ = Task.Run(async () =>
        {
            await Task.Delay(delayMs).ConfigureAwait(false);
            if (_view.IsLive) await RefreshAsync(CancellationToken.None).ConfigureAwait(false);
        });
    }

    /// <summary>Re-populates architecture context chips on the live staging/plan graph (UI thread).</summary>
    public void RefreshStagingChips() =>
        _view.PopulateStagingArchChips(_services.Staging.StagingGraph as StagingGraph);

    private void StartExactCheckOfShownFlow()
    {
        if (_view.ViewLevel == ArchViewLevel.Level1 && !string.IsNullOrWhiteSpace(_view.ActiveSubsystemId))
        {
            _exact.Start(_view.ActiveSubsystemId, force: true);
        }
    }

    /// <summary>
    /// The once-only Auto-group (0 tok, deterministic; UI thread): when a Level 0 build leaves more than
    /// <see cref="ArchSubsystemGrouping.SuggestAutoGroupThreshold"/> Primary subsystems ungrouped and the record has no
    /// groups yet, it is grouped and <see cref="WorkspaceArchitectureRecord.AutoGroupDone"/> is set so it never happens
    /// again for this record. A saved map whose auto groups put most of the product into one card
    /// (<see cref="ArchSubsystemGrouping.HasOversizedAutoGroup"/>) is regrouped once the same way. Returns the status line
    /// to show, or null when nothing was grouped.
    /// </summary>
    private string? AutoGroupOnFirstLoad()
    {
        string? status = null;
        _store.CommitOnUiThread(
            current =>
            {
                if (current == null) return current;
                bool regroup = ArchSubsystemGrouping.HasOversizedAutoGroup(current);
                if (!regroup)
                {
                    if (current.AutoGroupDone || current.SubsystemGroups is { Count: > 0 }) return current;
                    if (ArchSubsystemGrouping.UngroupedPrimaryCount(current) <= ArchSubsystemGrouping.SuggestAutoGroupThreshold) return current;
                }

                var regrouped = ArchSubsystemGrouping.AutoGroup(current);
                if (regroup && ReferenceEquals(regrouped, current)) return current;
                var grouped = regrouped with { AutoGroupDone = true, UpdatedAtUtc = DateTime.UtcNow };
                var groups = ArchSubsystemGrouping.EffectiveGroups(grouped);
                if (groups.Count > 0)
                {
                    int projects = groups.Sum(g => g.MemberIds.Count);
                    status = $"Grouped {ArchGraphProjector.Plural(projects, "project")} into {ArchGraphProjector.Plural(groups.Count, "group")} · Ungroup any group to undo";
                }
                return grouped;
            },
            reproject: false,
            persist: true);
        return status;
    }

    /// <summary>
    /// Evaluates staleness for the current record off the UI thread and applies the report on it, unless a newer
    /// evaluation has already been applied or the shown record is of another workspace by then. Returns the report (null
    /// when there is no record).
    /// </summary>
    public async Task<ArchEvaluationReport?> EvaluateAndApplyReportAsync(string? workspaceRoot, CancellationToken ct)
    {
        WorkspaceArchitectureRecord? record = null;
        WorkspaceSymbolMapPayload? symbolMap = null;
        Dictionary<string, IReadOnlyList<ArchSymbolCallEdge>>? exactEdges = null;
        long sequence = 0;
        await _dispatcher.InvokeAsync(() =>
        {
            record = _store.Current;
            symbolMap = _store.SymbolMap;
            exactEdges = _exact.CollectCachedExactEdges();
            sequence = ++_reportSequence;
        }).ConfigureAwait(false);

        if (record == null) return null;

        string? effectiveRoot = workspaceRoot ?? record.WorkspaceRoot;
        var unsavedFiles = await TryListUnsavedFilesAsync(symbolMap, effectiveRoot, ct).ConfigureAwait(false);
        Volatile.Write(ref _lastUnsavedFiles, unsavedFiles);

        var report = await _services.StalenessEvaluator.EvaluateAsync(
            enableArchitectureDag: true,
            architecture: record,
            symbolMap: symbolMap,
            workspaceRoot: effectiveRoot,
            exactCallEdgesBySubsystem: exactEdges!,
            ct: ct,
            includeLiveExactIpc: false,
            unsavedFiles: unsavedFiles).ConfigureAwait(false);

        ct.ThrowIfCancellationRequested();

        await _dispatcher.InvokeAsync(() =>
        {
            // A pass of the workspace shown before (the editor switched while it ran) is of another record: its report
            // and anchor rebaseline never land on this one, whatever their order.
            if (!string.Equals(_store.Current?.WorkspaceKey, record.WorkspaceKey, StringComparison.OrdinalIgnoreCase)) return;
            if (sequence < _appliedReportSequence) return;
            _appliedReportSequence = sequence;
            _store.Report = report;

            // Anchors hashed under older rules were recomputed, not compared; store them once so later passes compare.
            _store.CommitOnUiThread(current => current == null ? null : ArchAnchorRebaseline.Apply(current, report), reproject: false, persist: true);
        }).ConfigureAwait(false);

        return report;
    }

    /// <summary>
    /// The editor's set of unsaved files changed (<c>workspace/dirtyFilesChanged</c>: an edit, a save, a revert, a dirty
    /// file closed without saving). A revert writes nothing to disk, so no other trigger would clear its "Unsaved"
    /// badge. Staleness is evaluated again (the unsaved files are read with it) only when the set differs from the one
    /// the shown report used; no symbol map is fetched unless a file was written since. Never throws.
    /// </summary>
    public Task OnUnsavedFilesChangedAsync(IReadOnlyList<string> files)
    {
        if (!_view.IsLive || !_view.IsArchitectureDagEnabled || !_hasLoadedOnce) return Task.CompletedTask;
        return RunGuardedAsync("unsaved files", async token =>
        {
            var (record, map) = await _dispatcher.InvokeAsync(() => (_store.Current, _store.SymbolMap)).ConfigureAwait(false);
            if (record == null) return;
            var now = NormalizeUnsaved(files, map, record.WorkspaceRoot);
            var used = Volatile.Read(ref _lastUnsavedFiles) ?? new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            if (now.SetEquals(used)) return;

            await ReevaluateOnFreshFilesAsync(token).ConfigureAwait(false);
            await _dispatcher.InvokeAsync(_view.RequestReproject).ConfigureAwait(false);
        }, CancellationToken.None);
    }

    private static HashSet<string> NormalizeUnsaved(IEnumerable<string> files, WorkspaceSymbolMapPayload? symbolMap, string? workspaceRoot)
    {
        var roots = WorkspaceSymbolFormatter.NormalizeRoots(symbolMap?.WorkspaceRoot ?? workspaceRoot, symbolMap?.WorkspaceRoots);
        return files
            .Where(p => !string.IsNullOrWhiteSpace(p))
            .Select(p => ArchSymbolUtilities.NormalizeRelativePath(p, roots))
            .Where(p => p.Length > 0)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
    }

    /// <summary>
    /// The editor's unsaved files as workspace-relative paths, asked once per staleness pass so anchors edited only in
    /// unsaved buffers show as "Unsaved". Null (no call at all) when the feature is off or the editor is not
    /// connected; a failed or slow answer counts as no unsaved files.
    /// </summary>
    private async Task<IReadOnlySet<string>?> TryListUnsavedFilesAsync(
        WorkspaceSymbolMapPayload? symbolMap,
        string? workspaceRoot,
        CancellationToken ct)
    {
        if (!_view.IsArchitectureDagEnabled || _services.WorkspaceActions is not { IsConnected: true } actions) return null;

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(UnsavedFilesTimeout);
        try
        {
            var dirty = await actions.ListDirtyFilesAsync(timeout.Token).ConfigureAwait(false);
            return NormalizeUnsaved(dirty, symbolMap, workspaceRoot);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            Serilog.Log.Debug(ex, "[Architecture] Unsaved-file list unavailable; staleness uses what is on disk.");
            return null;
        }
    }

    /// <summary>The toolbar banner text: the git baseline notice and the multi-root collision notice, either or both.</summary>
    private static string? CombineToolbarNotices(ArchEvaluationReport report)
    {
        var parts = new[] { report.GitBaselineNotice, report.MultiRootNotice }
            .Where(n => !string.IsNullOrWhiteSpace(n))
            .ToList();
        return parts.Count == 0 ? null : string.Join(" · ", parts);
    }

    private async Task<WorkspaceSymbolMapPayload?> FetchSymbolMapAsync(CancellationToken ct)
    {
        if (!_services.Peripheral.IsConnected) return _store.SymbolMap;
        var (excludes, ruleIds, foldOver) = await _services.SymbolSource.ResolveSymbolMapScopeAsync(ct).ConfigureAwait(false);
        return await _services.Peripheral.GetWorkspaceSymbolMapAsync(
            customExcludes: excludes,
            activeReferenceRuleIds: ruleIds,
            maxListedFilesPerFolder: foldOver,
            ct: ct).ConfigureAwait(false);
    }

    /// <summary>
    /// The key the map is stored under: the host's workspace key, or (before the host has said which workspace is open)
    /// the same hash of the symbol map's root, so an early refresh finds the saved map instead of building a new one
    /// without its mapped flows under the raw path. "default" when neither is known.
    /// </summary>
    public string ResolveWorkspaceKey(WorkspaceSymbolMapPayload? symbolMap) =>
        !string.IsNullOrWhiteSpace(_services.HostBridge.WorkspaceKey)
            ? _services.HostBridge.WorkspaceKey!
            : WorkspaceInfoPayload.ComputeWorkspaceKey(symbolMap?.WorkspaceRoot) ?? "default";

    /// <summary>
    /// The symbol map names another workspace root than the linked editor's (both known). Both sides take the root
    /// from the editor's first workspace folder, so they agree except across a workspace switch. The roots are
    /// compared (normalized as the key normalizes them); the host's root and key change together.
    /// </summary>
    private bool AnswersForAnotherWorkspace(WorkspaceSymbolMapPayload? received)
    {
        // No key yet: the host has not said which workspace is open, so nothing is linked to disagree with.
        if (string.IsNullOrWhiteSpace(_services.HostBridge.WorkspaceKey)) return false;
        string? linked = WorkspaceInfoPayload.ComputeWorkspaceKey(_services.HostBridge.WorkspaceRootPath);
        string? answered = WorkspaceInfoPayload.ComputeWorkspaceKey(received?.WorkspaceRoot);
        return !string.IsNullOrWhiteSpace(linked) && answered != null &&
               !string.Equals(linked, answered, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>Cancels a running refresh (the feature was switched off).</summary>
    public void CancelLoad()
    {
        try
        {
            Volatile.Read(ref _loadCts)?.Cancel();
        }
        catch (ObjectDisposedException)
        {
        }
    }

    public void Dispose()
    {
        var loadCts = Interlocked.Exchange(ref _loadCts, null);
        try { loadCts?.Cancel(); } catch (ObjectDisposedException) { }
    }
}

/// <summary>
/// The latest file write a refresh has already answered. A write counts once: <see cref="TryAdvance"/> is true only
/// for a write later than every one before it, since the last <see cref="Reset"/>.
/// </summary>
internal sealed class WriteMark
{
    private long _ticks;

    public bool TryAdvance(DateTime written)
    {
        long ticks = written.Ticks;
        for (long seen = Interlocked.Read(ref _ticks); ticks > seen; seen = Interlocked.Read(ref _ticks))
        {
            if (Interlocked.CompareExchange(ref _ticks, ticks, seen) == seen) return true;
        }
        return false;
    }

    public void Reset() => Interlocked.Exchange(ref _ticks, 0);
}

/// <summary>The host services the refresh pipeline reads from (all owned by the host, none disposed here).</summary>
internal sealed record ArchRefreshServices(
    IArchHostBridge HostBridge,
    IStagingAreaCoordinator Staging,
    IEditorPeripheral Peripheral,
    WorkspaceSymbolContextSource SymbolSource,
    IWorkspaceArchitectureRepository? Repository,
    IWorkspaceGit? Git,
    IEditorWorkspaceActions? WorkspaceActions,
    ArchStalenessEvaluator StalenessEvaluator,
    IDiagnosticsLogSink? LogSink);
