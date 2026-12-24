using System;
using WonderBuild.Core.Llm;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Threading;
using WonderBuild.Core.Configuration;
using WonderBuild.Core.Llm.PromptCache;
using WonderBuild.Core.Models;
using WonderBuild.Core.Orchestration.Pipelines.Phases;
using WonderBuild.Core.Orchestration.Schemas;
using WonderBuild.Core.Prompts;

namespace WonderBuild.Core.Orchestration.Pipelines.Stages;

/// <summary>
/// Phase 2: generates the code for every planned change. The files the changes edit (and examples for new files) are
/// loaded first; files the generator says it is missing are loaded afterwards and only those changes are generated again.
/// </summary>
internal sealed class SynthesisStage : IPipelineStage
{
    private readonly MutationSynthesisPhase _synthesis;
    private readonly RunContextExpander _context;
    private readonly LlmServiceFactory _llmFactory;
    private readonly ModelProviderConfig _profile;
    private readonly ReferenceExcerptPhase? _excerpts;
    private readonly IPromptCatalog? _prompts;

    /// <param name="excerpts">Looks up the usages of the symbols the plan replaces; without it (or <paramref name="prompts"/>) no caller check runs.</param>
    public SynthesisStage(
        MutationSynthesisPhase synthesis,
        RunContextExpander context,
        LlmServiceFactory llmFactory,
        ModelProviderConfig profile,
        ReferenceExcerptPhase? excerpts = null,
        IPromptCatalog? prompts = null)
    {
        _synthesis = synthesis;
        _context = context;
        _llmFactory = llmFactory;
        _profile = profile;
        _excerpts = excerpts;
        _prompts = prompts;
    }

    public async IAsyncEnumerable<PromptExecutionProgress> RunAsync(PipelineRun run, [EnumeratorCancellation] CancellationToken ct)
    {
        var stopwatch = System.Diagnostics.Stopwatch.StartNew();
        var plan = run.Phase1 ?? throw new InvalidOperationException("Phase 2 needs a plan.");
        var deletions = plan.AllTargets.Where(t => t.Action.NeedsNoCode()).ToList();
        var targets = plan.AllTargets.Where(t => !t.Action.NeedsNoCode()).ToList();
        var outcome = new SynthesisOutcome(ResolveSynthesisModel(run, plan), run.RunSegment, stopwatch);
        run.Synthesis = outcome;
        foreach (var deletion in deletions) outcome.Code[deletion.Id] = string.Empty;

        // A task of symbol/file deletions only has no code to generate: no files are loaded and no model is called
        if (targets.Count == 0)
        {
            outcome.Duration.Stop();
            run.Total.Stop();
            yield return deletions.Count == 0
                ? Status(outcome, "Phase 2: Skipped, the plan has no changes.", "PHASE 2 SKIPPED",
                    "The plan has no changes; no code synthesis needed.")
                : Status(outcome, $"Phase 2: Skipped, the {deletions.Count} deletions need no code.", "PHASE 2 SKIPPED",
                    $"All {deletions.Count} mutations are symbol/file deletions; no code synthesis needed.");
            yield break;
        }

        var examples = NewFileExampleSelector.Select(
            targets.Where(t => t.Action == MutationAction.CreateFile).Select(t => t.FilePath), run.SymbolMap, run.HydratedFiles);

        // Decided before the files load: with parts of its own, the loader appends files instead of rebuilding the outline.
        var cache = DecideRunContextCache(run, plan, outcome.SynthesisModel);
        if (cache.Mode == RunContextCacheMode.Own && run.RunSegment.CacheParts == null)
        {
            run.RunSegment = run.RunSegment with { CacheParts = new[] { run.RunSegment.R0_BaseContext! } };
        }

        if (await _context.ExpandAsync(run, FilesToSee(run, targets, examples), ct, whole: true).ConfigureAwait(false))
        {
            yield return RunContextExpander.HydrationReport(run);
        }

        if (await CheckPlannedCallersAsync(run, outcome, plan.AllTargets, ct).ConfigureAwait(false) is { } callersLog)
        {
            yield return PipelineLog.Log("PLANNED CALLERS", callersLog);
        }

        string? outlineLog;
        (outcome.Segment, outlineLog) = Phase2Segment(run, cache, examples);
        if (cache.Log != null) yield return PipelineLog.Log("P2 CACHE", cache.Log);
        if (outlineLog != null) yield return PipelineLog.Log("PHASE 2 OUTLINE", outlineLog);

        var mode = run.Settings.MutationSynthesisMode;
        yield return Status(outcome, $"Phase 2: Synthesizing code for {targets.Count} mutations [{mode}] ({outcome.SynthesisModel.Profile.ProfileName})...", "PHASE 2 START",
            $"Dispatching code synthesis ({mode} mode) to {outcome.SynthesisModel.Profile.ProfileName} for {targets.Count} targets ({deletions.Count} symbol/file deletions bypassed)...");

        if (targets.Count > 0)
        {
            string cacheKey = run.Ledger.SessionPrefixHash;
            await foreach (var progress in GenerateAsync(run, outcome, targets, cacheKey, ct)) yield return WithCacheNote(progress, cache.Log);

            if (outcome.MissingFiles.Count > 0 && _context.IsConnected)
            {
                await foreach (var progress in ReboundAsync(run, outcome, targets, examples, cache, cacheKey, ct)) yield return WithCacheNote(progress, cache.Log);
            }
        }

        outcome.Duration.Stop();
        run.Total.Stop();
    }

