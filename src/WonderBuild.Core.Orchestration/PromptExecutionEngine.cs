using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Threading.Tasks;
using WonderBuild.Architecture;
using WonderBuild.Architecture.Runs;
using WonderBuild.Core.Configuration;
using WonderBuild.Core.History;
using WonderBuild.Core.Ipc;
using WonderBuild.Core.Llm;
using WonderBuild.Core.Llm.PromptCache;
using WonderBuild.Core.Llm.Schemas;
using WonderBuild.Core.Llm.Transport;
using WonderBuild.Core.Models;
using WonderBuild.Core.Orchestration.Pipelines;
using WonderBuild.Core.Orchestration.PromptCache;
using WonderBuild.Core.Orchestration.PromptCache.Sources;
using WonderBuild.Core.Prompts;

namespace WonderBuild.Core.Orchestration;

public sealed class PromptExecutionEngine
{
    public const int LargeAstTokenThreshold = WorkspaceExclusionRecord.DefaultLargeAstTokenThreshold;

    /// <summary>How the answer starts when the run is cancelled before any model call (the large-outline question declined).</summary>
    public const string CancelledBeforeStartPrefix = "Execution cancelled:";
    public const string OwnHydrationNoEditorError = "Error: Own hydration needs the editor connected.";

    private readonly LlmServiceFactory _llmFactory;
    private readonly IEditorPeripheral? _peripheral;
    private readonly PromptContextCoordinator _contextCoordinator;
    private readonly IPromptCatalog _prompts;
    private readonly IUserSettingsSource _settings;

    public PromptCacheLedger? PromptLedger => _contextCoordinator.PromptLedger;
    public PromptContextCoordinator ContextCoordinator => _contextCoordinator;

    public PromptExecutionEngine(
        LlmServiceFactory llmFactory,
        IPromptCatalog prompts,
        IUserSettingsSource settings,
        IEditorPeripheral? peripheral = null,
        PromptCacheLedger? sessionLedger = null,
        WorkspaceSymbolContextSource? astSource = null,
        ConversationJournalCoordinator? journalCoordinator = null)
    {
        _settings = settings ?? throw new ArgumentNullException(nameof(settings));
        _llmFactory = llmFactory ?? throw new ArgumentNullException(nameof(llmFactory));
        _prompts = prompts ?? throw new ArgumentNullException(nameof(prompts));
        _peripheral = peripheral;
        _contextCoordinator = new PromptContextCoordinator(
            peripheral,
            sessionLedger,
            astSource,
            journalCoordinator);
    }

