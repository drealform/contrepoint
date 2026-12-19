using System.Collections.Concurrent;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using WonderBuild.Contracts.Workspace;
using WonderBuild.Core.Configuration;
using WonderBuild.Core.History;
using WonderBuild.Core.Ipc;
using WonderBuild.Core.Llm;
using WonderBuild.Core.Models;

namespace WonderBuild.Core.Orchestration.PromptCache.Sources;

/// <summary>
/// Stateless, scope-aware workspace symbol context provider.
/// Generates LeanPlus AST for Phase 0 and Targeted Extended AST for Phase 1.
/// </summary>
public sealed partial class WorkspaceSymbolContextSource
{
    private readonly IEditorPeripheral? _peripheral;
    private readonly IWorkspaceExclusionRepository? _exclusionRepo;
    private readonly Func<string?>? _workspaceKeyProvider;
    private readonly object _lock = new();

    public int LastBaseTokens { get; private set; }
    public int LastBaseFileCount { get; private set; }

    /// <summary>The files of the last Phase 0 lean outline (after scope filtering), for checking paths a plan names.</summary>
    public IReadOnlyList<string> LastLeanOutlineFiles { get; private set; } = Array.Empty<string>();
    /// <summary>Workspace AST size that asks for confirmation before a prompt runs (per-workspace setting).</summary>
    public int LargeAstTokenThreshold { get; set; } = WorkspaceExclusionRecord.DefaultLargeAstTokenThreshold;

    /// <summary>
    /// The workspace's "fold folders over N path-only files" (per-workspace setting), as last read or saved: a map
    /// fetched with another number is out of date (<see cref="ScopeOutlineEstimator"/>).
    /// </summary>
    public int MaxListedFilesPerFolder { get; set; } = WorkspaceExclusionRecord.DefaultMaxListedFilesPerFolder;

    /// <summary>Phase 1 outline size above which file detail is reduced; separate from the confirmation threshold.</summary>
    public const int OutlineDetailTokenThreshold = 10_000;
    public int LargeAstTokenLimit { get; set; } = 20_000;

    private static readonly string[] ProjectMarkers =
    [
        // .NET / MSBuild
        "*.csproj", "*.fsproj", "*.vbproj",
        // JavaScript / TypeScript / Web
        "package.json", "tsconfig.json", "deno.json",
        // Godot
        "project.godot",
        // Python
        "pyproject.toml", "setup.py", "requirements.txt", "Pipfile",
        // Rust
        "Cargo.toml",
        // Go
        "go.mod",
        // C / C++
        "CMakeLists.txt", "compile_commands.json", "Makefile",
        // JVM
        "pom.xml", "build.gradle", "build.gradle.kts",
        // Other
        "Package.swift", "Gemfile", "composer.json"
    ];

    private static readonly ConcurrentDictionary<string, string> ProjectRootCache = new(StringComparer.OrdinalIgnoreCase);

    public WorkspaceSymbolContextSource(
        IEditorPeripheral? peripheral,
        IWorkspaceExclusionRepository? exclusionRepo = null,
        Func<string?>? workspaceKeyProvider = null)
    {
        _peripheral = peripheral;
        _exclusionRepo = exclusionRepo;
        _workspaceKeyProvider = workspaceKeyProvider;
    }

    public void Invalidate()
    {
        ProjectRootCache.Clear();
    }

    /// <summary>
    /// Loads the workspace exclusion record once and returns the symbol-map request scope: custom excludes, the
    /// reference-extraction rule IDs and the fold limit sent to the Hands peripheral. Null rule IDs (or an empty list)
    /// mean "apply all rules"; a null fold limit leaves the editor's own (no workspace record).
    /// </summary>
    public async Task<(IReadOnlyList<string>? Excludes, IReadOnlyList<string>? ActiveReferenceRuleIds, int? MaxListedFilesPerFolder)> ResolveSymbolMapScopeAsync(CancellationToken ct)
    {
        var record = await LoadExclusionRecordAsync(ct);
        if (record == null) return (null, null, null);

        if (record.LargeAstTokenThreshold > 0)
        {
            LargeAstTokenThreshold = record.LargeAstTokenThreshold;
        }
        if (record.LargeAstTokenLimit > 0)
        {
            LargeAstTokenLimit = record.LargeAstTokenLimit;
        }
        if (record.ActiveReferenceRuleIds is not { Count: > 0 })
        {
            Serilog.Log.Debug("[PromptCache] No ActiveReferenceRuleIds configured; all reference rules will be applied.");
        }

        int foldOver = WorkspaceExclusionRecord.ClampMaxListedFilesPerFolder(record.MaxListedFilesPerFolder);
        MaxListedFilesPerFolder = foldOver;

        return (record.Exclusions, record.ActiveReferenceRuleIds, foldOver);
    }

