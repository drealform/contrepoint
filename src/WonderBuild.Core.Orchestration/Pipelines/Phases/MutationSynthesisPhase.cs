using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Threading;
using WonderBuild.Core.Configuration;
using WonderBuild.Core.Llm.PromptCache;
using WonderBuild.Core.Llm.Schemas;
using WonderBuild.Core.Models;
using WonderBuild.Core.Orchestration.Pipelines.Phases.Synthesis;
using WonderBuild.Core.Prompts;

namespace WonderBuild.Core.Orchestration.Pipelines.Phases;

public sealed class MutationSynthesisPhase
{
    private readonly IMutationSynthesisStrategy _parallelStrategy;
    private readonly IMutationSynthesisStrategy _batchStrategy;

    /// <param name="keepChats">
    /// Keeps each synthesis call's proxy chat (a task run's Phase 2; a profile with
    /// <see cref="ModelProviderConfig.KeepProxyChats"/> only) and reports it per change as
    /// <see cref="PromptExecutionProgress.KeptChat"/>. Re-synthesis outside a run keeps none.
    /// </param>
    /// <param name="promptSet">The prompts added after the Task synthesis rules (a Bug run's); null for none.</param>
    /// <remarks>
    /// ExecuteAsync with a <see cref="RunChat"/> continues the Phase 1 chat instead of sending the run context again
    /// (<see cref="ModelProviderConfig.CacheRunContext"/>).
    /// </remarks>
    public MutationSynthesisPhase(JsonSerializerOptions jsonOptions, IPromptCatalog prompts, bool keepChats = false, TaskPromptSet? promptSet = null)
    {
        ArgumentNullException.ThrowIfNull(jsonOptions);
        ArgumentNullException.ThrowIfNull(prompts);

        var singleGenerator = new SingleMutationGenerator(jsonOptions, prompts, keepChats, promptSet);
        _parallelStrategy = new ParallelMutationSynthesisStrategy(singleGenerator);
        _batchStrategy = new BatchMutationSynthesisStrategy(jsonOptions, prompts, _parallelStrategy, keepChats: keepChats, promptSet: promptSet);
    }

    public async IAsyncEnumerable<PromptExecutionProgress> ExecuteAsync(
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
        MutationSynthesisMode mode,
        [EnumeratorCancellation] CancellationToken ct,
        RunChat? runChat = null,
        string? architecturalScope = null)
    {
        // How many requests run at once is the profile's MaxConcurrentRequests, read by each strategy.
        var strategy = mode == MutationSynthesisMode.Batch ? _batchStrategy : _parallelStrategy;
        // A lone alternative is staged in the direct scope, just like direct changes.
        string? scopeId = outline.Alternatives is { Count: > 1 }
            ? TaskPlanningPhase.SelectSynthesisAlternative(outline)?.Id?.Trim()
            : ScopedMutationId.DirectScope;

        await foreach (var progress in strategy.SynthesizeAsync(
            client,
            profile,
            ledger,
            runSegment,
            outline,
            targets,
            userPrompt,
            attachments,
            isFallback,
            cachedContentName,
            snippetLookup,
            reasoningEffort,
            ct,
            runChat,
            architecturalScope))
        {
            yield return progress.KeptChat is { } chat
                ? progress with { KeptChat = chat with { ChangeScopeId = scopeId, ChangeKey = chat.ChangeKey?.Trim() } }
                : progress;
        }
    }

    /// <summary>
    /// Backward-compatible overload for branch re-synthesis without attachments. That happens outside a pipeline run,
    /// so it uses the current synthesis mode.
    /// </summary>
    public IAsyncEnumerable<PromptExecutionProgress> ExecuteAsync(
        ILlmClient client,
        ModelProviderConfig profile,
        LedgerSnapshot ledger,
        RunSegment runSegment,
        TaskOutlineSchema outline,
        IReadOnlyList<TargetChangeItem> targets,
        string userPrompt,
        bool isFallback,
        string? cachedContentName,
        Dictionary<string, string> snippetLookup,
        string? reasoningEffort,
        CancellationToken ct)
    {
        return ExecuteAsync(
            client,
            profile,
            ledger,
            runSegment,
            outline,
            targets,
            userPrompt,
            attachments: null,
            isFallback,
            cachedContentName,
            snippetLookup,
            reasoningEffort,
            UserSettingsManager.Instance.Current.MutationSynthesisMode,
            ct);
    }
}
