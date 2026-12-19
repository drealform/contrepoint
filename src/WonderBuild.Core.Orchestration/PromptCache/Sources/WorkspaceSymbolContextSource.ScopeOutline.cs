using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using WonderBuild.Core.Ipc;

namespace WonderBuild.Core.Orchestration.PromptCache.Sources;

/// <summary>A symbol map as it came back from the editor, with what it was asked with (for <see cref="ScopeOutlineEstimator"/>).</summary>
/// <param name="CustomExcludes">The workspace exclusions the request sent; the Phase 0 outline drops these files again.</param>
/// <param name="ScopePatterns">The scope patterns the request sent: a cut map holds their files first.</param>
/// <param name="MaxFiles">The most files the request asked for: a map that found more was cut there.</param>
/// <param name="WorkspaceKey">The workspace the map is of, when known.</param>
/// <param name="MaxListedFilesPerFolder">The fold limit the request sent; null: the editor's own (500).</param>
public sealed record SymbolMapSnapshot(
    WorkspaceSymbolMapPayload Map,
    IReadOnlyList<string>? CustomExcludes,
    IReadOnlyList<string>? ScopePatterns,
    int MaxFiles,
    string? WorkspaceKey,
    DateTimeOffset FetchedAt,
    int? MaxListedFilesPerFolder = null);

/// <summary>
/// The part of a symbol map the outline names by path alone (<see cref="WorkspaceSymbolMapPayload.ListedFiles"/> and
/// <see cref="WorkspaceSymbolMapPayload.CollapsedFolders"/>), with the map's normalized workspace roots: what an outline
/// size estimate keeps of a map instead of the whole map.
/// </summary>
internal sealed record ListedSection(
    IReadOnlyList<string>? ListedFiles,
    IReadOnlyList<CollapsedFolderSummary>? CollapsedFolders,
    IReadOnlyList<string> NormalizedRoots)
{
    /// <summary>The map's listed part; null when it has none.</summary>
    public static ListedSection? Of(WorkspaceSymbolMapPayload map) =>
        map.ListedFiles is not { Count: > 0 } && map.CollapsedFolders is not { Count: > 0 }
            ? null
            : new ListedSection(map.ListedFiles, map.CollapsedFolders, WorkspaceSymbolFormatter.NormalizeRoots(map.WorkspaceRoot, map.WorkspaceRoots));
}

/// <summary>
/// The scope picker's outline size (1.0.3 item 7): every symbol map this source fetches is handed on, and each file's
/// share of the Phase 0 outline is measured the way <see cref="GetPhase0LeanAstWithMapAsync"/> formats it.
/// </summary>
public sealed partial class WorkspaceSymbolContextSource
{
    /// <summary>
    /// A symbol map came back from the editor (a run's Phase 0, or <see cref="FetchSymbolMapAsync"/>). Raised on the
    /// thread that fetched it: a handler that does real work moves it off that thread.
    /// </summary>
    public event Action<SymbolMapSnapshot>? SymbolMapFetched;

    /// <summary>The workspace this source reads now, when known.</summary>
    public string? CurrentWorkspaceKey => _workspaceKeyProvider?.Invoke();

    /// <summary>Whether a symbol map can be fetched now.</summary>
    public bool CanFetchSymbolMap => _peripheral is { IsConnected: true };

    private int _runSymbolMapFetches;

    /// <summary>
    /// A run's own symbol-map fetch is under way: its map comes through <see cref="SymbolMapFetched"/>, so a
    /// background fetch for the outline size would only repeat it (seconds on a very large workspace).
    /// </summary>
    public bool IsRunSymbolMapFetchInFlight => Volatile.Read(ref _runSymbolMapFetches) > 0;

    /// <summary>
    /// Marks a run's symbol-map fetch as under way until disposed (<see cref="IsRunSymbolMapFetchInFlight"/>). For the
    /// run's Phase 0 path: <c>using var _ = TrackRunSymbolMapFetch();</c> around its fetch.
    /// </summary>
    internal IDisposable TrackRunSymbolMapFetch()
    {
        Interlocked.Increment(ref _runSymbolMapFetches);
        return new RunFetchScope(this);
    }