    /// <summary>
    /// Coordinates prompt preparation, AST budget guard verification, and route dispatching.
    /// </summary>
    public async IAsyncEnumerable<PromptExecutionProgress> ExecuteStreamAsync(
        PromptExecutionOptions options,
        [EnumeratorCancellation] CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(options);

        // Read once: a settings change made while the task runs does not reach it half-way.
        var settings = options.Settings ?? RunSettings.Capture(_settings.Current);
        var (profile, client, configError) = ResolveProfileAndClient(settings);
        if (configError != null || profile == null || client == null)
        {
            yield return new PromptExecutionProgress(string.Empty, StatusMessage: configError ?? "Failed to initialize LLM client.");
            yield break;
        }

        // The kept chat already holds the context: no ledger, no outline, no workspace reads, no editor needed.
        if (IsContinueChatAsk(options))
        {
            await foreach (var progress in ExecuteContinueChatAskAsync(profile, options, ct).WithCancellation(ct))
            {
                yield return progress;
            }
            yield break;
        }

        var systemInstruction = PromptPayloadBuilder.BuildInvariantSystemInstruction(_prompts);
        var resolvedContext = await _contextCoordinator.ResolveContextAsync(
            systemInstruction,
            storeAsActiveRun: PromptTypes.IsTaskLike(options.PromptType),
            ct: ct,
            runId: options.RunId);

        if (IsSelectedTaskAsk(options))
        {
            await foreach (var progress in ExecuteSelectedTaskAskAsync(profile, client, resolvedContext, options, settings, ct).WithCancellation(ct))
            {
                yield return progress;
            }
            yield break;
        }

        bool isOwnHydrationAsk = IsOwnHydrationAsk(options);
        if (isOwnHydrationAsk && _peripheral is not { IsConnected: true })
        {
            yield return new PromptExecutionProgress(string.Empty, StatusMessage: OwnHydrationNoEditorError);
            yield break;
        }

        var (isAstApproved, astProgress, phase0Ast, symbolMap) = await CheckAstBudgetAsync(options, ct);
        if (!isAstApproved)
        {
            if (astProgress != null) yield return astProgress;
            yield break;
        }

        if (!string.IsNullOrWhiteSpace(phase0Ast))
        {
            resolvedContext = resolvedContext with { PrecomputedPhase0Ast = phase0Ast };
        }

        resolvedContext = resolvedContext with { PrecomputedSymbolMap = symbolMap };

        var executionStream = options.PromptType switch
        {
            _ when PromptTypes.IsTaskLike(options.PromptType) => ExecuteTaskPipelineAsync(profile, resolvedContext, options, settings, ct),
            PromptType.Plan => ExecutePlanDraftAsync(profile, client, resolvedContext, options, settings, ct),
            _ when isOwnHydrationAsk => ExecuteOwnHydrationAskAsync(profile, client, resolvedContext, options, settings, ct),
            _ => ExecuteConsultationAsync(profile, client, resolvedContext, options, ct)
        };

        await foreach (var progress in executionStream.WithCancellation(ct))
        {
            yield return progress;
        }
    }

    /// <summary>
    /// Preserves exact signature for existing callers (PromptExecutionViewModel, tests).
    /// </summary>
    public IAsyncEnumerable<PromptExecutionProgress> ExecuteStreamAsync(
        string userPrompt,
        string? reasoningEffort = null,
        PromptType promptType = PromptType.Task,
        Func<int, int, Task<bool>>? confirmLargeAst = null,
        IReadOnlyList<string>? activeScopePatterns = null,
        bool isQuickMode = false,
        CancellationToken ct = default)
    {
        var options = new PromptExecutionOptions(
            UserPrompt: userPrompt,
            Attachments: null,
            AttachmentPhases: AttachmentPhases.Default,
            ReasoningEffort: reasoningEffort,
            PromptType: promptType,
            ConfirmLargeAst: confirmLargeAst,
            ActiveScopePatterns: activeScopePatterns,
            IsQuickMode: isQuickMode);

        return ExecuteStreamAsync(options, ct);
    }

    /// <summary>
    /// Positional overload supporting explicit attachments and phase propagation.
    /// </summary>
    public IAsyncEnumerable<PromptExecutionProgress> ExecuteStreamAsync(
        string userPrompt,
        IReadOnlyList<PromptAttachment>? attachments,
        AttachmentPhases attachmentPhases = AttachmentPhases.Default,
        string? reasoningEffort = null,
        PromptType promptType = PromptType.Task,
        Func<int, int, Task<bool>>? confirmLargeAst = null,
        IReadOnlyList<string>? activeScopePatterns = null,
        bool isQuickMode = false,
        CancellationToken ct = default)
    {
        var options = new PromptExecutionOptions(
            UserPrompt: userPrompt,
            Attachments: attachments,
            AttachmentPhases: attachmentPhases,
            ReasoningEffort: reasoningEffort,
            PromptType: promptType,
            ConfirmLargeAst: confirmLargeAst,
            ActiveScopePatterns: activeScopePatterns,
            IsQuickMode: isQuickMode);

        return ExecuteStreamAsync(options, ct);
    }

