using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Serilog;
using WonderBuild.Core.Ipc;
using WonderBuild.Core.Llm;
using WonderBuild.Core.Orchestration.Pipelines;
using WonderBuild.Core.Orchestration.Pipelines.Phases;
using WonderBuild.Core.Llm.Schemas;
using WonderBuild.Core.Models;
using WonderBuild.Core.Llm.PromptCache;
using WonderBuild.Core.Orchestration;
using WonderBuild.Core.Orchestration.Schemas;
using WonderBuild.Presentation.Abstractions;
using WonderBuild.Presentation.Staging.Abstractions;
using WonderBuild.Presentation.Staging.ViewModels.Components;
using WonderBuild.Presentation.Staging.ViewModels.Graph;
using WonderBuild.Core.Prompts;

namespace WonderBuild.Presentation.Staging.Services;

public sealed class MutationBranchSynthesisService : IStagingBranchSynthesisService
{
    private readonly LlmServiceFactory _llmFactory;
    private readonly IEditorPeripheral? _peripheral;
    private readonly PromptCacheLedger? _promptLedger;
    private readonly IPromptCatalog _prompts;

    private readonly IDiagnosticsLogSink? _logSink;

    private int _busyCount;
    public bool IsBusy => _busyCount > 0;
    public event Action? BusyChanged;
    
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNameCaseInsensitive = true
    };

    public MutationBranchSynthesisService(
        LlmServiceFactory llmFactory,
        IPromptCatalog prompts,
        IEditorPeripheral? peripheral,
        IDiagnosticsLogSink? logSink = null,
        PromptCacheLedger? sessionLedger = null)
    {
        _llmFactory = llmFactory ?? throw new ArgumentNullException(nameof(llmFactory));
        _prompts = prompts ?? throw new ArgumentNullException(nameof(prompts));
        _peripheral = peripheral;
        _logSink = logSink;
        _promptLedger = sessionLedger;
    }

    public Task RetryMutationSynthesisAsync(
        string targetId,
        IStagingSynthesisTarget coordinator,
        IAgentProfileProvider agentConfig,
        CancellationToken ct = default) =>
        RetryMutationSynthesisAsync(ScopedMutationId.Direct(targetId), coordinator, agentConfig, ct);

    /// <summary>The synthesis profile's client, else the base profile's; a factory that throws (e.g. a bad base URL) yields null and its message.</summary>
    private ILlmClient? CreateClientOrNull(ModelProviderConfig profile, ModelProviderConfig baseProfile, out string? error)
    {
        error = null;
        try
        {
            return _llmFactory.CreateClientForProfile(profile) ?? _llmFactory.CreateClientForProfile(baseProfile);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            error = ex.Message;
            return null;
        }
    }

    public async Task RetryMutationSynthesisAsync(
        ScopedMutationId targetId,
        IStagingSynthesisTarget coordinator,
        IAgentProfileProvider agentConfig,
        CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(targetId.MutationId);
        ArgumentNullException.ThrowIfNull(coordinator);
        ArgumentNullException.ThrowIfNull(agentConfig);
        string? branchScopeId = targetId.ScopeId;

        IncrementBusy();
        try
        {
            var vertex = coordinator.QueueStore.Find(targetId);
            if (vertex == null)
            {
                _logSink?.AppendLog($"[RETRY ERROR] Mutation '{targetId}' not found in store.");
                return;
            }

            // A symbol or file delete has no code to generate: it is made ready without a model call
            if (vertex.Action.NeedsNoCode())
            {
                coordinator.UpdateMutationResult(new MutationCodeResult(targetId.ToString(), string.Empty, vertex.SearchAnchor));
                return;
            }

            var baseProfile = agentConfig.GetActiveProfileConfig();
            if (baseProfile == null)
            {
                coordinator.MarkMutationError(targetId, "No active agent profile configured.");
                return;
            }

            var profile = PhaseProfileResolver.ResolveSynthesisProfile(baseProfile);
            var client = CreateClientOrNull(profile, baseProfile, out var clientError);
            if (client == null)
            {
                coordinator.MarkMutationError(targetId, clientError ?? $"Could not instantiate client for profile '{profile.ProfileName}'.");
                return;
            }

            vertex.IsSynthesizing = true;
            vertex.ErrorMessage = null;

            var target = await ReadRetryTargetAsync(vertex.FilePath, ct);
            var context = target?.Text ?? string.Empty;
            if (string.IsNullOrEmpty(context) && _peripheral is { IsConnected: true })
            {
                var activeDoc = await _peripheral.GetActiveEditorContextAsync(ct);
                context = activeDoc?.Content ?? string.Empty;
            }

            var action = vertex.Action;

            var retryTarget = new TargetChangeItem(
                Id: vertex.Id,
                FilePath: vertex.FilePath,
                Description: vertex.Description,
                TargetSymbol: vertex.TargetSymbol,
                Action: action,
                SearchAnchor: vertex.SearchAnchor,
                Kind: vertex.Kind
            );

            var retryOutline = new TaskOutlineSchema(
                ChallengeLevel.Moderate,
                "Targeted mutation retry",
                null,
                null,
                new[] { retryTarget }
            );

            // Reuse the exact Session Ledger & Run Context (including all hydrated files) from the planning run
            LedgerSnapshot ledger;
            RunSegment runSegment;
            FileBaseline? generatedFrom = null;

            if (_promptLedger != null && _promptLedger.TryGetActiveRunContext(out var cachedLedger, out var cachedRun) && cachedLedger != null && cachedRun != null)
            {
                ledger = cachedLedger;
                runSegment = cachedRun;
            }
            else
            {
                ledger = new LedgerSnapshot(
                    L0_SystemInstruction: PromptPayloadBuilder.BuildInvariantSystemInstruction(_prompts),
                    L1_WorkspaceKnowledge: string.Empty
                );
                runSegment = new RunSegment(R0_BaseContext: context);
                // INVARIANT: a change's own baseline is the text it was generated from. With the cached run context that
                // is the run's text, which the file-level baseline already holds.
                if (target != null && ReferenceEquals(context, target.Text)) generatedFrom = target with { MutationId = FileBaselineStore.Key(targetId) };
            }

            var synthesisPhase = new MutationSynthesisPhase(JsonOptions, _prompts, promptSet: TaskPromptSet.ForChanges(new[] { vertex.Description }));
            var snippetLookup = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

            try
            {
                _logSink?.AppendLog($"[{DateTime.Now:HH:mm:ss}] Retrying synthesis for '{vertex.TargetSymbol}' ({vertex.Id})...");

                await foreach (var progress in synthesisPhase.ExecuteAsync(
                    client,
                    profile,
                    ledger,
                    runSegment,
                    retryOutline,
                    new[] { retryTarget },
                    userPrompt: "Targeted mutation retry",
                    isFallback: false,
                    cachedContentName: ledger.SessionPrefixHash,
                    snippetLookup: snippetLookup,
                    reasoningEffort: PhaseProfileResolver.ResolveSynthesisReasoningEffort(baseProfile, agentConfig.SelectedReasoningLevel),
                    ct: ct))
                {
                    if (progress.StructuredPayload is MutationCodeResult mutResult)
                    {
                        if (generatedFrom != null && mutResult.Succeeded && !string.IsNullOrWhiteSpace(mutResult.ReplacementCode))
                        {
                            coordinator.StoreChangeBaseline(targetId, generatedFrom.FilePath, generatedFrom.Text);
                        }
                        coordinator.UpdateMutationResult(mutResult);
                    }
                    else if (progress.StructuredPayload is WonderBuild.Core.History.ModelOutputEvent modelOutput)
                    {
                        coordinator.RecordModelOutput(modelOutput, branchScopeId);
                    }

                    if (!string.IsNullOrEmpty(progress.LogMessage))
                    {
                        _logSink?.AppendLog(progress.LogMessage);
                    }
                }

                // A failed result already carries its own reason on the vertex; the generic text is only for a silent miss.
                if (!vertex.IsLoaded && string.IsNullOrEmpty(vertex.ErrorMessage))
                {
                    coordinator.MarkMutationError(targetId, "Synthesis returned empty code.");
                }
            }
            catch (Exception ex)
            {
                coordinator.MarkMutationError(targetId, ex.Message);
                _logSink?.AppendLog($"[{DateTime.Now:HH:mm:ss}] [ERROR] Retry failed for '{targetId}': {ex.Message}");
            }
        }
        finally
        {
            DecrementBusy();
        }
    }

    /// <summary>
    /// The retried change's file as the editor holds it (unsaved edits included), by its absolute path; read from disk,
    /// with a log line, only while the editor is not connected. Null when the file cannot be found or read.
    /// </summary>
    private async Task<FileBaseline?> ReadRetryTargetAsync(string filePath, CancellationToken ct)
    {
        if (_peripheral is not { IsConnected: true })
        {
            Log.Warning("[Retry] The editor is not connected: '{FilePath}' is read from disk, without unsaved edits.", filePath);
            return Path.IsPathRooted(filePath) && File.Exists(filePath) ? new FileBaseline(filePath, await File.ReadAllTextAsync(filePath, ct)) : null;
        }

        try
        {
            if (await WorkspaceFileResolver.ResolveAsync(filePath, _peripheral, isCreateFile: false, FileResolutionMode.Exact, ct) is not { } resolved) return null;
            var read = await _peripheral.ReadFilesBatchAsync(new[] { resolved }, ct);
            return read.Count > 0 ? new FileBaseline(read[0].FilePath, read[0].Content) : null;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            Log.Warning(ex, "[Retry] Could not read '{FilePath}' through the editor.", filePath);
            return null;
        }
    }

    public async Task SynthesizeAlternativeBranchAsync(
        PlanAlternative option,
        IStagingSynthesisTarget coordinator,
        IAgentProfileProvider agentConfig,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(option);
        ArgumentNullException.ThrowIfNull(coordinator);
        string? branchScopeId = option.Id;
        ArgumentNullException.ThrowIfNull(agentConfig);

        IncrementBusy();
        try
        {

            if (option.Targets is not { Count: > 0 })
            {
                return;
            }

            var baseProfile = agentConfig.GetActiveProfileConfig();
            if (baseProfile == null)
            {
                _logSink?.AppendLog($"[{DateTime.Now:HH:mm:ss}] [ERROR] Cannot synthesize alternative '{option.Title}': No active profile configured.");
                return;
            }

            var profile = PhaseProfileResolver.ResolveSynthesisProfile(baseProfile);
            var client = CreateClientOrNull(profile, baseProfile, out var clientError);
            if (client == null)
            {
                _logSink?.AppendLog($"[{DateTime.Now:HH:mm:ss}] [ERROR] Cannot instantiate client for profile '{profile.ProfileName}'{(clientError == null ? "." : $": {clientError}")}");
                return;
            }

            ActiveFileData? activeDoc = null;
            if (_peripheral != null)
            {
                activeDoc = await _peripheral.GetActiveEditorContextAsync(ct);
            }
            var context = activeDoc?.Content ?? string.Empty;

            var targetsDto = ChangeSetMapper.ToDto(option.Targets);
            var branchOutline = new TaskOutlineSchema(
                ChallengeLevel.Moderate,
                option.Description,
                null,
                null,
                targetsDto
            );

            LedgerSnapshot ledger;
            RunSegment runSegment;

            if (_promptLedger != null && _promptLedger.TryGetActiveRunContext(out var cachedLedger, out var cachedRun) && cachedLedger != null && cachedRun != null)
            {
                ledger = cachedLedger;
                runSegment = cachedRun;
            }
            else
            {
                ledger = new LedgerSnapshot(
                    L0_SystemInstruction: PromptPayloadBuilder.BuildInvariantSystemInstruction(_prompts),
                    L1_WorkspaceKnowledge: string.Empty
                );
                runSegment = new RunSegment(R0_BaseContext: context);
            }

            var synthesisPhase = new MutationSynthesisPhase(JsonOptions, _prompts, promptSet: TaskPromptSet.ForChanges(targetsDto.Select(t => t.Description)));
            var snippetLookup = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

            try
            {
                _logSink?.AppendLog($"[{DateTime.Now:HH:mm:ss}] Synthesizing {option.Targets.Count} mutation(s) for alternative '{option.Title}'...");

                await foreach (var progress in synthesisPhase.ExecuteAsync(
                    client,
                    profile,
                    ledger,
                    runSegment,
                    branchOutline,
                    targetsDto,
                    userPrompt: $"Synthesize alternative branch: {option.Title}",
                    isFallback: false,
                    cachedContentName: ledger.SessionPrefixHash,
                    snippetLookup: snippetLookup,
                    reasoningEffort: PhaseProfileResolver.ResolveSynthesisReasoningEffort(baseProfile, agentConfig.SelectedReasoningLevel),
                    ct: ct))
                {
                    if (progress.StructuredPayload is MutationCodeResult mutResult)
                    {
                        coordinator.UpdateMutationResult(mutResult);
                    }
                    else if (progress.StructuredPayload is WonderBuild.Core.History.ModelOutputEvent modelOutput)
                    {
                        coordinator.RecordModelOutput(modelOutput, branchScopeId);
                    }
                    else if (progress.StructuredPayload is BatchMutationCodeResultSchema batchSchema && batchSchema.Mutations != null)
                    {
                        foreach (var mut in batchSchema.Mutations)
                        {
                            coordinator.UpdateMutationResult(mut);
                        }
                    }

                    if (!string.IsNullOrEmpty(progress.LogMessage))
                    {
                        _logSink?.AppendLog(progress.LogMessage);
                    }
                }
            }
            catch (Exception ex)
            {
                _logSink?.AppendLog($"[{DateTime.Now:HH:mm:ss}] [ERROR] Failed to synthesize alternative branch '{option.Title}': {ex.Message}");

                foreach (var target in option.Targets)
                {
                    if (!snippetLookup.ContainsKey(target.Id))
                    {
                        coordinator.MarkMutationError(ScopedMutationId.Direct(target.Id), ex.Message);
                    }
                }
            }
        }
        finally
        {
            DecrementBusy();
        }
    }

    public async Task SynthesizeMutationsBatchAsync(
        IReadOnlyList<MutationVertex> mutations,
        string taskTitle,
        IStagingSynthesisTarget coordinator,
        IAgentProfileProvider agentConfig,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(mutations);
        ArgumentNullException.ThrowIfNull(coordinator);
        // The model output of these targets belongs to their scope when they share one.
        string? branchScopeId = mutations.Select(m => m.ScopeId).Distinct(StringComparer.OrdinalIgnoreCase).Count() == 1
            ? mutations[0].ScopeId
            : null;
        ArgumentNullException.ThrowIfNull(agentConfig);

        if (mutations.Count == 0) return;

        IncrementBusy();
        try
        {
            var baseProfile = agentConfig.GetActiveProfileConfig();
            if (baseProfile == null)
            {
                _logSink?.AppendLog($"[{DateTime.Now:HH:mm:ss}] [ERROR] Cannot synthesize unloaded mutations: No active profile configured.");
                return;
            }

            var profile = PhaseProfileResolver.ResolveSynthesisProfile(baseProfile);
            var client = CreateClientOrNull(profile, baseProfile, out var clientError);
            if (client == null)
            {
                _logSink?.AppendLog($"[{DateTime.Now:HH:mm:ss}] [ERROR] Cannot instantiate client for profile '{profile.ProfileName}'{(clientError == null ? "." : $": {clientError}")}");
                return;
            }

            ActiveFileData? activeDoc = null;
            if (_peripheral != null)
            {
                activeDoc = await _peripheral.GetActiveEditorContextAsync(ct);
            }
            var context = activeDoc?.Content ?? string.Empty;

            var targetsDto = new List<TargetChangeItem>(mutations.Count);
            foreach (var m in mutations)
            {
                var action = m.Action;

                if (!Enum.TryParse<ChallengeLevel>(m.ChallengeLevel, ignoreCase: true, out var level))
                {
                    level = ChallengeLevel.Moderate;
                }

                targetsDto.Add(new TargetChangeItem(
                    Id: m.Id,
                    FilePath: m.FilePath,
                    Description: m.Description,
                    TargetSymbol: m.TargetSymbol,
                    Action: action,
                    SearchAnchor: m.SearchAnchor,
                    ChallengeLevel: level,
                    Kind: m.Kind
                ));
            }

            var batchOutline = new TaskOutlineSchema(
                ChallengeLevel.Moderate,
                taskTitle,
                null,
                null,
                targetsDto
            );

            LedgerSnapshot ledger;
            RunSegment runSegment;

            if (_promptLedger != null && _promptLedger.TryGetActiveRunContext(out var cachedLedger, out var cachedRun) && cachedLedger != null && cachedRun != null)
            {
                ledger = cachedLedger;
                runSegment = cachedRun;
            }
            else
            {
                ledger = new LedgerSnapshot(
                    L0_SystemInstruction: PromptPayloadBuilder.BuildInvariantSystemInstruction(_prompts),
                    L1_WorkspaceKnowledge: string.Empty
                );
                runSegment = new RunSegment(R0_BaseContext: context);
            }

            var synthesisPhase = new MutationSynthesisPhase(JsonOptions, _prompts, promptSet: TaskPromptSet.ForChanges(targetsDto.Select(t => t.Description)));
            var snippetLookup = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

            try
            {
                _logSink?.AppendLog($"[{DateTime.Now:HH:mm:ss}] Synthesizing {mutations.Count} unloaded mutation(s) for '{taskTitle}'...");

                await foreach (var progress in synthesisPhase.ExecuteAsync(
                    client,
                    profile,
                    ledger,
                    runSegment,
                    batchOutline,
                    targetsDto,
                    userPrompt: $"Synthesize unloaded mutations: {taskTitle}",
                    isFallback: false,
                    cachedContentName: ledger.SessionPrefixHash,
                    snippetLookup: snippetLookup,
                    reasoningEffort: PhaseProfileResolver.ResolveSynthesisReasoningEffort(baseProfile, agentConfig.SelectedReasoningLevel),
                    ct: ct))
                {
                    if (progress.StructuredPayload is MutationCodeResult mutResult)
                    {
                        coordinator.UpdateMutationResult(mutResult);
                    }
                    else if (progress.StructuredPayload is WonderBuild.Core.History.ModelOutputEvent modelOutput)
                    {
                        coordinator.RecordModelOutput(modelOutput, branchScopeId);
                    }
                    else if (progress.StructuredPayload is BatchMutationCodeResultSchema batchSchema && batchSchema.Mutations != null)
                    {
                        foreach (var mut in batchSchema.Mutations)
                        {
                            coordinator.UpdateMutationResult(mut);
                        }
                    }

                    if (!string.IsNullOrEmpty(progress.LogMessage))
                    {
                        _logSink?.AppendLog(progress.LogMessage);
                    }
                }
            }
            catch (Exception ex)
            {
                _logSink?.AppendLog($"[{DateTime.Now:HH:mm:ss}] [ERROR] Failed to synthesize unloaded mutations: {ex.Message}");

                foreach (var m in mutations)
                {
                    if (!snippetLookup.ContainsKey(m.Id))
                    {
                        coordinator.MarkMutationError(m.ScopedId, ex.Message);
                    }
                }
            }
        }
        finally
        {
            DecrementBusy();
        }
    }

    private void IncrementBusy()
    {
        if (Interlocked.Increment(ref _busyCount) == 1)
        {
            BusyChanged?.Invoke();
        }
    }

    private void DecrementBusy()
    {
        if (Interlocked.Decrement(ref _busyCount) == 0)
        {
            BusyChanged?.Invoke();
        }
    }    
}