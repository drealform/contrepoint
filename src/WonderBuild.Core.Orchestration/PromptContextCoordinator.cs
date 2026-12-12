using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using WonderBuild.Core.Configuration;
using WonderBuild.Core.Context;
using WonderBuild.Core.History;
using WonderBuild.Core.Ipc;
using WonderBuild.Core.Llm.PromptCache;
using WonderBuild.Core.Orchestration.PromptCache.Sources;

namespace WonderBuild.Core.Orchestration.PromptCache;

/// <param name="PrecomputedSymbolMap">The symbol map <see cref="PrecomputedPhase0Ast"/> was formatted from; Phase 0 reuses it.</param>
public sealed record ResolvedPromptContext(
    LedgerSnapshot Ledger,
    RunSegment RunSegment,
    string? PrecomputedPhase0Ast = null,
    WorkspaceSymbolMapPayload? PrecomputedSymbolMap = null
);

public sealed class PromptContextCoordinator
{
    private readonly IEditorPeripheral? _peripheral;
    private readonly PromptCacheLedger? _promptLedger;
    private readonly WorkspaceSymbolContextSource _astSource;
    private readonly ConversationJournalCoordinator? _journalCoordinator;

    public PromptCacheLedger? PromptLedger => _promptLedger;
    public WorkspaceSymbolContextSource AstSource => _astSource;

    public PromptContextCoordinator(
        IEditorPeripheral? peripheral = null,
        PromptCacheLedger? promptLedger = null,
        WorkspaceSymbolContextSource? astSource = null,
        ConversationJournalCoordinator? journalCoordinator = null)
    {
        _peripheral = peripheral;
        _promptLedger = promptLedger;
        _astSource = astSource ?? new WorkspaceSymbolContextSource(_peripheral);
        _journalCoordinator = journalCoordinator;
    }

    public async Task<ResolvedPromptContext> ResolveContextAsync(
        string baseSystemInstruction,
        bool storeAsActiveRun = true,
        CancellationToken ct = default,
        Guid? runId = null)
    {
        // INVARIANT: project rules are re-read every run so edits and workspace switches apply without a manual reset;
        // unchanged rules give the same prefix text, so the provider's prefix cache still hits.
        var ledger = await BuildSessionLedgerAsync(baseSystemInstruction, ct);

        // The run segment (H0 Conversation Journal) is captured fresh per turn. R0 starts empty: the editor's open file is
        // never passed implicitly; the user attaches it from the prompt bar (docs/manual.md).
        var runSegment = await BuildRunSegmentAsync(ct);
        // INVARIANT: the active run context is the last Task run's; mutation retry rebuilds a change from it.
        if (storeAsActiveRun) _promptLedger?.StoreActiveRunContext(ledger, runSegment, runId);

        return new ResolvedPromptContext(ledger, runSegment);
    }

    public async Task<LedgerSnapshot> BuildSessionLedgerAsync(
        string baseSystemInstruction,
        CancellationToken ct = default)
    {
        string workspaceKnowledge = string.Empty;

        if (_peripheral != null && _peripheral.IsConnected)
        {
            try
            {
                var knowledgeSource = new WorkspaceKnowledgeSource(_peripheral);
                var snapshot = await knowledgeSource.CaptureAsync(ct);
                workspaceKnowledge = snapshot.Content;
            }
            catch (Exception ex) when (!ct.IsCancellationRequested)
            {
                Serilog.Log.Warning(ex, "[PromptCache] Failed to capture workspace knowledge.");
            }
        }

        return new LedgerSnapshot(
            L0_SystemInstruction: baseSystemInstruction,
            L1_WorkspaceKnowledge: workspaceKnowledge,
            HashTracker: _promptLedger
        );
    }

    public async Task<RunSegment> BuildRunSegmentAsync(CancellationToken ct = default)
    {
        string? conversationJournal = _journalCoordinator != null
            ? await _journalCoordinator.BuildCurrentSessionJournalAsync(ct)
            : null;

        return new RunSegment(R0_BaseContext: string.Empty, H0_ConversationJournal: conversationJournal);
    }
}
