using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using WonderBuild.Architecture;
using WonderBuild.Architecture.Anchors;
using WonderBuild.Architecture.Level0;
using WonderBuild.Architecture.Staleness;
using WonderBuild.Core.Ipc;
using WonderBuild.Presentation.Abstractions;
using WonderBuild.Presentation.Common.Abstractions;

namespace WonderBuild.Presentation.Architecture;

/// <summary>
/// The Architecture tab's data on the UI thread: the record (with its single-writer commit funnel), the symbol map and
/// HEAD sha it was built from, and the last applied staleness report. Commits bump <see cref="Version"/>, hand the
/// record to the prompt bar (with an echo guard), and schedule a save through the persist queue.
/// </summary>
internal sealed class ArchRecordStore : IDisposable
{
    private readonly IUiDispatcher _dispatcher;
    private readonly IArchHostBridge _hostBridge;
    private readonly ArchitecturePersistQueue? _persistQueue;
    private readonly Func<bool> _isLive;

    // Single-writer state: _architecture is assigned only in CommitOnUiThread, which runs on the UI thread. The
    // symbol map and report below are likewise read and written on the UI thread only; async work captures what it
    // needs, awaits off the UI thread, and hands its result back through the dispatcher.
    private WorkspaceArchitectureRecord? _architecture;
    private long _version;
    private bool _pushingToHostBridge;

    /// <param name="isLive">False once the tab is disposed or the feature is off: commits are then ignored.</param>
    public ArchRecordStore(IUiDispatcher dispatcher, IArchHostBridge hostBridge, IWorkspaceArchitectureRepository? repository, Func<bool> isLive)
    {
        _dispatcher = dispatcher;
        _hostBridge = hostBridge;
        _isLive = isLive;
        _persistQueue = repository != null ? new ArchitecturePersistQueue(repository) : null;
    }

    /// <summary>
    /// Raised inside a commit (UI thread) right after the record changed, before the prompt bar hears of it: the
    /// previous record (or null) and the new one.
    /// </summary>
    public event Action<WorkspaceArchitectureRecord?, WorkspaceArchitectureRecord>? RecordChanged;

    /// <summary>Raised last in a commit (UI thread) with the commit's reproject flag.</summary>
    public event Action<bool>? Committed;

    public WorkspaceArchitectureRecord? Current => _architecture;

    /// <summary>Bumped by every committed change to <see cref="Current"/>.</summary>
    public long Version => _version;

    /// <summary>The symbol map the record was last built from (UI thread only).</summary>
    public WorkspaceSymbolMapPayload? SymbolMap { get; private set; }

    /// <summary>The HEAD sha read with <see cref="SymbolMap"/> (UI thread only).</summary>
    public string? HeadSha { get; private set; }

    /// <summary>
    /// Every root a file of the workspace may be under, normalised (UI thread only): the record's, then the symbol
    /// map's, which names each root of a multi-root workspace; the editor's when neither is known yet. A path from
    /// outside the map (a staged file, the file open in the editor) is made relative against all of them, never the
    /// first alone: the map's own files are.
    /// </summary>
    public IReadOnlyList<string> WorkspaceRoots()
    {
        var roots = new List<string?> { SymbolMap?.WorkspaceRoot };
        roots.AddRange(SymbolMap?.WorkspaceRoots ?? Array.Empty<string>());
        return WorkspaceSymbolFormatter.NormalizeRoots(
            _architecture?.WorkspaceRoot ?? SymbolMap?.WorkspaceRoot ?? _hostBridge.WorkspaceRootPath,
            roots.Where(r => !string.IsNullOrWhiteSpace(r)).Select(r => r!).ToList());
    }

    /// <summary>The last applied staleness report (UI thread only).</summary>
    public ArchEvaluationReport Report { get; set; } = ArchEvaluationReport.Disabled;

    /// <summary>
    /// Level 0 dependencies refreshes found since the tab loaded this workspace (see <see cref="ArchNewDependencies"/>;
    /// UI thread only, never stored).
    /// </summary>
    public IReadOnlyList<ArchNewDependency> NewDependencies { get; set; } = Array.Empty<ArchNewDependency>();

    /// <summary>Drops the new-dependency entry for <paramref name="key"/> (UI thread only).</summary>
    public void DismissNewDependency(string key) =>
        NewDependencies = NewDependencies.Where(d => !string.Equals(d.Key, key, StringComparison.OrdinalIgnoreCase)).ToList();

    /// <summary>
    /// Avoid rules removed since the last rebuild from a symbol map: the rebuild draws their pairs again, which is the
    /// rule going, not a new dependency (UI thread only, never stored).
    /// </summary>
    public HashSet<string> ReleasedRuleKeys { get; } = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>True while a commit hands the record to the prompt bar; the bridge's echo of it is then ignored.</summary>
    public bool IsPushingToHostBridge => _pushingToHostBridge;

