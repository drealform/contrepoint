using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using WonderBuild.Architecture;
using WonderBuild.Architecture.Runs;
using WonderBuild.Contracts.Workspace;
using WonderBuild.Core.Ipc;
using WonderBuild.Core.Llm.PromptCache;
using WonderBuild.Core.Orchestration.Pipelines.Phases;
using WonderBuild.Core.Orchestration.PromptCache.Sources;

namespace WonderBuild.Core.Orchestration.Pipelines.Stages;

/// <summary>
/// Loads more files into a run: reads them through the editor, rebuilds the targeted outline around everything loaded,
/// recomposes the run context and stores it. Both rebounds (Phase 1 and Phase 2) and Phase 2's target-file guarantee
/// go through here.
/// </summary>
internal sealed class RunContextExpander
{
    private readonly IEditorPeripheral? _peripheral;
    private readonly WorkspaceHydrationPhase _hydration;
    private readonly WorkspaceSymbolContextSource _astSource;
    private readonly PromptCacheLedger? _promptLedger;

    public RunContextExpander(IEditorPeripheral? peripheral, WorkspaceHydrationPhase hydration, WorkspaceSymbolContextSource astSource, PromptCacheLedger? promptLedger)
    {
        _peripheral = peripheral;
        _hydration = hydration;
        _astSource = astSource;
        _promptLedger = promptLedger;
    }

    public bool IsConnected => _peripheral is { IsConnected: true };

    /// <summary>Stores the run's current context for later phases and follow-ups.</summary>
    // The cache parts belong to this run's calls only: follow-ups that read the stored context get it as one block.
    public void Store(PipelineRun run) => _promptLedger?.StoreActiveRunContext(
        run.Ledger, run.RunSegment.CacheParts == null ? run.RunSegment : run.RunSegment with { CacheParts = null });

    /// <summary>
    /// Loads the files not yet in the run. Returns false when there was nothing new to load. Unknown or unreadable files
    /// stop the pipeline. <paramref name="whole"/> (files a change edits) loads a document whole, also one the run holds
    /// only the start of.
    /// </summary>
    public async Task<bool> ExpandAsync(PipelineRun run, IReadOnlyList<string> files, CancellationToken ct, bool whole = false)
    {
        if (files.Count == 0 || !IsConnected) return false;

        var resolution = MissingFileResolutionService.ResolveMatchingPaths(files, run.SymbolMap);
        if (!resolution.AllResolved)
        {
            throw new InvalidOperationException(
                $"[Pipeline Fail-Fast] Requested {resolution.UnmatchedQueries.Count} missing file(s) that could not be resolved in workspace: [{string.Join(", ", resolution.UnmatchedQueries)}]. Pipeline halted to prevent hallucination.");
        }

        var roots = WorkspaceRoots(run.SymbolMap);
        var documents = whole ? KnowledgeDocuments.None : KnowledgeDocuments.In(run.Ledger.L1_WorkspaceKnowledge, roots);
        var newPaths = resolution.ResolvedPaths
            .Where(p => !run.HydratedFiles.Contains(p, StringComparer.OrdinalIgnoreCase) || (whole && run.CutDocuments.Contains(p)))
            .ToList();
        if (newPaths.Count == 0) return false;

        var read = await _hydration.ReadFilesAsync(newPaths, roots, ct, documents: documents).ConfigureAwait(false);
        ct.ThrowIfCancellationRequested();
        string loaded = read.Context;
        if (read.Files.Count == 0)
        {
            throw new InvalidOperationException(
                $"[Pipeline Fail-Fast] Failed to read resolved file(s) from workspace peripheral: [{string.Join(", ", newPaths)}]. Pipeline halted.");
        }

        run.UnreadFiles.AddRange(read.UnreadFiles);
        run.FileTexts.RecordAll(read.Files);
        run.CutDocuments.ExceptWith(read.Files.Select(file => file.FilePath));
        run.CutDocuments.UnionWith(read.Files.Where(file => documents.IsCut(file.FilePath, file.Content)).Select(file => file.FilePath));
        run.HydratedFiles.AddRange(read.Files.Select(file => file.FilePath)
            .Except(run.HydratedFiles, StringComparer.OrdinalIgnoreCase).ToList());
        run.HydratedContent = string.IsNullOrWhiteSpace(run.HydratedContent) ? loaded : $"{run.HydratedContent}\n\n{loaded}";

        if (run.RunSegment.CacheParts is { } parts)
        {
            // Cache B: the new files go after what was sent before, which stays byte-identical for the prompt cache. The
            // outline is not rebuilt, so it still lists the files now also present as source: a superset, never less.
            run.RunSegment = run.RunSegment with
            {
                R0_BaseContext = $"{run.RunSegment.R0_BaseContext}\n\n{loaded}",
                R1_ReboundContext = null,
                CacheParts = parts.Append(loaded).ToList(),
            };
            Store(run);
            return true;
        }

        var candidates = new HashSet<string>(run.HydratedFiles, StringComparer.OrdinalIgnoreCase);
        string outline = _astSource.FormatPhase1TargetedExtendedAst(
            run.SymbolMap,
            candidates,
            fullyHydratedFilePaths: run.HydratedFiles,
            hydratedSourceText: run.HydratedContent,
            scopeFolderPatterns: run.ScopePatterns,
            limitInventoryToScope: run.Settings.LimitFileInventoryToScope,
            requiredOutlineFilePaths: StrictContractOutlinePaths(run.ArchScope, run.SymbolMap));

        run.RunSegment = run.RunSegment with { R0_BaseContext = ComposeContext(outline, run.RawBaseContext, run.HydratedContent), R1_ReboundContext = null };
        Store(run);
        return true;
    }