    private (ModelProviderConfig? Profile, ILlmClient? Client, string? Error) ResolveProfileAndClient(RunSettings settings)
    {
        var primaryProfile = settings.ActiveProfile;

        if (primaryProfile == null)
        {
            return (null, null, "No agent profiles configured. Please open Settings.");
        }

        var primaryClient = _llmFactory.CreateClientForProfile(primaryProfile);
        if (primaryClient == null)
        {
            return (null, null, $"Could not initialize client for profile '{primaryProfile.ProfileName}'.");
        }

        return (primaryProfile, primaryClient, null);
    }

    private async Task<(bool Approved, PromptExecutionProgress? AbortProgress, string? Phase0Ast, WorkspaceSymbolMapPayload? SymbolMap)> CheckAstBudgetAsync(
        PromptExecutionOptions options,
        CancellationToken ct)
    {
        int astTokens = 0;
        string? phase0Ast = null;
        WorkspaceSymbolMapPayload? symbolMap = null;
        if (_peripheral != null && _peripheral.IsConnected && _contextCoordinator.AstSource != null)
        {
            var (ast, tokens, _, map) = await _contextCoordinator.AstSource.GetPhase0LeanAstWithMapAsync(options.ActiveScopePatterns, ct: ct);
            phase0Ast = ast;
            astTokens = tokens;
            symbolMap = map;
        }
        else
        {
            astTokens = _contextCoordinator.AstSource?.LastBaseTokens ?? 0;
        }

        int threshold = _contextCoordinator.AstSource?.LargeAstTokenThreshold > 0
            ? _contextCoordinator.AstSource.LargeAstTokenThreshold
            : LargeAstTokenThreshold;

        if (astTokens > threshold && options.ConfirmLargeAst != null)
        {
            bool approved = await options.ConfirmLargeAst(astTokens, threshold);
            if (!approved)
            {
                var progress = new PromptExecutionProgress(
                    string.Empty,
                    StatusMessage: $"{CancelledBeforeStartPrefix} Workspace AST size ({astTokens:N0} tokens) exceeded threshold ({threshold:N0} tokens).",
                    LogMessage: $"[{DateTime.Now:HH:mm:ss.fff}] [WARN] Prompt execution cancelled by user: AST size ({astTokens:N0} tokens) exceeded {threshold:N0} token limit.");

                return (false, progress, null, null);
            }
        }

        return (true, null, phase0Ast, symbolMap);
    }

    private async IAsyncEnumerable<PromptExecutionProgress> ExecuteTaskPipelineAsync(
        ModelProviderConfig profile,
        ResolvedPromptContext resolvedContext,
        PromptExecutionOptions options,
        RunSettings settings,
        [EnumeratorCancellation] CancellationToken ct)
    {
        var orchestrator = new SovereignPipelineOrchestrator(
            _llmFactory,
            _prompts,
            profile,
            settings,
            _peripheral,
            _contextCoordinator.PromptLedger,
            _contextCoordinator.AstSource,
            TaskPromptSet.For(options.PromptType, options.ListsProblems, useCraftStub: settings.EnableCraftMode && options.UseCraftStub));

        await foreach (var progress in orchestrator.ExecutePipelineAsync(
            resolvedContext.Ledger,
            resolvedContext.RunSegment,
            options.UserPrompt,
            options.Attachments,
            options.AttachmentPhases,
            options.ReasoningEffort,
            options.ActiveScopePatterns,
            options.IsQuickMode,
            precomputedPhase0Ast: resolvedContext.PrecomputedPhase0Ast,
            precomputedSymbolMap: resolvedContext.PrecomputedSymbolMap,
            predecessorSymbols: options.PredecessorSymbols,
            archSelection: settings.EnableArchitectureDag ? options.ArchSelection : null,
            resolveUsageGap: options.ResolveUsageGap,
            confirmLargeContext: options.ConfirmLargeContext,
            confirmTaskSize: options.ConfirmTaskSize,
            ct: ct).WithCancellation(ct))
        {
            yield return progress;
        }
    }

