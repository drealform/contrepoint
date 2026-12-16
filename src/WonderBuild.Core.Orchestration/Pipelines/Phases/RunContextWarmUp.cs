using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using WonderBuild.Core.Llm;
using WonderBuild.Core.Orchestration.PromptCache;
using WonderBuild.Core.Telemetry;

namespace WonderBuild.Core.Orchestration.Pipelines.Phases;

/// <summary>
/// The prompt-cache warm-up (<see cref="ModelProviderConfig.WarmRunContextCache"/>): a request of the shared start of
/// Phase 1 and Phase 2 (every message before Phase 1's own last one) with one output token. Some providers reuse an
/// earlier request only up to where it ended (Meta's API, measured 2026-12-10: a shared start inside a longer request is
/// reused at random points or not at all), so Phase 1 and every Phase 2 call extend this request instead. Phase 1 waits for
/// it (DesignStage.WarmUpAsync).
/// </summary>
public static class RunContextWarmUp
{
    /// <summary>
    /// The warm-up request for Phase 1's <paramref name="composedMessages"/>, or null when there is no shared start. Sent as
    /// is: the transport's own request building joins the JSON instruction to the last user message, which here is the
    /// run context, and the start would then no longer match. INVARIANT: the same model, temperature, thinking level,
    /// response format and cache key as Phase 1 and Phase 2, which the provider's cache counts.
    /// </summary>
    public static LlmRequest? Build(
        ModelProviderConfig profile, IReadOnlyList<LlmChatMessage> composedMessages, StructuredOutputSpec? output,
        string? reasoningEffort, string? cacheKey)
    {
        ArgumentNullException.ThrowIfNull(profile);
        ArgumentNullException.ThrowIfNull(composedMessages);
        if (composedMessages.Count < 2) return null;
        return ForPrefix(profile, composedMessages.Take(composedMessages.Count - 1).ToList(), output, reasoningEffort, cacheKey);
    }

    /// <summary>
    /// The warm-up request for <paramref name="prefix"/>, a start later requests repeat unchanged; null when it holds no
    /// user message. Sent as is (see <see cref="Build"/>).
    /// </summary>
    public static LlmRequest? ForPrefix(
        ModelProviderConfig profile, IReadOnlyList<LlmChatMessage> prefix, StructuredOutputSpec? output,
        string? reasoningEffort, string? cacheKey)
    {
        ArgumentNullException.ThrowIfNull(profile);
        ArgumentNullException.ThrowIfNull(prefix);
        var shared = prefix.ToList();
        if (!shared.Any(m => m.Role == LlmRole.User)) return null;

        return new LlmRequest(
            Messages: shared,
            ModelOverride: profile.ModelName,
            Temperature: profile.Temperature,
            ReasoningEffort: profile.PassReasoningEffort ? reasoningEffort : null,
            MaxTokens: 1,
            CachedContentName: cacheKey,
            Output: output,
            UseToolCall: false);
    }

    /// <summary>How long a phase waits for its warm-up at most; a slower one only leaves that phase uncached.</summary>
    public static readonly TimeSpan MaxWait = TimeSpan.FromSeconds(15);

