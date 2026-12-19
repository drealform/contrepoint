using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using WonderBuild.Contracts.Workspace;
using WonderBuild.Core.Ipc;

namespace WonderBuild.Core.Orchestration.PromptCache.Sources;

/// <summary>
/// A text's characters and words: what <see cref="WonderBuild.Core.Llm.TokenEstimator.EstimateTokens(string?)"/>
/// reads. Both add up over texts joined at line breaks, so the outline's size is the sum of its files'.
/// </summary>
public readonly record struct OutlineTextSize(long Chars, long Words)
{
    public static OutlineTextSize operator +(OutlineTextSize a, OutlineTextSize b) => new(a.Chars + b.Chars, a.Words + b.Words);
    public static OutlineTextSize operator -(OutlineTextSize a, OutlineTextSize b) => new(a.Chars - b.Chars, a.Words - b.Words);

    /// <summary>Counted as <see cref="WonderBuild.Core.Llm.TokenEstimator.EstimateTokens(string?)"/> counts.</summary>
    public static OutlineTextSize Of(string? text)
    {
        if (string.IsNullOrEmpty(text)) return default;
        long words = 0;
        bool inWord = false;
        foreach (char c in text)
        {
            if (char.IsWhiteSpace(c))
            {
                inWord = false;
            }
            else if (!inWord)
            {
                inWord = true;
                words++;
            }
        }
        return new OutlineTextSize(text.Length, words);
    }

    /// <summary>The tokens of a text this size, by the same blend as <see cref="WonderBuild.Core.Llm.TokenEstimator"/>.</summary>
    public int ToTokens()
    {
        if (Chars <= 0) return 0;
        double estimate = Math.Max(Chars / 3.8, Words * 1.3);
        return (int)Math.Max(1, Math.Min(int.MaxValue, Math.Ceiling(estimate)));
    }
}

/// <summary>The Phase 0 outline's size for a scope.</summary>
/// <param name="Tokens">The estimated tokens.</param>
/// <param name="FileCount">The files outlined.</param>
/// <param name="IsLowerBound">
/// The map at hand was cut at the file cap with other scopes first: the run's map holds at least these files.
/// </param>
public readonly record struct ScopeOutlineEstimate(int Tokens, int FileCount, bool IsLowerBound);

/// <summary>
/// Each file's share of the Phase 0 outline, from one symbol map: an outline for any scope is the header plus the
/// files the scope keeps, so a tick of the picker only adds numbers.
/// </summary>
public sealed class ScopeOutlineTokenTable
{
    private readonly IReadOnlyList<(string DisplayPath, OutlineTextSize Size)> _files;
    private readonly OutlineTextSize _framing;
    // The map's path-only files and collapsed folders (1.0.3 item 11), rendered per estimate for the scope. Only that
    // part of the map is kept: its outlines are already measured in _files.
    private readonly ListedSection? _listed;
    private readonly IReadOnlyList<string>? _customExcludes;

    private ScopeOutlineTokenTable(
        IReadOnlyList<(string, OutlineTextSize)> files,
        OutlineTextSize framing,
        bool isCut,
        IReadOnlyList<string>? fetchedScopePatterns,
        string? workspaceKey,
        DateTimeOffset builtAt,
        ListedSection? listed = null,
        IReadOnlyList<string>? customExcludes = null,
        int? maxListedFilesPerFolder = null)
    {
        MaxListedFilesPerFolder = maxListedFilesPerFolder;
        _listed = listed;
        _customExcludes = customExcludes;
        _files = files;
        _framing = framing;
        IsCut = isCut;
        FetchedScopePatterns = fetchedScopePatterns;
        FetchedScopeKey = ScopeOutlineEstimator.ScopeKey(fetchedScopePatterns);
        WorkspaceKey = workspaceKey;
        BuiltAt = builtAt;
    }

    /// <summary>The editor found more files than the map holds: the files kept depend on the scope it was asked for.</summary>
    public bool IsCut { get; }

