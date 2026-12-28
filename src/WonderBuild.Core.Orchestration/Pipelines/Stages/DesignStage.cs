using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Threading;
using WonderBuild.Core.Configuration;
using WonderBuild.Core.Ipc;
using WonderBuild.Core.Llm;
using WonderBuild.Core.Llm.PromptCache;
using WonderBuild.Core.Models;
using WonderBuild.Core.Orchestration.Pipelines.Phases;
using WonderBuild.Core.Orchestration.Pipelines.Phases.Synthesis;
using WonderBuild.Core.Prompts;
using WonderBuild.Core.Telemetry;

namespace WonderBuild.Core.Orchestration.Pipelines.Stages;

/// <summary>
/// Phase 1: plans the task. When the planner asks for files it does not have (mid-stream or in its answer), they are
/// loaded and a second, terminal pass plans again with them.
/// </summary>
internal sealed class DesignStage : IPipelineStage
{
    private readonly DesignPhase _design;
    private readonly RunContextExpander _context;
    private readonly ModelProviderConfig _profile;
    private readonly IPromptCatalog _prompts;
    private readonly TaskPromptSet _promptSet;

    public DesignStage(DesignPhase design, RunContextExpander context, ModelProviderConfig profile, IPromptCatalog prompts, TaskPromptSet? promptSet = null)
    {
        _design = design;
        _context = context;
        _profile = profile;
        _prompts = prompts ?? throw new ArgumentNullException(nameof(prompts));
        _promptSet = promptSet ?? TaskPromptSet.Task;
    }

    public async IAsyncEnumerable<PromptExecutionProgress> RunAsync(PipelineRun run, [EnumeratorCancellation] CancellationToken ct)
    {
        yield return Status($"Phase 1: Designing the changes ({_profile.ProfileName})...", "PHASE 1",
            $"Initializing the design request (QuickMode={run.IsQuickMode})...\n" +
            PipelineLog.Line("CONFIG", $"Profile: {_profile.ProfileName} | Model: {_profile.ModelName} | Provider: {_profile.ProviderId}"));

        var tail = new PhaseTail(
            UserPrompt: run.UserPrompt,
            OutputSpec: _design.CreateOutputSpec(),
            OutputDirective: DesignPhase.BuildDesignDirective(_prompts, run.IsQuickMode, extraRulesId: _promptSet.DesignExtraId, scopePatterns: run.ScopePatterns),
            Attachments: run.AttachmentsFor(AttachmentPhases.Planning),
            ArchitecturalScope: run.Settings.EnableArchitectureDag ? run.ArchScope?.ArchitecturalScopeText : null);

        // Cache B (API profiles): the run context in parts of its own that Phase 1's later calls and Phase 2 repeat.
        // Set either way, so a segment carried over from an earlier run never keeps parts when the setting is off.
        bool cacheRunContext = UsesPromptCacheForRunContext(_profile);
        run.RunSegment = run.RunSegment with
        {
            CacheParts = cacheRunContext && !string.IsNullOrWhiteSpace(run.RunSegment.R0_BaseContext)
                ? new[] { run.RunSegment.R0_BaseContext }
                : null,
        };

        var composed = Compose(run, tail, PipelinePhases.Design, PipelinePhases.DesignName);
        yield return new PromptExecutionProgress(string.Empty, StructuredPayload: composed.Composition);

        // Cache B: Phase 2's key, so the provider routes Phase 1 and Phase 2 of the run to the same cache.
        string cacheKey = cacheRunContext ? run.Ledger.SessionPrefixHash : composed.Proof.SessionPrefixHash;
        await WarmUpAsync(run, composed, tail.OutputSpec, cacheKey, ct).ConfigureAwait(false);

        IReadOnlyList<string>? ejectedFiles = null;
        Phase1Result? firstPass = null;
        KeptChatHandle? firstChat = null;
        await foreach (var progress in _design.ExecuteComposedAsync(
            composed, run.ReasoningEffort, cacheKey,
            allowMissingFilesEject: true, onEjectTriggered: files => ejectedFiles = files,
            ct: ct, onCompleted: result => firstPass = result, symbolMap: run.SymbolMap))
        {
            if (progress.KeptChat != null) firstChat = progress.KeptChat;
            yield return progress;
        }

        run.Phase1 = firstPass;
        run.DesignChat = DesignChat(firstPass, firstChat, run.RunSegment.R0_BaseContext, composed, run.ReasoningEffort);
        var requested = ejectedFiles ?? firstPass?.Outline.MissingFiles;
        if (requested is { Count: > 0 })
        {
            if (!_context.IsConnected || ct.IsCancellationRequested)
            {
                RecordUnattemptedRequests(requested, ct.IsCancellationRequested
                    ? Phase1ContextFileStatus.Cancelled : Phase1ContextFileStatus.EditorDisconnected);
                ct.ThrowIfCancellationRequested();
            }
            else
            {
                await foreach (var progress in ReboundAsync(run, tail, requested, cacheKey, ct))
                {
                    yield return progress;
                }
            }
        }

        if (run.Phase1 == null)
        {
            throw new InvalidOperationException("Phase 1 (Design) failed to produce a valid change set. Execution stopped.");
        }

        if (await TaskSizeCheck.StopAsync(run.ConfirmTaskSize, run.Phase1.AllTargets.Count, ct).ConfigureAwait(false) is { } stopped)
        {
            run.Stopped = true;
            yield return stopped;
        }
    }

