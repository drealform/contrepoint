using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Threading;
using System.Threading.Tasks;
using WonderBuild.Core.Configuration;
using WonderBuild.Core.Llm;
using WonderBuild.Core.Llm.Schemas;
using WonderBuild.Core.Llm.Transport;

namespace WonderBuild.Benchmarking.Execution;

public sealed record BenchmarkTransportResponse(
    bool Succeeded,
    string Content,
    double ElapsedSeconds,
    double TtftSeconds,
    double GenerationTokensPerSec,
    int InputTokens,
    int OutputTokens,
    int CachedTokens,
    string? Error = null);

public delegate Task<BenchmarkTransportResponse> BenchmarkTransportDelegate(
    ModelProviderConfig profile,
    string? reasoningEffort,
    IReadOnlyList<LlmChatMessage> messages,
    StructuredOutputSpec? outputSpec,
    string phaseName,
    CancellationToken ct);

public static class BenchmarkTransport
{
    public static BenchmarkTransportDelegate CreateDefault(LlmServiceFactory llmFactory)
    {
        ArgumentNullException.ThrowIfNull(llmFactory);

        return async (profile, reasoningEffort, messages, outputSpec, phaseName, ct) =>
        {
            ArgumentNullException.ThrowIfNull(profile);
            ArgumentNullException.ThrowIfNull(messages);

            // Always construct a fresh uncached client from the draft profile so unsaved API key / URL / model edits apply.
            ILlmClient client;
            try
            {
                client = llmFactory.CreateUncachedClientForProfile(profile);
            }
            catch (Exception ex)
            {
                return new BenchmarkTransportResponse(
                    Succeeded: false,
                    Content: string.Empty,
                    ElapsedSeconds: 0,
                    TtftSeconds: 0,
                    GenerationTokensPerSec: 0,
                    InputTokens: 0,
                    OutputTokens: 0,
                    CachedTokens: 0,
                    Error: $"Could not initialize LLM client for profile '{profile.ProfileName}': {ex.Message}");
            }

            var sw = Stopwatch.StartNew();
            double ttftSeconds = -1;
            TokenUsageInfo? lastUsage = null;

            var attempt = await LlmTransportDispatcher.DispatchAttemptAsync(
                client: client,
                profile: profile,
                messages: messages,
                isFallback: false,
                reasoningEffort: reasoningEffort,
                output: outputSpec,
                cachedContentName: null,
                ct: ct,
                phaseName: phaseName,
                recordTelemetry: false,
                logToPromptsFile: false);

            while (await attempt.ProgressReader.WaitToReadAsync(ct))
            {
                while (attempt.ProgressReader.TryRead(out var chunk))
                {
                    if (ttftSeconds < 0 && !string.IsNullOrEmpty(chunk.Chunk))
                    {
                        ttftSeconds = sw.Elapsed.TotalSeconds;
                    }

                    if (chunk.Usage != null)
                    {
                        lastUsage = chunk.Usage;
                    }
                }
            }

            sw.Stop();
            double totalSec = Math.Round(sw.Elapsed.TotalSeconds, 2, MidpointRounding.AwayFromZero);
            double effectiveTtft = Math.Round(ttftSeconds >= 0 ? ttftSeconds : totalSec, 2, MidpointRounding.AwayFromZero);
            int inTokens = lastUsage?.InputTokens ?? TokenEstimator.EstimateTokens(messages);
            int outTokens = lastUsage?.OutputTokens ?? TokenEstimator.EstimateTokens(attempt.Content);
            int cachedTokens = lastUsage?.CachedTokens ?? 0;

            double genWindow = profile.UseStreaming ? Math.Max(0.1, totalSec - effectiveTtft) : Math.Max(0.1, totalSec);
            double tokPerSec = totalSec >= 0.1 && outTokens > 0
                ? Math.Round(outTokens / genWindow, 1, MidpointRounding.AwayFromZero)
                : 0.0;

            return new BenchmarkTransportResponse(
                Succeeded: attempt.Succeeded && attempt.LastError == null,
                Content: attempt.Content,
                ElapsedSeconds: totalSec,
                TtftSeconds: effectiveTtft,
                GenerationTokensPerSec: tokPerSec,
                InputTokens: inTokens,
                OutputTokens: outTokens,
                CachedTokens: cachedTokens,
                Error: attempt.LastError?.Message);
        };
    }
}