    public IReadOnlyList<string>? FetchedScopePatterns { get; }
    internal string FetchedScopeKey { get; }
    public string? WorkspaceKey { get; }
    public DateTimeOffset BuiltAt { get; }

    /// <summary>The fold limit the map was asked with; null: the editor's own.</summary>
    public int? MaxListedFilesPerFolder { get; }

    /// <summary>The files the outline can hold (the map's, less the exclusions).</summary>
    public int FileCount => _files.Count;

    public static ScopeOutlineTokenTable Build(SymbolMapSnapshot snapshot)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        var map = snapshot.Map;
        bool isCut = map.MatchedFileCount is int found && found > snapshot.MaxFiles;
        return new ScopeOutlineTokenTable(
            WorkspaceSymbolContextSource.MeasureDiscoveryEntries(map, snapshot.CustomExcludes),
            WorkspaceSymbolContextSource.MeasureDiscoveryFraming(),
            isCut,
            snapshot.ScopePatterns,
            snapshot.WorkspaceKey,
            snapshot.FetchedAt,
            ListedSection.Of(map),
            snapshot.CustomExcludes,
            snapshot.MaxListedFilesPerFolder);
    }

    /// <summary>The outline for <paramref name="scopePatterns"/> (null or empty: the whole workspace).</summary>
    public ScopeOutlineEstimate Estimate(IReadOnlyList<string>? scopePatterns, bool isLowerBound = false)
    {
        var inScope = scopePatterns is { Count: > 0 } ? ScopePatterns.MatchAny(scopePatterns) : null;
        var total = default(OutlineTextSize);
        int count = 0;
        foreach (var (path, size) in _files)
        {
            if (inScope != null && !inScope(path)) continue;
            total += size;
            count++;
        }

        var listed = _listed == null
            ? default
            : WorkspaceSymbolContextSource.MeasureListedSection(_listed, _customExcludes, scopePatterns);
        // An outline with no files is empty: no header either.
        bool empty = count == 0 && listed.Chars == 0;
        int tokens = empty ? 0 : (total + listed + _framing).ToTokens();
        return new ScopeOutlineEstimate(tokens, count, isLowerBound);
    }
}

/// <summary>
/// The scope picker's "outline ≈ N tokens": tables from the latest symbol maps (any run's, or one fetched in the
/// background when the picker opens on a missing or stale one), summed for the ticked scopes. A map cut at the file
/// cap depends on the scopes it was asked for: other scopes get a lower bound until their own map comes (fetched
/// after a short pause in the ticking).
/// </summary>
public sealed class ScopeOutlineEstimator : IDisposable
{
    /// <summary>Tables kept for cut maps, one per scope asked for.</summary>
    private const int MaxCutTables = 8;

    private readonly WorkspaceSymbolContextSource _source;
    private readonly TimeSpan _staleAfter;
    private readonly TimeSpan _refetchDelay;
    private readonly object _gate = new();

    // A table of a map that was not cut serves every scope; cut maps keep one table per scope they were asked for.
    private ScopeOutlineTokenTable? _whole;
    private readonly Dictionary<string, ScopeOutlineTokenTable> _cut = new(StringComparer.Ordinal);
    private ScopeOutlineTokenTable? _latestCut;

    private CancellationTokenSource? _pendingFetch;
    private string? _pendingKey;
    private bool _disposed;

    /// <summary>A new table is ready (raised off the UI thread).</summary>
    public event Action? Changed;

    public ScopeOutlineEstimator(WorkspaceSymbolContextSource source, TimeSpan? staleAfter = null, TimeSpan? refetchDelay = null)
    {
        _source = source ?? throw new ArgumentNullException(nameof(source));
        // A fetch lists every workspace file: seconds on a very large one, so a picker opening refetches rarely.
        _staleAfter = staleAfter ?? TimeSpan.FromMinutes(5);
        _refetchDelay = refetchDelay ?? TimeSpan.FromMilliseconds(500);
        _source.SymbolMapFetched += OnSymbolMapFetched;
    }