    /// <summary>Loads the files the planner asked for and plans again in a terminal pass (no further requests).</summary>
    private async IAsyncEnumerable<PromptExecutionProgress> ReboundAsync(
        PipelineRun run, PhaseTail tail, IReadOnlyList<string> requested, string cacheKey, [EnumeratorCancellation] CancellationToken ct)
    {
        var matches = new List<(string Requested, string? Resolved)>(requested.Count);
        var resolution = MissingFileResolutionService.ResolveMatchingPaths(requested, run.SymbolMap,
            onMatch: (requestedPath, resolvedPath) => matches.Add((requestedPath, resolvedPath)));
        var alreadyLoaded = resolution.ResolvedPaths.Where(p => run.HydratedFiles.Contains(p, StringComparer.OrdinalIgnoreCase)).ToList();
        bool expanded;
        try
        {
            if (!resolution.AllResolved)
            {
                var (failure, error) = PipelineLog.FailFast(PipelinePhases.Design, resolution.UnmatchedQueries);
                yield return failure;
                throw error;
            }
            yield return Status($"Phase 1: Hydrating {resolution.ResolvedPaths.Count} missing dependencies...", "PHASE 1 REBOUND",
                $"Requesting hydration for {resolution.ResolvedPaths.Count} missing dependencies: {FileNames(resolution.ResolvedPaths)}");
            expanded = await _context.ExpandAsync(run, resolution.ResolvedPaths, ct).ConfigureAwait(false);
        }
        finally
        {
            RecordReboundOutcomes(matches, alreadyLoaded, run.HydratedFiles, resolution.AllResolved, ct.IsCancellationRequested);
        }

        if (expanded) yield return RunContextExpander.HydrationReport(run);
        if (!expanded && alreadyLoaded.Count != resolution.ResolvedPaths.Count) yield break;

        await foreach (var progress in RunTerminalPassAsync(run, tail, alreadyLoaded, expanded, cacheKey, ct))
        {
            yield return progress;
        }
    }

