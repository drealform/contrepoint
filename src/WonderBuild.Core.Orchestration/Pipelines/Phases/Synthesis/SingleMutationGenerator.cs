using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Channels;
using System.Threading.Tasks;
using WonderBuild.Core.Configuration;
using WonderBuild.Core.History;
using WonderBuild.Core.Llm.Schemas;
using WonderBuild.Core.Llm.PromptCache;
using WonderBuild.Core.Orchestration.Schemas;
using WonderBuild.Core.Prompts;

namespace WonderBuild.Core.Orchestration.Pipelines.Phases.Synthesis;

public sealed record MutationResultData(
    string Id,
    string CodeSnippet,
    TimeSpan Duration,
    TokenUsageInfo? Usage,
    bool Succeeded,
    string? Error,
    string? SearchAnchor = null,
    IReadOnlyList<string>? MissingFiles = null,
    string? GuardRejection = null);

public sealed class SingleMutationGenerator
{
    private readonly JsonSerializerOptions _jsonOptions;

    private readonly IPromptCatalog _prompts;
    private readonly bool _keepChats;
    private readonly TaskPromptSet _promptSet;

    /// <param name="keepChats">Keeps each call's proxy chat and reports it for the target (see MutationSynthesisPhase).</param>
    /// <param name="promptSet">The prompts added after the Task synthesis rules (a Bug run's); null for none.</param>
    public SingleMutationGenerator(JsonSerializerOptions jsonOptions, IPromptCatalog prompts, bool keepChats = false, TaskPromptSet? promptSet = null)
    {
        _jsonOptions = jsonOptions ?? throw new ArgumentNullException(nameof(jsonOptions));
        _prompts = prompts ?? throw new ArgumentNullException(nameof(prompts));
        _keepChats = keepChats;
        _promptSet = promptSet ?? TaskPromptSet.Task;
    }

    /// <summary>
    /// Synthesizes one mutation. A result rejected by <see cref="SynthesizedCodeGuard"/> is regenerated once with the
    /// rejection reason; a second rejection fails the mutation so defective code never reaches the editor.
    /// </summary>
    public async Task<MutationResultData> GenerateAsync(
        ILlmClient client,
        ModelProviderConfig profile,
        LedgerSnapshot ledger,
        RunSegment runSegment,
        string architecturalNotes,
        IReadOnlyDictionary<string, TargetChangeItem> planTargets,
        TargetChangeItem target,
        string userPrompt,
        IReadOnlyList<PromptAttachment>? attachments,
        string? cachedContentName,
        ChannelWriter<PromptExecutionProgress>? progressWriter,
        string? reasoningEffort,
        CancellationToken ct,
        RunChat? runChat = null,
        string? architecturalScope = null)
    {
        var first = await GenerateOnceAsync(client, profile, ledger, runSegment, architecturalNotes, planTargets, target,
            userPrompt, attachments, cachedContentName, progressWriter, reasoningEffort, rejectionFeedback: null, runChat, architecturalScope, ct);
        if (first.GuardRejection == null) return first;

        progressWriter?.TryWrite(new PromptExecutionProgress(
            string.Empty,
            $"Regenerating '{target.Id}' after a rejected result...",
            false,
            profile.ProfileName,
            LogMessage: $"[{DateTime.Now:HH:mm:ss.fff}] [MUTATION GUARD] Rejected '{target.Id}': {first.GuardRejection} Regenerating once."));

        var second = await GenerateOnceAsync(client, profile, ledger, runSegment, architecturalNotes, planTargets, target,
            userPrompt, attachments, cachedContentName, progressWriter, reasoningEffort, first.GuardRejection, runChat, architecturalScope, ct);

        var combined = second with { Duration = first.Duration + second.Duration, Usage = second.Usage ?? first.Usage };
        if (second.GuardRejection == null)
        {
            progressWriter?.TryWrite(new PromptExecutionProgress(string.Empty, StructuredPayload: ModelOutputEvent.Change(
                ModelOutputRecording.Regenerated(target.Id, first.GuardRejection))));
            return combined;
        }

        return combined with { Succeeded = false, CodeSnippet = string.Empty, Error = $"Rejected twice by synthesis guard: {second.GuardRejection}" };
    }

