using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using WonderBuild.Core.Ipc;
using WonderBuild.Core.Llm.PromptCache;
using WonderBuild.Core.Orchestration.Pipelines.Phases;
using WonderBuild.Core.Orchestration.PromptCache.Sources;

namespace WonderBuild.Core.Orchestration.Pipelines.Stages;

/// <summary>
/// What discovery loaded: the composed run context (targeted outline, editor context, then the files and usage
/// excerpts), the loaded source with the excerpts, the excerpts' log line (null when there is nothing to report),
/// each loaded file's text, and the usages the editor could not look up (null: none missing).
/// </summary>
internal sealed record DiscoveredContext(
    string Context, string HydratedContent, string? ExcerptsLog, IReadOnlyList<(string FilePath, string Content)> LoadedFiles,
    ReferenceExcerptPhase.UsageLookup? UsageLookup = null, UsageGap? UsageGap = null);

/// <summary>
/// Phase 0's work around the discovery call, shared by <see cref="DiscoveryStage"/> and
/// <see cref="QuestionContextDiscovery"/>: the outline discovery picks from, the requested files resolved against the
/// symbol map, and the context composed from them. Stores nothing: storing the run context is the caller's choice.
/// </summary>
internal sealed class DiscoveryContextComposer
{
    private readonly WorkspaceSymbolContextSource _astSource;
    private readonly WorkspaceHydrationPhase _hydration;
    private readonly ReferenceExcerptPhase _referenceExcerpts;

    public DiscoveryContextComposer(WorkspaceSymbolContextSource astSource, WorkspaceHydrationPhase hydration, ReferenceExcerptPhase referenceExcerpts)
    {
        _astSource = astSource ?? throw new ArgumentNullException(nameof(astSource));
        _hydration = hydration ?? throw new ArgumentNullException(nameof(hydration));
        _referenceExcerpts = referenceExcerpts ?? throw new ArgumentNullException(nameof(referenceExcerpts));
    }

    /// <summary>The lean outline discovery picks from: <paramref name="precomputed"/> (the large-outline check's), else computed now.</summary>
    public async Task<string> LeanOutlineAsync(string? precomputed, IReadOnlyList<string>? scopePatterns, CancellationToken ct)
    {
        if (!string.IsNullOrWhiteSpace(precomputed)) return precomputed;

        var (outline, _, _) = await _astSource.GetPhase0LeanAstAsync(scopePatterns, maxFiles: WorkspaceSymbolMapCollector.MaxOutlineFiles, ct: ct);
        return outline;
    }

    /// <summary>The requested files the workspace holds, by the symbol map's paths.</summary>
    public static List<string> ResolveLoadPaths(IReadOnlyList<string> requested, WorkspaceSymbolMapPayload symbolMap) =>
        MissingFileResolutionService.ResolveMatchingPaths(requested, symbolMap).ResolvedPaths.ToList();

    /// <summary>
    /// Reads <paramref name="loadPaths"/>, fetches the usage excerpts of <paramref name="usageSymbols"/> and composes them
    /// with the targeted outline and <paramref name="baseSegment"/>'s editor context. <paramref name="outlineOnlyPaths"/>
    /// (Strict Node's 1-hop contracts) appear in the targeted outline only; their text is never read.
    /// <paramref name="outline"/>, when given, is used instead of the targeted outline (a plan keeps the lean outline of
    /// the whole workspace next to the files it read).
    /// </summary>
    public async Task<DiscoveredContext> LoadAsync(
        WorkspaceSymbolMapPayload symbolMap,
        IReadOnlyList<string> loadPaths,
        IReadOnlyList<string> usageSymbols,
        RunSegment baseSegment,
        IReadOnlyList<string>? scopePatterns,
        bool limitInventoryToScope,
        CancellationToken ct,
        IReadOnlyList<string>? outlineOnlyPaths = null,
        string? outline = null)
    {
        var roots = RunContextExpander.WorkspaceRoots(symbolMap);
        var files = loadPaths.Count > 0
            ? await _hydration.ReadFilesAsync(loadPaths, roots, ct)
            : HydratedFiles.Empty;
        string loaded = files.Context;

        var excerpts = await _referenceExcerpts.FetchAsync(usageSymbols, loadPaths, scopePatterns, roots, ct);
        string hydrated = string.IsNullOrEmpty(excerpts.Context)
            ? loaded
            : string.Join(Environment.NewLine + Environment.NewLine, loaded, excerpts.Context);

        outline ??= RunContextExpander.TargetedOutline(
            _astSource, symbolMap, loadPaths, loaded, scopePatterns, limitInventoryToScope, outlineOnlyPaths);
        return new DiscoveredContext(
            RunContextExpander.ComposeContext(outline, baseSegment.R0_BaseContext, hydrated), hydrated, excerpts.LogMessage, files.Files, excerpts.Lookup, excerpts.Gap);
    }
}
