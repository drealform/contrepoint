using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using WonderBuild.Architecture;
using WonderBuild.Architecture.Anchors;
using WonderBuild.Architecture.Level0;
using WonderBuild.Architecture.Staleness;
using WonderBuild.Presentation.Abstractions;
using WonderBuild.Core.Ipc;
using WonderBuild.Presentation.Common.Abstractions;

namespace WonderBuild.Presentation.Architecture;

/// <summary>
/// The L1-Exact side of the Architecture tab: the exact call edges cached per subsystem under its content stamp, the
/// stamps themselves, and the background check that fetches a shown flow's edges and re-evaluates. Cache and stamps
/// are touched on the UI thread only.
/// </summary>
internal sealed class ArchExactCheckCoordinator : IDisposable
{
    private static readonly byte[] FieldSeparator = { 0x1F };

    private readonly IUiDispatcher _dispatcher;
    private readonly IArchTabView _view;
    private readonly ArchRecordStore _store;
    private readonly ArchStalenessEvaluator _stalenessEvaluator;
    private readonly IEditorPeripheral _peripheral;
    private readonly Func<CancellationToken, Task> _reevaluate;

    // Exact call edges keyed per subsystem by its content stamp (see ComputeSubsystemStamp). The stamp memo is valid
    // for one symbol map and HEAD sha.
    private readonly Dictionary<string, (string Stamp, IReadOnlyList<ArchSymbolCallEdge> Edges, bool IsComplete, IReadOnlyList<string> Skipped)> _exactCallEdgeCache = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, (IReadOnlyList<string> Files, string Stamp)> _subsystemStampMemo = new(StringComparer.OrdinalIgnoreCase);
    private WorkspaceSymbolMapPayload? _stampMemoMap;
    private string? _stampMemoHeadSha;

    private CancellationTokenSource? _exactBackgroundCts;

    /// <param name="reevaluate">Re-evaluates staleness with the cached edges and applies the report (refresh coordinator).</param>
    public ArchExactCheckCoordinator(
        IUiDispatcher dispatcher,
        IArchTabView view,
        ArchRecordStore store,
        ArchStalenessEvaluator stalenessEvaluator,
        IEditorPeripheral peripheral,
        Func<CancellationToken, Task> reevaluate)
    {
        _dispatcher = dispatcher;
        _view = view;
        _store = store;
        _stalenessEvaluator = stalenessEvaluator;
        _peripheral = peripheral;
        _reevaluate = reevaluate;
    }

