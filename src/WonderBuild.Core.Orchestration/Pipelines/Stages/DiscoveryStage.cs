using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Threading;
using WonderBuild.Architecture;
using WonderBuild.Architecture.Runs;
using WonderBuild.Core.Configuration;
using WonderBuild.Core.Ipc;
using WonderBuild.Core.Models;
using WonderBuild.Core.Orchestration.Pipelines.Phases;
using WonderBuild.Core.Orchestration.PromptCache.Sources;
using WonderBuild.Core.Prompts;

namespace WonderBuild.Core.Orchestration.Pipelines.Stages;

/// <summary>
/// Phase 0: collects the workspace symbol map, asks the model which files the task needs, loads them with reference
/// excerpts, and composes the run context Phase 1 starts from.
/// </summary>
internal sealed class DiscoveryStage : IPipelineStage
{
    private readonly IEditorPeripheral? _peripheral;
    private readonly WorkspaceSymbolContextSource _astSource;
    private readonly WorkspaceDiscoveryPhase _discovery;
    private readonly DiscoveryContextComposer _composer;
    private readonly RunContextExpander _context;
    private readonly ModelProviderConfig _profile;
    private readonly TaskPromptSet _promptSet;

    public DiscoveryStage(
        IEditorPeripheral? peripheral,
        WorkspaceSymbolContextSource astSource,
        WorkspaceDiscoveryPhase discovery,
        WorkspaceHydrationPhase hydration,
        ReferenceExcerptPhase referenceExcerpts,
        RunContextExpander context,
        ModelProviderConfig profile,
        TaskPromptSet? promptSet = null)
    {
        _peripheral = peripheral;
        _astSource = astSource;
        _discovery = discovery;
        _composer = new DiscoveryContextComposer(astSource, hydration, referenceExcerpts);
        _context = context;
        _profile = profile;
        _promptSet = promptSet ?? TaskPromptSet.Task;
    }

