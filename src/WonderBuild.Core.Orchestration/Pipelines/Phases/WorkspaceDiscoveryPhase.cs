using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using WonderBuild.Core.Configuration;
using WonderBuild.Core.Llm;
using WonderBuild.Core.Llm.PromptCache;
using WonderBuild.Core.Llm.Schemas;
using WonderBuild.Core.Models;
using WonderBuild.Core.Orchestration.PromptCache;
using WonderBuild.Core.Orchestration.Schemas;
using WonderBuild.Core.Prompts;

namespace WonderBuild.Core.Orchestration.Pipelines.Phases;

public sealed record DiscoveryResult(
    IReadOnlyList<string> FilesToLoad,
    IReadOnlyList<string> UsageSymbols,
    string? LogMessage,
    PromptCompositionRecord Composition,
    TokenUsageInfo? Usage,
    bool Succeeded = true,
    string? FailureReason = null,

    // Cache A only (ModelProviderConfig.CacheDiscoveryOutline): how much of the outline the prompt cache should have
    // covered, and what the provider reported.
    string? CacheLog = null
);

public sealed class WorkspaceDiscoveryPhase
{
    private readonly LlmServiceFactory _llmFactory;
    private readonly JsonSerializerOptions _jsonOptions;

    private readonly IPromptCatalog _prompts;

    public WorkspaceDiscoveryPhase(LlmServiceFactory llmFactory, IPromptCatalog prompts, JsonSerializerOptions? jsonOptions = null)
    {
        _llmFactory = llmFactory ?? throw new ArgumentNullException(nameof(llmFactory));
        _prompts = prompts ?? throw new ArgumentNullException(nameof(prompts));
        _jsonOptions = jsonOptions ?? OrchestrationJsonContext.Default.Options;
    }

