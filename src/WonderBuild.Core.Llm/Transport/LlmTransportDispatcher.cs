using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Channels;
using System.Threading.Tasks;
using WonderBuild.Core.Configuration;
using WonderBuild.Core.Llm.Logging;
using WonderBuild.Core.Telemetry;

namespace WonderBuild.Core.Llm.Transport;

public static class LlmTransportDispatcher
{
    // A streamed chunk's ContentSnapshot is rebuilt at most this often (the UI shows progress every 50 ms too): copying
    // the whole answer on every chunk made each call allocate quadratically in the answer's length.
    private static readonly TimeSpan SnapshotInterval = TimeSpan.FromMilliseconds(50);

    public static Task<TransportAttemptResult> DispatchAttemptAsync(
        ILlmClient client,
        ModelProviderConfig profile,
        IReadOnlyList<LlmChatMessage> messages,
        bool isFallback,
        string? reasoningEffort,
        StructuredOutputSpec? output = null,
        string? cachedContentName = null,
        CancellationToken ct = default,
        string? phaseName = null,
        bool keepChat = false,
        string? continueChat = null,
        int reusedChatTokens = 0,
        bool recordTelemetry = true,
        bool logToPromptsFile = true,
        string? phaseId = null)
    {
        string correlationId = Guid.NewGuid().ToString("N")[..8];
        var responseBuilder = new StringBuilder();
        var progressChannel = Channel.CreateUnbounded<PromptExecutionProgress>(
            new UnboundedChannelOptions { SingleReader = true, SingleWriter = true });

        var channelWriter = progressChannel.Writer;
        var request = BuildTransportRequest(messages, profile, reasoningEffort, output, cachedContentName, keepChat, continueChat);
        string? chatHandle = null;

        var sentMessages = request.Messages;
        int sentTokens = TokenEstimator.EstimateTokens(sentMessages);
        // A continued proxy chat already holds the context this request leaves out. The gateway reports no usage, so
        // that part counts as cached input: the call's figures then read like an API call that resends it from a cache.
        int reusedTokens = request.ContinueChat != null ? Math.Max(0, reusedChatTokens) : 0;
        int estimatedInputTokens = sentTokens + reusedTokens;
        bool providerReportedUsage = false;
        int payloadBytes = sentMessages.Sum(m => 
            Encoding.UTF8.GetByteCount(m.Content) + 
            (m.Attachments?.Sum(a => (int)a.ByteLength) ?? 0));

        int runningOutputTokens = 0;
        TokenUsageInfo? lastUsage = new(estimatedInputTokens, 0, estimatedInputTokens, reusedTokens, HeldByChatTokens: reusedTokens);

        // 1. Log full prompt with AST, file sources, and attachments to the separate prompts log
        if (logToPromptsFile)
        {
            LlmPayloadLogger.LogPromptDispatched(
                correlationId,
                profile,
                LlmServiceFactory.ResolveEndpoint(profile),
                output?.SchemaType.Name,
                sentTokens,
                payloadBytes,
                sentMessages,
                request.Output,
                client.SendsTools(request));
        }

        // 2. Log condensed dispatch notice to the main log
        LlmPayloadLogger.LogDispatchSummaryToMainLog(
            correlationId,
            profile,
            output?.SchemaType.Name,
            sentTokens,
            sentMessages);

        EmitDispatchHeader(channelWriter, profile, sentMessages, isFallback, reasoningEffort, output, cachedContentName, sentTokens, payloadBytes, lastUsage, request, reusedTokens, correlationId);

        var attemptResult = new TransportAttemptResult(false, null, progressChannel.Reader, responseBuilder);

        _ = Task.Run(async () =>
        {
            var stopwatch = Stopwatch.StartNew();
            int chunkCount = 0;
            // Chunks that carry model output (IsContent, reasoning included); only these disarm the stall timer and set TTFT.
            int contentChunks = 0;
            // Chunks that carry part of the answer (IsAnswer); only these make the attempt succeed.
            int answerChunks = 0;
            long ttftMs = -1;
            Exception? caughtError = null;
            TimeSpan? stallTimeout = profile.UseStreaming ? profile.GetStallTimeout() : null;
            // Cancels the provider call when no first content chunk arrives in time; disarmed by the first content chunk.
            // The timer runs on the profile's stall clock (the system clock outside tests).
            using var stallTimer = new CancellationTokenSource(Timeout.InfiniteTimeSpan, profile.GetStallClock());
            using var stallCts = CancellationTokenSource.CreateLinkedTokenSource(ct, stallTimer.Token);
            if (stallTimeout is { } armed) stallTimer.CancelAfter(armed);

            try
            {
                if (profile.UseStreaming)
                {
                    // INVARIANT: between rebuilds a chunk carries the previous snapshot, which may not hold its own Chunk yet;
                    // the first answer text, a replacement, an error and the closing progress always carry the whole text.
                    var snapshotClock = profile.GetStallClock();
                    string snapshot = string.Empty;
                    long snapshotTakenAt = 0;
                    await foreach (var streamChunk in client.GenerateStreamWithUsageAsync(request, stallCts.Token).WithCancellation(stallCts.Token))
                    {
                        chunkCount++;
                        bool isFirstContent = false;
                        if (IsContent(streamChunk) && ++contentChunks == 1)
                        {
                            isFirstContent = true;
                            ttftMs = stopwatch.ElapsedMilliseconds;
                            stallTimer.CancelAfter(Timeout.InfiniteTimeSpan);
                        }
                        if (IsAnswer(streamChunk)) answerChunks++;

                        if (streamChunk.Usage != null)
                        {
                            providerReportedUsage = true;
                            // Stamped with this call's id: a provider's final usage (Claude marks it IsFinal) is passed on
                            // with this chunk and again at completion, and the run counts a call once by its id.
                            lastUsage = streamChunk.Usage with { CallId = correlationId };
                        }
                        else if (!string.IsNullOrEmpty(streamChunk.Text))
                        {
                            runningOutputTokens += (streamChunk.Text.Length + 3) / 4;
                            lastUsage = new TokenUsageInfo(estimatedInputTokens, runningOutputTokens, estimatedInputTokens + runningOutputTokens,
                                lastUsage.CachedTokens, HeldByChatTokens: lastUsage.HeldByChatTokens);
                        }

                        if (!string.IsNullOrEmpty(streamChunk.Text) && !streamChunk.IsReasoning)
                        {
                            responseBuilder.Append(streamChunk.Text);
                        }

                        if (streamChunk.ChatHandle != null) chatHandle = streamChunk.ChatHandle;
                        if (streamChunk.StopReason != null) attemptResult.StopReason = streamChunk.StopReason;

                        if (streamChunk.ReplacementContent != null)
                        {
                            ReplaceStreamedText(channelWriter, responseBuilder, streamChunk.ReplacementContent, isFallback, profile.ProfileName, correlationId, lastUsage);
                            snapshot = streamChunk.ReplacementContent;
                            snapshotTakenAt = snapshotClock.GetTimestamp();
                            continue;
                        }

                        if (responseBuilder.Length != snapshot.Length &&
                            (snapshot.Length == 0 || snapshotClock.GetElapsedTime(snapshotTakenAt) >= SnapshotInterval))
                        {
                            snapshot = responseBuilder.ToString();
                            snapshotTakenAt = snapshotClock.GetTimestamp();
                        }

                        string? logMsg = streamChunk.LogMessage;
                        if (isFirstContent && string.IsNullOrEmpty(logMsg))
                        {
                            logMsg = $"[{DateTime.Now:HH:mm:ss.fff}] [STREAM] First token received (TTFT: {ttftMs}ms). Receiving stream...";
                        }

                        channelWriter.TryWrite(new PromptExecutionProgress(
                            snapshot,
                            IsFallback: isFallback,
                            ActiveProfile: profile.ProfileName,
                            Usage: lastUsage,
                            Chunk: streamChunk.Text,
                            LogMessage: logMsg,
                            IsReasoningChunk: streamChunk.IsReasoning
                        ));
                    }

                    if (contentChunks == 0)
                    {
                        // OpenAI-compatible clients drop provider error frames (e.g. a gateway timeout) and simply end the stream;
                        // others end it after only a handshake log or a usage report.
                        throw new InvalidOperationException(
                            $"Provider stream ended without any content after {stopwatch.Elapsed.TotalSeconds:F1}s ({chunkCount} chunks without output, no error). See the provider's own log for the cause.");
                    }

                    if (answerChunks == 0)
                    {
                        // A thinking model that stops after its reasoning (e.g. at the output limit) leaves no answer.
                        throw new InvalidOperationException(
                            $"Provider stream ended after reasoning only, without an answer, after {stopwatch.Elapsed.TotalSeconds:F1}s ({chunkCount} chunks, no error). See the provider's own log for the cause.");
                    }
                }
                else
                {
                    channelWriter.TryWrite(new PromptExecutionProgress(
                        responseBuilder.ToString(),
                        StatusMessage: $"Waiting for {profile.ModelName} response...",
                        IsFallback: isFallback,
                        ActiveProfile: profile.ProfileName,
                        Usage: lastUsage,
                        LogMessage: $"[{DateTime.Now:HH:mm:ss.fff}] [NON-STREAMING] Dispatched to {LlmServiceFactory.ResolveEndpoint(profile)}."
                    ));

                    var response = await client.GenerateAsync(request, ct);
                    chatHandle = response.ChatHandle;
                    attemptResult.StopReason = response.StopReason;
                    bool hasAnswer = !string.IsNullOrEmpty(response.Content);
                    if (hasAnswer)
                    {
                        responseBuilder.Append(response.Content);
                        runningOutputTokens = response.CompletionTokens ?? TokenEstimator.EstimateTokens(response.Content);
                    }

                    providerReportedUsage = response.PromptTokens != null;
                    bool chatHeld = response.CachedTokens == null && !providerReportedUsage;
                    int cachedTokens = response.CachedTokens ?? (chatHeld ? reusedTokens : 0);
                    lastUsage = new TokenUsageInfo(
                        response.PromptTokens ?? estimatedInputTokens,
                        response.CompletionTokens ?? runningOutputTokens,
                        (response.PromptTokens ?? estimatedInputTokens) + (response.CompletionTokens ?? runningOutputTokens),
                        cachedTokens,
                        HeldByChatTokens: chatHeld ? reusedTokens : 0);

                    chunkCount = 1;
                    contentChunks = hasAnswer ? 1 : 0;
                    answerChunks = hasAnswer ? 1 : 0;
                    if (!hasAnswer)
                    {
                        throw new InvalidOperationException(
                            $"Provider returned an empty non-streaming response after {stopwatch.Elapsed.TotalSeconds:F1}s (no error). See the provider's own log for the cause.");
                    }

                    channelWriter.TryWrite(new PromptExecutionProgress(
                        responseBuilder.ToString(),
                        IsFallback: isFallback,
                        ActiveProfile: profile.ProfileName,
                        Usage: lastUsage,
                        Chunk: response.Content,
                        LogMessage: $"[{DateTime.Now:HH:mm:ss.fff}] [NON-STREAMING] Response received in {stopwatch.ElapsedMilliseconds}ms."
                    ));

                    // A stream says so itself (OutputLimitNotice.Chunk); without streaming the run's log is told here.
                    if (attemptResult.CutAtOutputLimit)
                    {
                        channelWriter.TryWrite(new PromptExecutionProgress(
                            responseBuilder.ToString(),
                            IsFallback: isFallback,
                            ActiveProfile: profile.ProfileName,
                            Usage: lastUsage,
                            LogMessage: Providers.OutputLimitNotice.Text(client.ProviderId, response.StopReason)));
                    }
                }

                stopwatch.Stop();
                if (answerChunks > 0 && caughtError == null)
                {
                    // 1. Log full response to separate prompts log
                    if (logToPromptsFile)
                    {
                        LlmPayloadLogger.LogResponseReceived(
                            correlationId,
                            profile.ProfileName,
                            profile.ModelName,
                            stopwatch.Elapsed,
                            chunkCount,
                            lastUsage,
                            responseBuilder.ToString());
                    }

                    // 2. Emit condensed logic log to main log and UI progress
                    EmitCompletionLog(channelWriter, responseBuilder, stopwatch, chunkCount, lastUsage, isFallback, profile.ProfileName, correlationId, attemptResult.CutAtOutputLimit);
                }
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                stopwatch.Stop();
                attemptResult.Succeeded = false;
                attemptResult.LastError = new OperationCanceledException(ct);
                if (logToPromptsFile)
                {
                    LlmPayloadLogger.LogResponseCancelled(correlationId, profile.ProfileName, profile.ModelName, stopwatch.Elapsed);
                }
            }
            catch (Exception ex)
            {
                stopwatch.Stop();
                // Provider rejections carry their reason in the response body; surface it as the error every phase reports.
                Exception error = ex switch
                {
                    // Clients surface the cancelled call differently (TaskCanceledException, IOException); any of them is the stall.
                    _ when stallTimeout is { } stalled && contentChunks == 0 && stallCts.IsCancellationRequested && !ct.IsCancellationRequested
                        => new LlmStallTimeoutException(profile.ProfileName, stalled),
                    System.ClientModel.ClientResultException clientError => LlmProviderRequestException.FromClientResult(clientError),
                    _ => ex
                };
                caughtError = error;
                attemptResult.Succeeded = false;
                attemptResult.LastError = error;
                if (logToPromptsFile)
                {
                    LlmPayloadLogger.LogResponseError(correlationId, profile.ProfileName, profile.ModelName, stopwatch.Elapsed, error, responseBuilder.ToString());
                }
                Serilog.Log.Warning(
                    "[LlmTransport] API Failed ({ProfileName}, ID: {CorrelationId}) after {Elapsed:F2}s: {ErrorMessage}{RawBody}",
                    profile.ProfileName, correlationId, stopwatch.Elapsed.TotalSeconds, error.Message,
                    error is LlmProviderRequestException { RawBody: { } body } ? $"\nBody: {body}" : string.Empty);

                channelWriter.TryWrite(new PromptExecutionProgress(
                    responseBuilder.ToString(),
                    IsFallback: isFallback,
                    ActiveProfile: profile.ProfileName,
                    Usage: lastUsage,
                    LogMessage: $"[{DateTime.Now:HH:mm:ss.fff}] [API ERROR] {error.Message} (Elapsed: {stopwatch.ElapsedMilliseconds}ms)"
                ));
            }
            finally
            {
                if (caughtError == null && !ct.IsCancellationRequested && answerChunks > 0)
                {
                    attemptResult.Succeeded = true;
                    attemptResult.LastError = null;
                    attemptResult.ChatHandle = chatHandle;
                }

                // Telemetry must never keep the stream open: the consumer waits for Complete().
                try
                {
                    if (recordTelemetry)
                    {
                        long finalTtfs = ttftMs > 0 ? ttftMs : stopwatch.ElapsedMilliseconds;
                        long totalElapsed = stopwatch.ElapsedMilliseconds;
                        int inTok = lastUsage?.InputTokens ?? estimatedInputTokens;
                        int outTok = lastUsage?.OutputTokens ?? runningOutputTokens;
                        int cchTok = lastUsage?.CachedTokens ?? 0;
                        LlmUsageScope.Record(inTok, outTok, cchTok);
                        // Ingestion is what the provider was sent, not what the continued chat already held.
                        int ingestedTok = providerReportedUsage ? inTok : Math.Max(0, inTok - reusedTokens);
                        double ingestSpeed = finalTtfs > 0 ? (ingestedTok / (finalTtfs / 1000.0)) : 0;
                        long genElapsed = Math.Max(1, totalElapsed - finalTtfs);
                        // Rates sampled over sub-100ms windows are numerically meaningless (e.g. 62 tokens in ~1ms reads as 62,000 tok/s); report 0 instead
                        double genSpeed = profile.UseStreaming
                            ? (genElapsed >= 100 ? outTok / (genElapsed / 1000.0) : 0)
                            : (totalElapsed >= 100 ? outTok / (totalElapsed / 1000.0) : 0);

                        string dispatchPhase = phaseName ?? output?.SchemaType.Name ?? "Consultation";
                        bool isCancelled = ct.IsCancellationRequested;

                        var telemetry = new LlmDispatchTelemetry(
                            Guid.NewGuid(),
                            DateTime.UtcNow,
                            PhaseName: dispatchPhase,
                            ProfileName: profile.ProfileName,
                            ModelName: profile.ModelName,
                            Endpoint: LlmServiceFactory.ResolveEndpoint(profile),
                            IsFallback: isFallback,
                            TtfsMs: finalTtfs,
                            TotalElapsedMs: totalElapsed,
                            InputTokens: inTok,
                            OutputTokens: outTok,
                            CachedTokens: cchTok,
                            IngestionTokensPerSec: ingestSpeed,
                            GenerationTokensPerSec: genSpeed,
                            WasSuccessful: caughtError == null && !isCancelled && answerChunks > 0,
                            ErrorMessage: isCancelled ? "Request was cancelled." : caughtError?.Message,
                            WasCancelled: isCancelled,
                            ReasoningEffort: request.ReasoningEffort,
                            OutputMode: request.Output == null ? LlmOutputModes.Text : request.UseToolCall ? LlmOutputModes.Tools : LlmOutputModes.Json,
                            UsageLimits: client.LatestUsageLimits,
                            PhaseId: phaseId
                        );

                        SystemHealthTelemetryStore.Instance.RecordLlmDispatch(telemetry);
                    }
                }
                catch (Exception telemetryError)
                {
                    Serilog.Log.Error(telemetryError, "[LLM] Recording dispatch telemetry failed");
                }
                finally
                {
                    channelWriter.Complete();
                }
            }
            // INVARIANT: not ct. A token already cancelled would skip the delegate, so its finally would never complete
            // the channel and readers waiting without a token would hang; the delegate observes ct itself.
        }, CancellationToken.None);

        return Task.FromResult(attemptResult);
    }

