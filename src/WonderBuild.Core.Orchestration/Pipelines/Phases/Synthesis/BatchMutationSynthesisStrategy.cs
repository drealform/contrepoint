using System;
using WonderBuild.Core.History;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Channels;
using System.Threading.Tasks;
using WonderBuild.Core.Configuration;
using WonderBuild.Core.Llm.PromptCache;
using WonderBuild.Core.Llm.Schemas;
using WonderBuild.Core.Models;
using WonderBuild.Core.Orchestration.Schemas;
using WonderBuild.Core.Prompts;

namespace WonderBuild.Core.Orchestration.Pipelines.Phases.Synthesis;

public sealed class BatchMutationSynthesisStrategy : IMutationSynthesisStrategy
{
    private readonly JsonSerializerOptions _jsonOptions;
    private readonly IMutationSynthesisStrategy _fallbackParallelStrategy;
    private const int MaxBatchSize = 3;
    // A prerequisite's code shown to a dependent batch is cut at this length, so one large file cannot crowd its prompt.
    internal const int MaxPrerequisiteCodeChars = 20_000;

    private readonly IPromptCatalog _prompts;
    private readonly bool _keepChats;
    private readonly TaskPromptSet _promptSet;

    /// <remarks>
    /// The profile's <see cref="ModelProviderConfig.MaxConcurrentRequests"/> sets how many batch requests run at once;
    /// 1 sends them one after another. INVARIANT: a chunk whose targets need a target of an earlier chunk (its plan
    /// "needs", or a name it consumes that the other provides) starts only after that chunk, and its prompt holds the
    /// code that chunk wrote: written at the same time, a parser called its node's constructor with its arguments in
    /// another order than the node defined them. Chunks with no such link still overlap.
    /// </remarks>
    /// <param name="keepChats">Keeps each batch call's proxy chat and reports it for every change of the chunk.</param>
    public BatchMutationSynthesisStrategy(
        JsonSerializerOptions jsonOptions,
        IPromptCatalog prompts,
        IMutationSynthesisStrategy fallbackParallelStrategy,
        bool keepChats = false,
        TaskPromptSet? promptSet = null)
    {
        _keepChats = keepChats;
        _promptSet = promptSet ?? TaskPromptSet.Task;
        _jsonOptions = jsonOptions ?? throw new ArgumentNullException(nameof(jsonOptions));
        _prompts = prompts ?? throw new ArgumentNullException(nameof(prompts));
        _fallbackParallelStrategy = fallbackParallelStrategy ?? throw new ArgumentNullException(nameof(fallbackParallelStrategy));
    }

    public async IAsyncEnumerable<PromptExecutionProgress> SynthesizeAsync(
        ILlmClient client,
        ModelProviderConfig profile,
        LedgerSnapshot ledger,
        RunSegment runSegment,
        TaskOutlineSchema outline,
        IReadOnlyList<TargetChangeItem> targets,
        string userPrompt,
        IReadOnlyList<PromptAttachment>? attachments,
        bool isFallback,
        string? cachedContentName,
        Dictionary<string, string> snippetLookup,
        string? reasoningEffort,
        [EnumeratorCancellation] CancellationToken ct,
        RunChat? runChat = null,
        string? architecturalScope = null)
    {
        var chunks = targets.Chunk(MaxBatchSize).Select(c => (IReadOnlyList<TargetChangeItem>)c.ToList()).ToList();
        var waitFor = ChunkPrerequisites(chunks, MutationSynthesisPromptFormatter.BuildTargetLookup(outline));

        IAsyncEnumerable<PromptExecutionProgress> Process(IReadOnlyList<TargetChangeItem> chunk, CancellationToken token) =>
            ProcessBatchChunkAsync(client, profile, ledger, runSegment, outline, chunk, userPrompt, attachments,
                isFallback, cachedContentName, snippetLookup, reasoningEffort, token, runChat, architecturalScope);

        int maxParallelBatches = profile.GetMaxConcurrentRequests();
        if (maxParallelBatches == 1 || chunks.Count == 1)
        {
            foreach (var chunk in chunks)
            {
                await foreach (var progress in Process(chunk, ct))
                {
                    yield return progress;
                }
            }
            yield break;
        }

        await foreach (var progress in RunConcurrentlyAsync(chunks, Process, maxParallelBatches, ct, waitFor))
        {
            yield return progress;
        }
    }