    /// <summary>The run segment with the Phase 0 lean outline in front of the editor context (Ask and Plan).</summary>
    private async Task<RunSegment> WithLeanOutlineAsync(ResolvedPromptContext resolvedContext, PromptExecutionOptions options, CancellationToken ct)
    {
        var runSegment = resolvedContext.RunSegment;
        if (_peripheral == null || !_peripheral.IsConnected || _contextCoordinator.AstSource == null) return runSegment;

        string? leanAst = resolvedContext.PrecomputedPhase0Ast;
        if (string.IsNullOrWhiteSpace(leanAst))
        {
            var (ast, _, _) = await _contextCoordinator.AstSource.GetPhase0LeanAstAsync(options.ActiveScopePatterns, ct: ct);
            leanAst = ast;
        }

        if (string.IsNullOrWhiteSpace(leanAst)) return runSegment;

        string mergedContext = !string.IsNullOrWhiteSpace(runSegment.R0_BaseContext)
            ? $"{leanAst}\n\n{runSegment.R0_BaseContext}"
            : leanAst;
        return runSegment with { R0_BaseContext = mergedContext };
    }

    /// <summary>The most files a plan reads before slicing; a longer discovery answer is cut to its first ones.</summary>
    public const int PlanDiscoveryMaxFiles = 4;

    /// <summary>
    /// The plan check's disk test: a planned path that exists under a workspace folder of the map is no wrong path, even
    /// when the outline does not show it. Null without a map (the outline alone decides).
    /// </summary>
    private static Func<string, bool>? PlannedFileExists(WorkspaceSymbolMapPayload? symbolMap) =>
        symbolMap == null ? null : path => MissingFileResolutionService.TryResolveOnDisk(path, symbolMap) != null;

    /// <summary>
    /// The planning call (<see cref="PlanDraftingPhase.RunAsync"/>) on the consultation context. Before it, the plan
    /// reads a few key files (<see cref="DiscoverPlanContextAsync"/>), composed with the lean outline of the whole
    /// workspace; when that fails the plan is drawn on the outline alone, as before (the plan is never blocked).
    /// </summary>
    private async IAsyncEnumerable<PromptExecutionProgress> ExecutePlanDraftAsync(
        ModelProviderConfig profile,
        ILlmClient client,
        ResolvedPromptContext resolvedContext,
        PromptExecutionOptions options,
        RunSettings settings,
        [EnumeratorCancellation] CancellationToken ct)
    {
        var (found, discoveryError) = await DiscoverPlanContextAsync(profile, resolvedContext, options, settings, ct);
        if (found != null)
        {
            if (found.Usage != null || found.Composition != null)
            {
                yield return new PromptExecutionProgress(string.Empty, Usage: found.Usage, StructuredPayload: found.Composition);
            }

            foreach (var log in found.LogMessages)
            {
                yield return new PromptExecutionProgress(string.Empty, LogMessage: log);
            }
        }

        RunSegment runSegment;
        if (found is { Succeeded: true })
        {
            runSegment = found.RunSegment!;
            yield return new PromptExecutionProgress(string.Empty, HydrationFiles: found.Files);
        }
        else
        {
            if ((found?.FailureReason ?? discoveryError) is { } reason)
            {
                yield return new PromptExecutionProgress(string.Empty,
                    LogMessage: $"[{DateTime.Now:HH:mm:ss.fff}] [PLAN] Reading key files failed ({reason}); planning on the outline only.");
            }

            runSegment = await WithLeanOutlineAsync(resolvedContext, options, ct);
        }

        if (await LargeContextCheck.StopAsync(options.ConfirmLargeContext, resolvedContext.Ledger, runSegment, options.UserPrompt, ct) is { } stopped)
        {
            yield return stopped;
            yield break;
        }

        // The profile may plan on another thinking level than the one selected; the tasks keep the selected one.
        string? reasoningEffort = PhaseProfileResolver.ResolvePlanReasoningEffort(profile, options.ReasoningEffort);
        bool forcedToolChoice = profile.UsesForcedToolChoice(reasoningEffort);
        // Plan drafting loads no files, so the scope only needs its T1 text; anchors are checked against the map when known.
        string? archScopeText = settings.EnableArchitectureDag
            ? ArchRunScopeBuilder.Resolve(options.ArchSelection, resolvedContext.PrecomputedSymbolMap)?.ArchitecturalScopeText
            : null;

        var stream = PlanDraftingPhase.RunAsync(
            _prompts,
            new PlanDraftRequest(options.UserPrompt, options.Attachments, options.IsQuickMode, _contextCoordinator.AstSource?.LastLeanOutlineFiles, profile.ProfileName, options.PlanRevision, archScopeText, settings.EnableCraftMode, options.PlanTaskPromptStyle,
                PlannedFileExists(resolvedContext.PrecomputedSymbolMap)),
            tail => PromptLayoutComposer.Compose(
                resolvedContext.Ledger, runSegment, tail, forcedToolChoice, PlanDraftingPhase.PhaseId, PlanDraftingPhase.PhaseName),
            (composed, onAnswer, token) => ExecuteConsultationTransportLoopAsync(
                profile, client, composed, reasoningEffort, token, composed.OutputSpec, onAnswer, reportFailure: false),
            ct);

        await foreach (var progress in stream.WithCancellation(ct))
        {
            yield return progress;
        }
    }