    /// <summary>
    /// Whether <paramref name="chunk"/> carries model output: streamed text (answer, tool-call arguments, or reasoning,
    /// since a thinking model is producing tokens) or the provider's final answer. Log-only chunks (e.g. Gemini's
    /// "[HTTP 200 OK]" handshake) and usage-only chunks (e.g. Claude's final usage report) are not output.
    /// </summary>
    internal static bool IsContent(LlmStreamChunk chunk) =>
        !string.IsNullOrEmpty(chunk.Text) || !string.IsNullOrEmpty(chunk.ReplacementContent);

    /// <summary>
    /// Whether <paramref name="chunk"/> carries part of the answer: streamed text that is not reasoning, or the provider's
    /// final answer. A stream succeeds only with at least one; reasoning alone is output (<see cref="IsContent"/>) but no answer.
    /// </summary>
    internal static bool IsAnswer(LlmStreamChunk chunk) =>
        (!string.IsNullOrEmpty(chunk.Text) && !chunk.IsReasoning) || !string.IsNullOrEmpty(chunk.ReplacementContent);

    internal static LlmRequest BuildTransportRequest(
        IReadOnlyList<LlmChatMessage> messages,
        ModelProviderConfig profile,
        string? reasoningEffort,
        StructuredOutputSpec? output,
        string? cachedContentName,
        bool keepChat = false,
        string? continueChat = null)
    {
        if (continueChat != null && !profile.KeepProxyChats)
        {
            throw new InvalidOperationException($"Profile '{profile.ProfileName}' does not keep proxy chats, so it cannot continue one.");
        }

        bool structured = output != null;
        // A continued chat gets only the follow-up: the gateway would send a tool manifest as chat text.
        bool useTool = structured
            ? StructuredOutputInstructions.UsesToolCall(profile, output, reasoningEffort)
            : continueChat == null && profile.UsesForcedToolChoice(reasoningEffort);

        IReadOnlyList<LlmChatMessage> requestMessages = StructuredOutputInstructions.AsSent(messages, profile, output, reasoningEffort);

        return new LlmRequest(
            Messages: requestMessages,
            ModelOverride: profile.ModelName,
            Temperature: profile.Temperature,
            MaxTokens: profile.MaxOutputTokens,
            ReasoningEffort: profile.PassReasoningEffort ? reasoningEffort : null,
            CachedContentName: cachedContentName,
            Output: output,
            UseToolCall: useTool,
            // INVARIANT: gateway fields only for a profile that keeps proxy chats; other APIs reject unknown fields.
            KeepChat: keepChat && profile.KeepProxyChats,
            ContinueChat: continueChat,
            ReplaceOk: profile.KeepProxyChats && profile.UseStreaming,
            AnyTool: useTool && PromptCacheShape.ContinuesPhase1(profile, reasoningEffort));
    }