    private async Task<WorkspaceExclusionRecord?> LoadExclusionRecordAsync(CancellationToken ct)
    {
        if (_exclusionRepo == null || _workspaceKeyProvider == null) return null;
        string? key = _workspaceKeyProvider();
        if (string.IsNullOrWhiteSpace(key)) return null;

        try
        {
            return await _exclusionRepo.GetExclusionsAsync(key, ct: ct);
        }
        catch (Exception ex) when (!ct.IsCancellationRequested)
        {
            Serilog.Log.Warning(ex, "[PromptCache] Failed to load workspace exclusions for '{Key}'.", key);
            return null;
        }
    }

    /// <summary>
    /// Phase 0: Retrieves workspace symbols, applies optional scope filtering, and formats as LeanPlus AST.
    /// </summary>
    public async Task<(string AstContent, int Tokens, int FileCount)> GetPhase0LeanAstAsync(
        IReadOnlyList<string>? scopeFolderPatterns = null,
        int maxFiles = WorkspaceOutlineLimits.MaxFiles,
        CancellationToken ct = default)
    {
        var (content, tokens, fileCount, _) = await GetPhase0LeanAstWithMapAsync(scopeFolderPatterns, maxFiles, ct);
        return (content, tokens, fileCount);
    }

    /// <summary>
    /// <see cref="GetPhase0LeanAstAsync"/> plus the symbol map it was formatted from (null when none came back), so a
    /// run reuses that map instead of requesting it again (<see cref="Pipelines.Stages.WorkspaceSymbolMapCollector"/>).
    /// </summary>
    public async Task<(string AstContent, int Tokens, int FileCount, WorkspaceSymbolMapPayload? SymbolMap)> GetPhase0LeanAstWithMapAsync(
        IReadOnlyList<string>? scopeFolderPatterns = null,
        int maxFiles = WorkspaceOutlineLimits.MaxFiles,
        CancellationToken ct = default)
    {
        if (_peripheral == null || !_peripheral.IsConnected)
        {
            ClearLeanOutlineFiles();
            return (string.Empty, 0, 0, null);
        }

        // The workspace asked: read before the request, so a switch while it runs does not file the map under the next one.
        string? workspaceKey = CurrentWorkspaceKey;
        var (customExcludes, activeReferenceRuleIds, foldOver) = await ResolveSymbolMapScopeAsync(ct);
        WorkspaceSymbolMapPayload? symbolMap;
        // The scope picker's estimate waits for this map instead of fetching its own meanwhile (ScopeOutlineEstimator).
        using (TrackRunSymbolMapFetch())
        {
            symbolMap = await _peripheral.GetWorkspaceSymbolMapAsync(maxFiles, customExcludes, activeReferenceRuleIds, scopeFolderPatterns, foldOver, ct);
        }
        OnSymbolMapFetched(symbolMap, customExcludes, scopeFolderPatterns, maxFiles, workspaceKey, foldOver);
        // A workspace of listed files alone (documents, data) still has an outline to show.
        if (symbolMap?.Outlines == null
            || (symbolMap.Outlines.Count == 0 && symbolMap.ListedFiles is not { Count: > 0 } && symbolMap.CollapsedFolders is not { Count: > 0 }))
        {
            ClearLeanOutlineFiles();
            return (string.Empty, 0, 0, symbolMap);
        }

        var (content, tokens, fileCount) = FormatPhase0LeanAst(symbolMap, customExcludes, scopeFolderPatterns);
        return (content, tokens, fileCount, symbolMap);
    }

    /// <summary>An empty list, not the previous workspace's files: the plan check then skips its path check.</summary>
    private void ClearLeanOutlineFiles()
    {
        lock (_lock) LastLeanOutlineFiles = Array.Empty<string>();
    }

    private (string AstContent, int Tokens, int FileCount) FormatPhase0LeanAst(
        WorkspaceSymbolMapPayload symbolMap,
        IReadOnlyList<string>? customExcludes,
        IReadOnlyList<string>? scopeFolderPatterns)
    {
        var roots = WorkspaceSymbolFormatter.NormalizeRoots(symbolMap.WorkspaceRoot, symbolMap.WorkspaceRoots);
        var filtered = FilterOutlines(symbolMap.Outlines, customExcludes, scopeFolderPatterns, roots);
        var pruned = PruneDiscoveryOutlines(filtered);
        // Files known by path alone and collapsed folders, filtered as the outlines are (an older editor sends neither).
        var listed = FilterPaths(symbolMap.ListedFiles, customExcludes, scopeFolderPatterns, roots, folder: false);
        var collapsed = FilterCollapsedFolders(symbolMap.CollapsedFolders, customExcludes, scopeFolderPatterns, roots);

        string content = WorkspaceSymbolFormatter.FormatOutlines(
            pruned,
            WonderBuild.Core.Llm.PromptCache.RunContextSections.Phase0SymbolOutlineHeader,
            symbolMap.WorkspaceRoot,
            symbolMap.WorkspaceRoots,
            AstDetailLevel.Discovery,
            listed,
            collapsed
        );

        int tokens = TokenEstimator.EstimateTokens(content);
        lock (_lock)
        {
            LastBaseTokens = tokens;
            LastBaseFileCount = filtered.Count;
            LastLeanOutlineFiles = filtered.Select(o => o.FilePath).Concat(listed).ToList();
            WonderBuild.Core.Telemetry.SystemHealthTelemetryStore.Instance.RecordAstMetrics(LastBaseFileCount, LastBaseTokens);
        }

        return (content, tokens, filtered.Count);
    }