    /// <summary>
    /// The plan's own hydration: an Ask's (<see cref="QuestionContextDiscovery"/>) with the goal as the question (a
    /// re-plan's notes added), <see cref="PromptIds.PlanDiscoveryScope"/> as its role, at most
    /// <see cref="PlanDiscoveryMaxFiles"/> files as extended outlines (no code, no usages), and the lean outline kept. A re-plan reads too; Quick mode reads nothing
    /// and plans on the outline alone. Null in Quick mode or without an editor or outline source (nothing to read; no
    /// failure); an exception is returned as the error.
    /// </summary>
    private async Task<(QuestionContext? Found, string? Error)> DiscoverPlanContextAsync(
        ModelProviderConfig profile,
        ResolvedPromptContext resolvedContext,
        PromptExecutionOptions options,
        RunSettings settings,
        CancellationToken ct)
    {
        if (options.IsQuickMode) return (null, null);

        var astSource = _contextCoordinator.AstSource;
        if (astSource == null || _peripheral is not { IsConnected: true }) return (null, null);

        try
        {
            var found = await new QuestionContextDiscovery(_llmFactory, _prompts, _peripheral, astSource).DiscoverAsync(
                new QuestionContextRequest(
                    PlanDiscoveryQuestion(options),
                    resolvedContext.Ledger,
                    resolvedContext.RunSegment,
                    profile,
                    options.ReasoningEffort,
                    settings,
                    options.ActiveScopePatterns,
                    options.AttachmentPhases.HasFlag(AttachmentPhases.Discovery) ? options.Attachments : null,
                    PrecomputedOutline: resolvedContext.PrecomputedPhase0Ast,
                    PrecomputedSymbolMap: resolvedContext.PrecomputedSymbolMap,
                    ScopePromptId: PromptIds.PlanDiscoveryScope,
                    KeepLeanOutline: true,
                    MaxFiles: PlanDiscoveryMaxFiles,
                    DesignOnly: true),
                ct);
            return (found, null);
        }
        catch (Exception ex) when (!ct.IsCancellationRequested)
        {
            Serilog.Log.Warning(ex, "[PLAN] Reading key files before planning failed");
            return (null, ex.Message);
        }
    }

    /// <summary>What the plan's discovery is asked: the goal, and a re-plan's notes (they may need other files).</summary>
    internal static string PlanDiscoveryQuestion(PromptExecutionOptions options) =>
        options.PlanRevision is { Notes.Count: > 0 } revision
            ? $"{options.UserPrompt}\n\n{string.Join("\n", revision.Notes.Select(n => $"- {n}"))}"
            : options.UserPrompt;