    public async IAsyncEnumerable<PromptExecutionProgress> RunAsync(PipelineRun run, [EnumeratorCancellation] CancellationToken ct)
    {
        var stopwatch = Stopwatch.StartNew();
        string context = run.RawBaseContext;

        if (_peripheral is { IsConnected: true })
        {
            run.SymbolMap = await WorkspaceSymbolMapCollector.CollectAsync(_peripheral, _astSource, ct, run.PrecomputedSymbolMap, run.ScopePatterns);
            if (WorkspaceOutlineLimits.CutNotice(run.SymbolMap, WorkspaceSymbolMapCollector.MaxOutlineFiles, run.ScopePatterns) is { } cut)
            {
                yield return PipelineLog.Log("PHASE 0 WARNING", cut);
            }
        }

        // Pinned Arch nodes are resolved here, against the map this run collected, so anchors are checked against the
        // live workspace; Planning reads the result. Hard gate: ignored when EnableArchitectureDag is off.
        run.ArchScope = run.Settings.EnableArchitectureDag ? ArchRunScopeBuilder.Resolve(run.ArchSelection, run.SymbolMap) : null;

        if (run.SymbolMap is null)
        {
            yield return new PromptExecutionProgress(string.Empty, HydrationFiles: Array.Empty<string>());
        }
        else if (WorkspaceSymbolMapCollector.IsEmptyWorkspace(run.SymbolMap))
        {
            yield return new PromptExecutionProgress(
                string.Empty, HydrationFiles: Array.Empty<string>(), LogMessage: WorkspaceSymbolMapCollector.EmptyWorkspaceLog);
        }
        else
        {
            var archScope = run.ArchScope;

            var documents = KnowledgeDocuments.In(run.Ledger.L1_WorkspaceKnowledge, RunContextExpander.WorkspaceRoots(run.SymbolMap));
            List<string> loadPaths;
            IReadOnlyList<string> usageSymbols = Array.Empty<string>();
            IReadOnlyList<string>? outlineOnlyPaths = null;
            var promptNamed = PromptNamedSymbols.Find(run.UserPrompt, run.SymbolMap);
            ReferenceExcerptPhase.EarlyLookup? earlyUsages = null;

            if (archScope != null && archScope.WasDowngradedFromStrict)
            {
                yield return PipelineLog.Log("ARCH SCOPE", $"{ArchRunScope.OnlyTheseFallbackPrefix} {archScope.StrictNodeDowngradeReason}");
            }

            if (archScope is { TrimmedFileCount: > 0, EffectiveMode: ArchNodeScopeMode.StrictNode })
            {
                yield return PipelineLog.Log("ARCH SCOPE",
                    $"Only these: {archScope.SeededFilePaths.Count + archScope.TrimmedFileCount} pinned files; {archScope.SeededFilePaths.Count} read in full, {archScope.TrimmedFileCount} as outlines only (pin and step order).");
            }

            if (archScope != null && archScope.EffectiveMode == ArchNodeScopeMode.StrictNode)
            {
                // Strict Node: skip Phase 0 LLM discovery; load the anchored files in full and show the 1-hop contracts as
                // outlines only (R0's targeted outline; T0/L0/L1 are untouched).
                loadPaths = DiscoveryContextComposer.ResolveLoadPaths(archScope.SeededFilePaths, run.SymbolMap);
                outlineOnlyPaths = RunContextExpander.StrictContractOutlinePaths(archScope, run.SymbolMap)
                    .Where(path => !loadPaths.Contains(path, StringComparer.OrdinalIgnoreCase))
                    .ToList();
                if (archScope.TrimmedContractOutlineCount > 0)
                {
                    yield return PipelineLog.Log("ARCH SCOPE",
                        $"Pinned nodes have {archScope.SafeContractOutlinePaths.Count + archScope.TrimmedContractOutlineCount} 1-hop contract file(s); outlining the first {archScope.SafeContractOutlinePaths.Count}.");
                }

                yield return PipelineLog.Log("ARCH SCOPE",
                    $"Strict Node: hydrating {loadPaths.Count} anchored file(s) with {outlineOnlyPaths.Count} 1-hop contract outline(s); Phase 0 discovery skipped.");
            }
            else
            {
                // Phase 0 is one awaited call: its log lines and token counts are passed on while it runs, so a long
                // call on a large outline is not silent.
                var live = System.Threading.Channels.Channel.CreateUnbounded<PromptExecutionProgress>();
                string leanOutline = await _composer.LeanOutlineAsync(run.PrecomputedPhase0Ast, run.ScopePatterns, ct);
                // The usages of what the prompt names are looked up while the model picks files: the task needs them right
                // after, and the lookup alone may take seconds.
                earlyUsages = _composer.StartUsageLookUp(promptNamed, ct);
                var discovering = _discovery.RequestFilesAsync(
                    run.Ledger,
                    run.UserPrompt,
                    run.AttachmentsFor(AttachmentPhases.Discovery),
                    leanOutline,
                    _profile,
                    run.ReasoningEffort,
                    run.InitialRunSegment.H0_ConversationJournal,
                    run.Settings.AgentProfiles,
                    ct,
                    scopeExtraPromptIds: _promptSet.DiscoveryExtraIds,
                    architecturalScope: archScope?.ArchitecturalScopeText,
                    workspaceRoot: run.SymbolMap.WorkspaceRoot,
                    onProgress: item => live.Writer.TryWrite(item));
                // Completed whether the call returned, threw or was cancelled: the await below then reports which.
                // A failure is read here too, so it is never left unobserved when the stream is abandoned (a stopped run).
                _ = discovering.ContinueWith(done => { _ = done.Exception; live.Writer.TryComplete(); }, System.Threading.Tasks.TaskScheduler.Default);
                await foreach (var item in live.Reader.ReadAllAsync(CancellationToken.None).ConfigureAwait(false))
                {
                    yield return item;
                }

                var discovery = await discovering;

                if (discovery.CacheLog != null)
                {
                    yield return PipelineLog.Log("P0 CACHE", discovery.CacheLog);
                }

                if (!discovery.Succeeded)
                {
                    yield return new PromptExecutionProgress(string.Empty, Usage: discovery.Usage, StructuredPayload: discovery.Composition, LogMessage: discovery.LogMessage);
                    throw new InvalidOperationException($"Phase 0 Workspace Discovery failed: {discovery.FailureReason}. Pipeline execution halted to prevent incomplete context.");
                }

                // A knowledge file is in the prompt already; one the task edits is loaded with the change's other targets.
                loadPaths = DiscoveryContextComposer.ResolveLoadPaths(discovery.FilesToLoad, run.SymbolMap)
                    .Where(p => !documents.IsAlwaysSent(p)).ToList();
                usageSymbols = discovery.UsageSymbols;
                // Seeded adds nothing here: the pins narrowed Phase 0's folder scope and named their files in its scope
                // text, so Phase 0's pick is the run's (a pin works as a scope, not as a list of files to read).

                yield return new PromptExecutionProgress(
                    string.Empty,
                    Usage: discovery.Usage,
                    StructuredPayload: discovery.Composition,
                    LogMessage: discovery.LogMessage);
                if (DiscoveryContextComposer.NotInWorkspaceLog(discovery.FilesToLoad, run.SymbolMap) is { } absent)
                {
                    yield return new PromptExecutionProgress(string.Empty, LogMessage: absent);
                }
            }

            // The types and members the prompt names, after the model's own symbols (the excerpt cap drops them first): a
            // change to a named type broke callers the model never asked about.
            var withPromptNamed = ReferenceExcerptPhase.Symbols(usageSymbols.Concat(promptNamed));
            var added = withPromptNamed.Except(usageSymbols, StringComparer.Ordinal).ToList();
            if (added.Count > 0)
            {
                yield return PipelineLog.Log("USAGE EXCERPTS", $"Also looking up the usages of what the prompt names: {string.Join(", ", added)}");
            }
            usageSymbols = withPromptNamed;

            var loaded = await _composer.LoadAsync(
                run.SymbolMap, loadPaths, usageSymbols, run.InitialRunSegment, run.ScopePatterns, run.Settings.LimitFileInventoryToScope, ct,
                outlineOnlyPaths, earlyUsages: earlyUsages, documents: documents);
            ct.ThrowIfCancellationRequested();

            // INVARIANT: usages the task asked for are required, not an enrichment: planned without them, a rename or
            // delete left its callers and tests behind. When the editor could not look them up the user decides.
            while (loaded.UsageGap is { } gap && run.ResolveUsageGap != null)
            {
                yield return PipelineLog.Log("USAGE EXCERPTS", $"The usages of {string.Join(", ", gap.Symbols)} are needed, but {gap.Reason}. Asking what to do.");
                var choice = await run.ResolveUsageGap(gap, ct);
                ct.ThrowIfCancellationRequested();
                if (choice == UsageGapChoice.Cancel)
                {
                    run.Stopped = true;
                    yield return new PromptExecutionProgress(
                        string.Empty,
                        StatusMessage: $"{PromptExecutionEngine.CancelledBeforeStartPrefix} the usages this task needs could not be looked up ({gap.Reason}).",
                        LogMessage: $"[{DateTime.Now:HH:mm:ss.fff}] [WARN] Task cancelled by user: the usages of {string.Join(", ", gap.Symbols)} could not be looked up ({gap.Reason}).");
                    yield break;
                }

                if (choice == UsageGapChoice.ContinueWithout)
                {
                    yield return PipelineLog.Log("USAGE EXCERPTS", "Going on without the missing usages, as the user chose.");
                    break;
                }

                loaded = await _composer.LoadAsync(
                    run.SymbolMap, loadPaths, usageSymbols, run.InitialRunSegment, run.ScopePatterns, run.Settings.LimitFileInventoryToScope, ct,
                    outlineOnlyPaths, documents: documents);
                ct.ThrowIfCancellationRequested();
            }

            run.MissingUsages = loaded.UsageGap?.Reason;
            // Only a lookup that succeeded counts, with every usage it returned: the planned-caller check after the plan
            // evaluates them again, and asks again for a symbol whose lookup failed.
            if (loaded.UsageLookup is { } lookup) run.RecordUsageLookup(lookup);
            if (loaded.ExcerptsLog != null)
            {
                yield return new PromptExecutionProgress(string.Empty, LogMessage: loaded.ExcerptsLog);
            }

            run.HydratedContent = loaded.HydratedContent;
            if (loaded.UnreadFiles != null) run.UnreadFiles.AddRange(loaded.UnreadFiles);
            if (documents.LoadedLog(loaded.LoadedFiles) is { } documentsLog)
            {
                yield return new PromptExecutionProgress(string.Empty, LogMessage: documentsLog);
            }
            run.CutDocuments.UnionWith(loaded.LoadedFiles.Where(f => documents.IsCut(f.FilePath, f.Content)).Select(f => f.FilePath));
            run.FileTexts.RecordAll(loaded.LoadedFiles);
            run.HydratedFiles.AddRange(loaded.LoadedFiles.Select(file => file.FilePath).Distinct(StringComparer.OrdinalIgnoreCase));
            yield return RunContextExpander.HydrationReport(run);
            context = loaded.Context;
        }

        run.RunSegment = run.InitialRunSegment with { R0_BaseContext = context };
        _context.Store(run);
        run.Phase0Duration = stopwatch.Elapsed;

        if (await LargeContextCheck.StopAsync(run.ConfirmLargeContext, run.Ledger, run.RunSegment, run.UserPrompt, ct) is { } stopped)
        {
            run.Stopped = true;
            yield return stopped;
        }
    }
}