    /// <summary>
    /// The provider's final answer replaces the streamed text (the gateway replaced text it had already streamed):
    /// the call's content becomes that answer, and consumers that build text from chunks take it from the snapshot.
    /// </summary>
    private static void ReplaceStreamedText(
        ChannelWriter<PromptExecutionProgress> writer,
        StringBuilder responseBuilder,
        string replacement,
        bool isFallback,
        string profileName,
        string correlationId,
        TokenUsageInfo usage)
    {
        int streamedLength = responseBuilder.Length;
        responseBuilder.Clear().Append(replacement);
        Serilog.Log.Information(
            "[LlmTransport] Streamed text was corrected by the provider's final answer ({ProfileName}, ID: {CorrelationId}): {StreamedChars} chars streamed, {FinalChars} final.",
            profileName, correlationId, streamedLength, replacement.Length);
        writer.TryWrite(new PromptExecutionProgress(
            replacement,
            IsFallback: isFallback,
            ActiveProfile: profileName,
            Usage: usage,
            LogMessage: $"[{DateTime.Now:HH:mm:ss.fff}] [STREAM] Streamed text was corrected by the provider's final answer ({streamedLength} chars streamed, {replacement.Length} final).",
            ReplacesContent: true));
    }

    private static void EmitDispatchHeader(
        ChannelWriter<PromptExecutionProgress> writer,
        ModelProviderConfig profile,
        IReadOnlyList<LlmChatMessage> messages,
        bool isFallback,
        string? reasoningEffort,
        StructuredOutputSpec? output,
        string? cachedContentName,
        int inputTokens,
        int bytes,
        TokenUsageInfo usage,
        LlmRequest request,
        int reusedTokens,
        string correlationId)
    {
        var sb = new StringBuilder();
        // The id pairs this block with its "API COMPLETED" block (the Diagnostics tab folds them into one call).
        sb.AppendLine($"[{DateTime.Now:HH:mm:ss.fff}] === API DISPATCH START (ID: {correlationId}) ===");
        sb.AppendLine($"Profile: {profile.ProfileName} | Model: {profile.ModelName} | Endpoint: {LlmServiceFactory.ResolveEndpoint(profile)}");
        sb.AppendLine($"Thinking: {(profile.PassReasoningEffort ? reasoningEffort ?? "off" : "disabled")} | Schema: {output?.SchemaType.Name ?? "Standard"} | CachedContent: {cachedContentName ?? "None"}");
        sb.AppendLine($"Payload: ~{inputTokens:N0} tokens ({bytes / 1024.0:0.0} KB across {messages.Count} messages)");
        if (request.ContinueChat != null)
        {
            sb.AppendLine(reusedTokens > 0
                ? $"Proxy chat: continue {request.ContinueChat} (holds ~{reusedTokens:N0} tokens of context, counted as cached)"
                : $"Proxy chat: continue {request.ContinueChat}");
        }
        else if (request.KeepChat) sb.AppendLine("Proxy chat: keep");

        writer.TryWrite(new PromptExecutionProgress(string.Empty, IsFallback: isFallback, ActiveProfile: profile.ProfileName, Usage: usage, LogMessage: sb.ToString().TrimEnd()));
    }