    private sealed class RunFetchScope(WorkspaceSymbolContextSource owner) : IDisposable
    {
        private int _disposed;

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _disposed, 1) == 0) Interlocked.Decrement(ref owner._runSymbolMapFetches);
        }
    }

    /// <summary>
    /// Fetches the symbol map a run with <paramref name="scopePatterns"/> would fetch (same exclusions, rules and file
    /// cap) and hands it to <see cref="SymbolMapFetched"/>, without formatting an outline. Null when not connected.
    /// </summary>
    public async Task<WorkspaceSymbolMapPayload?> FetchSymbolMapAsync(IReadOnlyList<string>? scopePatterns, CancellationToken ct = default)
    {
        if (_peripheral == null || !_peripheral.IsConnected) return null;

        // The workspace asked: read before the request, so a switch while it runs does not file the map under the next one.
        string? workspaceKey = CurrentWorkspaceKey;
        var (customExcludes, activeReferenceRuleIds, foldOver) = await ResolveSymbolMapScopeAsync(ct);
        var map = await _peripheral.GetWorkspaceSymbolMapAsync(WorkspaceOutlineLimits.MaxFiles, customExcludes, activeReferenceRuleIds, scopePatterns, foldOver, ct);
        OnSymbolMapFetched(map, customExcludes, scopePatterns, WorkspaceOutlineLimits.MaxFiles, workspaceKey, foldOver);
        return map;
    }

    private void OnSymbolMapFetched(
        WorkspaceSymbolMapPayload? map, IReadOnlyList<string>? customExcludes, IReadOnlyList<string>? scopePatterns, int maxFiles, string? workspaceKey,
        int? maxListedFilesPerFolder)
    {
        var handler = SymbolMapFetched;
        if (map?.Outlines == null || handler == null) return;

        try
        {
            handler(new SymbolMapSnapshot(map, customExcludes, scopePatterns, maxFiles, workspaceKey, DateTimeOffset.UtcNow, maxListedFilesPerFolder));
        }
        catch (Exception ex)
        {
            // The size estimate is best effort: it never fails the fetch it listens to.
            Serilog.Log.Debug(ex, "[PromptCache] Symbol map listener failed.");
        }
    }

    /// <summary>
    /// What each file of <paramref name="map"/> adds to the Phase 0 outline (exclusions applied, no scope), by its
    /// workspace-relative path: the file pruned and rendered alone, as <see cref="GetPhase0LeanAstWithMapAsync"/>
    /// renders it in the whole outline.
    /// </summary>
    internal static List<(string DisplayPath, OutlineTextSize Size)> MeasureDiscoveryEntries(
        WorkspaceSymbolMapPayload map,
        IReadOnlyList<string>? customExcludes)
    {
        var roots = WorkspaceSymbolFormatter.NormalizeRoots(map.WorkspaceRoot, map.WorkspaceRoots);
        var kept = FilterOutlines(map.Outlines, customExcludes, null, roots);
        var pruned = PruneDiscoveryOutlines(kept);
        var result = new List<(string, OutlineTextSize)>(pruned.Count);
        var single = new FileSymbolOutline[1];
        foreach (var outline in pruned)
        {
            single[0] = outline;
            string entry = WorkspaceSymbolFormatter.FormatOutlines(
                single, string.Empty, map.WorkspaceRoot, map.WorkspaceRoots, AstDetailLevel.Discovery);
            result.Add((WorkspaceSymbolFormatter.ToDisplayPath(outline.FilePath, roots), OutlineTextSize.Of(entry)));
        }
        return result;
    }

    /// <summary>
    /// The outline's path-only part for <paramref name="scopePatterns"/>: the listed files and collapsed folders the
    /// scope keeps, rendered as <see cref="FormatPhase0LeanAst"/> renders them (1.0.3 item 11). Rendered per estimate,
    /// not measured per file: the files are grouped by folder, so their sizes do not add up.
    /// </summary>
    internal static OutlineTextSize MeasureListedSection(
        ListedSection section,
        IReadOnlyList<string>? customExcludes,
        IReadOnlyList<string>? scopePatterns)
    {
        if (section.ListedFiles is not { Count: > 0 } && section.CollapsedFolders is not { Count: > 0 }) return default;
        var roots = section.NormalizedRoots;
        var listed = FilterPaths(section.ListedFiles, customExcludes, scopePatterns, roots, folder: false);
        var collapsed = FilterCollapsedFolders(section.CollapsedFolders, customExcludes, scopePatterns, roots);
        var sb = new System.Text.StringBuilder();
        WorkspaceSymbolFormatter.AppendListedFiles(sb, listed, collapsed, roots);
        return OutlineTextSize.Of(sb.ToString());
    }

    /// <summary>
    /// The Phase 0 outline's header, legend and closing rule: what a non-empty outline holds besides its files (the
    /// same outline with and without its header, so it follows the formatter).
    /// </summary>
    internal static OutlineTextSize MeasureDiscoveryFraming()
    {
        var probe = new[] { new FileSymbolOutline("probe.cs", Array.Empty<OutlineSymbol>()) };
        string framed = WorkspaceSymbolFormatter.FormatOutlines(
            probe, WonderBuild.Core.Llm.PromptCache.RunContextSections.Phase0SymbolOutlineHeader, null, null, AstDetailLevel.Discovery);
        string bare = WorkspaceSymbolFormatter.FormatOutlines(probe, string.Empty, null, null, AstDetailLevel.Discovery);
        return OutlineTextSize.Of(framed) - OutlineTextSize.Of(bare);
    }
}
