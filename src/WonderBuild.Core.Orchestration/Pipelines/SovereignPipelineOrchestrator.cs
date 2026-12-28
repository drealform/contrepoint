using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using System.Threading;
using WonderBuild.Architecture;
using WonderBuild.Architecture.Runs;
using WonderBuild.Core.Configuration;
using WonderBuild.Core.Ipc;
using WonderBuild.Core.Llm.PromptCache;
using WonderBuild.Core.Models;
using WonderBuild.Core.Orchestration.Pipelines.Phases;
using WonderBuild.Core.Orchestration.Pipelines.Stages;
using WonderBuild.Core.Orchestration.PromptCache.Sources;
using WonderBuild.Core.Prompts;

namespace WonderBuild.Core.Orchestration.Pipelines;

/// <summary>
/// Runs a task through the pipeline: discovery (Phase 0), planning (Phase 1), code synthesis (Phase 2) and completion.
/// Each stage lives in <c>Pipelines/Stages</c>; this class only wires them and runs them in order over one
/// <see cref="PipelineRun"/>.
/// </summary>
public sealed class SovereignPipelineOrchestrator
{
    private readonly IReadOnlyList<IPipelineStage> _stages;
    private readonly RunSettings _settings;

    public SovereignPipelineOrchestrator(
        LlmServiceFactory llmFactory,
        IPromptCatalog prompts,
        ModelProviderConfig initialProfile,
        RunSettings settings,
        IEditorPeripheral? peripheral = null,
        PromptCacheLedger? sessionLedger = null,
        WorkspaceSymbolContextSource? astSource = null,
        TaskPromptSet? promptSet = null)
    {
        ArgumentNullException.ThrowIfNull(llmFactory);
        ArgumentNullException.ThrowIfNull(prompts);
        ArgumentNullException.ThrowIfNull(initialProfile);
        _settings = settings ?? throw new ArgumentNullException(nameof(settings));
        promptSet ??= TaskPromptSet.Task;

        var jsonOptions = OrchestrationJsonContext.Default.Options;
        var symbols = astSource ?? new WorkspaceSymbolContextSource(peripheral);
        var hydration = new WorkspaceHydrationPhase(peripheral);
        var context = new RunContextExpander(peripheral, hydration, symbols, sessionLedger);

        _stages = new IPipelineStage[]
        {
            new DiscoveryStage(peripheral, symbols, new WorkspaceDiscoveryPhase(llmFactory, prompts, jsonOptions), hydration, new ReferenceExcerptPhase(peripheral), context, initialProfile, promptSet),
            new DesignStage(new DesignPhase(new StageFailoverExecutor(llmFactory, initialProfile, _settings.AgentProfiles), prompts, jsonOptions), context, initialProfile, prompts, promptSet),
            new SynthesisStage(new MutationSynthesisPhase(jsonOptions, prompts, keepChats: true, promptSet: promptSet), context, llmFactory, initialProfile,
                new ReferenceExcerptPhase(peripheral), prompts),
            new CompletionStage(peripheral, new ChangeSetAssemblyService(), initialProfile)
        };
    }

    public async IAsyncEnumerable<PromptExecutionProgress> ExecutePipelineAsync(
        LedgerSnapshot ledger,
        RunSegment initialRunSegment,
        string userPrompt,
        IReadOnlyList<PromptAttachment>? attachments,
        AttachmentPhases attachmentPhases,
        string? reasoningEffort,
        IReadOnlyList<string>? activeScopePatterns = null,
        bool isQuickMode = false,
        string? precomputedPhase0Ast = null,
        IReadOnlyList<string>? predecessorSymbols = null,
        WorkspaceSymbolMapPayload? precomputedSymbolMap = null,
        ArchScopeSelection? archSelection = null,
        UsageGapPolicy? resolveUsageGap = null,
        LargeContextPolicy? confirmLargeContext = null,
        TaskSizePolicy? confirmTaskSize = null,
        [EnumeratorCancellation] CancellationToken ct = default)
    {
        var run = new PipelineRun(
            ledger, initialRunSegment, userPrompt, attachments, attachmentPhases,
            reasoningEffort, activeScopePatterns, isQuickMode, precomputedPhase0Ast, _settings)
        {
            PredecessorSymbols = predecessorSymbols,
            PrecomputedSymbolMap = precomputedSymbolMap,
            ArchSelection = _settings.EnableArchitectureDag ? archSelection : null,
            ResolveUsageGap = resolveUsageGap,
            ConfirmLargeContext = confirmLargeContext,
            ConfirmTaskSize = confirmTaskSize
        };

        foreach (var stage in _stages)
        {
            await foreach (var progress in stage.RunAsync(run, ct))
            {
                yield return progress;
            }

            if (run.Stopped) yield break;
        }
    }
}