    /// <summary>
    /// Phase 2 must see the exact lines it anchors to, so every file it edits is loaded, plus the example files new files
    /// follow.
    /// </summary>
    private IReadOnlyList<string> FilesToSee(PipelineRun run, IReadOnlyList<TargetChangeItem> targets, IReadOnlyList<string> examples)
    {
        if (!_context.IsConnected) return Array.Empty<string>();

        var edited = targets
            .Where(t => t.Action != MutationAction.CreateFile && !string.IsNullOrWhiteSpace(t.FilePath))
            .Select(t => t.FilePath)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();

        return MissingFileResolutionService.ResolveMatchingPaths(edited, run.SymbolMap).ResolvedPaths
            .Concat(examples)
            .Where(p => !run.HydratedFiles.Contains(p, StringComparer.OrdinalIgnoreCase) || run.CutDocuments.Contains(p))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    /// <summary>Loads the files the generator asked for and generates those changes again with them.</summary>
    private async IAsyncEnumerable<PromptExecutionProgress> ReboundAsync(
        PipelineRun run, SynthesisOutcome outcome, IReadOnlyList<TargetChangeItem> targets, IReadOnlyList<string> examples,
        RunContextCache cache, string cacheKey, [EnumeratorCancellation] CancellationToken ct)
    {
        var allTargets = run.Phase1?.AllTargets ?? targets;
        var asked = outcome.MissingFiles.Values.SelectMany(f => f).Distinct(StringComparer.OrdinalIgnoreCase).ToList();

        // INVARIANT: a file this run creates or declares is not in the workspace yet; it is never loaded or a reason to fail.
        // Created files are skipped before resolving, so the guessing stages cannot swap them for a look-alike file.
        // A request that exists on disk as asked is never one of them: IsCreatedBy matches by path suffix, so a created
        // "types.ts" would otherwise hide the existing "src/billing/types.ts" the generator needs.
        var planned = asked
            .Where(r => PlannedFileRequests.IsCreatedBy(r, allTargets) && MissingFileResolutionService.TryResolveOnDisk(r, run.SymbolMap) == null)
            .ToList();
        var requested = asked.Except(planned, StringComparer.OrdinalIgnoreCase).ToList();
        var resolvedRequests = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var resolution = MissingFileResolutionService.ResolveMatchingPaths(requested, run.SymbolMap,
            onMatch: (req, match) => { if (!string.IsNullOrEmpty(match)) resolvedRequests.Add(req); });
        var declared = resolution.UnmatchedQueries.Where(r => PlannedFileRequests.IsDeclaredBy(r, allTargets)).ToList();
        planned.AddRange(declared);
        var unmatched = resolution.UnmatchedQueries.Except(declared, StringComparer.OrdinalIgnoreCase).ToList();

        if (planned.Count > 0)
        {
            yield return PipelineLog.Log("PHASE 2 REBOUND",
                $"Skipped {planned.Count} requested file(s) that this run creates: [{string.Join(", ", planned)}].");
        }
        if (unmatched.Count > 0)
        {
            // INVARIANT: a file Phase 2 asked for that the workspace does not have never stops the run: the other
            // changes are good, and this one keeps its first result with a review warning naming the file, because its
            // code may rely on something that does not exist. (Phase 1 still stops: a design on a missing file is not one.)
            foreach (var (targetId, files) in outcome.MissingFiles)
            {
                var absent = files.Where(f => unmatched.Contains(f, StringComparer.OrdinalIgnoreCase)).ToList();
                if (absent.Count > 0)
                {
                    outcome.MissingFileWarnings[targetId] =
                        $"Asked for {string.Join(", ", absent)}, which {(absent.Count == 1 ? "is" : "are")} not in the workspace: check that the code does not rely on {(absent.Count == 1 ? "it" : "them")}";
                }
            }

            yield return PipelineLog.Log("PHASE 2 REBOUND",
                $"{unmatched.Count} requested file(s) are not in the workspace: [{string.Join(", ", unmatched)}]. The changes that asked keep their code, with a review warning.");
        }
        if (resolution.ResolvedPaths.Count == 0) yield break;

        yield return Status(outcome, $"Phase 2: Hydrating {resolution.ResolvedPaths.Count} missing dependencies requested during code generation...", "PHASE 2 REBOUND",
            $"Hydrating {resolution.ResolvedPaths.Count} files requested by {outcome.MissingFiles.Count} mutation target(s)...");

        if (!await _context.ExpandAsync(run, resolution.ResolvedPaths, ct).ConfigureAwait(false)) yield break;
        yield return RunContextExpander.HydrationReport(run);

        outcome.Segment = Phase2Segment(run, cache, examples).Segment;

        // Only changes that asked for a file that was loaded are generated again; the rest keep their first result.
        var again = targets
            .Where(t => outcome.MissingFiles.TryGetValue(t.Id, out var files) && files.Any(resolvedRequests.Contains))
            .ToList();
        if (again.Count == 0) yield break;

        yield return Status(outcome, $"Phase 2: Re-synthesizing {again.Count} mutation(s) with expanded context...", "PHASE 2 REBOUND",
            $"Re-dispatching code generation for {again.Count} target(s) with expanded AST and hydrated source context...");
        await foreach (var progress in GenerateAsync(run, outcome, again, cacheKey, ct)) yield return progress;
    }

    /// <summary>
    /// Evaluates the usages of the existing symbols the plan replaces or deletes: those Phase 0 already returned, and,
    /// for a symbol no lookup has answered yet, a new one (an editor lookup, no model call). Usages in files no planned
    /// change edits go to the code step, to keep them compiling, and become review warnings on their changes. Returns
    /// the log line, or null when the plan replaces or deletes no existing symbol.
    /// </summary>
    private async System.Threading.Tasks.Task<string?> CheckPlannedCallersAsync(
        PipelineRun run, SynthesisOutcome outcome, IReadOnlyList<TargetChangeItem> allTargets, CancellationToken ct)
    {
        if (_excerpts == null || _prompts == null) return null;

        var changed = PlannedCallerCheck.ChangedSymbols(allTargets);
        if (changed.Count == 0) return null;

        string? failed = null;
        IReadOnlyList<string> notChecked = Array.Empty<string>();
        // Projects the editor had not loaded: from this lookup, else from Phase 0's (the user chose to go on without them).
        string? missing = run.MissingUsages;
        var symbols = PlannedCallerCheck.SymbolsToLookUp(allTargets, run.LookedUpUsageSymbols);
        if (symbols.Count > 0)
        {
            var (payload, failure) = await _excerpts.LookUpAsync(symbols, ct).ConfigureAwait(false);
            if (payload != null) run.RecordUsageLookup(new ReferenceExcerptPhase.UsageLookup(ReferenceExcerptPhase.LookedUp(symbols, payload.NotCheckedSymbols), payload.Excerpts, payload.MoreUsages));
            else if (failure != null) failed = $" (the lookup of {string.Join(", ", symbols)} failed: {failure})";
            if (payload?.LanguageIndex is { UnloadedProjects.Count: > 0 } index) missing = ReferenceExcerptPhase.IndexSummary(index);
            // INVARIANT: a symbol the editor ran out of time on is "not looked up", never "no usages outside the plan".
            notChecked = payload?.NotCheckedSymbols ?? Array.Empty<string>();
            if (notChecked.Count > 0)
            {
                Serilog.Log.Warning("[PLANNED CALLERS] The editor could not look up all usages of {Symbols}; the code step is told.", notChecked);
                failed = (failed ?? string.Empty) + $" (not looked up: {string.Join(", ", notChecked)})";
            }
        }

        var check = PlannedCallerCheck.Evaluate(run.UsageExcerpts, allTargets, RunContextExpander.WorkspaceRoots(run.SymbolMap), run.MoreUsages);
        string notCheckedNote = notChecked.Count > 0 ? ReferenceExcerptPhase.NotCheckedNotice(notChecked) : string.Empty;
        if (check.Callers == null)
        {
            if (notChecked.Count > 0) outcome.PlannedCallers = notCheckedNote;
            return PlannedCallerCheck.NoneOutsideThePlan(changed, missing, failed);
        }

        outcome.PlannedCallers = _prompts.Format(PromptIds.TaskSynthesisPlannedCallers, ("callers", check.Callers))
            + (notChecked.Count > 0 ? "\n" + notCheckedNote : string.Empty);
        foreach (var (id, warning) in check.Warnings) outcome.CallerWarnings[id] = warning;
        Serilog.Log.Warning("[PLANNED CALLERS] {Count} usage(s) outside the plan: {Warnings}", check.UncoveredCount, check.Warnings.Values);
        string unknown = missing == null ? string.Empty : $" ({missing}, so usages there are unknown)";
        return $"{check.UncoveredCount} usage(s) of {string.Join(", ", changed)} outside the plan{unknown}: shown to the code step to keep them compiling; " +
               string.Join(" | ", check.Warnings.Values) + (failed ?? string.Empty);
    }

    /// <summary>One synthesis pass over <paramref name="targets"/>; the outcome records each result.</summary>
    private async IAsyncEnumerable<PromptExecutionProgress> GenerateAsync(
        PipelineRun run, SynthesisOutcome outcome, IReadOnlyList<TargetChangeItem> targets, string cacheKey, [EnumeratorCancellation] CancellationToken ct)
    {
        var codegen = outcome.SynthesisModel;
        await foreach (var progress in _synthesis.ExecuteAsync(
            codegen.Client,
            codegen.Profile,
            run.Ledger,
            outcome.Segment,
            run.Phase1!.Outline,
            targets,
            run.UserPrompt,
            run.AttachmentsFor(AttachmentPhases.CodeGen),
            codegen.IsFallback,
            cacheKey,
            outcome.Code,
            codegen.Effort,
            run.Settings.MutationSynthesisMode,
            ct,
            run.DesignChat,
            // Code generation gets the pinned invariants and target folders plus the invariants of the nodes these changes
            // land on (compact, repeated per call), then the callers outside the plan: this text goes into every call's
            // own tail, fresh or continuing the planning chat, which only adds new files from the run context.
            JoinSections(
                run.Settings.EnableArchitectureDag
                    ? WonderBuild.Architecture.Runs.ArchRunScopeBuilder.CodeGenTextForChanges(
                        run.ArchScope?.CodeGenScopeText, run.ArchSelection?.Architecture, run.SymbolMap, targets.Select(t => t.FilePath))
                    : null,
                outcome.PlannedCallers)))
        {
            outcome.Record(progress);
            yield return progress;
        }
    }

    private SynthesisModel ResolveSynthesisModel(PipelineRun run, Phase1Result plan)
    {
        var profile = PhaseProfileResolver.ResolveSynthesisProfile(_profile, run.Settings.AgentProfiles);
        string? effort = PhaseProfileResolver.ResolveSynthesisReasoningEffort(_profile, run.ReasoningEffort);

        // Cache B on Claude, OpenAI Responses and Gemini continuing Phase 1: a different effort (thinking) misses the cached
        // messages, so Phase 2 keeps Phase 1's. Only on the profile Phase 1 actually ran on: after a Phase 1 fallback,
        // Phase 1's cache is another profile's.
        if (run.RunSegment.CacheParts != null
            && string.Equals(profile.ProfileName, plan.Profile.ProfileName, StringComparison.OrdinalIgnoreCase)
            && (string.Equals(profile.ProviderId, Llm.Providers.ClaudeClient.Provider, StringComparison.OrdinalIgnoreCase)
                || PromptCacheShape.ContinuesPhase1(profile, run.ReasoningEffort)
                || profile.UsesOpenAiResponses))
        {
            effort = run.ReasoningEffort;
        }

        return new SynthesisModel(
            profile,
            _llmFactory.CreateClientForProfile(profile) ?? plan.Client,
            effort,
            profile != _profile);
    }

    internal enum RunContextCacheMode
    {
        /// <summary>Phase 2 repeats Phase 1's run context parts, whole outline included, to hit Phase 1's cache.</summary>
        Reuse,

        /// <summary>Phase 2 cannot hit Phase 1's cache but its profile caches: parts of its own, outline narrowed.</summary>
        Own,

        /// <summary>No run context cache in Phase 2: no parts, outline narrowed as configured.</summary>
        None,
    }

    internal sealed record RunContextCache(RunContextCacheMode Mode, string? Log);

    /// <summary>A Phase 2 call's composition with the cache decision's log as its note (the Prompt Composition view shows it).</summary>
    internal static PromptExecutionProgress WithCacheNote(PromptExecutionProgress progress, string? log) =>
        progress.StructuredPayload is PromptCompositionRecord composition && !string.IsNullOrWhiteSpace(log)
            ? progress with { StructuredPayload = PromptCacheReport.Report(composition with { CacheNote = log.Trim() }) }
            : progress;

    /// <summary>
    /// Whether Phase 2 can reuse the run context Phase 1 cached. It compares Phase 2's model with the profile Phase 1
    /// actually ran on (a fallback counts), and when it cannot, whether Phase 2's own profile caches.
    /// </summary>
    internal static RunContextCache DecideRunContextCache(PipelineRun run, Phase1Result plan, SynthesisModel model)
    {
        bool phase1Cached = run.RunSegment.CacheParts != null;
        string? mismatch = phase1Cached
            ? PromptCacheShape.RunContextMismatch(plan.Profile, run.ReasoningEffort, model.Profile, model.Effort)
            : null;
        if (phase1Cached && mismatch == null)
        {
            return new RunContextCache(RunContextCacheMode.Reuse, "Phase 2 reuses Phase 1's prompt cache: same profile, thinking and output settings.");
        }

        string why = phase1Cached ? $"Phase 2 cannot reuse Phase 1's prompt cache: {mismatch}" : "Phase 1 did not cache the run context";
        if (DesignStage.UsesPromptCacheForRunContext(model.Profile) && !string.IsNullOrWhiteSpace(run.RunSegment.R0_BaseContext))
        {
            string outline = run.Settings.NarrowPhase2Outline ? " with a narrowed outline" : string.Empty;
            return new RunContextCache(RunContextCacheMode.Own, $"{why}. Phase 2 caches its own calls{outline}.");
        }

        return new RunContextCache(RunContextCacheMode.None,
            phase1Cached ? $"{why}. Phase 2's profile does not cache the run context." : null);
    }

    /// <summary>
    /// Phase 2's copy of the run context for <paramref name="cache"/>, with the outline log when the outline was kept
    /// whole or narrowed. The stored run context (later phases and follow-ups) keeps the full outline. Called again after
    /// a rebound load: the narrowing is deterministic, so Phase 2's own parts keep their prefix and only gain the files.
    /// </summary>
    internal static (RunSegment Segment, string? OutlineLog) Phase2Segment(
        PipelineRun run, RunContextCache cache, IReadOnlyCollection<string> examples)
    {
        var segment = run.RunSegment;
        bool narrow = run.Settings.NarrowPhase2Outline;
        switch (cache.Mode)
        {
            case RunContextCacheMode.Reuse:
                return (segment, narrow ? "Outline kept whole: Phase 2 repeats Phase 1's run context for the prompt cache." : null);

            case RunContextCacheMode.Own when segment.CacheParts is { Count: > 0 } parts:
            {
                string? log = null;
                var own = new List<string> { narrow ? NarrowText(run, parts[0], examples, out log) : parts[0] };
                own.AddRange(parts.Skip(1));
                return (segment with { R0_BaseContext = string.Join("\n\n", own), CacheParts = own }, log);
            }

            default:
            {
                segment = segment with { CacheParts = null };
                if (!narrow) return (segment, null);
                string r0 = NarrowText(run, segment.R0_BaseContext ?? string.Empty, examples, out string log);
                return (segment with { R0_BaseContext = r0 }, log);
            }
        }
    }

    /// <summary><paramref name="context"/> with the symbol outline narrowed to the files the plan touches.</summary>
    private static string NarrowText(PipelineRun run, string context, IReadOnlyCollection<string> examples, out string log)
    {
        string after = Phase2OutlineFilter.Filter(context, run.Phase1!.AllTargets, run.Phase1.Outline.ArchitecturalNotes, run.SymbolMap, out int removed, run.UserPrompt, examples);
        log = $"Narrowed for Phase 2: {removed} unrelated outline entr{(removed == 1 ? "y" : "ies")} removed (~{TokenEstimator.EstimateTokens(context) - TokenEstimator.EstimateTokens(after):N0} tok).";
        Serilog.Log.Information("[PHASE 2 OUTLINE] {Log}", log);
        return after;
    }

    private static string? JoinSections(string? first, string? second) =>
        string.IsNullOrWhiteSpace(first) ? second : string.IsNullOrWhiteSpace(second) ? first : $"{first}\n\n{second}";

    private static PromptExecutionProgress Status(SynthesisOutcome outcome, string status, string tag, string message) =>
        PipelineLog.Status(status, outcome.SynthesisModel.Profile.ProfileName, outcome.SynthesisModel.IsFallback, tag, message);
}