    /// <summary>
    /// The discovery call. <paramref name="scopePromptId"/> is its role (a task's by default, a question's for an Ask);
    /// <paramref name="dispatchPhaseName"/> names the call in telemetry, null for a run's Phase 0 (then the Phase 0 id and name);
    /// <paramref name="scopeExtraPromptIds"/> are prompts added after the role, in order (the errors-pill hint, a Bug
    /// run's), null for none. <paramref name="workspaceRoot"/> keys the outline cache (Cache A) with the profile, so
    /// another workspace starts afresh. <paramref name="onProgress"/> gets the call's log lines and running token counts
    /// while it runs (called from the reading loop, in order); null for a caller that shows nothing of it.
    /// </summary>
    public async Task<DiscoveryResult> RequestFilesAsync(
        LedgerSnapshot ledger,
        string userPrompt,
        IReadOnlyList<PromptAttachment>? attachments,
        string phase0Ast,
        ModelProviderConfig activeProfile,
        string? reasoningEffort,
        string? conversationJournal,
        IReadOnlyList<ModelProviderConfig> profiles,
        CancellationToken ct = default,
        string scopePromptId = PromptIds.TaskDiscoveryScope,
        string? dispatchPhaseName = null,
        IReadOnlyList<string>? scopeExtraPromptIds = null,
        string? architecturalScope = null,
        string? workspaceRoot = null,
        Action<PromptExecutionProgress>? onProgress = null)
    {
        ArgumentNullException.ThrowIfNull(ledger);
        ArgumentNullException.ThrowIfNull(profiles);
        var sw = Stopwatch.StartNew();
        
        var effectiveProfile = PhaseProfileResolver.ResolveDiscoveryProfile(activeProfile, profiles);
        var client = _llmFactory.CreateClientForProfile(effectiveProfile)
            ?? throw new InvalidOperationException($"Could not initialize client for hydration profile '{effectiveProfile.ProfileName}'.");

        var runSegment = new RunSegment(
            R0_BaseContext: phase0Ast ?? string.Empty,
            H0_ConversationJournal: conversationJournal);
            
        var outputSpec = OrchestrationToolSpecs.RequestWorkspaceFiles(_prompts);
        var tail = new PhaseTail(
            UserPrompt: userPrompt,
            TargetScope: TaskPromptSet.Append(_prompts, _prompts.Get(scopePromptId), scopeExtraPromptIds),
            OutputSpec: outputSpec,
            Attachments: attachments,
            ArchitecturalScope: architecturalScope
        );

        var targetEffort = PhaseProfileResolver.ResolveDiscoveryReasoningEffort(activeProfile, reasoningEffort);
        var effectiveEffort = effectiveProfile.PassReasoningEffort
            ? (targetEffort ?? "none")
            : null;

        // Cache A: the outline in chunks of their own, so the next task's Phase 0 hits the prompt cache up to the first
        // chunk that changed. Local proxies have no prompt cache.
        // Entries unchanged since this profile's last Phase 0 keep their place; new and changed ones go last.
        bool cacheOutline = effectiveProfile.CacheDiscoveryOutline && !effectiveProfile.KeepProxyChats;
        string cacheKey = DiscoveryOutlineCacheTracker.KeyFor(effectiveProfile.ProfileName, workspaceRoot);
        var arranged = cacheOutline
            ? DiscoveryOutlineCacheTracker.Shared.Arrange(cacheKey, phase0Ast, DateTimeOffset.UtcNow)
            : null;
        var outlineChunks = arranged?.Chunks;

        var composed = PromptLayoutComposer.Compose(
            ledger,
            runSegment,
            tail,
            effectiveProfile.UsesForcedToolChoice(effectiveEffort),
            phaseId: PipelinePhases.Discovery,
            phaseName: PipelinePhases.DiscoveryName,
            contextChunks: outlineChunks);

        string effectiveCacheKey = composed.Proof.SessionPrefixHash;
        var cacheExpectation = outlineChunks is { Chunks.Count: > 0 }
            ? DiscoveryOutlineCacheTracker.Shared.Track(cacheKey, composed.Messages, DateTimeOffset.UtcNow,
                toolTokens: composed.Composition.Segments.FirstOrDefault(s => s.Id == "T0")?.EstimatedTokens ?? 0)
            : null;
        // What the composition shows: the expectation the outline tracker gives, and the cache note (its [P0 CACHE] line,
        // or why Phase 0 cannot cache on this profile).
        var composition = composed.Composition with { ExpectedCacheableTokens = cacheExpectation?.ExpectedCachedTokens ?? 0 };
        string? noCacheReason = cacheOutline ? null
            : effectiveProfile.KeepProxyChats
                ? "A local proxy has no prompt cache, so Phase 0 is sent whole; only a kept chat reuses context (Phase 2)."
                : "The outline cache is off for this profile (Cache discovery outline), so Phase 0 is sent whole.";
        string? outlineLayout = arranged == null ? null
            : arranged.Sorted ? "outline sorted"
            : arranged.MovedEntries == 0 ? $"outline as last sent ({arranged.KeptEntries} item(s))"
            : $"{arranged.MovedEntries} changed file(s) appended as updates after the {arranged.KeptEntries} item(s) sent before";

        // Gemini reuses the last Phase 0 only for a request at least as long, so a shorter one (a shorter task text, no
        // outline update) is padded at the start of its last message, the part never cached anyway.
        var messages = composed.Messages;
        int toolTokens = composed.Composition.Segments.FirstOrDefault(s => s.Id == "T0")?.EstimatedTokens ?? 0;
        bool padsToLast = cacheOutline && PromptCacheShape.CachesOnlyForLongerRequests(effectiveProfile);
        if (padsToLast && messages.Count > 0)
        {
            var tracker = DiscoveryOutlineCacheTracker.Shared;
            int padding = tracker.PaddingFor(cacheKey, TokenEstimator.EstimateTokens(messages) + toolTokens, DateTimeOffset.UtcNow);
            if (padding > 0)
            {
                var last = messages[^1];
                messages = messages.Take(messages.Count - 1)
                    .Append(last with { Content = DiscoveryOutlineCacheTracker.Filler(padding, tracker.Ratio(cacheKey)) + last.Content })
                    .ToList();
                outlineLayout = $"{outlineLayout ?? "outline"}; padded ~{padding:N0} tokens to the last Phase 0's size";
            }
        }

        // The outline warm-up (WarmRunContextCache): its base chunks sent once, so this and later tasks' Phase 0s extend them.
        string? warmedPrefix = cacheOutline && arranged != null
            ? await WarmOutlineAsync(client, effectiveProfile, cacheKey, composed.Messages, arranged, outputSpec, effectiveEffort, effectiveCacheKey, ct).ConfigureAwait(false)
            : null;

        // A requisition cut off before its end carries a silently shortened file list; re-dispatch once instead of
        // hydrating a partial context. Cut off: the provider said so, or the JSON ends in a string or with more than one
        // delimiter open (between two paths no string is). Small repairable mistakes (unescaped quotes, commas, one
        // missing brace) never trigger this.
        const int maxAttempts = 2;

        // Every attempt is a billed call, so the task's totals count them all; the cache log reads the last one only.
        TokenUsageInfo? usage = null;

        for (int attempt = 1; ; attempt++)
        {
            var result = await PromptExecutionEngine.RunSingleTransportAttemptAsync(
                client,
                effectiveProfile,
                messages,
                isFallback: effectiveProfile != activeProfile,
                reasoningEffort: effectiveEffort,
                output: outputSpec,
                cachedContentName: effectiveCacheKey,
                ct: ct,
                phaseName: dispatchPhaseName ?? PipelinePhases.DiscoveryName,
                phaseId: dispatchPhaseName == null ? PipelinePhases.Discovery : null);

            TokenUsageInfo? lastUsage = null;
            while (await result.ProgressReader.WaitToReadAsync(ct))
            {
                while (result.ProgressReader.TryRead(out var chunk))
                {
                    if (chunk.Usage != null)
                    {
                        lastUsage = chunk.Usage;
                    }

                    // The call's log lines and running token counts, while it runs: never its text (a requisition is not
                    // an answer to show) nor its final usage (the result carries the total of every attempt).
                    var running = chunk.Usage is { IsFinal: false } ? chunk.Usage : null;
                    if (onProgress != null && (chunk.LogMessage != null || running != null))
                    {
                        onProgress(new PromptExecutionProgress(string.Empty, IsFallback: chunk.IsFallback, ActiveProfile: chunk.ActiveProfile,
                            Usage: running, LogMessage: chunk.LogMessage));
                    }
                }
            }

            sw.Stop();
            usage = SumUsage(usage, lastUsage);
            if (warmedPrefix != null
                && DiscoveryOutlineCacheTracker.Shared.RecordWarmedPhase0(cacheKey, warmedPrefix, lastUsage?.CachedTokens, DateTimeOffset.UtcNow))
            {
                Serilog.Log.Information("[PHASE 0 WARM-UP] {Profile}: Phase 0 missed the warmed outline {Misses} times in a row; warming pauses for {Hours}h.",
                    effectiveProfile.ProfileName, DiscoveryOutlineCacheTracker.MaxWarmMisses, DiscoveryOutlineCacheTracker.CacheLifetime.TotalHours);
            }
            if (padsToLast && lastUsage is { InputTokens: > 0 })
            {
                DiscoveryOutlineCacheTracker.Shared.RecordPrompt(cacheKey, lastUsage.InputTokens,
                    TokenEstimator.EstimateTokens(messages) + toolTokens, DateTimeOffset.UtcNow);
            }
            string? cacheLog = cacheExpectation?.Describe(lastUsage?.CachedTokens, outlineLayout);

            if (!result.Succeeded || result.LastError != null)
            {
                var errMessage = result.LastError?.Message ?? "Phase 0 Workspace Discovery transport attempt failed or timed out.";
                var errLog = $"[{DateTime.Now:HH:mm:ss.fff}] [PHASE 0 ERROR] ({effectiveProfile.ProfileName}) Hydration failed: {errMessage}";
                return new DiscoveryResult(
                    Array.Empty<string>(),
                    Array.Empty<string>(),
                    errLog,
                    Noted(composition, cacheLog ?? noCacheReason),
                    usage,
                    Succeeded: false,
                    FailureReason: errMessage,
                    CacheLog: cacheLog);
            }

            if (JsonExtraction.TryDeserializeBalancedJson(
                result.Content,
                OrchestrationJsonContext.Default.FileRequisitionSchema,
                ScoreRequisition,
                out var parsed,
                out _))
            {
                var truncated = result.CutAtOutputLimit
                    || JsonStabilizer.RequiredEofTruncationRepair(result.Content)
                    || JsonStabilizer.AppearsTruncated(result.Content);
                if (!truncated || attempt >= maxAttempts)
                {
                    var files = parsed?.RequiredFiles ?? Array.Empty<string>();
                    var truncationNote = truncated ? " (accepted EOF-truncated requisition after retry)" : string.Empty;
                    var log = $"[{DateTime.Now:HH:mm:ss.fff}] [PHASE 0 HYDRATION] ({effectiveProfile.ProfileName}) Requisitioned {files.Count} files in {sw.Elapsed.TotalSeconds:0.00}s ({parsed?.Intent}){truncationNote}";
                    return new DiscoveryResult(files, parsed?.UsageSymbols ?? Array.Empty<string>(), log, Noted(composition, cacheLog ?? noCacheReason), usage, Succeeded: true, CacheLog: cacheLog);
                }

                Serilog.Log.Warning(
                    "[PHASE 0] Requisition JSON was EOF-truncated on attempt {Attempt}/{Max}; re-dispatching for a complete file list.",
                    attempt,
                    maxAttempts);
                continue;
            }

            return new DiscoveryResult(
                Array.Empty<string>(),
                Array.Empty<string>(),
                $"[{DateTime.Now:HH:mm:ss.fff}] [PHASE 0 ERROR] Failed to parse workspace file requisition JSON from model response.",
                Noted(composition, cacheLog ?? noCacheReason),
                usage,
                Succeeded: false,
                FailureReason: "Failed to deserialize balanced FileRequisitionSchema from model output.",
                CacheLog: cacheLog);
        }
    }