    private static bool IsSelectedTaskAsk(PromptExecutionOptions options) =>
        options.PromptType == PromptType.Ask && options.AskContext?.Mode == AskContextMode.SelectedTaskContext;

    /// <summary>An Ask on the files the selected task read (<see cref="SelectedTaskContextBuilder"/>); no lean outline.</summary>
    private async IAsyncEnumerable<PromptExecutionProgress> ExecuteSelectedTaskAskAsync(
        ModelProviderConfig profile,
        ILlmClient client,
        ResolvedPromptContext resolvedContext,
        PromptExecutionOptions options,
        RunSettings settings,
        [EnumeratorCancellation] CancellationToken ct)
    {
        var built = await new SelectedTaskContextBuilder(_peripheral, _contextCoordinator.AstSource).BuildAsync(
            resolvedContext.RunSegment, options.AskContext!.Files, options.ActiveScopePatterns, settings.LimitFileInventoryToScope, ct,
            resolvedContext.PrecomputedSymbolMap, resolvedContext.Ledger.L1_WorkspaceKnowledge);
        if (built.Error != null || built.RunSegment == null)
        {
            yield return new PromptExecutionProgress(string.Empty, StatusMessage: built.Error ?? SelectedTaskContextBuilder.UnreadableError);
            yield break;
        }

        if (built.Warning != null) yield return new PromptExecutionProgress(string.Empty, LogMessage: built.Warning);
        yield return new PromptExecutionProgress(string.Empty, HydrationFiles: built.Files);

        await foreach (var progress in ConsultAsync(profile, client, resolvedContext.Ledger, built.RunSegment, options, ct).WithCancellation(ct))
        {
            yield return progress;
        }
    }

    public const string NoKeptChatError = "Error: The selected task has no kept proxy chat.";

    private static bool IsContinueChatAsk(PromptExecutionOptions options) =>
        options.PromptType == PromptType.Ask && options.AskContext?.Mode == AskContextMode.ContinueChat;

    /// <summary>
    /// An Ask that continues a kept proxy chat with only the question (<see cref="ChatContinuation"/>), on the
    /// chat's own profile. It reports the chat's handle after its answer, so a follow-up Ask continues the same chat.
    /// </summary>
    private async IAsyncEnumerable<PromptExecutionProgress> ExecuteContinueChatAskAsync(
        ModelProviderConfig profile,
        PromptExecutionOptions options,
        [EnumeratorCancellation] CancellationToken ct)
    {
        var chat = options.AskContext!.Chat;
        if (chat == null)
        {
            yield return new PromptExecutionProgress(string.Empty, StatusMessage: NoKeptChatError);
            yield break;
        }

        string question = $"{_prompts.Get(PromptIds.AskContinueChat)}\n\n" +
            $"{ResolveConsultationDirective(_prompts, options.IsQuickMode)}\n\n" +
            options.UserPrompt;
        var messages = new[] { new LlmChatMessage(LlmRole.User, question, options.Attachments) };

        await foreach (var progress in new ChatContinuation(_llmFactory).AskAsync(chat, profile, options.ReasoningEffort, messages, phaseName: null, ct).WithCancellation(ct))
        {
            yield return progress;
        }
    }

    private static bool IsOwnHydrationAsk(PromptExecutionOptions options) =>
        options.PromptType == PromptType.Ask && options.AskContext?.Mode == AskContextMode.OwnHydration;