    private async Task<MutationResultData> GenerateOnceAsync(
        ILlmClient client,
        ModelProviderConfig profile,
        LedgerSnapshot ledger,
        RunSegment runSegment,
        string architecturalNotes,
        IReadOnlyDictionary<string, TargetChangeItem> planTargets,
        TargetChangeItem target,
        string userPrompt,
        IReadOnlyList<PromptAttachment>? attachments,
        string? cachedContentName,
        ChannelWriter<PromptExecutionProgress>? progressWriter,
        string? reasoningEffort,
        string? rejectionFeedback,
        RunChat? runChat,
        string? architecturalScope,
        CancellationToken ct)
    {
        if (target.Action.NeedsNoCode())
        {
            return new MutationResultData(
                target.Id,
                string.Empty,
                TimeSpan.Zero,
                null,
                true,
                null,
                string.Empty);
        }

        var sw = Stopwatch.StartNew();
        var targetScope = $"{MutationSynthesisPromptFormatter.BuildSynthesizerPrompt(_prompts, PromptIds.TaskSynthesisRoleSingle, _promptSet.SynthesisExtraId)}\n\n" +
                  $"Task Overview:\n{architecturalNotes}\n\n" +
                  $"{MutationSynthesisPromptFormatter.FormatTargetBlock(_prompts, target, planTargets)}" +
                  (rejectionFeedback == null ? string.Empty : MutationSynthesisPromptFormatter.RejectionNote(_prompts, rejectionFeedback));

        var outputSpec = OrchestrationToolSpecs.StageSynthesizedCode(_prompts);
        var tail = new PhaseTail(
            UserPrompt: userPrompt,
            TargetScope: targetScope,
            OutputSpec: outputSpec,
            Attachments: attachments,
            ArchitecturalScope: architecturalScope
        );

        string phaseName = $"{PipelinePhases.SynthesisName} ({target.Id})";
        bool forcedTools = profile.UsesForcedToolChoice(reasoningEffort);
        var composed = PromptLayoutComposer.Compose(
            ledger,
            runSegment,
            tail,
            forcedTools,
            phaseId: PipelinePhases.Synthesis,
            phaseName: phaseName);
        progressWriter?.TryWrite(new PromptExecutionProgress(string.Empty, StructuredPayload: composed.Composition));

        (TransportAttemptResult Result, TokenUsageInfo? Usage, string Thinking)? attempt = null;
        if (runChat?.TryClaim(profile) == true)
        {
            var (followUp, newFiles) = runChat.FollowUp(_prompts, ledger, runSegment, tail, forcedTools, PipelinePhases.Synthesis, phaseName);
            WriteLog(progressWriter, profile, "RUN CHAT", runChat.DescribeContinue(newFiles.Count, Chars(followUp), Chars(composed.Messages)));
            var continued = await DispatchAsync(phaseName, client, profile, followUp, outputSpec, reasoningEffort, cachedContentName,
                progressWriter, runChat.Handle, ct, runChat.ReusedTokens(followUp, composed.Messages));
            if (continued.Result.Succeeded && continued.Result.LastError == null && ParsesAsResult(continued.Result.Content))
            {
                runChat.Sent(newFiles);
                attempt = continued;
            }
            else
            {
                ct.ThrowIfCancellationRequested();
                runChat.MarkFailed(continued.Result.LastError?.Message ?? "The continued chat's answer held no code result.");
                WriteLog(progressWriter, profile, "RUN CHAT",
                    $"Continuing the Phase 1 chat failed ({runChat.FailedReason}); sending the complete request for '{target.Id}', and fresh requests from now on.");
            }
        }

        var (result, lastUsage, thinking) = attempt ?? await DispatchAsync(phaseName, client, profile, composed.Messages.ToList(), outputSpec,
            reasoningEffort, cachedContentName, progressWriter, continueChat: null, ct);

        sw.Stop();

        if (result.Succeeded && result.ChatHandle is { } handle)
        {
            // A regeneration's chat replaces the first one: the last successful call per change is the one kept.
            progressWriter?.TryWrite(new PromptExecutionProgress(string.Empty,
                KeptChat: new KeptChatHandle(handle, profile.ProfileName, PipelinePhases.Synthesis, target.Id)));
        }

        if (!string.IsNullOrEmpty(result.Content) || thinking.Length > 0)
        {
            progressWriter?.TryWrite(new PromptExecutionProgress(string.Empty, StructuredPayload: ModelOutputEvent.Raw(
                ModelOutputRecording.CodeStage, result.Content, thinking, new[] { target.Id })));
        }

        if (!result.Succeeded || result.LastError != null)
        {
            return new MutationResultData(
                target.Id, string.Empty, sw.Elapsed, lastUsage, false, result.LastError?.Message ?? "Transport failed or timed out",
                target.SearchAnchor);
        }

        if (JsonExtraction.TryDeserializeBalancedJson(
            result.Content,
            OrchestrationJsonContext.Default.MutationCodeResult,
            ScoreMutation,
            out var parsed,
            out var parseError))
        {
            var isDelete = target.Action.IsDeletion();
            var finalCode = target.Action == MutationAction.DeleteFile
                ? string.Empty
                : TaskOutlineNormalizer.HealDoubledQuotesInCode(parsed?.ReplacementCode ?? string.Empty, target.FilePath);

            if (!isDelete && string.IsNullOrWhiteSpace(finalCode))
            {
                return new MutationResultData(
                    target.Id,
                    string.Empty,
                    sw.Elapsed,
                    lastUsage,
                    false,
                    "Model produced empty replacement code for non-delete mutation.",
                    TaskOutlineNormalizer.HealDoubledQuotes(parsed?.SearchAnchor ?? target.SearchAnchor, target.FilePath));
            }

            string healedAnchor = TaskOutlineNormalizer.HealDoubledQuotes(parsed?.SearchAnchor ?? target.SearchAnchor, target.FilePath);
            var formatChanges = ModelOutputRecording.Present(
                ModelOutputRecording.JsonRepair(ModelOutputRecording.CodeStage, result.Content, target.Id),
                isDelete ? null : ModelOutputRecording.QuotesHealed(ModelOutputRecording.CodeStage, parsed?.ReplacementCode, finalCode, target.Id),
                ModelOutputRecording.QuotesHealed(ModelOutputRecording.CodeStage, parsed?.SearchAnchor, healedAnchor, target.Id));
            if (formatChanges.Count > 0)
            {
                progressWriter?.TryWrite(new PromptExecutionProgress(string.Empty, StructuredPayload: ModelOutputEvent.Changes(formatChanges)));
            }

            string? defect = isDelete || parsed == null
                ? null
                : SynthesizedCodeGuard.FindResponseDefect(result.Content) ?? SynthesizedCodeGuard.FindDefect(parsed, finalCode, target.FilePath);

            return new MutationResultData(
                target.Id,
                finalCode,
                sw.Elapsed,
                lastUsage,
                defect == null,
                defect,
                TaskOutlineNormalizer.HealDoubledQuotes(parsed?.SearchAnchor ?? target.SearchAnchor, target.FilePath),
                parsed?.MissingFiles,
                defect);
        }

        return new MutationResultData(
            target.Id, result.Content ?? string.Empty, sw.Elapsed, lastUsage, false, parseError,
            target.SearchAnchor);
    }