    private static PromptCompositionRecord Noted(PromptCompositionRecord composition, string? note) =>
        string.IsNullOrWhiteSpace(note) ? composition
            : PromptCacheReport.Report(composition with { CacheNote = $"Phase 0 cache: {note.Trim()}" });

    /// <summary>The usage of two calls added up (the later call's IsFinal kept); either may be missing.</summary>
    internal static TokenUsageInfo? SumUsage(TokenUsageInfo? total, TokenUsageInfo? next) =>
        total == null ? next
        : next == null ? total
        : new TokenUsageInfo(
            total.InputTokens + next.InputTokens,
            total.OutputTokens + next.OutputTokens,
            total.TotalTokens + next.TotalTokens,
            total.CachedTokens + next.CachedTokens,
            next.IsFinal,
            total.HeldByChatTokens + next.HeldByChatTokens,
            next.CallId);

    /// <summary>
    /// An explicit empty list (e.g. a task that only creates files) is a valid answer and must outscore a stray fragment
    /// that deserializes with no list at all (score 0 is rejected by the extractor).
    /// </summary>
    internal static int ScoreRequisition(FileRequisitionSchema r) => r.RequiredFiles == null ? 0 : r.RequiredFiles.Count + 1;

    /// <summary>
    /// Warms the outline's base chunks for <paramref name="cacheKey"/> when the profile asks for it and they are not warm
    /// yet (<see cref="DiscoveryOutlineCacheTracker.NeedsWarmUp"/>), at Phase 0's own thinking level and response format,
    /// and waits for it (at most <see cref="RunContextWarmUp.MaxWait"/>). Returns the warmed prefix's hash, or null when no
    /// warm-up applies. Not in tool mode: the warm-up sends no tools, and Phase 0's tools would make its start differ.
    /// </summary>
    private static async System.Threading.Tasks.Task<string?> WarmOutlineAsync(
        ILlmClient client, ModelProviderConfig profile, string cacheKey, IReadOnlyList<LlmChatMessage> messages,
        ArrangedOutline arranged, StructuredOutputSpec output, string? effort, string requestCacheKey, CancellationToken ct)
    {
        if (!profile.WarmRunContextCache || profile.UsesForcedToolChoice(effort)) return null;
        var prefix = RunContextWarmUp.OutlinePrefix(messages, arranged);
        var request = prefix == null ? null : RunContextWarmUp.ForPrefix(profile, prefix, output, effort, requestCacheKey);
        if (request == null) return null;

        string hash = RunContextWarmUp.PrefixHash(request.Messages);
        var tracker = DiscoveryOutlineCacheTracker.Shared;
        if (!tracker.NeedsWarmUp(cacheKey, hash, DateTimeOffset.UtcNow)) return hash;
        try
        {
            if (!await RunContextWarmUp.SendAsync(client, profile, request, ct, "PHASE 0 WARM-UP", RunContextWarmUp.Phase0Name).WaitAsync(RunContextWarmUp.MaxWait, ct).ConfigureAwait(false))
            {
                return null;
            }
        }
        catch (TimeoutException)
        {
            Serilog.Log.Information("[PHASE 0 WARM-UP] Still running after {Seconds}s on {Profile}; Phase 0 starts without waiting.",
                RunContextWarmUp.MaxWait.TotalSeconds, profile.ProfileName);
            return null;
        }

        tracker.RecordWarmUp(cacheKey, hash, TokenEstimator.EstimateTokens(request.Messages), DateTimeOffset.UtcNow);
        return hash;
    }
}