    /// <summary>A fingerprint of <paramref name="messages"/>: equal only for the same roles and texts in the same order.</summary>
    public static string PrefixHash(IReadOnlyList<LlmChatMessage> messages)
    {
        ArgumentNullException.ThrowIfNull(messages);
        var text = string.Join("\u0001", messages.Select(m => $"{m.Role}\u0002{m.Content}"));
        return Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(text)));
    }

    /// <summary>
    /// Phase 0's warm-up prefix: the messages before the outline (system, knowledge) and the outline's base chunks, the
    /// ones sent before any update was appended. Later Phase 0s keep those chunks byte-identical
    /// (<see cref="DiscoveryOutlineChunker.Arrange"/>) and add updates, the closing and the task after them, so they extend
    /// this prefix. Null when the layout is not that (no chunks, no base chunk).
    /// </summary>
    public static IReadOnlyList<LlmChatMessage>? OutlinePrefix(IReadOnlyList<LlmChatMessage> composedMessages, ArrangedOutline arranged)
    {
        ArgumentNullException.ThrowIfNull(composedMessages);
        ArgumentNullException.ThrowIfNull(arranged);
        var chunks = arranged.Chunks.Chunks;
        var entries = arranged.Order.Entries;
        int updatesAt = entries.ToList().IndexOf(DiscoveryOutlineChunker.UpdatesHeader);
        int baseEnd = updatesAt >= 0 ? updatesAt : entries.Count;
        int baseChunks = arranged.Order.Cuts.Count(c => c <= baseEnd);
        // The composer leaves out empty chunks; one message per chunk it kept, then the task's own message last.
        int sentChunks = chunks.Count(c => !string.IsNullOrWhiteSpace(c));
        int sentBase = chunks.Take(baseChunks).Count(c => !string.IsNullOrWhiteSpace(c));
        int leading = composedMessages.Count - 1 - sentChunks;
        if (sentBase == 0 || leading < 1) return null;
        return composedMessages.Take(leading + sentBase).ToList();
    }

    /// <summary>
    /// Sends <paramref name="request"/> and logs what the provider read and cached; true when it answered. Never throws:
    /// a warm-up that fails only leaves the requests after it uncached, as without it. An answered or failed warm-up is
    /// in Health as <paramref name="phaseName"/> (id <see cref="LlmDispatchPhases.WarmUp"/>); a cancelled one is not.
    /// </summary>
    public static async Task<bool> SendAsync(ILlmClient client, ModelProviderConfig profile, LlmRequest request, CancellationToken ct,
        string label = "PHASE 1 WARM-UP", string phaseName = Phase1Name)
    {
        ArgumentNullException.ThrowIfNull(client);
        ArgumentNullException.ThrowIfNull(profile);
        ArgumentNullException.ThrowIfNull(request);
        var sw = Stopwatch.StartNew();
        try
        {
            int? input = null, cached = null, output = null;
            if (profile.UseStreaming)
            {
                await foreach (var chunk in client.GenerateStreamWithUsageAsync(request, ct).WithCancellation(ct).ConfigureAwait(false))
                {
                    if (chunk.Usage is { } usage) (input, cached, output) = (usage.InputTokens, usage.CachedTokens, usage.OutputTokens);
                }
            }
            else
            {
                var response = await client.GenerateAsync(request, ct).ConfigureAwait(false);
                (input, cached, output) = (response.PromptTokens, response.CachedTokens, response.CompletionTokens);
            }

            Serilog.Log.Information(
                "[{Label}] {Profile}: sent the shared start ({Messages} messages) in {Elapsed:0.00}s: In={In}, Cached={Cached}, Out={Out}.",
                label, profile.ProfileName, request.Messages.Count, sw.Elapsed.TotalSeconds, input, cached, output);
            Record(client, profile, request, phaseName, sw.ElapsedMilliseconds, input ?? 0, output ?? 0, cached ?? 0, error: null);
            return true;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            return false; // The run was cancelled; nothing to warm.
        }
        catch (Exception ex)
        {
            Serilog.Log.Warning("[{Label}] {Profile}: the warm-up failed after {Elapsed:0.00}s, so the requests after it run uncached: {Error}",
                label, profile.ProfileName, sw.Elapsed.TotalSeconds, ex.Message);
            Record(client, profile, request, phaseName, sw.ElapsedMilliseconds, 0, 0, 0, ex.Message);
            return false;
        }
    }

    public const string Phase0Name = "Phase 0: Warm-up";
    public const string Phase1Name = "Phase 1: Warm-up";

    /// <summary>The warm-up's Health entry; never throws, as the warm-up itself.</summary>
    private static void Record(ILlmClient client, ModelProviderConfig profile, LlmRequest request, string phaseName,
        long elapsedMs, int input, int output, int cached, string? error)
    {
        try
        {
            SystemHealthTelemetryStore.Instance.RecordLlmDispatch(new LlmDispatchTelemetry(
                Guid.NewGuid(), DateTime.UtcNow, phaseName, profile.ProfileName, profile.ModelName,
                LlmServiceFactory.ResolveEndpoint(profile), IsFallback: false, TtfsMs: 0, TotalElapsedMs: elapsedMs,
                InputTokens: input, OutputTokens: output, CachedTokens: cached,
                IngestionTokensPerSec: 0, GenerationTokensPerSec: 0, WasSuccessful: error == null, ErrorMessage: error,
                ReasoningEffort: request.ReasoningEffort, OutputMode: request.Output == null ? LlmOutputModes.Text : LlmOutputModes.Json,
                UsageLimits: client.LatestUsageLimits, PhaseId: LlmDispatchPhases.WarmUp));
        }
        catch (Exception ex)
        {
            Serilog.Log.Error(ex, "[WARM-UP] Recording the warm-up in Health failed");
        }
    }
}
