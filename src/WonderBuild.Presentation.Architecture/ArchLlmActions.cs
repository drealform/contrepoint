using System;
using System.Diagnostics.CodeAnalysis;
using System.Windows.Input;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Threading.Tasks;
using WonderBuild.Architecture;
using WonderBuild.Architecture.Anchors;
using WonderBuild.Architecture.Llm;
using WonderBuild.Architecture.Level0;
using WonderBuild.Architecture.Level1;
using WonderBuild.Architecture.Staleness;
using WonderBuild.Core.Ipc;
using WonderBuild.Core.Llm;
using WonderBuild.Presentation.Abstractions;
using WonderBuild.Presentation.Common;
using WonderBuild.Presentation.Common.Abstractions;

namespace WonderBuild.Presentation.Architecture;

/// <summary>
/// The paid, user-confirmed Architecture LLM actions (Map flow, Update steps, Refine Subsystems), their token
/// estimates and the labels that show them. Every call and estimate takes its model from
/// <see cref="ResolveArchitectureLlm"/>; nothing is sent until a click.
/// </summary>
internal sealed partial class ArchLlmActions
{
    private readonly IUiDispatcher _dispatcher;
    private readonly IArchTabView _view;
    private readonly ArchRecordStore _store;
    private readonly ArchRefreshCoordinator _refresh;
    private readonly ArchExactCheckCoordinator _exact;
    private readonly IArchHostBridge _hostBridge;
    private readonly ArchLevel1ExtractionService? _extractionService;
    private readonly ArchSubsystemRefineService? _refineService;

    // Every paid call's token estimate, by call kind and target (ArchTokenEstimates).
    private readonly ArchTokenEstimates _estimates = new();

    public ArchLlmActions(
        IUiDispatcher dispatcher,
        IArchTabView view,
        ArchRecordStore store,
        ArchRefreshCoordinator refresh,
        ArchExactCheckCoordinator exact,
        IArchHostBridge hostBridge,
        ArchLevel1ExtractionService? extractionService,
        ArchSubsystemRefineService? refineService)
    {
        _dispatcher = dispatcher;
        _view = view;
        _store = store;
        _refresh = refresh;
        _exact = exact;
        _hostBridge = hostBridge;
        _extractionService = extractionService;
        _refineService = refineService;
    }

    /// <summary>The Refine estimate shown in the toolbar (null when Refine cannot run).</summary>
    public int? RefineTokens { get; private set; }

    /// <summary>
    /// The one place every Architecture LLM call (Map Level 1, Update, Refine Subsystems) and its estimate takes the
    /// model profile and reasoning effort from.
    /// </summary>
    public (ModelProviderConfig? Profile, string Effort) ResolveArchitectureLlm() =>
        (_hostBridge.ResolveProfile(_hostBridge.ExtractionModelChoice.SelectedProfileName), _hostBridge.ExtractionModelChoice.SelectedReasoningLevel);

    // 1 while a paid call (Map flow, Update, Refine) runs. The same action is offered by several buttons (card,
    // inspector, empty state) that a redraw rebuilds, so a per-button guard cannot stop a second call: this one does.
    private int _paidCallRunning;

    // The workspace of the record the running paid call started from (UI thread): a failure reported after another
    // workspace opened gets no Try again hint there, whose project of the same id it would act on.
    private string? _paidCallWorkspaceKey;

    /// <summary>Claims the single paid-call slot; false (with a status line) while another paid call runs.</summary>
    private bool TryBeginPaidCall()
    {
        if (Interlocked.CompareExchange(ref _paidCallRunning, 1, 0) != 0)
        {
            _view.StatusMessage = "A model call is already running; wait for it to finish.";
            return false;
        }
        _paidCallWorkspaceKey = _store.Current?.WorkspaceKey;
        _paidCallView = WhereNow();
        return true;
    }

    // Where the view was when the running paid call started (UI thread): level, group, project, flow and selection.
    private (ArchViewLevel Level, string? Group, string? Subsystem, string? Flow, string? Selected) _paidCallView;

    private (ArchViewLevel, string?, string?, string?, string?) WhereNow() =>
        (_view.ViewLevel, _view.ActiveGroupId, _view.ActiveSubsystemId, Navigator?.ActiveFlowId, Navigator?.SelectedNodeId);

    /// <summary>
    /// True while the view is where it was when the paid call started (UI thread): its result then opens. Once the user
    /// opened or selected something else meanwhile, the result only redraws and says where it is.
    /// </summary>
    private bool ViewUnmoved() => WhereNow() == _paidCallView;

    private void EndPaidCall() => Volatile.Write(ref _paidCallRunning, 0);

    /// <summary>The status line when a paid call's answer is dropped because another workspace was opened meanwhile.</summary>
    internal const string WorkspaceChangedText = "Another workspace was opened while the model ran; its answer was not saved.";

    /// <summary>
    /// Commits a paid call's answer into the record as it is now, only while that record is still of the workspace the
    /// call started in (<paramref name="started"/>): a workspace opened while the model ran may have a project with the
    /// same id, and the answer must not land there. False, with a status line, when the answer was dropped; the caller
    /// then stops (no redraw, no navigation).
    /// </summary>
    private async Task<bool> CommitPaidAsync(
        WorkspaceArchitectureRecord started,
        Func<WorkspaceArchitectureRecord, WorkspaceArchitectureRecord?> mutate,
        bool reproject = false)
    {
        // From here on the answer is being saved: a Stop has no effect, and one that came before ends the call unsaved.
        Volatile.Read(ref _paidCallStop)?.BeginSaving();
        bool same = false;
        await _store.CommitAsync(current =>
        {
            if (current == null || !IsSameWorkspace(current, started)) return null;
            same = true;
            return mutate(current);
        }, reproject).ConfigureAwait(false);
        if (!same) await _dispatcher.InvokeAsync(() => _view.StatusMessage = WorkspaceChangedText);
        return same;
    }

