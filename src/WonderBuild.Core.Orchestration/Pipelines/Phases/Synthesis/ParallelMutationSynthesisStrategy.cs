using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Threading.Channels;
using System.Threading.Tasks;
using WonderBuild.Core.Configuration;
using WonderBuild.Core.Llm.Schemas;
using WonderBuild.Core.Llm.PromptCache;

namespace WonderBuild.Core.Orchestration.Pipelines.Phases.Synthesis;

public sealed class ParallelMutationSynthesisStrategy : IMutationSynthesisStrategy
{
    private readonly SingleMutationGenerator _singleGenerator;

    /// <summary>One request per change, at most the profile's <see cref="ModelProviderConfig.MaxConcurrentRequests"/> at once.</summary>
    public ParallelMutationSynthesisStrategy(SingleMutationGenerator singleGenerator)
    {
        _singleGenerator = singleGenerator ?? throw new ArgumentNullException(nameof(singleGenerator));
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
        for (int i = 0; i < targets.Count; i++)
        {
            var t = targets[i];
            yield return new PromptExecutionProgress(
                string.Empty,
                $"Secondary prompt queued for '{t.Id}' ({i + 1}/{targets.Count})...",
                isFallback,
                profile.ProfileName,
                LogMessage: $"[{DateTime.Now:HH:mm:ss.fff}] [MUTATION QUEUED] Target #{t.ExecutionOrder} '{t.Id}': [{t.Action.ToString().ToUpperInvariant()}] {t.TargetSymbol ?? "Symbol"} in {Path.GetFileName(t.FilePath)} (Anchor: \"{t.SearchAnchor}\")");
        }

        var progressChannel = Channel.CreateUnbounded<PromptExecutionProgress>(
            new UnboundedChannelOptions { SingleReader = true, SingleWriter = false });

        int completedCount = 0;
        // Disposed only after all workers complete (in the WhenAll continuation below): a `using` here would
        // dispose it when the iterator is abandoned on Stop, while in-flight workers still call Release() in
        // their finally blocks — an unobserved ObjectDisposedException on the finalizer thread.
        int maxConcurrency = profile.GetMaxConcurrentRequests();
        var throttle = new SemaphoreSlim(maxConcurrency, maxConcurrency);

        var planTargets = MutationSynthesisPromptFormatter.BuildTargetLookup(outline);
        var pendingTasks = targets.Select(async target =>
        {
            await throttle.WaitAsync(ct);
            try
            {
                progressChannel.Writer.TryWrite(new PromptExecutionProgress(
                    string.Empty,
                    $"Synthesizing code for '{target.Id}'...",
                    isFallback,
                    profile.ProfileName,
                    LogMessage: $"[{DateTime.Now:HH:mm:ss.fff}] [MUTATION START] Connecting to API for '{target.Id}' ({target.TargetSymbol ?? "Symbol"})..."));

                var res = await _singleGenerator.GenerateAsync(
                    client,
                    profile,
                    ledger,
                    runSegment,
                    outline.ArchitecturalNotes,
                    planTargets,
                    target,
                    userPrompt,
                    attachments,
                    cachedContentName,
                    progressChannel.Writer,
                    reasoningEffort,
                    ct,
                    runChat,
                    architecturalScope);

                int done = Interlocked.Increment(ref completedCount);
                if (res.Succeeded && !string.IsNullOrWhiteSpace(res.CodeSnippet))
                {
                    lock (snippetLookup) snippetLookup[target.Id] = res.CodeSnippet;
                }

                string tokenInfo = res.Usage != null
                    ? $"{res.Usage.InputTokens:N0} in, {res.Usage.OutputTokens:N0} out tokens"
                    : $"~{TokenEstimator.EstimateTokens(res.CodeSnippet)} output tokens";

                string statusText = res.Succeeded
                    ? $"completed in {res.Duration.TotalSeconds:0.00}s ({tokenInfo}). Staged to Visual Graph."
                    : $"failed after {res.Duration.TotalSeconds:0.00}s: {res.Error}";

                progressChannel.Writer.TryWrite(new PromptExecutionProgress(
                    string.Empty,
                    $"Synthesized mutation '{target.Id}' ({done}/{targets.Count})...",
                    isFallback,
                    profile.ProfileName,
                    Usage: res.Usage,
                    StructuredPayload: new MutationCodeResult(
                        TargetId: target.Id,
                        ReplacementCode: res.CodeSnippet,
                        SearchAnchor: res.SearchAnchor,
                        Succeeded: res.Succeeded,
                        ErrorMessage: res.Succeeded ? null : (res.Error ?? "Synthesis failed"),
                        MissingFiles: res.MissingFiles),
                    LogMessage: $"[{DateTime.Now:HH:mm:ss.fff}] [MUTATION DONE] Target '{target.Id}' ({done}/{targets.Count}) {statusText}"));
            }
            finally
            {
                throttle.Release();
            }
        }).ToList();

        _ = CompleteWhenDone(Task.WhenAll(pendingTasks), progressChannel.Writer, throttle);

        while (await progressChannel.Reader.WaitToReadAsync(ct))
        {
            while (progressChannel.Reader.TryRead(out var progress))
            {
                yield return progress;
            }
        }
    }

    /// <summary>
    /// Ends the progress stream once every worker finished. A worker that threw ends it with that error, so the phase
    /// fails visibly instead of the target silently getting no code.
    /// </summary>
    internal static Task CompleteWhenDone(Task workers, ChannelWriter<PromptExecutionProgress> writer, IDisposable throttle) =>
        workers.ContinueWith(t =>
        {
            writer.TryComplete(t.IsFaulted ? t.Exception!.GetBaseException() : null);
            throttle.Dispose();
        }, CancellationToken.None, TaskContinuationOptions.None, TaskScheduler.Default);
}