    /// <summary>
    /// Fetches the exact call edges of <paramref name="subsystemId"/>'s Level 1 flow in the background. Navigation
    /// reuses cached edges while the subsystem's stamp holds; <paramref name="force"/> (refresh, tab open) fetches
    /// anyway, which is how call-only edits inside unchanged symbol boundaries are picked up.
    /// </summary>
    public void Start(string subsystemId, bool force = false)
    {
        Cancel();
        var architecture = _store.Current;
        if (!_view.IsLive || architecture == null || _store.SymbolMap == null || !_peripheral.IsConnected)
        {
            return;
        }

        var sub = architecture.Subsystems.FirstOrDefault(s => string.Equals(s.Id, subsystemId, StringComparison.OrdinalIgnoreCase));
        if (sub?.Level1Graph == null) return;

        string? stamp = ComputeSubsystemStamp(sub.Id);
        if (stamp == null) return;
        // Only a complete result is final; a partial one (host time budget spent) is shown but fetched again.
        if (!force && _exactCallEdgeCache.TryGetValue(sub.Id, out var cached) && cached.IsComplete &&
            string.Equals(cached.Stamp, stamp, StringComparison.Ordinal))
        {
            return;
        }

        var cts = new CancellationTokenSource();
        var token = cts.Token;
        Interlocked.Exchange(ref _exactBackgroundCts, cts)?.Cancel();
        var level1 = sub.Level1Graph;
        var symbolMap = _store.SymbolMap;

        _ = Task.Run(async () =>
        {
            try
            {
                // Not a check cancelled before it began: nothing would end its flag while a newer one runs.
                await _dispatcher.InvokeAsync(() =>
                {
                    if (!token.IsCancellationRequested) _view.IsRunningExactCheck = true;
                });
                var fetched = await _stalenessEvaluator.FetchLevel1ExactCallEdgesWithStatusAsync(level1, symbolMap, token).ConfigureAwait(false);
                if (token.IsCancellationRequested) return;
                // INVARIANT: a complete answer with no calls is cached as an empty list: the check is not asked again
                // while the stamp holds, and it replaces calls cached before the code stopped making them. An empty
                // list reads as "no call data" everywhere (never as "this code calls nothing"), so an editor without
                // call support changes nothing on the map. No answer, or a partial one with no calls, caches nothing.
                var edges = fetched.Edges ?? (fetched.IsComplete ? Array.Empty<ArchSymbolCallEdge>() : null);
                if (edges == null) return;

                // The cache, like the record, is only touched on the UI thread.
                bool stored = await _dispatcher.InvokeAsync(() =>
                {
                    if (token.IsCancellationRequested || !_view.IsLive) return false;
                    if (_store.Current is not { } currentArch ||
                        !ReferenceEquals(ArchRecordQueries.FindSubsystem(currentArch, subsystemId)?.Level1Graph, level1))
                    {
                        return false;
                    }
                    bool hadCalls = _exactCallEdgeCache.TryGetValue(subsystemId, out var before) && before.Edges.Count > 0;
                    CacheExactCallEdges(subsystemId, edges, stamp, fetched.IsComplete, fetched.SkippedTargets);
                    // Nothing to redraw when no calls replace no calls.
                    if (edges.Count == 0 && !hadCalls) return false;
                    if (!fetched.IsComplete)
                    {
                        _view.StatusMessage = fetched.SkippedTargets.Count > 0
                            ? $"Exact call check is partial: {fetched.SkippedTargets.Count} anchor(s) not checked in time; it retries on the next refresh."
                            : "Exact call check is partial (editor did not answer in time); it retries on the next refresh.";
                    }
                    return true;
                }).ConfigureAwait(false);
                if (!stored) return;

                await _reevaluate(token).ConfigureAwait(false);
                if (token.IsCancellationRequested) return;
                await _dispatcher.InvokeAsync(_view.RequestReproject);
            }
            catch (OperationCanceledException)
            {
            }
            catch (Exception ex)
            {
                Serilog.Log.Debug(ex, "[Architecture] Background L1-Exact check skipped for '{SubsystemId}'.", subsystemId);
            }
            finally
            {
                Interlocked.CompareExchange(ref _exactBackgroundCts, null, cts);
                cts.Dispose();
                try
                {
                    // INVARIANT: the flag ends with the last check, however it ended: done, failed or cancelled with no
                    // check after it (leaving the flow). A newer check that replaced this one is the active one and
                    // ends the flag itself. Checks start and are cancelled on the UI thread, where this runs.
                    await _dispatcher.InvokeAsync(() =>
                    {
                        if (Volatile.Read(ref _exactBackgroundCts) == null) _view.IsRunningExactCheck = false;
                    });
                }
                catch (Exception ex)
                {
                    Serilog.Log.Debug(ex, "[Architecture] Could not clear the L1-Exact busy flag.");
                }
            }
        }, CancellationToken.None);
    }

    /// <summary>
    /// Drops the cached call data and the stamp memo, and cancels a check still running: they belong
    /// to the previous workspace (a check's result would be discarded anyway) and must not keep its symbol map alive.
    /// UI thread only.
    /// </summary>
    public void ForgetWorkspace()
    {
        Cancel();
        _exactCallEdgeCache.Clear();
        _subsystemStampMemo.Clear();
        _stampMemoMap = null;
        _stampMemoHeadSha = null;
    }

    /// <summary>The stamp memo holds <paramref name="map"/> or call data of <paramref name="subsystemId"/> is cached (test hook).</summary>
    internal bool Holds(WorkspaceSymbolMapPayload map, string subsystemId) =>
        ReferenceEquals(_stampMemoMap, map) || _exactCallEdgeCache.ContainsKey(subsystemId);