    private static void EmitCompletionLog(
        ChannelWriter<PromptExecutionProgress> writer,
        StringBuilder responseBuilder,
        Stopwatch sw,
        int chunks,
        TokenUsageInfo usage,
        bool isFallback,
        string profileName,
        string correlationId,
        bool cutAtOutputLimit)
    {
        var rawResponse = responseBuilder.ToString();
        var logicSummary = LlmPayloadCondenser.CondenseResponse(rawResponse);

        var log = $"[{DateTime.Now:HH:mm:ss.fff}] === API COMPLETED (ID: {correlationId}) ===\n" +
                  $"Elapsed: {sw.Elapsed.TotalSeconds:F2}s | Chunks: {chunks} | Tokens: In={usage.InputTokens:N0}, Out={usage.OutputTokens:N0}, Cached={usage.CachedTokens:N0}\n" +
                  $"--- LOGIC SUMMARY ---\n{logicSummary}\n" +
                  $"========================";

        Serilog.Log.Information(
            "[LlmTransport] API Completed ({ProfileName}, ID: {CorrelationId}): Elapsed={Elapsed:F2}s, Chunks={Chunks}, Tokens: In={InTokens:N0}, Out={OutTokens:N0}, Cached={CachedTokens:N0}.\n--- LOGIC SUMMARY ---\n{Summary}",
            profileName,
            correlationId,
            sw.Elapsed.TotalSeconds,
            chunks,
            usage.InputTokens,
            usage.OutputTokens,
            usage.CachedTokens,
            logicSummary);

        writer.TryWrite(new PromptExecutionProgress(rawResponse, IsFallback: isFallback, ActiveProfile: profileName, Usage: usage with { IsFinal = true, CallId = correlationId }, LogMessage: log,
            CutAtOutputLimit: cutAtOutputLimit));
    }
}