    private async IAsyncEnumerable<PromptExecutionProgress> RunTerminalPassAsync(
        PipelineRun run, PhaseTail tail, IReadOnlyList<string> alreadyLoaded, bool expanded, string cacheKey,
        [EnumeratorCancellation] CancellationToken ct)
    {

        if (!expanded)
        {
            yield return Status("Phase 1: Requested files are already loaded; designing again...", "PHASE 1 REBOUND",
                $"Requested files are already in context: {FileNames(alreadyLoaded)}. Designing again without loading.");
        }

        var terminalTail = tail with
        {
            OutputDirective = DesignPhase.BuildDesignDirective(_prompts, run.IsQuickMode, isTerminalPass: true, extraRulesId: _promptSet.DesignExtraId, scopePatterns: run.ScopePatterns)
                + (expanded ? string.Empty : AlreadyLoadedNote(_prompts, alreadyLoaded, run.SymbolMap))
        };
        var composed = Compose(run, terminalTail, PipelinePhases.DesignPass2, PipelinePhases.DesignPass2Name);
        string sentContext = run.RunSegment.R0_BaseContext;
        yield return new PromptExecutionProgress(string.Empty, StructuredPayload: composed.Composition);
        yield return Status("Phase 1: Designing again with the expanded context (Pass 2)...", "PHASE 1 PASS 2",
            "Running the final design pass with the expanded context...");

        Phase1Result? secondPass = null;
        KeptChatHandle? secondChat = null;
        await foreach (var progress in _design.ExecuteComposedAsync(
            composed, run.ReasoningEffort, cacheKey,
            allowMissingFilesEject: false, onEjectTriggered: null,
            ct: ct, onCompleted: result => secondPass = result, symbolMap: run.SymbolMap))
        {
            if (progress.KeptChat != null) secondChat = progress.KeptChat;
            yield return progress;
        }

        if (secondPass != null)
        {
            if (secondPass.Outline.MissingFiles is { Count: > 0 } requested)
            {
                RecordUnattemptedRequests(requested, Phase1ContextFileStatus.TerminalPass);
            }
            ct.ThrowIfCancellationRequested();
            run.Phase1 = secondPass;
            run.DesignChat = DesignChat(secondPass, secondChat, sentContext, composed, run.ReasoningEffort);
        }
        else if (!expanded)
        {
            throw new InvalidOperationException(
                $"Phase 1 kept asking for files already in its context ({FileNames(alreadyLoaded)}) and produced no plan.");
        }
    }

    /// <summary>
    /// The chat Phase 2 continues: the one of the pass whose plan the run uses, holding the run context it was sent
    /// (<paramref name="sentContext"/>). Both cases go by the profile the pass actually ran on (<c>plan.Profile</c>, the
    /// fallback after a failover), not the run's initial one. Over the API (Gemini, PromptCacheShape.ContinuesPhase1) it
    /// is that pass's request as the transport sent it plus its answer. Null when that profile does not reuse it or the
    /// pass kept no chat or answer.
    /// </summary>
    internal RunChat? DesignChat(Phase1Result? plan, KeptChatHandle? chat, string? sentContext, ComposedPrompt composed, string? effort)
    {
        if (plan == null) return null;
        if (chat != null && RunChat.IsEnabled(plan.Profile))
        {
            return new RunChat(chat.Handle, chat.ProfileName, RunChat.FilesIn(sentContext));
        }

        return !string.IsNullOrWhiteSpace(plan.Answer) && PromptCacheShape.ContinuesPhase1(plan.Profile, effort)
            ? RunChat.OverApi(StructuredOutputInstructions.AsSent(composed.Messages, plan.Profile, composed.OutputSpec, effort),
                plan.Answer, plan.Profile.ProfileName, RunChat.FilesIn(sentContext))
            : null;
    }

    /// <summary>
    /// Sends the prompt-cache warm-up when the profile asks for it and both phases would reuse it
    /// (<see cref="PromptCacheShape.WarmUpBlocker"/>), and waits for it (at most <see cref="RunContextWarmUp.MaxWait"/>): Phase 1 sent
    /// while Meta still reads the warm-up missed it in 3 of 3 runs (e2e, 2026-12-10), and a warm-up only Phase 2 reuses
    /// costs more than it saves for a task with one code call.
    /// </summary>
    private async System.Threading.Tasks.Task WarmUpAsync(PipelineRun run, ComposedPrompt composed, StructuredOutputSpec? output, string cacheKey, CancellationToken ct)
    {
        if (!_profile.WarmRunContextCache) return;
        var coding = PhaseProfileResolver.ResolveSynthesisProfile(_profile, run.Settings.AgentProfiles);
        string? codingEffort = PhaseProfileResolver.ResolveSynthesisReasoningEffort(_profile, run.ReasoningEffort);
        string? blocker = run.RunSegment.CacheParts == null
            ? "the run context is not in parts of its own"
            : PromptCacheShape.WarmUpBlocker(_profile, run.ReasoningEffort, coding.ProfileName, codingEffort);
        var request = blocker == null ? RunContextWarmUp.Build(_profile, composed.Messages, output, run.ReasoningEffort, cacheKey) : null;
        if (request == null)
        {
            Serilog.Log.Information("[PHASE 1 WARM-UP] Skipped on {Profile}: {Why}.", _profile.ProfileName, blocker ?? "there is no shared start");
            return;
        }

        try
        {
            await _design.WarmRunContextAsync(request, ct).WaitAsync(RunContextWarmUp.MaxWait, ct).ConfigureAwait(false);
        }
        catch (TimeoutException)
        {
            Serilog.Log.Information("[PHASE 1 WARM-UP] Still running after {Seconds}s on {Profile}; Phase 1 starts without waiting.",
                RunContextWarmUp.MaxWait.TotalSeconds, _profile.ProfileName);
        }
    }