    /// <summary>
    /// Phase 1: Filters workspace symbol outlines to the candidate files' 1st-degree dependencies
    /// and directory siblings, excluding files whose full source is already hydrated in context,
    /// applying tiered detail (Extended for Tier 1 dependencies; Extended / LeanPlus for Tier 2 siblings;
    /// distant unreferenced files omitted) and enforcing token budget limits with graceful fallback.
    /// <paramref name="requiredOutlineFilePaths"/> (Strict Node's 1-hop contracts) are always outlined as Tier 1, wherever
    /// they live and whatever the folder scope, unless already hydrated as full source.
    /// </summary>
    public string FormatPhase1TargetedExtendedAst(
        WorkspaceSymbolMapPayload? symbolMap,
        IEnumerable<string> candidateFilePaths,
        IEnumerable<string>? fullyHydratedFilePaths = null,
        string? hydratedSourceText = null,
        IReadOnlyList<string>? scopeFolderPatterns = null,
        int? maxAstTokens = null,
        int? maxAstTokenLimit = null,
        bool limitInventoryToScope = true,
        IEnumerable<string>? requiredOutlineFilePaths = null)
    {
        if (symbolMap?.Outlines == null || symbolMap.Outlines.Count == 0 || candidateFilePaths == null)
        {
            return string.Empty;
        }

        var candidates = candidateFilePaths.Where(p => !string.IsNullOrWhiteSpace(p)).ToList();
        if (candidates.Count == 0)
        {
            return string.Empty;
        }

        var projectRoots = ResolveOwningProjectRoots(candidates, symbolMap.WorkspaceRoot, symbolMap.WorkspaceRoots);
        if (projectRoots.Count == 0)
        {
            return string.Empty;
        }

        // Normalize hydrated files set to exclude them from duplicate AST emission
        // Matched by workspace-relative path: a bare file name would hide every file of that name (e.g. all index.ts).
        var roots = WorkspaceSymbolFormatter.NormalizeRoots(symbolMap.WorkspaceRoot, symbolMap.WorkspaceRoots);
        var hydratedSet = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var h in fullyHydratedFilePaths ?? Array.Empty<string>())
        {
            if (!string.IsNullOrWhiteSpace(h)) hydratedSet.Add(WorkspaceSymbolFormatter.ToDisplayPath(h, roots));
        }

        var projectOutlines = symbolMap.Outlines
            .Where(o => MatchesAnyRoot(o.FilePath, projectRoots) && !hydratedSet.Contains(WorkspaceSymbolFormatter.ToDisplayPath(o.FilePath, roots)))
            .ToList();

        // Required outlines (Strict Node's 1-hop contracts) come from the whole map: they may live in another project.
        var requiredSet = new HashSet<string>(
            (requiredOutlineFilePaths ?? Array.Empty<string>())
                .Where(p => !string.IsNullOrWhiteSpace(p))
                .Select(p => WorkspaceSymbolFormatter.ToDisplayPath(p, roots)),
            StringComparer.OrdinalIgnoreCase);
        var requiredOutlines = requiredSet.Count == 0
            ? new List<FileSymbolOutline>()
            : symbolMap.Outlines
                .Where(o =>
                {
                    string display = WorkspaceSymbolFormatter.ToDisplayPath(o.FilePath, roots);
                    return requiredSet.Contains(display) && !hydratedSet.Contains(display);
                })
                .ToList();

        if (projectOutlines.Count == 0 && requiredOutlines.Count == 0)
        {
            return string.Empty;
        }

        // Tier 1 (Priority 1): 1st-degree dependencies referenced or instantiated in hydrated files, plus required outlines
        var tier1Dependencies = Resolve1stDegreeDependencies(symbolMap, hydratedSourceText, fullyHydratedFilePaths, projectOutlines);
        tier1Dependencies.UnionWith(requiredOutlines);

