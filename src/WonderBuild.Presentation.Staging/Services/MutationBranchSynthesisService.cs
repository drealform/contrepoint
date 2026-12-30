using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Serilog;
using WonderBuild.Core.Configuration;
using WonderBuild.Core.Ipc;
using WonderBuild.Core.Llm;
using WonderBuild.Core.Orchestration.Pipelines;
using WonderBuild.Core.Orchestration.Pipelines.Phases;
using WonderBuild.Core.Llm.Schemas;
using WonderBuild.Core.Models;
using WonderBuild.Core.Llm.PromptCache;
using WonderBuild.Core.Orchestration;
using WonderBuild.Core.Orchestration.PromptCache.Sources;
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
    private readonly IUserSettingsSource _settings;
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
        IUserSettingsSource settings,
        IDiagnosticsLogSink? logSink = null,
        PromptCacheLedger? sessionLedger = null)
    {
        _settings = settings ?? throw new ArgumentNullException(nameof(settings));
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
        CancellationToken ct = default,
        IReadOnlyList<string>? contextFiles = null,
        bool readFilesAgain = false)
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

            // A retry from another entry point (card, focus modal, manuscript) while this one runs: one call per change.
            if (vertex.IsSynthesizing) return;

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

            var profile = PhaseProfileResolver.ResolveSynthesisProfile(baseProfile, _settings.Current.AgentProfiles);
            var client = CreateClientOrNull(profile, baseProfile, out var clientError);
            if (client == null)
            {
                coordinator.MarkMutationError(targetId, clientError ?? $"Could not instantiate client for profile '{profile.ProfileName}'.");
                return;
            }

            vertex.IsSynthesizing = true;
            vertex.ErrorMessage = null;

            // INVARIANT: everything from here on is in the try: a retry that fails while it reads its files would stay
            // marked as generating, and every later retry of the change would be refused.
            try
            {
                // A Manual change need not concern a file; the open editor's text would then be about something else.
                var target = string.IsNullOrWhiteSpace(vertex.FilePath) ? null : await ReadRetryTargetAsync(vertex.FilePath, ct);
                var context = target?.Text ?? string.Empty;
                if (string.IsNullOrEmpty(context) && !vertex.IsManual && _peripheral is { IsConnected: true })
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

                // The design run's context while it is this change set's, else its files read again (ResolveContextAsync).
                LedgerSnapshot ledger;
                RunSegment runSegment;
                FileBaseline? generatedFrom = null;

                if (await ResolveContextAsync(contextFiles, new[] { vertex.FilePath }, ct, useCachedRun: !readFilesAgain) is { } resolved)
                {
                    ledger = resolved.Ledger;
                    runSegment = resolved.Run;
                    // INVARIANT: a change's own baseline is the text it was generated from: the file as read again.
                    if (resolved.ReadFiles.TryGetValue(vertex.FilePath, out var own)) generatedFrom = own with { MutationId = FileBaselineStore.Key(targetId) };
                }
                else
                {
                    ledger = await BuildLedgerAsync(ct);
                    runSegment = new RunSegment(R0_BaseContext: context);
                    // INVARIANT: a change's own baseline is the text it was generated from. With the cached run context that
                    // is the run's text, which the file-level baseline already holds.
                    if (target != null && ReferenceEquals(context, target.Text)) generatedFrom = target with { MutationId = FileBaselineStore.Key(targetId) };
                }

                var synthesisPhase = new MutationSynthesisPhase(JsonOptions, _prompts, promptSet: TaskPromptSet.ForChanges(new[] { vertex.Description }));
                var snippetLookup = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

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
                    synthesisMode: _settings.Current.MutationSynthesisMode,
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

            var profile = PhaseProfileResolver.ResolveSynthesisProfile(baseProfile, _settings.Current.AgentProfiles);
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
                ledger = await BuildLedgerAsync(ct);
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
                    synthesisMode: _settings.Current.MutationSynthesisMode,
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
        CancellationToken ct = default,
        IReadOnlyList<string>? contextFiles = null)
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

            var profile = PhaseProfileResolver.ResolveSynthesisProfile(baseProfile, _settings.Current.AgentProfiles);
            var client = CreateClientOrNull(profile, baseProfile, out var clientError);
            if (client == null)
            {
                _logSink?.AppendLog($"[{DateTime.Now:HH:mm:ss}] [ERROR] Cannot instantiate client for profile '{profile.ProfileName}'{(clientError == null ? "." : $": {clientError}")}");
                return;
            }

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

            // The design run's context while it is this change set's, else its files read again (ResolveContextAsync);
            // with no file known at all, the cached context or the active editor's document as before.
            LedgerSnapshot ledger;
            RunSegment runSegment;
            var resolved = await ResolveContextAsync(contextFiles, mutations.Select(m => m.FilePath), ct);

            if (resolved != null)
            {
                ledger = resolved.Ledger;
                runSegment = resolved.Run;
            }
            else if (_promptLedger != null && _promptLedger.TryGetActiveRunContext(out var cachedLedger, out var cachedRun) && cachedLedger != null && cachedRun != null)
            {
                ledger = cachedLedger;
                runSegment = cachedRun;
            }
            else
            {
                var activeDoc = _peripheral != null && mutations.Any(m => !m.IsManual) ? await _peripheral.GetActiveEditorContextAsync(ct) : null;
                ledger = await BuildLedgerAsync(ct);
                runSegment = new RunSegment(R0_BaseContext: activeDoc?.Content ?? string.Empty);
            }

            // A change generated from files read again keeps the text it was generated from as its baseline.
            var byId = new Dictionary<string, MutationVertex>(StringComparer.OrdinalIgnoreCase);
            foreach (var m in mutations)
            {
                byId[m.Id] = m;
                byId[m.ScopedId.ToString()] = m;
            }
            void Update(MutationCodeResult result)
            {
                if (resolved != null && result.Succeeded && !string.IsNullOrWhiteSpace(result.ReplacementCode) &&
                    byId.TryGetValue(result.TargetId ?? string.Empty, out var change) &&
                    resolved.ReadFiles.TryGetValue(change.FilePath, out var file))
                {
                    coordinator.StoreChangeBaseline(change.ScopedId, file.FilePath, file.Text);
                }
                coordinator.UpdateMutationResult(result);
            }

            var synthesisPhase = new MutationSynthesisPhase(JsonOptions, _prompts, promptSet: TaskPromptSet.ForChanges(targetsDto.Select(t => t.Description)));
            var snippetLookup = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

            try
            {
                string contextNote = resolved == null ? "no file context" : resolved.ReadFiles.Count > 0 ? $"{resolved.ReadFiles.Count} file(s) read again" : "the design run's context";
                _logSink?.AppendLog($"[{DateTime.Now:HH:mm:ss}] Synthesizing {mutations.Count} mutation(s) for '{taskTitle}' ({contextNote})...");

                await foreach (var progress in synthesisPhase.ExecuteAsync(
                    client,
                    profile,
                    ledger,
                    runSegment,
                    batchOutline,
                    targetsDto,
                    userPrompt: $"Synthesize mutations: {taskTitle}",
                    isFallback: false,
                    cachedContentName: ledger.SessionPrefixHash,
                    snippetLookup: snippetLookup,
                    reasoningEffort: PhaseProfileResolver.ResolveSynthesisReasoningEffort(baseProfile, agentConfig.SelectedReasoningLevel),
                    synthesisMode: _settings.Current.MutationSynthesisMode,
                    ct: ct))
                {
                    if (progress.StructuredPayload is MutationCodeResult mutResult)
                    {
                        Update(mutResult);
                    }
                    else if (progress.StructuredPayload is WonderBuild.Core.History.ModelOutputEvent modelOutput)
                    {
                        coordinator.RecordModelOutput(modelOutput, branchScopeId);
                    }
                    else if (progress.StructuredPayload is BatchMutationCodeResultSchema batchSchema && batchSchema.Mutations != null)
                    {
                        foreach (var mut in batchSchema.Mutations)
                        {
                            Update(mut);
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

    /// <summary>The run context code is generated in, and the files read again for it (empty when the cache is used).</summary>
    private sealed record SynthesisContext(LedgerSnapshot Ledger, RunSegment Run, IReadOnlyDictionary<string, FileBaseline> ReadFiles);

    /// <summary>
    /// The context for generating the code of changes in <paramref name="targetFiles"/> of a change set that read
    /// <paramref name="contextFiles"/> (its hydrated files): the cached run context while it holds every one of them (the
    /// run that planned the change set, still in memory), else those files read again from disk. The cache holds only
    /// the latest run, so after a restart or once another task ran it is another task's or empty, and is not used.
    /// Without <paramref name="useCachedRun"/> the files are always read again. Null when no file is known or none can
    /// be read.
    /// </summary>
    private async Task<SynthesisContext?> ResolveContextAsync(IReadOnlyList<string>? contextFiles, IEnumerable<string> targetFiles,
        CancellationToken ct, bool useCachedRun = true)
    {
        var wanted = (contextFiles ?? Array.Empty<string>()).Concat(targetFiles)
            .Where(f => !string.IsNullOrWhiteSpace(f))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();
        if (wanted.Count == 0) return null;

        if (useCachedRun && _promptLedger != null && _promptLedger.TryGetActiveRunContext(out var cachedLedger, out var cachedRun) &&
            cachedLedger != null && cachedRun != null && HoldsAll(cachedRun, wanted))
        {
            return new SynthesisContext(cachedLedger, cachedRun, new Dictionary<string, FileBaseline>());
        }

        // The run's files have full paths, the changes' files workspace ones: a file named both ways is sent once, under
        // the name its change uses.
        var read = new Dictionary<string, FileBaseline>(StringComparer.OrdinalIgnoreCase);
        var onDisk = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (string path in targetFiles.Where(f => !string.IsNullOrWhiteSpace(f)).Concat(wanted).Distinct(StringComparer.OrdinalIgnoreCase))
        {
            if (await ReadRetryTargetAsync(path, ct) is { } file && onDisk.Add(file.FilePath.Replace('\\', '/'))) read[path] = file;
        }
        if (read.Count == 0) return null;

        var ledger = await BuildLedgerAsync(ct);
        // The files the changes edit are sent whole, also when they are project documents.
        var targets = targetFiles.ToHashSet(StringComparer.OrdinalIgnoreCase);
        var documents = KnowledgeDocuments.In(ledger.L1_WorkspaceKnowledge, null).Except(targets);
        string files = WorkspaceHydrationPhase.Compose(read.Select(f => (f.Key, f.Value.Text)).ToList(), null, documents);
        return new SynthesisContext(ledger, new RunSegment(R0_BaseContext: files), read);
    }

    /// <summary>The instructions and the workspace's knowledge files, for code made without the run's own context.</summary>
    private async Task<LedgerSnapshot> BuildLedgerAsync(CancellationToken ct) => new(
        L0_SystemInstruction: PromptPayloadBuilder.BuildInvariantSystemInstruction(_prompts),
        L1_WorkspaceKnowledge: await WorkspaceKnowledgeSource.ReadOrEmptyAsync(_peripheral, ct));

    /// <summary>Whether the run's context names every one of <paramref name="files"/> (as its file headers show them).</summary>
    internal static bool HoldsAll(RunSegment run, IEnumerable<string> files)
    {
        string text = $"{run.R0_BaseContext}\n{run.R1_ReboundContext}".Replace('\\', '/');
        return files.All(f => text.Contains(f.Replace('\\', '/').TrimStart('/'), StringComparison.OrdinalIgnoreCase));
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