    /// <summary>
    /// An Ask that finds its own files (<see cref="QuestionContextDiscovery"/>, on the outline the large-outline check
    /// computed), then answers on them. A discovery failure fails the Ask: no answer on less context.
    /// </summary>
    private async IAsyncEnumerable<PromptExecutionProgress> ExecuteOwnHydrationAskAsync(
        ModelProviderConfig profile,
        ILlmClient client,
        ResolvedPromptContext resolvedContext,
        PromptExecutionOptions options,
        RunSettings settings,
        [EnumeratorCancellation] CancellationToken ct)
    {
        var astSource = _contextCoordinator.AstSource
            ?? throw new InvalidOperationException("Own hydration needs the workspace outline source.");
        var found = await new QuestionContextDiscovery(_llmFactory, _prompts, _peripheral, astSource).DiscoverAsync(
            new QuestionContextRequest(
                options.UserPrompt,
                resolvedContext.Ledger,
                resolvedContext.RunSegment,
                profile,
                options.ReasoningEffort,
                settings,
                options.ActiveScopePatterns,
                options.AttachmentPhases.HasFlag(AttachmentPhases.Discovery) ? options.Attachments : null,
                PrecomputedOutline: resolvedContext.PrecomputedPhase0Ast,
                PrecomputedSymbolMap: resolvedContext.PrecomputedSymbolMap),
            ct);

        if (found.Usage != null || found.Composition != null)
        {
            yield return new PromptExecutionProgress(string.Empty, Usage: found.Usage, StructuredPayload: found.Composition);
        }

        foreach (var log in found.LogMessages)
        {
            yield return new PromptExecutionProgress(string.Empty, LogMessage: log);
        }

        if (!found.Succeeded)
        {
            yield return new PromptExecutionProgress(string.Empty, StatusMessage: $"Error: Own hydration failed: {found.FailureReason}");
            yield break;
        }

        yield return new PromptExecutionProgress(string.Empty, HydrationFiles: found.Files);

        await foreach (var progress in ConsultAsync(profile, client, resolvedContext.Ledger, found.RunSegment!, options, ct).WithCancellation(ct))
        {
            yield return progress;
        }
    }

    private async IAsyncEnumerable<PromptExecutionProgress> ExecuteConsultationAsync(
        ModelProviderConfig profile,
        ILlmClient client,
        ResolvedPromptContext resolvedContext,
        PromptExecutionOptions options,
        [EnumeratorCancellation] CancellationToken ct)
    {
        var runSegment = await WithLeanOutlineAsync(resolvedContext, options, ct);
        await foreach (var progress in ConsultAsync(profile, client, resolvedContext.Ledger, runSegment, options, ct).WithCancellation(ct))
        {
            yield return progress;
        }
    }

    /// <summary>The free-text consultation (Ask) on <paramref name="runSegment"/>.</summary>
    private async IAsyncEnumerable<PromptExecutionProgress> ConsultAsync(
        ModelProviderConfig profile,
        ILlmClient client,
        LedgerSnapshot ledger,
        RunSegment runSegment,
        PromptExecutionOptions options,
        [EnumeratorCancellation] CancellationToken ct)
    {
        if (await LargeContextCheck.StopAsync(options.ConfirmLargeContext, ledger, runSegment, options.UserPrompt, ct) is { } stopped)
        {
            yield return stopped;
            yield break;
        }

        var tail = new PhaseTail(
            UserPrompt: options.UserPrompt,
            TargetScope: null,
            OutputSpec: null,
            OutputDirective: ResolveConsultationDirective(_prompts, options.IsQuickMode),
            Attachments: options.Attachments
        );

        var composed = PromptLayoutComposer.Compose(
            ledger,
            runSegment,
            tail,
            profile.UsesForcedToolChoice(options.ReasoningEffort),
            phaseId: options.PromptType.ToString(),
            phaseName: $"{options.PromptType}: Free-Text Consultation");

        yield return new PromptExecutionProgress(string.Empty, StructuredPayload: composed.Composition);

        await foreach (var progress in ExecuteConsultationTransportLoopAsync(profile, client, composed, options.ReasoningEffort, ct).WithCancellation(ct))
        {
            yield return progress;
        }
    }

