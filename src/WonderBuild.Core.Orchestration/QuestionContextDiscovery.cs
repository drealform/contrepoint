using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using WonderBuild.Core.Configuration;
using WonderBuild.Core.Ipc;
using WonderBuild.Core.Llm;
using WonderBuild.Core.Llm.PromptCache;
using WonderBuild.Core.Models;
using WonderBuild.Core.Orchestration.Pipelines;
using WonderBuild.Core.Orchestration.Pipelines.Phases;
using WonderBuild.Core.Orchestration.Pipelines.Stages;
using WonderBuild.Core.Orchestration.PromptCache.Sources;
using WonderBuild.Core.Prompts;

namespace WonderBuild.Core.Orchestration;

/// <summary>
/// A question to find the context for. <paramref name="BaseSegment"/> is the editor context (and conversation journal)
/// the found files are composed with. <paramref name="Settings"/> gives the profiles the discovery profile is resolved
/// from and the outline's inventory scope. <paramref name="DispatchPhaseName"/> names the discovery call in telemetry:
/// null for Phase 0's, <see cref="WonderBuild.Core.Telemetry.LlmDispatchPhases.QuickAsk"/> for a call outside a run.
/// <paramref name="PrecomputedOutline"/> is the lean outline when the caller already has it (the large-outline check's).
/// </summary>
public sealed record QuestionContextRequest(
    string Question,
    LedgerSnapshot Ledger,
    RunSegment BaseSegment,
    ModelProviderConfig Profile,
    string? ReasoningEffort,
    RunSettings Settings,
    IReadOnlyList<string>? ScopePatterns = null,
    IReadOnlyList<PromptAttachment>? Attachments = null,
    string? DispatchPhaseName = null,
    string? PrecomputedOutline = null,
    WorkspaceSymbolMapPayload? PrecomputedSymbolMap = null);

/// <summary>
/// The context found for a question: <see cref="RunSegment"/> (the base segment with the targeted outline, editor
/// context, files and usage excerpts as its R0) and the <see cref="Files"/> read; else <see cref="FailureReason"/>.
/// <see cref="Usage"/> and <see cref="Composition"/> are the discovery call's (null when it was not made);
/// <see cref="LogMessages"/> are the lines to log, in order, on success and on failure.
/// </summary>
public sealed record QuestionContext(
    RunSegment? RunSegment,
    IReadOnlyList<string> Files,
    TokenUsageInfo? Usage,
    PromptCompositionRecord? Composition,
    IReadOnlyList<string> LogMessages,
    string? FailureReason = null)
{
    public bool Succeeded => FailureReason == null && RunSegment != null;

    internal static QuestionContext Failed(string reason, TokenUsageInfo? usage = null, PromptCompositionRecord? composition = null, IReadOnlyList<string>? logs = null) =>
        new(null, Array.Empty<string>(), usage, composition, logs ?? Array.Empty<string>(), reason);
}

/// <summary>
/// Phase 0 for a question (docs/ask-context-modes.md, own hydration): collects the symbol map, asks the discovery model
/// which files answer the question (<see cref="PromptIds.AskDiscoveryScope"/>), reads them with usage excerpts and
/// composes them with the targeted outline, as <see cref="DiscoveryStage"/> does for a task.
/// INVARIANT: stores nothing. The ledger's active run context and committed prefix hashes are left alone (the
/// discovery call is composed with no cached tokens, so its ledger's hash tracker is only read and may be null).
/// </summary>
public sealed class QuestionContextDiscovery
{
    public const string NoEditorReason = "The editor is not connected.";

    private readonly IEditorPeripheral? _peripheral;
    private readonly WorkspaceSymbolContextSource _astSource;
    private readonly WorkspaceDiscoveryPhase _discovery;
    private readonly DiscoveryContextComposer _composer;

    public QuestionContextDiscovery(LlmServiceFactory llmFactory, IPromptCatalog prompts, IEditorPeripheral? peripheral, WorkspaceSymbolContextSource astSource)
    {
        ArgumentNullException.ThrowIfNull(llmFactory);
        ArgumentNullException.ThrowIfNull(prompts);
        _peripheral = peripheral;
        _astSource = astSource ?? throw new ArgumentNullException(nameof(astSource));
        _discovery = new WorkspaceDiscoveryPhase(llmFactory, prompts);
        _composer = new DiscoveryContextComposer(astSource, new WorkspaceHydrationPhase(peripheral), new ReferenceExcerptPhase(peripheral));
    }

    /// <summary>
    /// The context for <see cref="QuestionContextRequest.Question"/>. Fails (never throws) when the editor is not
    /// connected, the symbol map cannot be collected, or the discovery call fails; cancellation throws.
    /// </summary>
    public async Task<QuestionContext> DiscoverAsync(QuestionContextRequest request, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(request.Ledger);
        ArgumentNullException.ThrowIfNull(request.BaseSegment);
        ArgumentNullException.ThrowIfNull(request.Profile);
        ArgumentNullException.ThrowIfNull(request.Settings);
        if (_peripheral is not { IsConnected: true }) return QuestionContext.Failed(NoEditorReason);

        WorkspaceSymbolMapPayload symbolMap;
        DiscoveryResult discovery;
        try
        {
            symbolMap = await WorkspaceSymbolMapCollector.CollectAsync(_peripheral, _astSource, ct, request.PrecomputedSymbolMap);
            if (WorkspaceSymbolMapCollector.IsEmptyWorkspace(symbolMap))
            {
                return new QuestionContext(
                    request.BaseSegment, Array.Empty<string>(), null, null, new[] { WorkspaceSymbolMapCollector.EmptyWorkspaceLog });
            }

            discovery =await _discovery.RequestFilesAsync(
                request.Ledger,
                request.Question,
                request.Attachments,
                await _composer.LeanOutlineAsync(request.PrecomputedOutline, request.ScopePatterns, ct),
                request.Profile,
                request.ReasoningEffort,
                request.BaseSegment.H0_ConversationJournal,
                request.Settings.AgentProfiles,
                ct,
                PromptIds.AskDiscoveryScope,
                request.DispatchPhaseName,
                workspaceRoot: symbolMap.WorkspaceRoot);
        }
        catch (InvalidOperationException ex) when (!ct.IsCancellationRequested)
        {
            return QuestionContext.Failed(ex.Message);
        }

        var logs = new List<string>(2);
        if (discovery.LogMessage != null) logs.Add(discovery.LogMessage);
        if (!discovery.Succeeded)
        {
            return QuestionContext.Failed(discovery.FailureReason ?? "Workspace discovery failed.", discovery.Usage, discovery.Composition, logs);
        }

        var loadPaths = DiscoveryContextComposer.ResolveLoadPaths(discovery.FilesToLoad, symbolMap);
        var loaded = await _composer.LoadAsync(
            symbolMap, loadPaths, discovery.UsageSymbols, request.BaseSegment, request.ScopePatterns, request.Settings.LimitFileInventoryToScope, ct);
        if (loaded.ExcerptsLog != null) logs.Add(loaded.ExcerptsLog);

        return new QuestionContext(
            request.BaseSegment with { R0_BaseContext = loaded.Context },
            loadPaths,
            discovery.Usage,
            discovery.Composition,
            logs);
    }
}
