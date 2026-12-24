using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using WonderBuild.Core.Ipc;
using WonderBuild.Core.Llm.PromptCache;
using WonderBuild.Core.Orchestration.Pipelines;
using WonderBuild.Core.Orchestration.Pipelines.Phases;
using WonderBuild.Core.Orchestration.Pipelines.Stages;
using WonderBuild.Core.Orchestration.PromptCache.Sources;

namespace WonderBuild.Core.Orchestration;

/// <summary>
/// The context of an Ask on the selected task's context: <see cref="RunSegment"/> on success, else <see cref="Error"/>
/// (a status that fails the run). <see cref="Files"/> are the files read; <see cref="Warning"/> names the ones left out.
/// </summary>
internal sealed record SelectedTaskContext(RunSegment? RunSegment, IReadOnlyList<string> Files, string? Error = null, string? Warning = null)
{
    public static SelectedTaskContext Failed(string error) => new(null, Array.Empty<string>(), error);
}

/// <summary>
/// Builds an Ask's context from the files the selected task read, as they are on disk now: the targeted outline, the
/// editor context and the files, composed the way Phase 0 composes a run's context (docs/ask-context-modes.md).
/// </summary>
internal sealed class SelectedTaskContextBuilder
{
    public const string NoEditorError = "Error: Selected task context needs the editor connected.";
    public const string NoFilesError = "Error: The selected task read no files; choose AST outline.";
    public const string NoneLeftError = "Error: None of the files the selected task read exist any more; choose AST outline.";
    public const string UnreadableError = "Error: The files the selected task read could not be read through the editor.";

    private readonly IEditorPeripheral? _peripheral;
    private readonly WorkspaceSymbolContextSource _astSource;

    public SelectedTaskContextBuilder(IEditorPeripheral? peripheral, WorkspaceSymbolContextSource astSource)
    {
        _peripheral = peripheral;
        _astSource = astSource ?? throw new ArgumentNullException(nameof(astSource));
    }

    public async Task<SelectedTaskContext> BuildAsync(
        RunSegment runSegment,
        IReadOnlyList<string> files,
        IReadOnlyList<string>? scopePatterns,
        bool limitInventoryToScope,
        CancellationToken ct,
        WorkspaceSymbolMapPayload? precomputedSymbolMap = null,
        string? knowledge = null)
    {
        ArgumentNullException.ThrowIfNull(runSegment);
        ArgumentNullException.ThrowIfNull(files);
        if (_peripheral is not { IsConnected: true }) return SelectedTaskContext.Failed(NoEditorError);
        if (files.Count == 0) return SelectedTaskContext.Failed(NoFilesError);

        var symbolMap = await WorkspaceSymbolMapCollector.CollectAsync(_peripheral, _astSource, ct, precomputedSymbolMap);
        var (resolved, gone) = MatchExactly(files, symbolMap);
        if (resolved.Count == 0) return SelectedTaskContext.Failed(NoneLeftError);

        var roots = RunContextExpander.WorkspaceRoots(symbolMap);
        string loaded = await new WorkspaceHydrationPhase(_peripheral)
            .HydrateFilesAsync(resolved, roots, ct, KnowledgeDocuments.In(knowledge, roots));
        if (string.IsNullOrWhiteSpace(loaded))
        {
            return SelectedTaskContext.Failed(UnreadableError);
        }

        string outline = RunContextExpander.TargetedOutline(
            _astSource, symbolMap, resolved, loaded, scopePatterns, limitInventoryToScope);
        var context = runSegment with { R0_BaseContext = RunContextExpander.ComposeContext(outline, runSegment.R0_BaseContext, loaded) };
        return new SelectedTaskContext(context, resolved, Warning: LeftOutWarning(gone));
    }

    /// <summary>
    /// The files still present, and the rest: by path in the symbol map (<see cref="WorkspaceHydrationPhase.IsSameFile"/>),
    /// else on disk at that exact path inside a workspace root (files the outline does not list, such as XAML or JSON).
    /// INVARIANT: no fuzzy matching; the files are the run's own resolved paths, so a near name is another file.
    /// </summary>
    private static (List<string> Resolved, List<string> Gone) MatchExactly(IReadOnlyList<string> files, WorkspaceSymbolMapPayload symbolMap)
    {
        var resolved = new List<string>(files.Count);
        var gone = new List<string>();
        foreach (var file in files.Where(f => !string.IsNullOrWhiteSpace(f)))
        {
            string? match = symbolMap.Outlines.FirstOrDefault(o => WorkspaceHydrationPhase.IsSameFile(o.FilePath, file))?.FilePath
                            ?? MissingFileResolutionService.TryResolveOnDisk(file, symbolMap);
            if (match == null) gone.Add(file);
            else if (!resolved.Contains(match, StringComparer.OrdinalIgnoreCase)) resolved.Add(match);
        }
        return (resolved, gone);
    }

    private static string? LeftOutWarning(IReadOnlyList<string> unmatched) =>
        unmatched.Count == 0
            ? null
            : $"[{DateTime.Now:HH:mm:ss.fff}] [WARN] Selected task context: {unmatched.Count} file(s) the task read are gone and were left out: {string.Join(", ", unmatched)}";
}
