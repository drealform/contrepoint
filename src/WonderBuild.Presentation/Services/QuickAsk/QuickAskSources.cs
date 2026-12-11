using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using WonderBuild.Core.Configuration;
using WonderBuild.Core.History;
using WonderBuild.Core.Ipc;
using WonderBuild.Core.Llm;
using WonderBuild.Core.Llm.PromptCache;
using WonderBuild.Core.Orchestration;
using WonderBuild.Core.Orchestration.Pipelines.Phases;
using WonderBuild.Core.Orchestration.PromptCache.Sources;
using WonderBuild.Core.Prompts;
using WonderBuild.Core.Telemetry;
using WonderBuild.Presentation.Abstractions;

namespace WonderBuild.Presentation.Services;

/// <summary>
/// Quick Ask's context read on demand: the journal from history, the outline and file text from the editor, and the
/// files a question needs (<see cref="QuestionContextDiscovery"/>). None of it goes through
/// <c>PromptContextCoordinator</c>, which would overwrite the prompt cache ledger's last-run context.
/// </summary>
public sealed class QuickAskSources : IQuickAskSources
{
    private readonly ConversationJournalCoordinator _journal;
    private readonly WorkspaceSymbolContextSource _outline;
    private readonly IEditorPeripheral _editor;
    private readonly IStagedRunSource _stagedRun;
    private readonly ISessionRepository _history;
    private readonly QuestionContextDiscovery _discovery;
    private readonly IPromptCatalog _prompts;
    private readonly IDiagnosticsLogSink? _log;
    private readonly IUserSettingsSource _settings;

    public QuickAskSources(
        ConversationJournalCoordinator journal,
        WorkspaceSymbolContextSource outline,
        IEditorPeripheral editor,
        IStagedRunSource stagedRun,
        ISessionRepository history,
        QuestionContextDiscovery discovery,
        IPromptCatalog prompts,
        IUserSettingsSource settings,
        IDiagnosticsLogSink? log = null)
    {
        _settings = settings ?? throw new ArgumentNullException(nameof(settings));
        _journal = journal ?? throw new ArgumentNullException(nameof(journal));
        _outline = outline ?? throw new ArgumentNullException(nameof(outline));
        _editor = editor ?? throw new ArgumentNullException(nameof(editor));
        _stagedRun = stagedRun ?? throw new ArgumentNullException(nameof(stagedRun));
        _history = history ?? throw new ArgumentNullException(nameof(history));
        _discovery = discovery ?? throw new ArgumentNullException(nameof(discovery));
        _prompts = prompts ?? throw new ArgumentNullException(nameof(prompts));
        _log = log;
    }

    public bool IsEditorConnected => _editor.IsConnected;

    public Task<string> GetJournalAsync(CancellationToken ct) => OffUi(() => _journal.BuildCurrentSessionJournalAsync(ct));

    public Task<string> GetOutlineAsync(IReadOnlyList<string>? scopePatterns, CancellationToken ct) =>
        OffUi(async () => (await _outline.GetPhase0LeanAstAsync(scopePatterns, ct: ct)).AstContent);

    public Task<string> ReadFilesAsync(IReadOnlyList<string> files, CancellationToken ct) =>
        OffUi(() => new WorkspaceHydrationPhase(_editor).HydrateFilesAsync(files, ct: ct));

    public Task<string?> GetStagedTaskPromptAsync(CancellationToken ct) =>
        _stagedRun.StagedRunId is { } run
            ? OffUi(async () => (await _history.GetTaskAsync(run, ct))?.UserPrompt)
            : Task.FromResult<string?>(null);

    /// <summary>
    /// INVARIANT: the ledger has no hash tracker and the base segment is empty, so nothing reaches
    /// <c>PromptCacheLedger</c>; L1 (workspace knowledge: coding conventions) is left out, discovery only picks files.
    /// </summary>
    public async Task<QuickAskFoundFiles> FindFilesAsync(
        string question, ModelProviderConfig profile, string? reasoningLevel, IReadOnlyList<string>? scopePatterns, CancellationToken ct)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(question);
        ArgumentNullException.ThrowIfNull(profile);

        var found = await OffUi(() => _discovery.DiscoverAsync(
            new QuestionContextRequest(
                question,
                new LedgerSnapshot(PromptPayloadBuilder.BuildInvariantSystemInstruction(_prompts), string.Empty),
                new RunSegment(string.Empty),
                profile,
                reasoningLevel,
                RunSettings.Capture(_settings.Current),
                scopePatterns,
                DispatchPhaseName: LlmDispatchPhases.QuickAsk),
            ct));

        foreach (var line in found.LogMessages) _log?.AppendLog($"[Quick Ask] {line}");
        return found.Succeeded
            ? new QuickAskFoundFiles(found.RunSegment!.R0_BaseContext, found.Files)
            : QuickAskFoundFiles.Failed(found.FailureReason ?? "Discovery failed.");
    }

    /// <summary>
    /// INVARIANT: Quick Ask calls these from the UI thread; the editor's replies (a symbol map can be over a megabyte) and
    /// the outline and file text built from them are processed on the thread pool. The caller resumes on its own context.
    /// </summary>
    private static Task<T> OffUi<T>(Func<Task<T>> work) => Task.Run(work);
}
