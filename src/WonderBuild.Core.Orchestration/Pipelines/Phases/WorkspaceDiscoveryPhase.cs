using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using WonderBuild.Core.Configuration;
using WonderBuild.Core.Context;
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
    /// <paramref name="dispatchPhaseName"/> names the call in telemetry, null for Phase 0's (derived from the schema);
    /// <paramref name="scopeExtraPromptIds"/> are prompts added after the role, in order (the errors-pill hint, a Bug
    /// run's), null for none. <paramref name="workspaceRoot"/> keys the outline cache (Cache A) with the profile, so
    /// another workspace starts afresh.
    /// </summary>
    public async Task<DiscoveryResult> RequestFilesAsync(
        LedgerSnapshot ledger,
        string userPrompt,
        IReadOnlyList<PromptAttachment>? attachments,
        string phase0Ast,
        ModelProviderConfig activeProfile,
        string? reasoningEffort,
        string? conversationJournal = null,
        IReadOnlyList<ModelProviderConfig>? profiles = null,
        CancellationToken ct = default,
        string scopePromptId = PromptIds.TaskDiscoveryScope,
        string? dispatchPhaseName = null,
        IReadOnlyList<string>? scopeExtraPromptIds = null,
        string? architecturalScope = null,
        string? workspaceRoot = null)
    {
        ArgumentNullException.ThrowIfNull(ledger);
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
            actualCachedTokens: 0,
            phaseId: PipelinePhases.Discovery,
            phaseName: PipelinePhases.DiscoveryName,
            contextChunks: outlineChunks);

        string effectiveCacheKey = composed.Proof.SessionPrefixHash;
        var cacheExpectation = outlineChunks is { Chunks.Count: > 0 }
            ? DiscoveryOutlineCacheTracker.Shared.Track(cacheKey, composed.Messages, DateTimeOffset.UtcNow,
                toolTokens: composed.Composition.Segments.FirstOrDefault(s => s.Id == "T0")?.EstimatedTokens ?? 0)
            : null;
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

        // A requisition whose JSON was salvaged from an EOF truncation carries a
        // silently shortened file list; re-dispatch once instead of hydrating a
        // partial context. Small repairable mistakes (unescaped quotes, commas)
        // never trigger this — only a closed unterminated string literal does.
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
                phaseName: dispatchPhaseName);

            TokenUsageInfo? lastUsage = null;
            while (await result.ProgressReader.WaitToReadAsync(ct))
            {
                while (result.ProgressReader.TryRead(out var chunk))
                {
                    if (chunk.Usage != null)
                    {
                        lastUsage = chunk.Usage;
                    }
                }
            }

            sw.Stop();
            usage = SumUsage(usage, lastUsage);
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
                    composed.Composition,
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
                var truncated = JsonStabilizer.RequiredEofTruncationRepair(result.Content);
                if (!truncated || attempt >= maxAttempts)
                {
                    var files = parsed?.RequiredFiles ?? Array.Empty<string>();
                    var truncationNote = truncated ? " (accepted EOF-truncated requisition after retry)" : string.Empty;
                    var log = $"[{DateTime.Now:HH:mm:ss.fff}] [PHASE 0 HYDRATION] ({effectiveProfile.ProfileName}) Requisitioned {files.Count} files in {sw.Elapsed.TotalSeconds:0.00}s ({parsed?.Intent}){truncationNote}";
                    return new DiscoveryResult(files, parsed?.UsageSymbols ?? Array.Empty<string>(), log, composed.Composition, usage, Succeeded: true, CacheLog: cacheLog);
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
                composed.Composition,
                usage,
                Succeeded: false,
                FailureReason: "Failed to deserialize balanced FileRequisitionSchema from model output.",
                CacheLog: cacheLog);
        }
    }

    /// <summary>The usage of two calls added up (the later call's IsFinal kept); either may be missing.</summary>
    internal static TokenUsageInfo? SumUsage(TokenUsageInfo? total, TokenUsageInfo? next) =>
        total == null ? next
        : next == null ? total
        : new TokenUsageInfo(
            total.InputTokens + next.InputTokens,
            total.OutputTokens + next.OutputTokens,
            total.TotalTokens + next.TotalTokens,
            total.CachedTokens + next.CachedTokens,
            next.IsFinal);

    /// <summary>
    /// An explicit empty list (e.g. a task that only creates files) is a valid answer and must outscore a stray fragment
    /// that deserializes with no list at all (score 0 is rejected by the extractor).
    /// </summary>
    internal static int ScoreRequisition(FileRequisitionSchema r) => r.RequiredFiles == null ? 0 : r.RequiredFiles.Count + 1;
}