    private static int ScoreMutation(MutationCodeResult m) =>
        string.IsNullOrWhiteSpace(m.TargetId) ? 0 : 1 + (m.ReplacementCode?.Length ?? 0);

    private static bool ParsesAsResult(string content) =>
        JsonExtraction.TryDeserializeBalancedJson(content, OrchestrationJsonContext.Default.MutationCodeResult, ScoreMutation, out _, out _);

    internal static int Chars(IReadOnlyList<LlmChatMessage> messages) => messages.Sum(m => m.Content?.Length ?? 0);

    private static void WriteLog(ChannelWriter<PromptExecutionProgress>? writer, ModelProviderConfig profile, string tag, string message) =>
        writer?.TryWrite(new PromptExecutionProgress(string.Empty, null, false, profile.ProfileName,
            LogMessage: $"[{DateTime.Now:HH:mm:ss.fff}] [{tag}] {message}"));

    /// <summary>One transport call, its progress forwarded to <paramref name="progressWriter"/>: usage, log lines, thinking.</summary>
    private async Task<(TransportAttemptResult Result, TokenUsageInfo? Usage, string Thinking)> DispatchAsync(
        string phaseName,
        ILlmClient client,
        ModelProviderConfig profile,
        IReadOnlyList<LlmChatMessage> messages,
        StructuredOutputSpec outputSpec,
        string? reasoningEffort,
        string? cachedContentName,
        ChannelWriter<PromptExecutionProgress>? progressWriter,
        string? continueChat,
        CancellationToken ct,
        int reusedChatTokens = 0)
    {
        var result = await PromptExecutionEngine.RunSingleTransportAttemptAsync(
            client,
            profile,
            messages,
            isFallback: false,
            reasoningEffort: reasoningEffort,
            output: outputSpec,
            cachedContentName: cachedContentName,
            ct: ct,
            keepChat: _keepChats && continueChat == null,
            continueChat: continueChat,
            reusedChatTokens: reusedChatTokens,
            phaseName: phaseName,
            phaseId: PipelinePhases.Synthesis);

        TokenUsageInfo? lastUsage = null;
        var thinking = new System.Text.StringBuilder();
        while (await result.ProgressReader.WaitToReadAsync(ct))
        {
            while (result.ProgressReader.TryRead(out var chunk))
            {
                if (chunk.IsReasoningChunk && !string.IsNullOrEmpty(chunk.Chunk) && thinking.Length < TaskModelOutput.MaxThinkingChars)
                {
                    thinking.Append(chunk.Chunk);
                }

                if (chunk.Usage != null)
                {
                    lastUsage = chunk.Usage;
                    progressWriter?.TryWrite(new PromptExecutionProgress(
                        string.Empty,
                        null,
                        false,
                        profile.ProfileName,
                        Usage: chunk.Usage
                    ));
                }

                if (!string.IsNullOrEmpty(chunk.LogMessage) && progressWriter != null)
                {
                    progressWriter.TryWrite(new PromptExecutionProgress(
                        string.Empty,
                        null,
                        false,
                        profile.ProfileName,
                        LogMessage: chunk.LogMessage
                    ));
                }
            }
        }

        return (result, lastUsage, thinking.ToString());
    }
}