    /// <summary>
    /// When the editor was asked for <see cref="SymbolMap"/> (UTC, UI thread only); null when that is not known (no
    /// map, or one handed in). A file written after it may not match the held outline (see <see cref="ArchDiskChanges"/>).
    /// </summary>
    public DateTime? SymbolMapReadAtUtc { get; private set; }

    /// <summary>
    /// Stores the symbol map a refresh built from, its HEAD sha and when the editor was asked for it (UI thread only).
    /// The held map handed back (a rebuild without a fetch) keeps the time it was read at.
    /// </summary>
    public void SetSymbolMap(WorkspaceSymbolMapPayload symbolMap, string? headSha, DateTime? readAtUtc)
    {
        if (!ReferenceEquals(symbolMap, SymbolMap)) SymbolMapReadAtUtc = readAtUtc;
        SymbolMap = symbolMap;
        HeadSha = headSha;
        _hostBridge.SetArchSymbolMap(symbolMap);
    }

    /// <summary>
    /// Forgets the held symbol map and its HEAD sha (UI thread only): another workspace's map was committed without
    /// files, and its anchors must not be checked against the previous workspace's outlines.
    /// </summary>
    public void ClearSymbolMap()
    {
        SymbolMap = null;
        SymbolMapReadAtUtc = null;
        HeadSha = null;
        _hostBridge.SetArchSymbolMap(null);
    }

    // Derived lookups, cached per record (and symbol map) instance: records are immutable, so a commit or a new map
    // is a new key and nothing needs invalidating. UI thread only, like the rest of the store's readers.
    private (WorkspaceArchitectureRecord Record, ReverseAnchorIndex Index)? _reverseIndex;

    /// <summary>The file → node reverse index of <paramref name="record"/>, built once per record (UI thread only).</summary>
    public ReverseAnchorIndex ReverseIndexFor(WorkspaceArchitectureRecord record)
    {
        if (_reverseIndex is { } cached && ReferenceEquals(cached.Record, record)) return cached.Index;
        var index = new ReverseAnchorIndex(record);
        _reverseIndex = (record, index);
        return index;
    }

    /// <summary>
    /// The only writer of the record. Runs <paramref name="mutate"/> on the UI thread against the record as it is at
    /// that moment; when it returns a different record, that record becomes current, the version is bumped, the prompt
    /// bar's copy is updated, a save is scheduled and (optionally) the canvas is reprojected. Returning null or the
    /// record it was given means "no change".
    /// </summary>
    public WorkspaceArchitectureRecord? Commit(
        Func<WorkspaceArchitectureRecord?, WorkspaceArchitectureRecord?> mutate,
        bool reproject = true,
        bool persist = true) =>
        _dispatcher.Invoke(() => CommitOnUiThread(mutate, reproject, persist));

    public Task<WorkspaceArchitectureRecord?> CommitAsync(
        Func<WorkspaceArchitectureRecord?, WorkspaceArchitectureRecord?> mutate,
        bool reproject = true,
        bool persist = true) =>
        _dispatcher.InvokeAsync(() => CommitOnUiThread(mutate, reproject, persist));

    public WorkspaceArchitectureRecord? CommitOnUiThread(
        Func<WorkspaceArchitectureRecord?, WorkspaceArchitectureRecord?> mutate,
        bool reproject,
        bool persist)
    {
        var current = _architecture;
        if (!_isLive()) return current;

        var next = mutate(current);
        if (next == null || ReferenceEquals(next, current)) return current;

        _architecture = next;
        _version++;
        RecordChanged?.Invoke(current, next);
        PushToHostBridge(next);
        if (persist) _persistQueue?.Enqueue(next);
        Committed?.Invoke(reproject);
        return next;
    }

    /// <summary>Completes once every committed record has been written (skips the save debounce).</summary>
    public Task FlushPendingSavesAsync() => _persistQueue?.FlushAsync() ?? Task.CompletedTask;

    /// <summary>
    /// Hands the committed record and its pins to the prompt bar (UI thread only). The guard keeps the bridge's
    /// echo of this change from coming back in as a host-side edit.
    /// </summary>
    private void PushToHostBridge(WorkspaceArchitectureRecord record)
    {
        _pushingToHostBridge = true;
        try
        {
            _hostBridge.SetPinnedArchNodes(record, record.SelectedNodeIds ?? Array.Empty<string>(), record.NodeScopeMode);
        }
        finally
        {
            _pushingToHostBridge = false;
        }
    }

    public void Dispose() => _persistQueue?.Dispose();
}