    /// <summary>The run context Phase 1 and 2 see: targeted outline, then the editor context, then the loaded files.</summary>
    internal static string ComposeContext(string? targetedOutline, string? editorContext, string? loadedFiles)
    {
        var parts = new List<string>(3);
        if (!string.IsNullOrWhiteSpace(targetedOutline)) parts.Add(targetedOutline);
        if (!string.IsNullOrWhiteSpace(editorContext)) parts.Add(editorContext);
        if (!string.IsNullOrWhiteSpace(loadedFiles)) parts.Add(loadedFiles);
        return string.Join("\n\n", parts);
    }

    /// <summary>
    /// The extended outline of the loaded files and their dependencies, leaving out what is already present as full
    /// source (Phase 0's composition). <paramref name="outlineOnlyPaths"/> are always outlined, never loaded (Strict
    /// Node's 1-hop contracts).
    /// </summary>
    internal static string TargetedOutline(
        WorkspaceSymbolContextSource astSource,
        WorkspaceSymbolMapPayload? symbolMap,
        IReadOnlyList<string> loadPaths,
        string loadedSource,
        IReadOnlyList<string>? scopePatterns,
        bool limitInventoryToScope,
        IReadOnlyList<string>? outlineOnlyPaths = null,
        IReadOnlyList<string>? unreadPaths = null)
    {
        var candidates = new HashSet<string>(loadPaths, StringComparer.OrdinalIgnoreCase);
        return astSource.FormatPhase1TargetedExtendedAst(
            symbolMap,
            candidates,
            // A file that could not be read keeps its outline: it is all the model has of it.
            fullyHydratedFilePaths: unreadPaths is { Count: > 0 } ? loadPaths.Except(unreadPaths, StringComparer.OrdinalIgnoreCase).ToList() : loadPaths,
            hydratedSourceText: loadedSource,
            scopeFolderPatterns: scopePatterns,
            limitInventoryToScope: limitInventoryToScope,
            requiredOutlineFilePaths: outlineOnlyPaths);
    }

    /// <summary>
    /// Strict Node's 1-hop contract files by the symbol map's paths, to be shown as outlines only; empty in any other
    /// mode (Seeded lets Phase 0 pick its files).
    /// </summary>
    internal static IReadOnlyList<string> StrictContractOutlinePaths(ArchRunScope? scope, WorkspaceSymbolMapPayload? symbolMap) =>
        scope is { EffectiveMode: ArchNodeScopeMode.StrictNode } && symbolMap != null && scope.SafeContractOutlinePaths.Count > 0
            ? MissingFileResolutionService.ResolveMatchingPaths(scope.SafeContractOutlinePaths, symbolMap).ResolvedPaths.ToList()
            : Array.Empty<string>();

    /// <summary>
    /// The run's loaded files so far (Phase 0's and every addition): the full list, replacing the one reported before.
    /// Files newly loaded from outside the run's folder scope are named in its log line once: reading them is allowed
    /// (they are read-only context, so the model need not guess their contracts), but the user sees it happened. So are
    /// files the editor could not read.
    /// </summary>
    internal static PromptExecutionProgress HydrationReport(PipelineRun run)
    {
        var lines = new List<string>(2);
        var outside = OutOfScopeReads(run);
        if (outside.Count > 0)
        {
            lines.Add(PipelineLog.Line("SCOPE", $"Read {outside.Count} file(s) outside the scope as read-only context: {string.Join(", ", outside.Take(8))}{(outside.Count > 8 ? ", …" : string.Empty)}"));
        }

        if (run.UnreadFiles.Count > 0)
        {
            lines.Add(UnreadLog(run.UnreadFiles));
            run.UnreadFiles.Clear();
        }
        return new(string.Empty, HydrationFiles: run.HydratedFiles.ToList(), LogMessage: lines.Count == 0 ? null : string.Join(Environment.NewLine, lines));
    }

    internal static string UnreadLog(IReadOnlyList<string> unread) =>
        PipelineLog.Line("WARN", $"{unread.Count} file(s) could not be read, so the model works without their code: {string.Join(", ", unread)}");

    /// <summary>
    /// Loaded files outside the run's folder scope not logged before (marks them logged). The folders of pinned
    /// subsystems count as in scope, as for the staging marks (a pin is a folder scope).
    /// </summary>
    private static List<string> OutOfScopeReads(PipelineRun run)
    {
        var outside = new List<string>();
        if (run.ScopePatterns is not { Count: > 0 } scopePatterns) return outside;

        var patterns = scopePatterns
            .Concat(ArchRunScopeBuilder.PinnedFolderPatterns(run.ArchSelection))
            .Where(p => !string.IsNullOrWhiteSpace(p))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();
        if (patterns.Count == 0) return outside;
        var inScope = ScopePatterns.MatchAny(patterns);
        var roots = WorkspaceSymbolFormatter.NormalizeRoots(run.SymbolMap?.WorkspaceRoot, run.SymbolMap?.WorkspaceRoots);
        foreach (var file in run.HydratedFiles)
        {
            string display = WorkspaceSymbolFormatter.ToDisplayPath(file, roots);
            if (inScope(display) || !run.LoggedOutOfScopeReads.Add(display)) continue;
            outside.Add(display);
        }
        return outside;
    }

    internal static IReadOnlyList<string>? WorkspaceRoots(WorkspaceSymbolMapPayload? symbolMap)
    {
        if (symbolMap?.WorkspaceRoots is { Count: > 0 } roots) return roots;
        if (!string.IsNullOrWhiteSpace(symbolMap?.WorkspaceRoot)) return new[] { symbolMap.WorkspaceRoot };
        return null;
    }
}