    /// <summary>
    /// Runs a paid call that stamps code (its anchors' hashes and line spans) once the held symbol map matches the
    /// disk, reading the editor's files again when a file or folder was written since
    /// (<see cref="ArchRefreshCoordinator.RefreshBeforeStampingAsync"/>), on the UI thread, from the record and symbol
    /// map as they are then. Not started when another workspace was opened meanwhile: its project of the same id is
    /// not the one clicked.
    /// </summary>
    private async Task OnFreshFilesAsync(Func<Task> paidCall)
    {
        string? workspace = _store.Current?.WorkspaceKey;
        await _refresh.RefreshBeforeStampingAsync(files: null, CancellationToken.None).ConfigureAwait(false);
        var started = await _dispatcher.InvokeAsync(() =>
        {
            if (string.Equals(_store.Current?.WorkspaceKey, workspace, StringComparison.OrdinalIgnoreCase)) return paidCall();
            _view.StatusMessage = "Another workspace was opened while the editor's files were read; nothing was sent.";
            return Task.CompletedTask;
        }).ConfigureAwait(false);
        await started.ConfigureAwait(false);
    }

    internal static bool IsSameWorkspace(WorkspaceArchitectureRecord a, WorkspaceArchitectureRecord b) =>
        string.Equals(a.WorkspaceKey, b.WorkspaceKey, StringComparison.OrdinalIgnoreCase);

    /// <summary>Why a paid action clicked with no model profile picked sends nothing.</summary>
    internal const string NoModelReason = "no model is picked. Choose a model profile in the prompt bar's model picker, then try again.";

    /// <summary>
    /// A paid action clicked with no model profile picked (UI thread): nothing is sent. Shown like a failed call, in red in
    /// the status line and at the top of the Hints list with Try again, so the click is never silent.
    /// </summary>
    private void RefuseWithoutModel(ArchLlmOperation operation, string what, string? subsystemId, string? targetId = null,
        IReadOnlyList<string>? withTargetIds = null)
    {
        var refusal = new ArchLlmFailure(operation, what, subsystemId, NoModelReason, targetId, NotSent: true, withTargetIds);
        _view.LlmFailure = refusal;
        _view.StatusMessage = refusal.Text;
    }

    /// <summary>
    /// One paid call as the user sees it: what it is ("Map flow for Core", for the status, the failure and Try again),
    /// what it acts on (the project, a step or room, the neighbours taken in), the status and busy texts while it runs,
    /// whether the project's card shows it mapping, and the cancellation that ends it quietly (Map flow's).
    /// </summary>
    private sealed record PaidCall(
        ArchLlmOperation Operation,
        string What,
        string? SubsystemId,
        string Status,
        string Busy,
        string? TargetId = null,
        IReadOnlyList<string>? WithTargetIds = null,
        bool ShowsMapping = false,
        CancellationToken Cancellation = default,
        ArchMappingScope? MappingScope = null);

    /// <summary>No model picked: <paramref name="call"/> is refused (shown like a failure, with Try again). True when refused.</summary>
    private bool RefusedWithoutModel([NotNullWhen(false)] ModelProviderConfig? profile, PaidCall call)
    {
        if (profile != null) return false;
        RefuseWithoutModel(call.Operation, call.What, call.SubsystemId, call.TargetId, call.WithTargetIds);
        return true;
    }