    private static void RecordUnattemptedRequests(IReadOnlyList<string> requested, Phase1ContextFileStatus status) =>
        SystemHealthTelemetryStore.Instance.RecordPhase1ContextOutcomes(requested
            .Where(path => !string.IsNullOrWhiteSpace(path))
            .Select(path => new Phase1ContextFileOutcome(path, null, status)).ToArray());

    private static void RecordReboundOutcomes(
        IReadOnlyList<(string Requested, string? Resolved)> matches, IReadOnlyList<string> alreadyLoaded,
        IReadOnlyList<string> hydratedFiles, bool allResolved, bool cancelled)
    {
        var otherwise = !allResolved ? Phase1ContextFileStatus.BlockedByUnresolvedRequest
            : cancelled ? Phase1ContextFileStatus.Cancelled : Phase1ContextFileStatus.ReadFailed;
        var outcomes = new Phase1ContextFileOutcome[matches.Count];
        for (int i = 0; i < matches.Count; i++)
        {
            var (requested, resolved) = matches[i];
            string? hydratedPath = resolved == null ? null : hydratedFiles.FirstOrDefault(
                path => WorkspaceHydrationPhase.IsSameFile(resolved, path));
            var status = resolved == null ? Phase1ContextFileStatus.Unresolved : otherwise;
            if (hydratedPath != null)
            {
                status = alreadyLoaded.Contains(resolved!, StringComparer.OrdinalIgnoreCase)
                    ? Phase1ContextFileStatus.AlreadyLoaded : Phase1ContextFileStatus.Loaded;
            }
            outcomes[i] = new Phase1ContextFileOutcome(requested, hydratedPath ?? resolved, status);
        }
        SystemHealthTelemetryStore.Instance.RecordPhase1ContextOutcomes(outcomes);
    }

    internal static string AlreadyLoadedNote(IPromptCatalog prompts, IReadOnlyList<string> files, WorkspaceSymbolMapPayload? symbolMap) =>
        "\n\n" + prompts.Format(PromptIds.TaskPlanningAlreadyLoaded, ("files",
            string.Join(", ", files.Select(f => WorkspaceSymbolFormatter.ToDisplayPath(f, RunContextExpander.WorkspaceRoots(symbolMap))))));

    /// <summary>
    /// Cache B on an API profile. On a local proxy the same setting continues
    /// the Phase 1 chat instead (<see cref="Phases.Synthesis.RunChat"/>).
    /// </summary>
    internal static bool UsesPromptCacheForRunContext(ModelProviderConfig profile) =>
        profile.CacheRunContext && !profile.KeepProxyChats;

    private ComposedPrompt Compose(PipelineRun run, PhaseTail tail, string phaseId, string phaseName)
    {
        var composed = PromptLayoutComposer.Compose(
            run.Ledger,
            run.RunSegment,
            tail,
            _profile.UsesForcedToolChoice(run.ReasoningEffort),
            phaseId: phaseId,
            phaseName: phaseName);
        string? note = CacheNote(_profile);
        return note == null ? composed
            : composed with { Composition = PromptCacheReport.Report(composed.Composition with { CacheNote = note }) };
    }

    /// <summary>Phase 1's note in the Prompt Composition view: what its profile does with the run context.</summary>
    internal static string? CacheNote(ModelProviderConfig profile) =>
        profile.KeepProxyChats
            ? profile.CacheRunContext
                ? "A local proxy has no prompt cache; Phase 2 continues this call's chat instead of sending the run context again."
                : "A local proxy has no prompt cache."
            : UsesPromptCacheForRunContext(profile)
                ? "The run context is sent in cache-marked parts, so Phase 2 can reuse this call's cache."
                : null;

    private PromptExecutionProgress Status(string status, string tag, string message) =>
        PipelineLog.Status(status, _profile.ProfileName, isFallback: false, tag, message);

    private static string FileNames(IEnumerable<string> paths) => string.Join(", ", paths.Select(Path.GetFileName));
}