    /// <summary>The outline size above which a run asks before it starts (the workspace's setting).</summary>
    public int LargeOutlineThreshold => _source.LargeAstTokenThreshold;

    /// <summary>The outline for <paramref name="scopePatterns"/>; null while no map of this workspace is at hand.</summary>
    public ScopeOutlineEstimate? Estimate(IReadOnlyList<string>? scopePatterns)
    {
        var (table, lowerBound) = TableFor(ScopeKey(scopePatterns));
        return table?.Estimate(scopePatterns, lowerBound);
    }

    /// <summary>
    /// The picker opened: fetches a map in the background when none is at hand for these scopes, it is older than
    /// the stale age, or it was folded at another limit than the workspace's setting now. Never waits.
    /// </summary>
    public void EnsureFresh(IReadOnlyList<string>? scopePatterns)
    {
        string key = ScopeKey(scopePatterns);
        var (table, lowerBound) = TableFor(key);
        if (table == null || lowerBound || DateTimeOffset.UtcNow - table.BuiltAt > _staleAfter || FoldedOtherwise(table))
        {
            ScheduleFetch(scopePatterns, key, TimeSpan.Zero);
        }
    }

    /// <summary>
    /// The scopes changed: when only a lower bound is known for them (a cut map asked with other scopes), fetches
    /// their own map after a short pause, so quick ticking sends one request.
    /// </summary>
    public void Track(IReadOnlyList<string>? scopePatterns)
    {
        string key = ScopeKey(scopePatterns);
        var (table, lowerBound) = TableFor(key);
        if (table != null && lowerBound)
        {
            ScheduleFetch(scopePatterns, key, _refetchDelay);
            return;
        }

        // Back on scopes already known: a fetch waiting for others is not needed.
        lock (_gate)
        {
            if (_pendingKey != null && _pendingKey != key && _pendingFetch != null)
            {
                _pendingFetch.Cancel();
                _pendingFetch = null;
                _pendingKey = null;
            }
        }
    }

    public void Dispose()
    {
        _source.SymbolMapFetched -= OnSymbolMapFetched;
        lock (_gate)
        {
            _disposed = true;
            _pendingFetch?.Cancel();
            _pendingFetch = null;
            _pendingKey = null;
        }
    }

    /// <summary>The scope patterns as one key: order, case, separators and repeats do not matter; none is the whole workspace.</summary>
    public static string ScopeKey(IReadOnlyList<string>? scopePatterns)
    {
        if (scopePatterns is not { Count: > 0 }) return string.Empty;
        return string.Join("\n", scopePatterns
            .Where(p => !string.IsNullOrWhiteSpace(p))
            .Select(p => p.Trim().Replace('\\', '/').ToLowerInvariant())
            .Distinct(StringComparer.Ordinal)
            .OrderBy(p => p, StringComparer.Ordinal));
    }

    /// <summary>The table's map was folded at another limit than the workspace's setting (changed since it was fetched).</summary>
    private bool FoldedOtherwise(ScopeOutlineTokenTable table) =>
        (table.MaxListedFilesPerFolder ?? WonderBuild.Core.Models.WorkspaceExclusionRecord.DefaultMaxListedFilesPerFolder) != _source.MaxListedFilesPerFolder;

    private (ScopeOutlineTokenTable? Table, bool LowerBound) TableFor(string key)
    {
        string? workspace = _source.CurrentWorkspaceKey;
        lock (_gate)
        {
            DropOtherWorkspaces(workspace);
            if (_whole != null) return (_whole, false);
            if (_cut.TryGetValue(key, out var exact)) return (exact, false);
            return _latestCut != null ? (_latestCut, true) : (null, false);
        }
    }

    private void DropOtherWorkspaces(string? workspace)
    {
        if (_whole != null && !SameWorkspace(_whole.WorkspaceKey, workspace)) _whole = null;
        if (_latestCut != null && !SameWorkspace(_latestCut.WorkspaceKey, workspace))
        {
            _cut.Clear();
            _latestCut = null;
        }
    }