    /// <summary>
    /// Runs one paid call from start to end, the same way for every call: the single paid-call slot (a second click
    /// waits), the busy state and status while the model runs (and the project's card marked as mapping), then
    /// <paramref name="work"/> (the call, its commit, its navigation); a failure is reported with what Try again needs
    /// (<see cref="ArchLlmFailure"/>, from <paramref name="call"/>), and the busy state always ends.
    /// </summary>
    private async Task RunPaidCallAsync(PaidCall call, Func<CancellationToken, Task> work)
    {
        if (!TryBeginPaidCall()) return;
        // Stop (StopPaidCall) cancels this; the work checks it once the answer is in, and CommitPaidAsync before saving.
        using var stop = new PaidCallStop(call.Cancellation);
        Volatile.Write(ref _paidCallStop, stop);
        bool stopped = false;
        // INVARIANT: the slot is freed exactly once, on every path (a start that never reached the UI thread too), and
        // only once this call's busy state is cleared, on the UI thread, so a second paid call started at once never has
        // its busy text and mapping mark cleared by this one. Not freed again after that: a call started once it was
        // freed would lose its slot.
        var freed = new StrongBox<int>();
        void Free()
        {
            if (Interlocked.Exchange(ref freed.Value, 1) == 0) EndPaidCall();
        }
        // Set on the UI thread when the busy state began; only then is it ended (BeginBusy and EndBusy pair up).
        bool busyStarted = false;
        try
        {
            await _dispatcher.InvokeAsync(() =>
            {
                _view.BeginBusy();
                busyStarted = true;
                _view.LlmFailure = null;
                _view.StatusMessage = call.Status;
                _view.BusyText = call.Busy;
                if (call.ShowsMapping)
                {
                    _view.MappingScope = call.MappingScope;
                    _view.MappingSubsystemId = call.SubsystemId;
                }
            });
            await work(stop.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (call.Cancellation.IsCancellationRequested)
        {
            // The app closing (Map flow's own token): ends quietly, neither stopped nor failed.
        }
        catch (Exception ex) when (stop.Stopped && IsCancellation(ex))
        {
            // Stopped before the answer was being saved. Any other failure, Stop pending or not, is reported below.
            stopped = true;
        }
        catch (Exception ex)
        {
            // A cancellation nobody asked for is the model call timing out: a failure like any other.
            Serilog.Log.Warning(ex, "[Architecture] {What} failed.", call.What);
            await ReportFailureAsync(new ArchLlmFailure(call.Operation, call.What, call.SubsystemId, Reason(ex), call.TargetId,
                WithTargetIds: call.WithTargetIds));
        }
        finally
        {
            try
            {
                await _dispatcher.InvokeAsync(() =>
                {
                    try
                    {
                        Interlocked.CompareExchange(ref _paidCallStop, null, stop);
                        if (stopped) _view.StatusMessage = $"Stopped: {call.What}. Nothing was changed.";
                        if (busyStarted)
                        {
                            _view.EndBusy();
                            _view.BusyText = null;
                            _view.MappingSubsystemId = null;
                            _view.MappingScope = null;
                        }
                    }
                    finally
                    {
                        Free();
                    }
                });
            }
            finally
            {
                // The dispatch failed (the app closing): freed here, or no paid call could run again.
                Interlocked.CompareExchange(ref _paidCallStop, null, stop);
                Free();
            }
        }
    }

    /// <summary>A failed paid call: a red hint at the top of the Hints list (Try again, Dismiss) and the status line.</summary>
    private Task ReportFailureAsync(ArchLlmFailure failure) => _dispatcher.InvokeAsync(() =>
    {
        if (!string.Equals(_store.Current?.WorkspaceKey, _paidCallWorkspaceKey, StringComparison.OrdinalIgnoreCase))
        {
            _view.StatusMessage = $"In the workspace open before: {failure.Text}";
            return;
        }
        _view.LlmFailure = failure;
        _view.StatusMessage = failure.Text;
    });

    /// <summary>Why a paid call failed, in one short line (a cancellation nobody asked for is the call timing out).</summary>
    internal static string Reason(Exception ex)
    {
        if (ex is OperationCanceledException) return "the model did not answer in time. Try again, or pick another model profile.";
        string text = string.Join(" ", (ex.Message ?? ex.GetType().Name).Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
        if (text.Length == 0) text = ex.GetType().Name;
        return text.Length > 220 ? text[..219] + "…" : text;
    }

    /// <summary>A cancellation, also one a provider wrapped in its own exception.</summary>
    private static bool IsCancellation(Exception ex)
    {
        for (Exception? e = ex; e != null; e = e.InnerException)
        {
            if (e is OperationCanceledException) return true;
        }
        return false;
    }

    // The running paid call's Stop; null when none runs.
    private PaidCallStop? _paidCallStop;

    /// <summary>
    /// One paid call's Stop, linked to the call's own token (the app closing). A Stop counts only before the answer is
    /// being saved (<see cref="BeginSaving"/>): one that comes later has no effect, so a saved answer is never reported as
    /// "Nothing was changed.".
    /// </summary>
    private sealed class PaidCallStop(CancellationToken appClosing) : IDisposable
    {
        private readonly CancellationTokenSource _source = CancellationTokenSource.CreateLinkedTokenSource(appClosing);
        private readonly object _gate = new();
        private bool _saving;

        public CancellationToken Token => _source.Token;

        /// <summary>True once the user's Stop took effect.</summary>
        public bool Stopped { get; private set; }

        public void Stop()
        {
            lock (_gate)
            {
                if (_saving || Stopped) return;
                Stopped = true;
            }
            // Outside the lock: Cancel runs the request's callbacks.
            _source.Cancel();
        }

        /// <summary>The answer is about to be saved: throws when the call was stopped (or the app is closing) first.</summary>
        public void BeginSaving()
        {
            lock (_gate)
            {
                if (Stopped) throw new OperationCanceledException(Token);
                Token.ThrowIfCancellationRequested();
                _saving = true;
            }
        }

        public void Dispose() => _source.Dispose();
    }

    /// <summary>
    /// Stops the running paid call: the model request is cancelled (what was sent so far may still be billed), and an
    /// answer that arrives anyway is not saved. Nothing happens when no call runs or its answer is being saved already.
    /// </summary>
    public void StopPaidCall()
    {
        try
        {
            Volatile.Read(ref _paidCallStop)?.Stop();
        }
        catch (ObjectDisposedException)
        {
            // The call ended meanwhile.
        }
    }

    /// <summary>True while a paid call runs (tests).</summary>
    internal bool IsPaidCallRunning => Volatile.Read(ref _paidCallRunning) == 1;

    /// <summary>
    /// The paid Map flow of <paramref name="subsystemId"/>, and its Remap when it is mapped already: the model is asked
    /// from the outline alone (never shown the old flow), and the answer is merged like an Update, so pinned steps, the
    /// user's edited, allowed and deleted transitions, and the ids and positions of the steps that come back are kept;
    /// every other old step goes. A failed call leaves the flow as it was.
    /// </summary>
    public Task MapLevel1Async(string subsystemId, CancellationToken ct) => OnFreshFilesAsync(() => MapLevel1CoreAsync(subsystemId, ct));

    private async Task MapLevel1CoreAsync(string subsystemId, CancellationToken ct)
    {
        var architecture = _store.Current;
        var symbolMap = _store.SymbolMap;
        if (!_view.IsLive || architecture == null || symbolMap == null || _extractionService == null)
        {
            return;
        }

        var sub = ArchRecordQueries.FindSubsystem(architecture, subsystemId);
        var profile = ResolveArchitectureLlm().Profile;
        if (sub == null) return;
        bool remap = sub.Level1Graph != null;
        var call = new PaidCall(ArchLlmOperation.MapFlow, $"{(remap ? "Remap" : "Map")} flow for {sub.Title}", sub.Id,
            remap ? $"Remapping the flow of {sub.Title} from its code…" : $"Mapping the flow of {sub.Title}…",
            $"Mapping {sub.Title} flow · {ModelName}", ShowsMapping: true, Cancellation: ct);
        if (RefusedWithoutModel(profile, call)) return;

        await RunPaidCallAsync(call, async stop =>
        {
            var neighbors = ArchRecordQueries.NeighborEdgesOf(architecture, sub.Id);

            var result = await _extractionService.ExtractAsync(
                sub,
                symbolMap,
                ArchSubsystemMembership.For(architecture, symbolMap),
                profile,
                ResolveArchitectureLlm().Effort,
                neighbors,
                architecture.LastSyncedCommitSha,
                architecture.SyncedBranch,
                ct: stop).ConfigureAwait(false);

            stop.ThrowIfCancellationRequested();

            // Merged once, into the record as it is now, not the one captured before the (paid) extraction: a step or
            // edge deleted while the model ran stays deleted.
            int mappedSteps = 0;
            if (!await CommitPaidAsync(architecture, current =>
                {
                    var next = ArchPatchReconciler.ApplyToRecord(current, result.Graph);
                    mappedSteps = ArchRecordQueries.FindSubsystem(next, sub.Id)?.Level1Graph?.Steps.Count ?? 0;
                    return next;
                }).ConfigureAwait(false)) return;

            await _refresh.EvaluateAndApplyReportAsync(workspaceRoot: null, ct).ConfigureAwait(false);

            await _dispatcher.InvokeAsync(() =>
            {
                bool open = ViewUnmoved();
                if (open) Navigator?.EnterFlow(sub.Id);
                // A map of rooms opens on its lobby, unless a room of the new map is shown already (Remap from inside it).
                var tree = _store.Current is { } now ? ArchRoomTree.From(ArchRecordQueries.FindSubsystem(now, sub.Id)?.Level1Graph) : null;
                if (open && tree != null && tree.Find(Navigator?.ActiveFlowId) == null && Navigator != null) Navigator.ShowFlow(tree.Main.FlowId);
                else _view.RequestReproject();
                string verb = remap ? "Remapped" : "Mapped";
                _view.StatusMessage = (result.RejectedAnchors.Count > 0
                    ? $"{verb} {mappedSteps} steps ({result.RejectedAnchors.Count} anchors outside this project's code dropped)."
                    : $"{verb} {mappedSteps} verified behavioral steps for {sub.Title}.") + OpenToSee(open, sub.Id, sub.Title);
                // The new anchors evicted the old exact edges (see the store's commit); fetch the new flow's edges now.
                _exact.Start(sub.Id, force: true);
            });
        });
    }

    /// <summary>
    /// The paid, user-confirmed patch of <paramref name="subsystemId"/>'s broken, drifted and edited steps (the active
    /// Level 1 subsystem for Update Drifted Steps; any mapped subsystem from the inspector).
    /// </summary>
    public Task UpdateSubsystemStepsAsync(string? subsystemId) => OnFreshFilesAsync(() => UpdateSubsystemStepsCoreAsync(subsystemId));

    private async Task UpdateSubsystemStepsCoreAsync(string? subsystemId)
    {
        var architecture = _store.Current;
        var symbolMap = _store.SymbolMap;
        if (!_view.IsLive || architecture == null || symbolMap == null || _extractionService == null)
        {
            return;
        }

        var sub = ArchRecordQueries.FindSubsystem(architecture, subsystemId);
        var profile = ResolveArchitectureLlm().Profile;
        if (sub == null) return;
        var call = new PaidCall(ArchLlmOperation.UpdateSteps, $"Update steps of {sub.Title}", sub.Id,
            $"Updating drifted steps for {sub.Title}…", $"Updating {sub.Title} steps · {ModelName}");
        if (RefusedWithoutModel(profile, call)) return;

        var changedFiles = CollectDirtyFilesForSubsystem(sub);
        if (changedFiles.Count == 0)
        {
            _view.StatusMessage = "No drifted or stale steps to update.";
            return;
        }

        IReadOnlyList<string> StepIdsOf(WorkspaceArchitectureRecord record) =>
            ArchRecordQueries.FindSubsystem(record, sub.Id)?.Level1Graph?.Steps.Select(s => s.Id).ToList() ?? new List<string>();

        await RunPaidCallAsync(call, async stop =>
        {
            var result = await _extractionService.PatchAsync(
                sub,
                changedFiles,
                symbolMap,
                ArchSubsystemMembership.For(architecture, symbolMap),
                profile,
                ResolveArchitectureLlm().Effort,
                architecture.LastSyncedCommitSha,
                architecture.SyncedBranch, ct: stop).ConfigureAwait(false);
            stop.ThrowIfCancellationRequested(); // Stop: nothing of the answer is saved

            // Merged once, into the record as it is now (see MapLevel1Async).
            int syncedSteps = 0, removedSteps = 0;
            if (!await CommitPaidAsync(architecture, current =>
                {
                    var next = ArchPatchReconciler.ApplyToRecord(current, result.Graph);
                    var kept = StepIdsOf(next);
                    syncedSteps = kept.Count;
                    // Said, because a step the model left out is gone from the map.
                    removedSteps = StepIdsOf(current).Except(kept, StringComparer.OrdinalIgnoreCase).Count();
                    return next;
                }).ConfigureAwait(false)) return;

            await _refresh.EvaluateAndApplyReportAsync(workspaceRoot: null, CancellationToken.None).ConfigureAwait(false);

            await _dispatcher.InvokeAsync(() =>
            {
                _view.RequestReproject();
                _view.StatusMessage = $"Updated {sub.Title} ({syncedSteps} steps synced{(removedSteps > 0 ? $", {removedSteps} removed" : string.Empty)}).";

                // The patched anchors evicted the old exact edges; a shown flow fetches its new ones now, any other
                // subsystem on its next open (the eviction makes that a cache miss).
                if (_view.ViewLevel == ArchViewLevel.Level1 && string.Equals(_view.ActiveSubsystemId, sub.Id, StringComparison.OrdinalIgnoreCase))
                {
                    _exact.Start(sub.Id, force: true);
                }
            });
        });
    }

    /// <summary>
    /// The files Map the rest sends for <paramref name="sub"/>: the ones it owns that no step anchors, without the files
    /// new since mapping (Update's job), without plumbing (<see cref="ArchRoomSignalsResult.Plumbing"/>: never sent) and
    /// without what <see cref="ArchRestFiles.Filter"/> leaves out (files that never hold a step, files an earlier call
    /// found no step in). Sorted; empty without a flow or a report.
    /// </summary>
    public IReadOnlyList<string> RestFiles(ArchSubsystemNode sub)
    {
        if (sub.Level1Graph == null || !_store.Report.SubsystemResults.TryGetValue(sub.Id, out var st) ||
            st.UncoveredFiles is not { Count: > 0 } uncovered)
        {
            return Array.Empty<string>();
        }
        var isNew = new HashSet<string>(st.UnmappedFiles, StringComparer.OrdinalIgnoreCase);
        var plumbing = new HashSet<string>(RoomSignalsOf(sub).Plumbing, StringComparer.OrdinalIgnoreCase);
        var outlines = OutlinesByRelativePath();
        return ArchRestFiles.Filter(
                uncovered.Where(f => !isNew.Contains(f) && !plumbing.Contains(f)),
                sub.Level1Graph.NoStepFiles,
                f => outlines.TryGetValue(f, out var o) ? o : null)
            .OrderBy(f => f, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    /// <summary>The symbol map's outlines by workspace-relative path (asked on every redraw; built once per map).</summary>
    private IReadOnlyDictionary<string, FileSymbolOutline> OutlinesByRelativePath() => ArchOutlineIndex.For(_store.SymbolMap);

    /// <summary>The files a Map the rest sends, with their outline hashes now (<see cref="ArchLevel1Graph.NoStepFiles"/>).</summary>
    private IReadOnlyList<ArchCheckedFile> CheckedFiles(IReadOnlyList<string> files)
    {
        var outlines = OutlinesByRelativePath();
        return files
            .Select(f => outlines.TryGetValue(f, out var o) ? new ArchCheckedFile(f, ArchRestFiles.OutlineHash(o)) : null)
            .OfType<ArchCheckedFile>()
            .ToList();
    }

    /// <summary>
    /// Which files no step covers the mapped steps' code calls or uses, each with the step that does (set by the tab:
    /// <see cref="ArchStepConnectionsBuilder.CalledUncovered"/>); null marks nothing as called.
    /// </summary>
    public Func<ArchSubsystemNode, IReadOnlyCollection<string>, IReadOnlyDictionary<string, string>>? CalledUncovered { get; set; }

    /// <summary>The uncovered files the mapped steps reach (<see cref="CalledUncovered"/>), sorted.</summary>
    public IReadOnlyList<string> CalledRestFiles(ArchSubsystemNode sub)
    {
        var rest = RestFiles(sub);
        if (rest.Count == 0 || CalledUncovered == null) return Array.Empty<string>();
        var called = CalledUncovered(sub, rest);
        return rest.Where(called.ContainsKey).ToList();
    }

    /// <summary>The paid "Map the rest" action of a mapped subsystem with files no step covers, or null.</summary>
    public ArchActionItem? MapRestAction(ArchSubsystemNode sub) => RestAction(sub, onlyCalled: false, RestFiles(sub));

    /// <summary>
    /// The cheaper "Map the called files" action: only the uncovered files the mapped steps call or use, when they are
    /// some but not all of them (else Map the rest is the same call). Null otherwise.
    /// </summary>
    public ArchActionItem? MapCalledAction(ArchSubsystemNode sub)
    {
        var called = CalledRestFiles(sub);
        return called.Count > 0 && called.Count < RestFiles(sub).Count ? RestAction(sub, onlyCalled: true, called) : null;
    }

    private ArchActionItem? RestAction(ArchSubsystemNode sub, bool onlyCalled, IReadOnlyList<string> files)
    {
        var symbolMap = _store.SymbolMap;
        if (_extractionService == null || symbolMap == null) return null;
        if (files.Count == 0) return null;

        var (profile, effort) = ResolveArchitectureLlm();
        // The estimate builds the whole prompt (outlines of every file sent); the shell and inspector ask on every redraw.
        int tokens = _estimates.Get(onlyCalled ? "called" : "rest", sub.Id, symbolMap, sub,
            $"{profile?.ProfileName}|{effort}|{ArchMapTuning.MapTokenBudget}|{string.Join("|", files)}",
            () => _extractionService.EstimateExtendTokens(sub, files, symbolMap, profile, effort));
        string id = sub.Id;
        return PaidAction(
            onlyCalled ? MapCalledLabel : MapRestLabel, files.Count, tokens,
            new AsyncRelayCommand(() => MapRestAsync(id, onlyCalled)),
            PaidTip(onlyCalled
                ? $"Asks the model once to map only the {ArchGraphProjector.Plural(files.Count, "uncovered file")} the mapped steps call or use: code the flow " +
                  "depends on but does not show. Cheaper than Map the rest; entry points nothing calls are left for it. Nothing is sent until you click."
                : $"Asks the model once to map only the {ArchGraphProjector.Plural(files.Count, "file")} no step covers, as new flows beside the mapped ones. " +
                  "Nothing already mapped changes. Files that are only records or wiring stay uncovered. Nothing is sent until you click.", tokens));
    }

    /// <summary>The tab's navigation (<see cref="ArchNavigation"/>): the only way a paid call's result changes the shown view.</summary>
    internal IArchViewNavigator? Navigator { get; set; }

    /// <summary>" Open Core to see it." when a paid call's result was not opened and the user is outside its project.</summary>
    private string OpenToSee(bool opened, string subsystemId, string where) =>
        opened || (_view.ViewLevel is ArchViewLevel.Level1 or ArchViewLevel.StructuralFiles &&
                   string.Equals(_view.ActiveSubsystemId, subsystemId, StringComparison.OrdinalIgnoreCase))
            ? string.Empty
            : $" Open {where} to see it.";


    /// <summary>
    /// The flows a Map the rest or Map this area put new steps in (steps not in <paramref name="idsBefore"/>), new rooms
    /// first (flows of new steps only, before a mapped flow a step joined), so the view opens on what the call made; and
    /// the first new step of the first of them, or of the map when it has no flows.
    /// </summary>
    internal static (IReadOnlyList<ArchLevel1Flow> Flows, string? FirstNewStep) NewFlowsOf(ArchLevel1Graph? graph, IReadOnlySet<string> idsBefore)
    {
        if (graph == null) return (Array.Empty<ArchLevel1Flow>(), null);
        bool IsNew(ArchStepNode s) => !idsBefore.Contains(s.Id);
        bool In(ArchStepNode s, ArchLevel1Flow f) => string.Equals(s.FlowId, f.Id, StringComparison.OrdinalIgnoreCase);
        var flows = graph.SafeFlows
            .Where(f => graph.Steps.Any(s => IsNew(s) && In(s, f)))
            .OrderBy(f => graph.Steps.Any(s => !IsNew(s) && In(s, f)))
            .ToList();
        var first = flows.Count > 0 ? graph.Steps.FirstOrDefault(s => IsNew(s) && In(s, flows[0])) : graph.Steps.FirstOrDefault(IsNew);
        return (flows, first?.Id);
    }

    public const string MapRestLabel = "Map the rest";
    public const string MapCalledLabel = "Map called files";

    /// <summary>
    /// The paid Map the rest of <paramref name="subsystemId"/>: the files no step covers become new flows in the same
    /// graph (stored with the project's flow like any step), the mapped steps stay as they are.
    /// </summary>
    public Task MapRestAsync(string subsystemId, bool onlyCalled = false) => OnFreshFilesAsync(() => MapRestCoreAsync(subsystemId, onlyCalled));

    private async Task MapRestCoreAsync(string subsystemId, bool onlyCalled)
    {
        var architecture = _store.Current;
        var symbolMap = _store.SymbolMap;
        if (!_view.IsLive || architecture == null || symbolMap == null || _extractionService == null) return;

        var sub = ArchRecordQueries.FindSubsystem(architecture, subsystemId);
        var (profile, effort) = ResolveArchitectureLlm();
        if (sub?.Level1Graph == null) return;
        var files = onlyCalled ? CalledRestFiles(sub) : RestFiles(sub);
        var call = new PaidCall(onlyCalled ? ArchLlmOperation.MapCalled : ArchLlmOperation.MapRest,
            onlyCalled ? $"Map the called files of {sub.Title}" : $"Map the rest of {sub.Title}", sub.Id,
            $"Mapping the {ArchGraphProjector.Plural(files.Count, "file")} no step of {sub.Title} covers…",
            $"Mapping the rest of {sub.Title} · {ModelName}", ShowsMapping: true, MappingScope: new ArchMappingScope(Files: files));
        if (RefusedWithoutModel(profile, call)) return;

        if (files.Count == 0)
        {
            _view.StatusMessage = onlyCalled
                ? $"The mapped steps of {sub.Title} reach no file outside the flow."
                : $"Every file of {sub.Title} is covered by a step.";
            return;
        }

        // Hashed as sent: a file the model finds no step in is left out of the next Map the rest until it changes.
        var sent = CheckedFiles(files);
        await RunPaidCallAsync(call, async stop =>
        {
            var result = await _extractionService.ExtendAsync(
                sub, files, symbolMap, profile, effort, architecture.LastSyncedCommitSha, architecture.SyncedBranch, ct: stop).ConfigureAwait(false);
            stop.ThrowIfCancellationRequested(); // Stop: nothing of the answer is saved

            // The answer is added to the flow as it is now, not as it was when the call started: edits made while the
            // model ran (Still correct, anchors, portals, edges) stay.
            int added = 0, joined = 0;
            bool changed = false;
            var idsBefore = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            if (!await CommitPaidAsync(architecture, current =>
            {
                if (ArchRecordQueries.FindSubsystem(current, sub.Id)?.Level1Graph is { } flowNow)
                {
                    idsBefore.UnionWith(flowNow.Steps.Select(s => s.Id));
                }
                // Only files the model saw the code of count as holding no step; path-only ones are offered again.
                var (next, count, joinedCount) = ArchPatchReconciler.AppendToRecord(current, result.Added, result.Seen(sent));
                added = count;
                joined = joinedCount;
                changed = !ReferenceEquals(next, current);
                return next;
            }).ConfigureAwait(false)) return;

            if (changed) await _refresh.EvaluateAndApplyReportAsync(workspaceRoot: null, CancellationToken.None).ConfigureAwait(false);

            // No step (the prompt allows none for trivial files): no new flow and no exact-edge pass, only the status
            // (and a redraw when the answer still changed the flow, e.g. a portal).
            if (added == 0)
            {
                await _dispatcher.InvokeAsync(() =>
                {
                    _view.StatusMessage = $"The model found no behavior worth a step in the {ArchGraphProjector.Plural(files.Count, "file")} no step covers.";
                    if (changed) _view.RequestReproject();
                });
                return;
            }

            var after = _store.Current is { } now ? ArchRecordQueries.FindSubsystem(now, sub.Id) : null;
            var (newFlows, firstNew) = NewFlowsOf(after?.Level1Graph, idsBefore);
            await _dispatcher.InvokeAsync(() =>
            {
                // On the UI thread: RestFiles reads the room-signal and outline caches the UI thread fills.
                int left = after != null ? RestFiles(after).Count : 0;
                bool open = ViewUnmoved();
                if (open) Navigator?.EnterFlow(sub.Id);
                // Showing a flow reprojects; without one, the view is reprojected here (a one-flow map: the new step
                // is still selected, so it is found at once).
                if (open && newFlows.Count > 0 && Navigator != null) Navigator.OpenRoom(newFlows[0].Id, firstNew);
                else
                {
                    _view.RequestReproject();
                    if (open && firstNew != null) Navigator?.SetSelection(firstNew);
                }
                string shown = !open ? OpenToSee(open, sub.Id, sub.Title) : newFlows.Count switch
                {
                    0 => string.Empty,
                    1 => $" Showing '{newFlows[0].Title}'.",
                    _ => $" Showing '{newFlows[0].Title}'; {newFlows.Count - 1} more new in the flow menu."
                };
                _view.StatusMessage =
                    $"Added {ArchGraphProjector.Plural(added, "step")} to {sub.Title}; {ArchGraphProjector.Plural(left, "file")} still in no step.{shown}"
                    + (joined > 0 ? $" {ArchGraphProjector.Plural(joined, "step")} joined the flow they link to: too few for a room (at least {ArchRoomTree.MinRoomSteps})." : string.Empty);
                _exact.Start(sub.Id, force: true);
            });
        });
    }

    /// <summary>
    /// The paid, user-confirmed Refine Subsystems call (its label shows the estimate). The answer is validated and
    /// applied to the record as it is when the answer arrives; user-edited groups and user-pinned names are kept.
    /// </summary>
    public async Task RefineSubsystemsAsync()
    {
        var architecture = _store.Current;
        if (!_view.IsLive || architecture == null || _refineService == null) return;

        var (profile, effort) = ResolveArchitectureLlm();
        var call = new PaidCall(ArchLlmOperation.RefineNames, RefineNamesLabel, null, "Refining groups and names…", $"Refining names · {ModelName}");
        if (RefusedWithoutModel(profile, call)) return;

        if (!ArchSubsystemRefineService.CanRefine(architecture))
        {
            _view.StatusMessage = "Refine names needs at least two projects outside the groups you edited.";
            return;
        }

        var symbolMap = _store.SymbolMap;
        await RunPaidCallAsync(call, async stop =>
        {
            var result = await _refineService.RefineAsync(architecture, symbolMap, profile, effort, ct: stop).ConfigureAwait(false);
            stop.ThrowIfCancellationRequested(); // Stop: nothing of the answer is saved

            // Applied to the record as it is now, not the one captured before the (paid) call.
            ArchRefinementOutcome? outcome = null;
            if (!await CommitPaidAsync(architecture, current =>
            {
                outcome = result.ApplyTo(current);
                return outcome.Record;
            }, reproject: true).ConfigureAwait(false)) return;

            await _dispatcher.InvokeAsync(() =>
            {
                if (outcome == null) return;
                _view.StatusMessage = outcome.Dropped.Count > 0
                    ? $"Refined: {outcome.AppliedGroups} group(s), {outcome.AppliedRenames} rename(s); {outcome.Dropped.Count} invalid item(s) dropped."
                    : $"Refined: {outcome.AppliedGroups} group(s), {outcome.AppliedRenames} rename(s).";
                if (outcome.Dropped.Count > 0)
                {
                    Serilog.Log.Information("[Architecture] Refine Subsystems dropped: {Dropped}", string.Join("; ", outcome.Dropped));
                }
            });
        });
    }

    /// <summary>Refine names (paid, the top level), or null while it cannot run.</summary>
    public ArchActionItem? RefineNamesAction() =>
        _view.CanRefineSubsystems && RefineTokens is { } refine
            ? PaidAction(
                RefineNamesLabel, null, refine,
                _view.RefineSubsystemsCommand,
                PaidTip("Asks the model once for clearer groups and project names. Nothing is sent until you click.", refine))
            : null;

    /// <summary>
    /// Toolbar state for groups (UI thread): the ungrouped hint and the Refine names estimate of exactly the request
    /// the click sends, cached per record version, symbol map and model choice.
    /// </summary>
    public void UpdateGroupingToolbar()
    {
        var arch = _store.Current;
        int ungrouped = ArchSubsystemGrouping.UngroupedPrimaryCount(arch);
        _view.UngroupedHintText = ungrouped > ArchSubsystemGrouping.SuggestAutoGroupThreshold
            ? $"{ungrouped} projects ungrouped · Auto-group"
            : null;

        bool canRefine = _refineService != null && ArchSubsystemRefineService.CanRefine(arch);
        if (!canRefine || arch == null)
        {
            RefineTokens = null;
        }
        else
        {
            var (profile, effort) = ResolveArchitectureLlm();
            // The record by its version (a commit makes a new one), the symbol map by reference.
            int tokens = _estimates.Get("refine", string.Empty, _store.SymbolMap, null, $"{_store.Version}|{profile?.ProfileName}|{effort}",
                () => _refineService!.EstimateRefineTokens(arch, _store.SymbolMap, profile, effort));
            RefineTokens = tokens;
        }

        if (_view.CanRefineSubsystems != canRefine)
        {
            _view.CanRefineSubsystems = canRefine;
            _view.RaiseCommandStates();
        }
    }

    public static string FormatTokens(int tokens) => tokens >= 1000
        ? (tokens / 1000.0).ToString("0.#", System.Globalization.CultureInfo.InvariantCulture) + "k"
        : tokens.ToString(System.Globalization.CultureInfo.InvariantCulture);

    /// <summary>
    /// Input tokens Map flow would send for <paramref name="sub"/>, or null when it cannot be mapped (no extraction
    /// service or symbol map). The estimate builds the whole extraction prompt the click would send (same neighbors,
    /// profile and effort), so it is cached per subsystem until its content stamp or the chosen model moves.
    /// </summary>
    public int? EstimateMapTokens(ArchSubsystemNode sub)
    {
        var architecture = _store.Current;
        var symbolMap = _store.SymbolMap;
        if (_extractionService == null || symbolMap == null || architecture == null) return null;

        var profile = ResolveArchitectureLlm().Profile;
        string effort = ResolveArchitectureLlm().Effort;
        string? contentStamp = _exact.ComputeSubsystemStamp(sub.Id);
        // The prompt also carries the focus text, the pinned invariant, the outline's budget: any of them moves it.
        string? stamp = contentStamp == null
            ? null
            : $"{contentStamp}|{profile?.ProfileName}|{effort}|{ArchMapTuning.MapTokenBudget}|{sub.MapFocus}|{sub.InvariantNote}";
        return _estimates.Get("map", sub.Id, null, null, stamp, () => _extractionService.EstimateExtractionTokens(
            sub,
            symbolMap,
            ArchSubsystemMembership.For(architecture, symbolMap),
            ArchRecordQueries.NeighborEdgesOf(architecture, sub.Id),
            profile,
            effort));
    }

    /// <summary>
    /// What Update would patch for <paramref name="sub"/> (broken and drifted steps, new unmapped files) and the input
    /// tokens it would send; null when there is nothing to update or it cannot run.
    /// </summary>
    public (int Count, int Tokens)? EstimateUpdate(ArchSubsystemNode sub, ArchSubsystemStalenessResult? st, bool includeEdited = false)
    {
        var symbolMap = _store.SymbolMap;
        if (st == null || _extractionService == null || symbolMap == null || sub.Level1Graph == null) return null;
        int dirtyCount = st.BrokenStepCount + st.DriftedStepCount + (includeEdited ? st.EditedStepCount : 0);
        if (dirtyCount == 0 && st.UnmappedFiles.Count == 0) return null;

        var changedFiles = CollectDirtyFilesForSubsystem(sub);
        if (changedFiles.Count == 0) return null;

        // Asked on every redraw (toolbar, inspector, hints): cached for the project, symbol map and files it would send.
        var (profile, effort) = ResolveArchitectureLlm();
        changedFiles.Sort(StringComparer.OrdinalIgnoreCase);
        int tok = _estimates.Get("update", sub.Id, symbolMap, sub, $"{profile?.ProfileName}|{effort}|{ArchMapTuning.MapTokenBudget}|{string.Join("|", changedFiles)}",
            () => _extractionService.EstimatePatchTokens(sub, changedFiles, symbolMap, profile, effort));
        return (Math.Max(dirtyCount, changedFiles.Count), tok);
    }

    private List<string> CollectDirtyFilesForSubsystem(ArchSubsystemNode sub)
    {
        var files = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (_store.Report.SubsystemResults.TryGetValue(sub.Id, out var st))
        {
            foreach (var f in st.UnmappedFiles) files.Add(f);
            foreach (var stepResult in st.StepResults.Values)
            {
                if (stepResult.Staleness is ArchNodeStaleness.Broken or ArchNodeStaleness.Drifted or ArchNodeStaleness.Edited)
                {
                    foreach (var a in stepResult.Anchors)
                    {
                        if (!string.IsNullOrWhiteSpace(a.Anchor.RelativeFilePath))
                        {
                            files.Add(a.Anchor.RelativeFilePath);
                        }
                    }
                }
            }
        }
        return files.ToList();
    }

    /// <summary>The prompt bar's model profile the paid calls use.</summary>
    private string ModelName => _hostBridge.ExtractionModelChoice.SelectedProfileName is { Length: > 0 } name ? name : "no model";

    /// <summary>
    /// A paid action's label: its name, its count when it has one, and the estimate ("Map called files · 1 (~2.5k tok)").
    /// The model is never in a label: every paid call of the tab uses the same one, and <see cref="PaidTip"/> names it.
    /// </summary>
    public static string PaidLabel(string name, int? count, int tokens) =>
        $"{name}{(count is { } n ? $" · {n}" : string.Empty)} (~{FormatTokens(tokens)} tok)";

    /// <summary>
    /// A paid action: <see cref="PaidLabel"/> for menus without a cost column, and its name and estimate apart for the
    /// buttons that draw the estimate dim beside the name.
    /// </summary>
    public static ArchActionItem PaidAction(string name, int? count, int tokens, ICommand command, string toolTip) =>
        new(PaidLabel(name, count, tokens), command, toolTip, IsPaid: true)
        {
            ShortLabel = $"{name}{(count is { } n ? $" · {n}" : string.Empty)}",
            CostText = $"~{FormatTokens(tokens)}"
        };

    /// <summary>A paid action's tooltip: what it does, then the estimate in full and the model it is sent to.</summary>
    public string PaidTip(string text, int tokens) =>
        $"{text} About {tokens.ToString("N0", System.Globalization.CultureInfo.InvariantCulture)} tokens, sent to {PaidModelName}.";

    /// <summary>The model profile the paid calls are sent to (the prompt bar's), named once in the inspector's Map heading.</summary>
    public string PaidModelName =>
        ResolveArchitectureLlm().Profile?.ProfileName is { Length: > 0 } name
            ? name
            : _hostBridge.ExtractionModelChoice.SelectedProfileName is { Length: > 0 } chosen ? chosen : "no model";

    /// <summary>The paid "Map flow" action of an unmapped subsystem, or null when it cannot be mapped.</summary>
    public ArchActionItem? MapFlowAction(ArchSubsystemNode sub)
    {
        if (sub.Level1Graph != null || EstimateMapTokens(sub) is not { } tokens) return null;
        string id = sub.Id;
        return PaidAction(
            MapFlowLabel, null, tokens,
            new AsyncRelayCommand(() => MapLevel1Async(id, CancellationToken.None)),
            PaidTip("Asks the model once for this project's steps and their code anchors. Nothing is sent until you click.", tokens));
    }

    /// <summary>
    /// The paid "Remap flow" action of a mapped subsystem, offered even when nothing drifted: for a flow mapped badly or
    /// by an older version. Null when it cannot be mapped (no model, no symbol map).
    /// </summary>
    public ArchActionItem? RemapFlowAction(ArchSubsystemNode sub)
    {
        if (sub.Level1Graph == null || EstimateMapTokens(sub) is not { } tokens) return null;
        string id = sub.Id;
        return PaidAction(
            RemapFlowLabel, null, tokens,
            new AsyncRelayCommand(() => MapLevel1Async(id, CancellationToken.None)),
            PaidTip("Maps this project's flow again from its code, as Map flow does, and replaces the steps. Rooms made with Expand into room stay (with the step they hang from), pinned steps, your " +
            "edited, allowed and deleted transitions, and the positions of steps that come back are kept. Nothing is sent " +
            "until you click; a failed call leaves the flow as it is.", tokens)) with { IsSecondary = true };
    }

    public const string RemapFlowLabel = "Remap flow";
    public const string MapFlowLabel = "Map flow";
    public const string RefineNamesLabel = "Refine names";

    /// <summary>The paid "Update N steps" action of a mapped subsystem.</summary>
    public ArchActionItem UpdateAction(ArchSubsystemNode sub, (int Count, int Tokens) estimate, string noun = "step")
    {
        string id = sub.Id;
        return PaidAction(
            $"Update {ArchGraphProjector.Plural(estimate.Count, noun)}", null, estimate.Tokens,
            new AsyncRelayCommand(() => UpdateSubsystemStepsAsync(id)),
            PaidTip("Asks the model once to patch the stale, drifted and edited steps. Nothing is sent until you click.", estimate.Tokens))
            with { Section = ArchActionSection.Fix };
    }
}