    /// <summary>
    /// The consultation directive; Quick mode only adds brevity, so it keeps the base constraints. Bug runs the task
    /// pipeline and never gets here (<see cref="PromptIds.AskConsultBug"/> is kept for a future diagnose-only option).
    /// </summary>
    internal static string ResolveConsultationDirective(IPromptCatalog prompts, bool isQuickMode)
    {
        ArgumentNullException.ThrowIfNull(prompts);
        string baseDirective = prompts.Get(PromptIds.AskConsultAsk);
        return isQuickMode ? $"{baseDirective} {prompts.Get(PromptIds.AskConsultQuick)}" : baseDirective;
    }

    private async IAsyncEnumerable<PromptExecutionProgress> ExecuteConsultationTransportLoopAsync(
        ModelProviderConfig profile,
        ILlmClient client,
        ComposedPrompt composed,
        string? reasoningEffort,
        [EnumeratorCancellation] CancellationToken ct,
        StructuredOutputSpec? output = null,
        Action<string>? onAnswer = null,
        bool reportFailure = true)
    {
        string effectiveCacheKey = composed.Proof.SessionPrefixHash;
        int maxRetries = Math.Max(1, profile.MaxErrorRetriesBeforeFallback);
        Exception? lastError = null;

        for (int attempt = 1; attempt <= maxRetries; attempt++)
        {
            ct.ThrowIfCancellationRequested();

            var result = await RunSingleTransportAttemptAsync(
                client,
                profile,
                composed.Messages,
                isFallback: false,
                reasoningEffort: reasoningEffort,
                output: output,
                cachedContentName: effectiveCacheKey,
                ct: ct,
                phaseName: composed.Composition.PhaseName,
                phaseId: composed.Composition.PhaseId);

            TokenUsageInfo? lastUsage = null;
            while (await result.ProgressReader.WaitToReadAsync(ct))
            {
                while (result.ProgressReader.TryRead(out var chunk))
                {
                    if (chunk.Usage != null) lastUsage = chunk.Usage;
                    yield return chunk;
                }
            }

            if (result.Succeeded && result.LastError == null)
            {
                onAnswer?.Invoke(result.Content);

                yield return new PromptExecutionProgress(
                    result.Content,
                    Usage: lastUsage, // already passed on by the transport: its call id makes the composition count it once
                    CutAtOutputLimit: result.CutAtOutputLimit);

                yield break;
            }

            lastError = result.LastError ?? lastError;
            if (result.LastError != null && attempt < maxRetries)
            {
                WonderBuild.Core.Telemetry.SystemHealthTelemetryStore.Instance.RecordErrorRetry(
                    profile.ProfileName,
                    profile.ModelName,
                    "Consultation",
                    attempt,
                    maxRetries,
                    result.LastError.Message);

                await Task.Delay(1500 * attempt, ct);
            }
        }

        // Every attempt failed: say so, or the run ends without an answer and is taken as completed. A caller that
        // reports the failure itself (plan drafting: no answer) turns this off.
        ct.ThrowIfCancellationRequested();
        if (reportFailure) yield return new PromptExecutionProgress(string.Empty, StatusMessage: $"Error: {ChatContinuation.DescribeFailure(lastError)}");
    }

    public static Task<TransportAttemptResult> RunSingleTransportAttemptAsync(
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
        string? phaseId = null)
    {
        return LlmTransportDispatcher.DispatchAttemptAsync(
            client, profile, messages, isFallback, reasoningEffort, output, cachedContentName, ct, phaseName, keepChat, continueChat,
            reusedChatTokens, phaseId: phaseId);
    }

    public static LlmRequest BuildTransportRequest(
        IReadOnlyList<LlmChatMessage> messages,
        ModelProviderConfig profile,
        string? reasoningEffort,
        StructuredOutputSpec? output = null,
        string? cachedContentName = null)
    {
        return LlmTransportDispatcher.BuildTransportRequest(messages, profile, reasoningEffort, output, cachedContentName);
    }
}