    private static bool SameWorkspace(string? a, string? b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);

    private void ScheduleFetch(IReadOnlyList<string>? scopePatterns, string key, TimeSpan delay)
    {
        if (!_source.CanFetchSymbolMap) return;
        // A run is fetching its own map: it comes through SymbolMapFetched, so a second request would only repeat it.
        if (_source.IsRunSymbolMapFetchInFlight) return;

        CancellationTokenSource cts;
        lock (_gate)
        {
            if (_disposed) return;
            // One fetch per scope at a time; another scope's waiting fetch gives way (the debounce).
            if (_pendingFetch != null && _pendingKey == key) return;
            _pendingFetch?.Cancel();
            cts = new CancellationTokenSource();
            _pendingFetch = cts;
            _pendingKey = key;
        }

        var patterns = scopePatterns?.ToList();
        _ = Task.Run(async () =>
        {
            try
            {
                if (delay > TimeSpan.Zero) await Task.Delay(delay, cts.Token).ConfigureAwait(false);
                // The source hands the map to OnSymbolMapFetched, which builds the table.
                await _source.FetchSymbolMapAsync(patterns, cts.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
            }
            catch (Exception ex)
            {
                Serilog.Log.Debug(ex, "[PromptCache] Outline size estimate: symbol map fetch failed.");
            }
            finally
            {
                lock (_gate)
                {
                    if (ReferenceEquals(_pendingFetch, cts))
                    {
                        _pendingFetch = null;
                        _pendingKey = null;
                    }
                }
                cts.Dispose();
            }
        });
    }

    private void OnSymbolMapFetched(SymbolMapSnapshot snapshot)
    {
        // A run's Phase 0 raises this on its own path: the table is built elsewhere.
        _ = Task.Run(() =>
        {
            try
            {
                Accept(ScopeOutlineTokenTable.Build(snapshot));
            }
            catch (Exception ex)
            {
                Serilog.Log.Debug(ex, "[PromptCache] Outline size estimate: table build failed.");
            }
        });
    }

    /// <summary>
    /// Keeps <paramref name="table"/> as the latest for its workspace and scopes, then raises <see cref="Changed"/>; a
    /// table of another workspace than the current one is dropped.
    /// </summary>
    internal void Accept(ScopeOutlineTokenTable table)
    {
        string? workspace = _source.CurrentWorkspaceKey;
        lock (_gate)
        {
            if (_disposed) return;
            // A map of a workspace left while it was fetched is dropped: it would evict the current workspace's tables.
            if (!SameWorkspace(table.WorkspaceKey, workspace)) return;
            DropOtherWorkspaces(workspace);
            // Tables are built in parallel: one of an older map that finishes last must not replace a newer one.
            if (IsOlderThanKept(table)) return;
            if (!table.IsCut)
            {
                _whole = table;
                _cut.Clear();
                _latestCut = null;
            }
            else
            {
                // The workspace now holds more than the cap: a table of the whole of it is out of date.
                _whole = null;
                _cut[table.FetchedScopeKey] = table;
                _latestCut = table;
                if (_cut.Count > MaxCutTables)
                {
                    var oldest = _cut.OrderBy(kv => kv.Value.BuiltAt).First().Key;
                    _cut.Remove(oldest);
                }
            }
        }

        Changed?.Invoke();
    }

    /// <summary>
    /// A newer map is already kept for what <paramref name="table"/> would replace: the whole-workspace table, or the
    /// cut table of its scope (a whole table replaces every cut one, and a cut one the whole one, so both are compared).
    /// </summary>
    private bool IsOlderThanKept(ScopeOutlineTokenTable table)
    {
        if (_whole != null && table.BuiltAt < _whole.BuiltAt) return true;
        if (table.IsCut)
        {
            return _cut.TryGetValue(table.FetchedScopeKey, out var kept) && table.BuiltAt < kept.BuiltAt;
        }
        return _cut.Values.Any(kept => table.BuiltAt < kept.BuiltAt);
    }
}