        // Tier 2 (Priority 2): Directory siblings of candidate files
        var siblingDirs = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var c in candidates)
        {
            string? d = Path.GetDirectoryName(c);
            if (!string.IsNullOrEmpty(d))
            {
                siblingDirs.Add(d.Replace('\\', '/').TrimEnd('/') + "/");
            }
        }

        var tier2Siblings = projectOutlines
            .Where(o => !tier1Dependencies.Contains(o) && IsInSiblingDirectory(o.FilePath, siblingDirs))
            .ToList();

        // A folder scope narrows only the siblings. Tier 1 dependencies stay whatever the scope: they are the signatures
        // the loaded code calls (read-only contracts), and hiding them makes the model guess them. Before, an all-or-
        // nothing filter dropped every out-of-scope dependency when anything matched and widened to everything,
        // unrelated siblings included, when nothing did.
        if (scopeFolderPatterns != null && scopeFolderPatterns.Count > 0)
        {
            tier2Siblings = FilterOutlines(tier2Siblings, null, scopeFolderPatterns, roots);
        }

        // Tier 1 (1st-degree dependencies) + Tier 2 (directory siblings). Distant unreferenced files omitted.
        var targetOutlines = tier1Dependencies
            .Concat(tier2Siblings)
            .ToList();

        // Deterministic ordering by file path for prompt cache stability
        targetOutlines = targetOutlines.OrderBy(o => o.FilePath, StringComparer.OrdinalIgnoreCase).ToList();

        const string Header = WonderBuild.Core.Llm.PromptCache.RunContextSections.Phase1SymbolOutlineHeader;
        int softThreshold = maxAstTokens ?? OutlineDetailTokenThreshold;
        int hardLimit = maxAstTokenLimit ?? LargeAstTokenLimit;

        // Level 1: Both Tier 1 (Dependencies) and Tier 2 (Siblings) get Extended
        string content = WorkspaceSymbolFormatter.FormatOutlines(
            targetOutlines,
            Header,
            symbolMap.WorkspaceRoot,
            symbolMap.WorkspaceRoots,
            AstDetailLevel.Extended
        );

        int estimatedTokens = TokenEstimator.EstimateTokens(content);

        // Level 2 (Soft limit exceeded): Downgrade Tier 2 (siblings) to LeanPlus; Tier 1 (dependencies) remains Extended
        if (estimatedTokens > softThreshold)
        {
            AstDetailLevel Level2Selector(FileSymbolOutline outline) =>
                tier1Dependencies.Contains(outline) ? AstDetailLevel.Extended : AstDetailLevel.LeanPlus;

            content = WorkspaceSymbolFormatter.FormatOutlines(
                targetOutlines,
                Header,
                symbolMap.WorkspaceRoot,
                symbolMap.WorkspaceRoots,
                Level2Selector
            );
            estimatedTokens = TokenEstimator.EstimateTokens(content);
        }

        // Level 3 (Still over soft limit): Downgrade all files to LeanPlus
        if (estimatedTokens > softThreshold)
        {
            content = WorkspaceSymbolFormatter.FormatOutlines(
                targetOutlines,
                Header,
                symbolMap.WorkspaceRoot,
                symbolMap.WorkspaceRoots,
                AstDetailLevel.LeanPlus
            );
            estimatedTokens = TokenEstimator.EstimateTokens(content);
        }

        // Level 4 (Hard limit exceeded): Prune files deterministically until strictly under hardLimit.
        // Subtract per-file token estimates first to avoid O(N^2) full-list re-rendering, then render once and trim any remainder.
        if (estimatedTokens > hardLimit)
        {
            var remaining = new List<FileSymbolOutline>(targetOutlines);
            var perFileTokens = new Dictionary<FileSymbolOutline, int>(remaining.Count);
            foreach (var o in remaining)
            {
                string single = WorkspaceSymbolFormatter.FormatOutlines(
                    new[] { o }, string.Empty, symbolMap.WorkspaceRoot, symbolMap.WorkspaceRoots, AstDetailLevel.LeanPlus);
                perFileTokens[o] = Math.Max(1, TokenEstimator.EstimateTokens(single));
            }

            var pruneOrder = remaining
                .Where(o => !tier1Dependencies.Contains(o))
                .OrderByDescending(o => o.FilePath, StringComparer.OrdinalIgnoreCase)
                .Concat(remaining
                    .Where(tier1Dependencies.Contains)
                    .OrderByDescending(o => o.FilePath, StringComparer.OrdinalIgnoreCase))
                .ToList();

            int approxTokens = estimatedTokens;
            int pruned = 0;
            while (approxTokens > hardLimit && remaining.Count > 1 && pruned < pruneOrder.Count)
            {
                var candidate = pruneOrder[pruned++];
                if (remaining.Remove(candidate))
                {
                    approxTokens -= perFileTokens.GetValueOrDefault(candidate, 1);
                }
            }

            content = WorkspaceSymbolFormatter.FormatOutlines(
                remaining, Header, symbolMap.WorkspaceRoot, symbolMap.WorkspaceRoots, AstDetailLevel.LeanPlus);
            estimatedTokens = TokenEstimator.EstimateTokens(content);

            while (estimatedTokens > hardLimit && remaining.Count > 1 && pruned < pruneOrder.Count)
            {
                var candidate = pruneOrder[pruned++];
                if (!remaining.Remove(candidate)) continue;
                content = WorkspaceSymbolFormatter.FormatOutlines(
                    remaining, Header, symbolMap.WorkspaceRoot, symbolMap.WorkspaceRoots, AstDetailLevel.LeanPlus);
                estimatedTokens = TokenEstimator.EstimateTokens(content);
            }

            // The per-file estimates are approximate, so they may have dropped a file or two too many: put back the
            // most recently removed ones while the rendered outline still fits (usually one or two renders).
            while (pruned > 0 && estimatedTokens <= hardLimit)
            {
                var candidate = pruneOrder[pruned - 1];
                var kept = new HashSet<FileSymbolOutline>(remaining) { candidate };
                var trial = targetOutlines.Where(kept.Contains).ToList();
                string trialContent = WorkspaceSymbolFormatter.FormatOutlines(
                    trial, Header, symbolMap.WorkspaceRoot, symbolMap.WorkspaceRoots, AstDetailLevel.LeanPlus);
                int trialTokens = TokenEstimator.EstimateTokens(trialContent);
                if (trialTokens > hardLimit) break;
                remaining = trial;
                content = trialContent;
                estimatedTokens = trialTokens;
                pruned--;
            }

            targetOutlines = remaining;
        }

        // The inventory lists only project files the outline above does not show, so they are known to exist. With a
        // scope selected it lists only in-scope files (unless the setting is off): the planner may ask for any file
        // it lists, so an unscoped list is how out-of-scope files get loaded and edited.
        var outlined = new HashSet<string>(targetOutlines.Select(o => o.FilePath), StringComparer.OrdinalIgnoreCase);
        IReadOnlyList<FileSymbolOutline> inventoryOutlines = projectOutlines.Where(o => !outlined.Contains(o.FilePath)).ToList();
        if (limitInventoryToScope && scopeFolderPatterns is { Count: > 0 })
        {
            inventoryOutlines = FilterOutlines(inventoryOutlines, null, scopeFolderPatterns, roots);
        }

        string inventory = WorkspaceSymbolFormatter.FormatCompressedProjectInventory(
            inventoryOutlines,
            symbolMap.WorkspaceRoot,
            symbolMap.WorkspaceRoots);

        if (!string.IsNullOrEmpty(inventory))
        {
            content = string.IsNullOrEmpty(content)
                ? inventory
                : $"{content}\n\n{inventory}";
            estimatedTokens = TokenEstimator.EstimateTokens(content);
        }

        lock (_lock)
        {
            LastBaseTokens = estimatedTokens;
            LastBaseFileCount = targetOutlines.Count;
            WonderBuild.Core.Telemetry.SystemHealthTelemetryStore.Instance.RecordAstMetrics(LastBaseFileCount, LastBaseTokens);
        }

        return content;
    }

    private static bool IsInSiblingDirectory(string filePath, HashSet<string> siblingDirs)
    {
        string? fileDir = Path.GetDirectoryName(filePath);
        if (string.IsNullOrEmpty(fileDir)) return false;
        string norm = fileDir.Replace('\\', '/').TrimEnd('/') + "/";
        return siblingDirs.Contains(norm);
    }

    private static HashSet<FileSymbolOutline> Resolve1stDegreeDependencies(
        WorkspaceSymbolMapPayload symbolMap,
        string? hydratedSourceText,
        IEnumerable<string>? fullyHydratedFilePaths,
        List<FileSymbolOutline> projectOutlines)
    {
        var result = new HashSet<FileSymbolOutline>();
        if (projectOutlines.Count == 0) return result;

        var typeToFileMap = new Dictionary<string, List<FileSymbolOutline>>(StringComparer.Ordinal);
        foreach (var outline in projectOutlines)
        {
            CollectDeclaredTypes(outline.Symbols, outline, typeToFileMap);
        }

        if (typeToFileMap.Count == 0) return result;

        var candidateTokens = new HashSet<string>(StringComparer.Ordinal);

        if (!string.IsNullOrWhiteSpace(hydratedSourceText))
        {
            var matches = System.Text.RegularExpressions.Regex.Matches(hydratedSourceText, @"\b[A-Za-z_][A-Za-z0-9_]*\b");
            foreach (System.Text.RegularExpressions.Match m in matches)
            {
                if (m.Length > 2 && typeToFileMap.ContainsKey(m.Value))
                {
                    candidateTokens.Add(m.Value);
                }
            }
        }

        if (fullyHydratedFilePaths != null)
        {
            var roots = WorkspaceSymbolFormatter.NormalizeRoots(symbolMap.WorkspaceRoot, symbolMap.WorkspaceRoots);
            var hydratedPaths = new HashSet<string>(
                fullyHydratedFilePaths.Where(p => !string.IsNullOrWhiteSpace(p)).Select(p => WorkspaceSymbolFormatter.ToDisplayPath(p, roots)),
                StringComparer.OrdinalIgnoreCase);
            foreach (var outline in symbolMap.Outlines)
            {
                if (hydratedPaths.Contains(WorkspaceSymbolFormatter.ToDisplayPath(outline.FilePath, roots)))
                {
                    CollectSymbolTokens(outline.Symbols, typeToFileMap, candidateTokens);
                }
            }
        }

        foreach (var token in candidateTokens)
        {
            if (typeToFileMap.TryGetValue(token, out var matchingOutlines))
            {
                foreach (var match in matchingOutlines)
                {
                    result.Add(match);
                }
            }
        }

        return result;
    }

    private static void CollectDeclaredTypes(
        IReadOnlyList<OutlineSymbol>? symbols,
        FileSymbolOutline outline,
        Dictionary<string, List<FileSymbolOutline>> map)
    {
        if (symbols == null || symbols.Count == 0) return;
        foreach (var sym in symbols)
        {
            string kind = sym.Kind?.ToLowerInvariant() ?? string.Empty;
            if (kind is "class" or "interface" or "struct" or "enum" or "record")
            {
                string bareName = ExtractBareTypeName(sym.Name);
                if (!string.IsNullOrWhiteSpace(bareName))
                {
                    if (!map.TryGetValue(bareName, out var list))
                    {
                        list = new List<FileSymbolOutline>();
                        map[bareName] = list;
                    }
                    if (!list.Contains(outline)) list.Add(outline);
                }
            }
            if (sym.Children != null && sym.Children.Count > 0)
            {
                CollectDeclaredTypes(sym.Children, outline, map);
            }
        }
    }

    private static string ExtractBareTypeName(string? rawSymbolName)
    {
        if (string.IsNullOrWhiteSpace(rawSymbolName))
        {
            return string.Empty;
        }

        ReadOnlySpan<char> span = rawSymbolName.AsSpan().Trim();
        int stopIdx = span.IndexOfAny(":<( ");
        return (stopIdx >= 0 ? span[..stopIdx] : span).Trim().ToString();
    }

    private static void CollectSymbolTokens(
        IReadOnlyList<OutlineSymbol>? symbols,
        Dictionary<string, List<FileSymbolOutline>> typeMap,
        HashSet<string> tokens)
    {
        if (symbols == null || symbols.Count == 0) return;
        foreach (var sym in symbols)
        {
            if (!string.IsNullOrWhiteSpace(sym.Name))
            {
                var matches = System.Text.RegularExpressions.Regex.Matches(sym.Name, @"\b[A-Za-z_][A-Za-z0-9_]*\b");
                foreach (System.Text.RegularExpressions.Match m in matches)
                {
                    if (m.Length > 2 && typeMap.ContainsKey(m.Value))
                    {
                        tokens.Add(m.Value);
                    }
                }
            }
            if (sym.Children != null && sym.Children.Count > 0)
            {
                CollectSymbolTokens(sym.Children, typeMap, tokens);
            }
        }
    }

    /// <summary>
    /// Phase 0 discovery prune: drops symbol kinds with no retrieval value for file discovery —
    /// XAML named controls (implementation detail; style/template keys are kept) and surviving
    /// field declarations (consts/statics). Recursively preserves all other kinds.
    /// </summary>
    private static List<FileSymbolOutline> PruneDiscoveryOutlines(List<FileSymbolOutline> outlines)
    {
        var result = new List<FileSymbolOutline>(outlines.Count);
        foreach (var outline in outlines)
        {
            var prunedSymbols = PruneDiscoverySymbols(outline.Symbols);
            result.Add(new FileSymbolOutline(outline.FilePath, prunedSymbols));
        }
        return result;
    }

    private static IReadOnlyList<OutlineSymbol> PruneDiscoverySymbols(IReadOnlyList<OutlineSymbol>? symbols)
    {
        if (symbols == null || symbols.Count == 0) return Array.Empty<OutlineSymbol>();

        var result = new List<OutlineSymbol>(symbols.Count);
        foreach (var sym in symbols)
        {
            string kind = sym.Kind.ToLowerInvariant();
            if (kind is "control" or "field")
            {
                continue;
            }

            var prunedChildren = PruneDiscoverySymbols(sym.Children);
            result.Add(new OutlineSymbol(sym.Name, sym.Kind, sym.StartLine, sym.EndLine,
                prunedChildren.Count > 0 ? prunedChildren : null));
        }
        return result;
    }

    private static List<FileSymbolOutline> FilterOutlines(
        IReadOnlyList<FileSymbolOutline> outlines,
        IReadOnlyList<string>? customExcludes,
        IReadOnlyList<string>? scopeFolderPatterns,
        IReadOnlyList<string>? normalizedRoots)
    {
        var result = new List<FileSymbolOutline>(outlines.Count);
        // Read like the Hands read them when they put in-scope files first (ScopePatterns).
        var inScope = scopeFolderPatterns is { Count: > 0 } ? ScopePatterns.MatchAny(scopeFolderPatterns) : null;

        foreach (var o in outlines)
        {
            string displayPath = WorkspaceSymbolFormatter.ToDisplayPath(o.FilePath, normalizedRoots);
            if (customExcludes != null && ExclusionPatternMatcher.IsExcluded(displayPath, customExcludes))
            {
                continue;
            }

            if (inScope != null && !inScope(displayPath))
            {
                continue;
            }

            result.Add(o);
        }

        return result;
    }

    /// <summary>
    /// <see cref="FilterOutlines"/> for paths known without an outline: listed files, or (<paramref name="folder"/>)
    /// collapsed folders, asked as the folder path with a trailing '/'. A collapsed folder that holds a scope (scope
    /// "Assets/Images/Icons" in collapsed "Assets/Images/") is kept too: its line is where that scope's files are counted.
    /// </summary>
    internal static List<string> FilterPaths(
        IReadOnlyList<string>? paths,
        IReadOnlyList<string>? customExcludes,
        IReadOnlyList<string>? scopeFolderPatterns,
        IReadOnlyList<string>? normalizedRoots,
        bool folder)
    {
        var result = new List<string>();
        if (paths == null) return result;
        var patternMatches = scopeFolderPatterns is { Count: > 0 } ? ScopePatterns.MatchAny(scopeFolderPatterns) : null;
        var scopeBases = folder && scopeFolderPatterns is { Count: > 0 } ? scopeFolderPatterns.Select(ScopeBasePath).ToList() : null;
        Func<string, bool>? inScope = patternMatches == null
            ? null
            : display => patternMatches(display)
                         || (scopeBases != null && scopeBases.Any(b => b.StartsWith(display, StringComparison.OrdinalIgnoreCase)));
        foreach (string path in paths)
        {
            // A folder is asked with its trailing '/' ("Assets/Images/"); the workspace folder itself ("") is always kept:
            // its line counts files in every scope.
            string displayPath = WorkspaceSymbolFormatter.ToDisplayPath(folder ? path.TrimEnd('/', '\\') + "/" : path, normalizedRoots);
            if (folder && displayPath.Length == 0)
            {
                result.Add(path);
                continue;
            }
            if (customExcludes != null && ExclusionPatternMatcher.IsExcluded(displayPath, customExcludes)) continue;
            if (inScope != null && !inScope(displayPath)) continue;
            result.Add(path);
        }
        return result;
    }

    /// <summary>The collapsed folders <see cref="FilterPaths"/> keeps (asked as folders), in their order; one pass over all.</summary>
    internal static List<CollapsedFolderSummary> FilterCollapsedFolders(
        IReadOnlyList<CollapsedFolderSummary>? folders,
        IReadOnlyList<string>? customExcludes,
        IReadOnlyList<string>? scopeFolderPatterns,
        IReadOnlyList<string>? normalizedRoots)
    {
        if (folders is not { Count: > 0 }) return new List<CollapsedFolderSummary>();
        var kept = new HashSet<string>(
            FilterPaths(folders.Select(f => f.FolderPath).ToList(), customExcludes, scopeFolderPatterns, normalizedRoots, folder: true),
            StringComparer.Ordinal);
        return folders.Where(f => kept.Contains(f.FolderPath)).ToList();
    }

    /// <summary>
    /// The fixed folder part of a scope pattern, with a trailing '/': "Assets/Images/Icons/**" and "Assets/Images/Icons"
    /// are "Assets/Images/Icons/", "src/*/Views" is "src/".
    /// </summary>
    private static string ScopeBasePath(string pattern)
    {
        string p = pattern.Trim().Replace('\\', '/');
        while (p.StartsWith("./", StringComparison.Ordinal)) p = p[2..];
        int wildcard = p.IndexOfAny(new[] { '*', '?', '[', '{' });
        if (wildcard >= 0) p = p[..(p.LastIndexOf('/', Math.Max(0, wildcard - 1)) + 1)];
        p = p.TrimStart('/');
        return p.Length == 0 || p.EndsWith('/') ? p : p + "/";
    }

    /// <summary>Code or markup by the outline's file-kind table (<see cref="WorkspaceFileKinds"/>), not a listed file.</summary>
    public static bool HasSupportedCodeExtension(string filePath) => WorkspaceFileKinds.IsOutlinedByExtension(filePath);

    public static HashSet<string> ResolveOwningProjectRoots(
        IEnumerable<string> filePaths,
        string? workspaceRoot,
        IReadOnlyList<string>? workspaceRoots = null)
    {
        var roots = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var normalizedWorkspaceRoots = WorkspaceSymbolFormatter.NormalizeRoots(workspaceRoot, workspaceRoots);

        foreach (var path in filePaths)
        {
            if (string.IsNullOrWhiteSpace(path)) continue;
            if (!HasSupportedCodeExtension(path)) continue;
            string root = ResolveSingleProjectRoot(path, normalizedWorkspaceRoots);
            if (!string.IsNullOrEmpty(root))
            {
                roots.Add(root);
            }
        }

        return roots;
    }

    public static HashSet<string> ResolveOwningProjectRoots(IEnumerable<string> filePaths, string? workspaceRoot) =>
        ResolveOwningProjectRoots(filePaths, workspaceRoot, null);

    public static string ResolveSingleProjectRoot(string filePath, string? workspaceRoot) =>
        ResolveSingleProjectRoot(filePath, WorkspaceSymbolFormatter.NormalizeRoots(workspaceRoot, null));

    public static string ResolveSingleProjectRoot(string filePath, IReadOnlyList<string> normalizedWorkspaceRoots)
    {
        string? dir = Path.GetDirectoryName(filePath);
        if (string.IsNullOrEmpty(dir)) return string.Empty;

        string normalizedDir = dir.Replace('\\', '/').TrimEnd('/') + "/";
        if (ProjectRootCache.TryGetValue(normalizedDir, out var cached))
        {
            return cached;
        }

        string current = dir;
        string resolved = string.Empty;

        try
        {
            while (!string.IsNullOrEmpty(current))
            {
                string normCurrent = current.Replace('\\', '/').TrimEnd('/') + "/";

                if (Directory.Exists(current))
                {
                    foreach (var marker in ProjectMarkers)
                    {
                        if (marker.StartsWith("*."))
                        {
                            if (Directory.EnumerateFiles(current, marker).Any())
                            {
                                resolved = normCurrent;
                                break;
                            }
                        }
                        else
                        {
                            if (File.Exists(Path.Combine(current, marker)))
                            {
                                resolved = normCurrent;
                                break;
                            }
                        }
                    }

                    if (!string.IsNullOrEmpty(resolved))
                    {
                        break;
                    }
                }

                // Check if we hit any workspace root
                bool hitRoot = false;
                foreach (var wsRoot in normalizedWorkspaceRoots)
                {
                    if (string.Equals(normCurrent, wsRoot, StringComparison.OrdinalIgnoreCase))
                    {
                        hitRoot = true;
                        break;
                    }
                }

                if (hitRoot)
                {
                    resolved = FindTopLevelFolderUnderRoot(normalizedDir, normalizedWorkspaceRoots) ?? normCurrent;
                    break;
                }

                var parent = Directory.GetParent(current);
                if (parent == null || string.Equals(parent.FullName, current, StringComparison.OrdinalIgnoreCase))
                {
                    break;
                }
                current = parent.FullName;
            }
        }
        catch (Exception ex)
        {
            Serilog.Log.Debug(ex, "[PromptCache] Error resolving project root for '{FilePath}'.", filePath);
            resolved = normalizedDir;
        }

        if (string.IsNullOrEmpty(resolved))
        {
            resolved = normalizedDir;
        }

        ProjectRootCache[normalizedDir] = resolved;
        return resolved;
    }

    private static readonly HashSet<string> MonorepoContainerFolders = new(StringComparer.OrdinalIgnoreCase)
    {
        "src", "source", "packages", "apps", "libs", "modules", "projects", "services", "plugins"
    };

    private static string? FindTopLevelFolderUnderRoot(string normalizedDir, IReadOnlyList<string> normalizedWorkspaceRoots)
    {
        foreach (var wsRoot in normalizedWorkspaceRoots)
        {
            if (normalizedDir.StartsWith(wsRoot, StringComparison.OrdinalIgnoreCase) && normalizedDir.Length > wsRoot.Length)
            {
                string relative = normalizedDir.Substring(wsRoot.Length).TrimStart('/');
                var parts = relative.Split('/', StringSplitOptions.RemoveEmptyEntries);
                if (parts.Length > 0)
                {
                    if (parts.Length >= 2 && MonorepoContainerFolders.Contains(parts[0]))
                    {
                        return wsRoot + parts[0] + "/" + parts[1] + "/";
                    }
                    return wsRoot + parts[0] + "/";
                }
                return wsRoot + relative.TrimEnd('/') + "/";
            }
        }
        return null;
    }

    private static bool MatchesAnyRoot(string filePath, HashSet<string> normalizedRoots)
    {
        string posix = filePath.Replace('\\', '/');
        foreach (var root in normalizedRoots)
        {
            if (posix.StartsWith(root, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }
        return false;
    }
}