    /// <summary>
    /// The ids of the plan targets that <paramref name="chunk"/>'s targets need and that are not in the chunk: each
    /// target's plan "needs", and every target providing a name it consumes.
    /// </summary>
    internal static IReadOnlyList<string> PrerequisiteIds(
        IReadOnlyList<TargetChangeItem> chunk,
        IReadOnlyDictionary<string, TargetChangeItem> planTargets)
    {
        var inChunk = new HashSet<string>(chunk.Select(t => t.Id), StringComparer.OrdinalIgnoreCase);
        var ids = new List<string>();
        void Add(string id)
        {
            if (!inChunk.Contains(id) && !ids.Contains(id, StringComparer.OrdinalIgnoreCase)) ids.Add(id);
        }

        foreach (var target in chunk)
        {
            foreach (var need in target.DependsOn ?? Array.Empty<string>()) Add(need);
            if (target.Consumes is not { Count: > 0 } consumed) continue;
            foreach (var other in planTargets.Values)
            {
                if (other.Provides is { Count: > 0 } provided && provided.Intersect(consumed, StringComparer.Ordinal).Any()) Add(other.Id);
            }
        }

        return ids;
    }

    /// <summary>
    /// For each chunk, the earlier chunks holding one of its prerequisites. Only earlier ones: the targets come in plan
    /// order (prerequisites first), and a link to a later chunk could otherwise make two chunks wait for each other.
    /// </summary>
    internal static IReadOnlyList<IReadOnlyList<int>> ChunkPrerequisites(
        IReadOnlyList<IReadOnlyList<TargetChangeItem>> chunks,
        IReadOnlyDictionary<string, TargetChangeItem> planTargets)
    {
        var chunkOf = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        for (int i = 0; i < chunks.Count; i++)
        {
            foreach (var target in chunks[i]) chunkOf[target.Id] = i;
        }

        return chunks.Select((chunk, i) => (IReadOnlyList<int>)PrerequisiteIds(chunk, planTargets)
            .Where(chunkOf.ContainsKey).Select(id => chunkOf[id]).Where(j => j < i).Distinct().OrderBy(j => j).ToList()).ToList();
    }

    /// <summary>
    /// The code the prerequisites of <paramref name="chunk"/> already have in <paramref name="snippetLookup"/>, one
    /// block per target, for the chunk's prompt; null when none has code yet.
    /// </summary>
    internal static string? FormatPrerequisiteCode(
        IReadOnlyList<TargetChangeItem> chunk,
        IReadOnlyDictionary<string, TargetChangeItem> planTargets,
        Dictionary<string, string> snippetLookup)
    {
        var blocks = new StringBuilder();
        foreach (var id in PrerequisiteIds(chunk, planTargets))
        {
            string? code;
            lock (snippetLookup) snippetLookup.TryGetValue(id, out code);
            if (string.IsNullOrWhiteSpace(code)) continue;

            string shown = code.Length <= MaxPrerequisiteCodeChars
                ? code
                : code[..MaxPrerequisiteCodeChars] + $"\n... ({code.Length - MaxPrerequisiteCodeChars:N0} more characters not shown)";
            string where = planTargets.TryGetValue(id, out var target)
                ? $"{target.FilePath.Replace('\\', '/')} ({target.Action} {target.TargetSymbol})"
                : id;
            blocks.AppendLine($"--- Prerequisite {id}: {where} ---");
            blocks.AppendLine("```");
            blocks.AppendLine(shown.TrimEnd());
            blocks.AppendLine("```");
        }

        return blocks.Length == 0 ? null : blocks.ToString().TrimEnd();
    }

    /// <summary>
    /// Runs each chunk's stream with at most <paramref name="maxConcurrency"/> at once and yields their progress as it
    /// arrives. A chunk listed in <paramref name="waitFor"/> starts only after the chunks named there have finished
    /// (however they ended). A chunk that throws ends the stream with that error, as a failed sequential chunk would.
    /// </summary>
    internal static async IAsyncEnumerable<PromptExecutionProgress> RunConcurrentlyAsync(
        IReadOnlyList<IReadOnlyList<TargetChangeItem>> chunks,
        Func<IReadOnlyList<TargetChangeItem>, CancellationToken, IAsyncEnumerable<PromptExecutionProgress>> process,
        int maxConcurrency,
        [EnumeratorCancellation] CancellationToken ct,
        IReadOnlyList<IReadOnlyList<int>>? waitFor = null)
    {
        var channel = Channel.CreateUnbounded<PromptExecutionProgress>(
            new UnboundedChannelOptions { SingleReader = true, SingleWriter = false });
        // Disposed when every worker is done (see ParallelMutationSynthesisStrategy.CompleteWhenDone), not on Stop.
        var throttle = new SemaphoreSlim(maxConcurrency, maxConcurrency);

        var finished = chunks.Select(_ => new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously)).ToList();
        var workers = chunks.Select(async (chunk, i) =>
        {
            try
            {
                // Waited for before taking a slot, so a waiting chunk never holds one its prerequisite needs.
                if (waitFor != null && i < waitFor.Count && waitFor[i].Count > 0)
                {
                    await Task.WhenAll(waitFor[i].Select(j => finished[j].Task)).WaitAsync(ct);
                }

                await throttle.WaitAsync(ct);
                try
                {
                    await foreach (var progress in process(chunk, ct))
                    {
                        channel.Writer.TryWrite(progress);
                    }
                }
                finally
                {
                    throttle.Release();
                }
            }
            finally
            {
                finished[i].TrySetResult();
            }
        }).ToList();