    public void Cancel()
    {
        var previous = Interlocked.Exchange(ref _exactBackgroundCts, null);
        if (previous == null) return;
        try { previous.Cancel(); } catch (ObjectDisposedException) { }
        // The label goes down now, not when the editor's call has unwound. Through the dispatcher: a settings change
        // cancels from another thread. A check started meanwhile owns the flag (the field is set again).
        _ = _dispatcher.InvokeAsync(() =>
        {
            if (Volatile.Read(ref _exactBackgroundCts) == null) _view.IsRunningExactCheck = false;
        });
    }

    /// <summary>
    /// The cached exact call edges that are still valid: those whose subsystem stamp matches the current one. Stale
    /// entries are dropped. UI thread only.
    /// </summary>
    public Dictionary<string, IReadOnlyList<ArchSymbolCallEdge>> CollectCachedExactEdges()
    {
        var result = new Dictionary<string, IReadOnlyList<ArchSymbolCallEdge>>(StringComparer.OrdinalIgnoreCase);
        List<string>? stale = null;
        foreach (var (subId, entry) in _exactCallEdgeCache)
        {
            if (string.Equals(entry.Stamp, ComputeSubsystemStamp(subId), StringComparison.Ordinal))
            {
                result[subId] = entry.Edges;
            }
            else
            {
                (stale ??= new List<string>()).Add(subId);
            }
        }

        if (stale != null)
        {
            foreach (string subId in stale) _exactCallEdgeCache.Remove(subId);
        }
        return result;
    }

    /// <summary>
    /// Caches exact call edges for <paramref name="subsystemId"/> under <paramref name="stamp"/> (the subsystem's
    /// current stamp when null). A partial result (<paramref name="isComplete"/> false) is used for display but never
    /// counts as a cache hit, so the next trigger fetches again. UI thread only.
    /// </summary>
    public void CacheExactCallEdges(
        string subsystemId, IReadOnlyList<ArchSymbolCallEdge> edges, string? stamp = null, bool isComplete = true, IReadOnlyList<string>? skippedTargets = null)
    {
        stamp ??= ComputeSubsystemStamp(subsystemId);
        if (stamp == null) return;
        _exactCallEdgeCache[subsystemId] = (stamp, edges, isComplete, skippedTargets ?? Array.Empty<string>());
    }

    /// <summary>
    /// Whether the subsystem's cached call data is complete, and which anchors it skipped; null when nothing valid is
    /// cached (no call data, or the code changed since). UI thread only.
    /// </summary>
    public ArchCallCheckStatus? CallCheckStatusOf(string subsystemId) =>
        _exactCallEdgeCache.TryGetValue(subsystemId, out var entry)
        && string.Equals(entry.Stamp, ComputeSubsystemStamp(subsystemId), StringComparison.Ordinal)
            ? new ArchCallCheckStatus(entry.IsComplete, entry.Skipped)
            : null;

    /// <summary>
    /// Drops the cached exact call edges of every subsystem whose Level 1 anchors changed between two records (Map,
    /// Update, an edit). The subsystem stamp covers the files' outlines only, not the flow's anchors, so without this a
    /// new flow would be checked against edges fetched for the old one until the outlines moved. A layout or note edit
    /// keeps the anchors and the cache. UI thread only.
    /// </summary>
    public void EvictExactEdgesOfChangedFlows(WorkspaceArchitectureRecord? before, WorkspaceArchitectureRecord after)
    {
        if (_exactCallEdgeCache.Count == 0 || before == null || ReferenceEquals(before.Subsystems, after.Subsystems)) return;

        var previous = new Dictionary<string, ArchLevel1Graph?>(StringComparer.OrdinalIgnoreCase);
        foreach (var sub in before.Subsystems) previous.TryAdd(sub.Id, sub.Level1Graph);

        foreach (var subId in _exactCallEdgeCache.Keys.ToList())
        {
            var nextGraph = ArchRecordQueries.FindSubsystem(after, subId)?.Level1Graph;
            previous.TryGetValue(subId, out var prevGraph);
            if (ReferenceEquals(prevGraph, nextGraph)) continue;
            if (prevGraph == null || nextGraph == null || AnchorKey(prevGraph) != AnchorKey(nextGraph))
            {
                _exactCallEdgeCache.Remove(subId);
            }
        }

        static string AnchorKey(ArchLevel1Graph graph) => string.Join(
            "\u001F",
            graph.Steps
                .SelectMany(s => s.SafeAnchors.Select(a => $"{s.Id}|{a.RelativeFilePath}|{a.SymbolPath}"))
                .OrderBy(k => k, StringComparer.OrdinalIgnoreCase));
    }