        _ = ParallelMutationSynthesisStrategy.CompleteWhenDone(Task.WhenAll(workers), channel.Writer, throttle);

        while (await channel.Reader.WaitToReadAsync(ct))
        {
            while (channel.Reader.TryRead(out var progress))
            {
                yield return progress;
            }
        }
    }

    /// <summary>One batch call's outcome, filled by <see cref="DispatchAsync"/> while its progress is yielded.</summary>
    private sealed class BatchAttempt
    {
        public TransportAttemptResult? Result;
        public TokenUsageInfo? Usage;
        public readonly StringBuilder Thinking = new();
    }

    private static int ScoreBatch(BatchMutationCodeResultSchema b) => b.Mutations?.Count ?? 0;

    private static bool ParsesAsBatch(string content) =>
        JsonExtraction.TryDeserializeBalancedJson(content, OrchestrationJsonContext.Default.BatchMutationCodeResultSchema, ScoreBatch,
            out var parsed, out _) && parsed?.Mutations is { Count: > 0 };

    private static PromptExecutionProgress Log(ModelProviderConfig profile, bool isFallback, string tag, string message) =>
        new(string.Empty, null, isFallback, profile.ProfileName, LogMessage: $"[{DateTime.Now:HH:mm:ss.fff}] [{tag}] {message}");

    /// <summary>One transport call; yields its progress and records the result, usage and thinking in <paramref name="attempt"/>.</summary>
    private async IAsyncEnumerable<PromptExecutionProgress> DispatchAsync(
        BatchAttempt attempt,
        ILlmClient client,
        ModelProviderConfig profile,
        IReadOnlyList<LlmChatMessage> messages,
        bool isFallback,
        string? reasoningEffort,
        StructuredOutputSpec outputSpec,
        string? cachedContentName,
        string? continueChat,
        [EnumeratorCancellation] CancellationToken ct,
        int reusedChatTokens = 0)
    {
        var result = await PromptExecutionEngine.RunSingleTransportAttemptAsync(
            client,
            profile,
            messages,
            isFallback: isFallback,
            reasoningEffort: reasoningEffort,
            output: outputSpec,
            cachedContentName: cachedContentName,
            ct: ct,
            keepChat: _keepChats && continueChat == null,
            continueChat: continueChat,
            reusedChatTokens: reusedChatTokens,
            phaseName: PipelinePhases.SynthesisName,
            phaseId: PipelinePhases.Synthesis);

        while (await result.ProgressReader.WaitToReadAsync(ct))
        {
            while (result.ProgressReader.TryRead(out var pChunk))
            {
                if (pChunk.Usage != null) attempt.Usage = pChunk.Usage;
                if (pChunk.IsReasoningChunk && !string.IsNullOrEmpty(pChunk.Chunk) && attempt.Thinking.Length < TaskModelOutput.MaxThinkingChars)
                {
                    attempt.Thinking.Append(pChunk.Chunk);
                }
                yield return pChunk;
            }
        }

        attempt.Result = result;
    }

    /// <summary>
    /// Pairs each batch result with the chunk target it answers (first answer wins). Results for targets outside the chunk
    /// are returned as stray ids and never staged: a model that re-emits the whole plan would otherwise overwrite targets
    /// already synthesized and validated by earlier chunks, bypassing the guard that needs the real target's file.
    /// </summary>
    internal static IReadOnlyList<(MutationCodeResult Result, TargetChangeItem Target)> MatchResultsToChunk(
        IReadOnlyList<MutationCodeResult> results,
        IReadOnlyList<TargetChangeItem> chunk,
        out IReadOnlyList<string> strayIds)
    {
        ArgumentNullException.ThrowIfNull(results);
        ArgumentNullException.ThrowIfNull(chunk);

        var matched = new List<(MutationCodeResult, TargetChangeItem)>(chunk.Count);
        var answered = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var strays = new List<string>();
        foreach (var result in results)
        {
            if (result is null || string.IsNullOrWhiteSpace(result.TargetId)) continue;

            var target = chunk.FirstOrDefault(t => string.Equals(t.Id, result.TargetId, StringComparison.OrdinalIgnoreCase));
            if (target is null)
            {
                strays.Add(result.TargetId);
            }
            else if (answered.Add(target.Id))
            {
                matched.Add((result, target));
            }
        }

        strayIds = strays;
        return matched;
    }

    private async IAsyncEnumerable<PromptExecutionProgress> ProcessBatchChunkAsync(
        ILlmClient client,
        ModelProviderConfig profile,
        LedgerSnapshot ledger,
        RunSegment runSegment,
        TaskOutlineSchema outline,
        IReadOnlyList<TargetChangeItem> chunk,
        string userPrompt,
        IReadOnlyList<PromptAttachment>? attachments,
        bool isFallback,
        string? cachedContentName,
        Dictionary<string, string> snippetLookup,
        string? reasoningEffort,
        [EnumeratorCancellation] CancellationToken ct,
        RunChat? runChat = null,
        string? architecturalScope = null)
    {
        var sw = Stopwatch.StartNew();

        yield return new PromptExecutionProgress(
            string.Empty,
            $"Batch synthesizing code for {chunk.Count} mutations ({profile.ProfileName})...",
            isFallback,
            profile.ProfileName,
            LogMessage: $"[{DateTime.Now:HH:mm:ss.fff}] [MUTATION BATCH START] Requesting {chunk.Count} mutation targets in a single request...");

        var planTargets = MutationSynthesisPromptFormatter.BuildTargetLookup(outline);
        var targetsBuilder = new StringBuilder();
        if (FormatPrerequisiteCode(chunk, planTargets, snippetLookup) is { } prerequisiteCode)
        {
            targetsBuilder.AppendLine(_prompts.Format(PromptIds.TaskSynthesisPrerequisiteCode, ("code", prerequisiteCode)));
            targetsBuilder.AppendLine();
        }
        foreach (var t in chunk)
        {
            targetsBuilder.AppendLine(MutationSynthesisPromptFormatter.FormatTargetBlock(_prompts, t, planTargets));
            targetsBuilder.AppendLine();
        }

        var targetScope = $"{MutationSynthesisPromptFormatter.BuildSynthesizerPrompt(_prompts, PromptIds.TaskSynthesisRoleBatch, _promptSet.SynthesisExtraId)}\n\n" +
                        $"Task Overview:\n{outline.ArchitecturalNotes}\n\n" +
                        $"Mutation Targets To Synthesize:\n{targetsBuilder}";

        var outputSpec = OrchestrationToolSpecs.StageBatchSynthesizedCode(_prompts);
        var tail = new PhaseTail(
            UserPrompt: userPrompt,
            TargetScope: targetScope,
            OutputSpec: outputSpec,
            Attachments: attachments,
            ArchitecturalScope: architecturalScope
        );

        bool forcedTools = profile.UsesForcedToolChoice(reasoningEffort);
        var composed = PromptLayoutComposer.Compose(
            ledger,
            runSegment,
            tail,
            forcedTools,
            phaseId: PipelinePhases.Synthesis,
            phaseName: PipelinePhases.SynthesisName);
        yield return new PromptExecutionProgress(string.Empty, StructuredPayload: composed.Composition);

        var attempt = new BatchAttempt();
        if (runChat?.TryClaim(profile) == true)
        {
            var (followUp, newFiles) = runChat.FollowUp(_prompts, ledger, runSegment, tail, forcedTools,
                PipelinePhases.Synthesis, PipelinePhases.SynthesisName);
            yield return Log(profile, isFallback, "RUN CHAT",
                runChat.DescribeContinue(newFiles.Count, SingleMutationGenerator.Chars(followUp), SingleMutationGenerator.Chars(composed.Messages)));
            await foreach (var progress in DispatchAsync(attempt, client, profile, followUp, isFallback, reasoningEffort, outputSpec,
                cachedContentName, runChat.Handle, ct, runChat.ReusedTokens(followUp, composed.Messages)))
            {
                yield return progress;
            }

            if (attempt.Result is { Succeeded: true, LastError: null } && ParsesAsBatch(attempt.Result.Content))
            {
                runChat.Sent(newFiles);
            }
            else
            {
                ct.ThrowIfCancellationRequested();
                runChat.MarkFailed(attempt.Result?.LastError?.Message ?? "The continued chat's answer held no code results.");
                yield return Log(profile, isFallback, "RUN CHAT",
                    $"Continuing the Phase 1 chat failed ({runChat.FailedReason}); sending the complete request, and fresh requests from now on.");
                attempt = new BatchAttempt();
            }
        }

        if (attempt.Result == null)
        {
            await foreach (var progress in DispatchAsync(attempt, client, profile, composed.Messages.ToList(), isFallback, reasoningEffort,
                outputSpec, cachedContentName, continueChat: null, ct))
            {
                yield return progress;
            }
        }

        var result = attempt.Result!;
        var lastUsage = attempt.Usage;
        var thinking = attempt.Thinking;

        sw.Stop();

        if (result.Succeeded && result.ChatHandle is { } handle)
        {
            // One chat answered every change of the chunk; a change regenerated on its own below gets its own chat.
            foreach (var target in chunk)
            {
                yield return new PromptExecutionProgress(string.Empty,
                    KeptChat: new KeptChatHandle(handle, profile.ProfileName, PipelinePhases.Synthesis, target.Id));
            }
        }

        if (!string.IsNullOrEmpty(result.Content) || thinking.Length > 0)
        {
            yield return new PromptExecutionProgress(string.Empty, StructuredPayload: ModelOutputEvent.Raw(
                ModelOutputRecording.CodeStage, result.Content, thinking.ToString(), chunk.Select(t => t.Id).ToList()));
        }

        BatchMutationCodeResultSchema? parsed = null;
        if (result.Succeeded && result.LastError == null && !string.IsNullOrWhiteSpace(result.Content))
        {
            JsonExtraction.TryDeserializeBalancedJson(
                result.Content,
                OrchestrationJsonContext.Default.BatchMutationCodeResultSchema,
                ScoreBatch,
                out parsed,
                out _);

            if (parsed?.Mutations is { Count: > 0 } && SynthesizedCodeGuard.FindResponseDefect(result.Content) is { } responseDefect)
            {
                // Every code value in an interrupted payload is suspect; the guarded single-target fallback regenerates the chunk.
                parsed = null;
                yield return new PromptExecutionProgress(
                    string.Empty,
                    null,
                    isFallback,
                    profile.ProfileName,
                    LogMessage: $"[{DateTime.Now:HH:mm:ss.fff}] [MUTATION GUARD] Rejected batch response: {responseDefect} Regenerating individually.");
            }
        }

        if (parsed?.Mutations != null && parsed.Mutations.Count > 0)
        {
            var matched = MatchResultsToChunk(parsed.Mutations, chunk, out var strayIds);
            if (strayIds.Count > 0)
            {
                yield return new PromptExecutionProgress(
                    string.Empty,
                    null,
                    isFallback,
                    profile.ProfileName,
                    LogMessage: $"[{DateTime.Now:HH:mm:ss.fff}] [MUTATION GUARD] Ignored {strayIds.Count} batch result(s) for targets outside this request: {string.Join(", ", strayIds)}.");
            }

            var overreach = SynthesizedCodeGuard.FindAnchorOverreach(matched
                .Select(p => (p.Target.Id, p.Target.FilePath, p.Target.Action, (string?)(p.Result.SearchAnchor ?? p.Target.SearchAnchor)))
                .ToList());

            int done = 0;
            // Track what THIS chunk synthesized: on a Phase 2 rebound, snippetLookup already holds pass-1 entries,
            // so checking snippetLookup.ContainsKey would hide targets omitted or rejected during the rebound.
            var synthesizedIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var (mut, fallbackTarget) in matched)
            {
                done++;
                if (overreach.TryGetValue(fallbackTarget.Id, out var coveredSibling))
                {
                    yield return new PromptExecutionProgress(string.Empty, StructuredPayload: ModelOutputEvent.Change(ModelOutputRecording.Regenerated(
                        fallbackTarget.Id, $"in the batch answer its anchor covered code of target '{coveredSibling}'.")));
                    // Applying it would overwrite the sibling's anchor; on its own the target is synthesized without siblings in view.
                    yield return new PromptExecutionProgress(
                        string.Empty,
                        null,
                        isFallback,
                        profile.ProfileName,
                        LogMessage: $"[{DateTime.Now:HH:mm:ss.fff}] [MUTATION GUARD] Rejected batch result '{mut.TargetId}': its anchor covers code of target '{coveredSibling}'. Regenerating individually.");
                    continue;
                }

                var isDelete = fallbackTarget.Action.IsDeletion();
                var finalCode = isDelete
                    ? string.Empty
                    : TaskOutlineNormalizer.HealDoubledQuotesInCode(mut.ReplacementCode ?? string.Empty, fallbackTarget.FilePath);

                if (!isDelete && string.IsNullOrWhiteSpace(finalCode))
                {
                    // Model produced empty code in batch; leave in missing list so parallel fallback strategy can recover it
                    continue;
                }

                if (!isDelete && SynthesizedCodeGuard.FindDefect(mut, finalCode, fallbackTarget.FilePath) is { } defect)
                {
                    yield return new PromptExecutionProgress(string.Empty, StructuredPayload: ModelOutputEvent.Change(
                        ModelOutputRecording.Regenerated(fallbackTarget.Id, defect)));
                    // Rejected results stay missing; the guarded single-target fallback regenerates them.
                    yield return new PromptExecutionProgress(
                        string.Empty,
                        null,
                        isFallback,
                        profile.ProfileName,
                        LogMessage: $"[{DateTime.Now:HH:mm:ss.fff}] [MUTATION GUARD] Rejected batch result '{mut.TargetId}': {defect} Regenerating individually.");
                    continue;
                }

                // Shared with the other chunks when batches run at once (and with the single-target fallback).
                lock (snippetLookup) snippetLookup[fallbackTarget.Id] = finalCode;
                synthesizedIds.Add(fallbackTarget.Id);

                string batchAnchor = TaskOutlineNormalizer.HealDoubledQuotes(mut.SearchAnchor ?? fallbackTarget.SearchAnchor, fallbackTarget.FilePath);
                var formatChanges = ModelOutputRecording.Present(
                    isDelete ? null : ModelOutputRecording.QuotesHealed(ModelOutputRecording.CodeStage, mut.ReplacementCode, finalCode, fallbackTarget.Id),
                    ModelOutputRecording.QuotesHealed(ModelOutputRecording.CodeStage, mut.SearchAnchor, batchAnchor, fallbackTarget.Id));
                if (formatChanges.Count > 0)
                {
                    yield return new PromptExecutionProgress(string.Empty, StructuredPayload: ModelOutputEvent.Changes(formatChanges));
                }

                yield return new PromptExecutionProgress(
                    string.Empty,
                    $"Synthesized mutation '{mut.TargetId}' ({done}/{chunk.Count})...",
                    isFallback,
                    profile.ProfileName,
                    Usage: done == matched.Count ? lastUsage : null,
                    StructuredPayload: new MutationCodeResult(
                        TargetId: fallbackTarget.Id,
                        ReplacementCode: finalCode,
                        SearchAnchor: batchAnchor,
                        Succeeded: true,
                        ErrorMessage: null,
                        MissingFiles: mut.MissingFiles),
                    LogMessage: $"[{DateTime.Now:HH:mm:ss.fff}] [MUTATION BATCH DONE] Target '{mut.TargetId}' completed in batch. Staged to Visual Graph.");
            }

            var missing = chunk.Where(t => !synthesizedIds.Contains(t.Id)).ToList();
            if (missing.Count > 0)
            {
                yield return new PromptExecutionProgress(
                    string.Empty,
                    $"Synthesizing {missing.Count} missed target(s)...",
                    isFallback,
                    profile.ProfileName,
                    LogMessage: $"[{DateTime.Now:HH:mm:ss.fff}] [MUTATION BATCH RECOVERY] {missing.Count} target(s) missing from batch response. Recovering with parallel generation...");

                await foreach (var progress in _fallbackParallelStrategy.SynthesizeAsync(
                    client, profile, ledger, runSegment, outline, missing, userPrompt, attachments,
                    isFallback, cachedContentName, snippetLookup, reasoningEffort, ct, runChat, architecturalScope))
                {
                    yield return progress;
                }
            }
        }
        else
        {
            await foreach (var progress in _fallbackParallelStrategy.SynthesizeAsync(
                client, profile, ledger, runSegment, outline, chunk, userPrompt, attachments,
                isFallback, cachedContentName, snippetLookup, reasoningEffort, ct, runChat, architecturalScope))
            {
                yield return progress;
            }
        }
    }
}