    /// <summary>
    /// The L1-Exact cache key of one subsystem (UI thread only): a SHA-256 over the outlines of the files it owns
    /// (<see cref="ArchSubsystemMembership.FilesOf"/>) — relative path and, recursively per symbol, kind, name,
    /// signature when present, start and end line — plus the HEAD sha when known. A rename, a signature change, a
    /// moved symbol boundary, an added or removed file, or a commit changes only the stamps of the subsystems it
    /// touches, so the other subsystems keep their cached edges. An edit inside a body that adds a call without moving
    /// any symbol boundary leaves the stamp as it is: it is picked up on the next trigger (task settled, workspace
    /// commit, tab open), which fetches the shown flow's edges again, not instantly. Null without a record or map.
    /// </summary>
    public string? ComputeSubsystemStamp(string subsystemId)
    {
        var record = _store.Current;
        var map = _store.SymbolMap;
        if (record == null || map == null) return null;

        if (!ReferenceEquals(map, _stampMemoMap) || !string.Equals(_store.HeadSha, _stampMemoHeadSha, StringComparison.Ordinal))
        {
            _subsystemStampMemo.Clear();
            _stampMemoMap = map;
            _stampMemoHeadSha = _store.HeadSha;
        }

        var files = ArchSubsystemMembership.For(record, map).FilesOf(subsystemId);
        if (_subsystemStampMemo.TryGetValue(subsystemId, out var memo) &&
            (ReferenceEquals(memo.Files, files) || memo.Files.SequenceEqual(files, StringComparer.Ordinal)))
        {
            return memo.Stamp;
        }

        string stamp = HashSubsystemOutlines(files, ArchOutlineIndex.For(map), _store.HeadSha);
        _subsystemStampMemo[subsystemId] = (files, stamp);
        return stamp;
    }

    private static string HashSubsystemOutlines(
        IReadOnlyList<string> files,
        IReadOnlyDictionary<string, FileSymbolOutline> outlinesByRelativePath,
        string? headSha)
    {
        using var hash = System.Security.Cryptography.IncrementalHash.CreateHash(System.Security.Cryptography.HashAlgorithmName.SHA256);

        void Append(string? value)
        {
            if (!string.IsNullOrEmpty(value)) hash.AppendData(System.Text.Encoding.UTF8.GetBytes(value));
            hash.AppendData(FieldSeparator);
        }

        void AppendSymbols(IReadOnlyList<OutlineSymbol>? symbols)
        {
            if (symbols == null) return;
            Append("(");
            foreach (var symbol in symbols)
            {
                Append(symbol.Kind);
                Append(symbol.Name);
                Append(symbol.Signature);
                Append(symbol.StartLine.ToString(System.Globalization.CultureInfo.InvariantCulture));
                Append(symbol.EndLine.ToString(System.Globalization.CultureInfo.InvariantCulture));
                AppendSymbols(symbol.Children);
            }
            Append(")");
        }

        Append(headSha);
        foreach (string file in files)
        {
            Append(file);
            if (outlinesByRelativePath.TryGetValue(file, out var outline)) AppendSymbols(outline.Symbols);
        }

        return Convert.ToHexString(hash.GetHashAndReset());
    }

    public void Dispose() => Cancel();
}
