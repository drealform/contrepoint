using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using WonderBuild.Core.History;
using WonderBuild.Core.Llm;
using WonderBuild.Core.Orchestration;
using WonderBuild.Core.Prompts;
using WonderBuild.Core.Telemetry;

namespace WonderBuild.Presentation.Services;

/// <summary>One free-text model call that returns the whole answer (Compact Journal, commit messages).</summary>
public interface IJournalCompactionModel
{
    /// <summary>Throws when the call fails. <paramref name="phaseName"/> labels the call in the prompt log and Health.</summary>
    Task<string> CompleteAsync(
        ModelProviderConfig profile, string? reasoningEffort, IReadOnlyList<LlmChatMessage> messages, string phaseName,
        CancellationToken ct);
}

/// <summary>The call through the shared transport under its own phase, so it shows in the prompt log and Health.</summary>
public sealed class LlmJournalCompactionModel : IJournalCompactionModel
{
    private readonly LlmServiceFactory _clients;

    public LlmJournalCompactionModel(LlmServiceFactory clients) => _clients = clients ?? throw new ArgumentNullException(nameof(clients));

    public async Task<string> CompleteAsync(
        ModelProviderConfig profile, string? reasoningEffort, IReadOnlyList<LlmChatMessage> messages, string phaseName,
        CancellationToken ct)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(phaseName);
        ArgumentNullException.ThrowIfNull(profile);
        var client = _clients.CreateClientForProfile(profile)
            ?? throw new InvalidOperationException($"No client could be made for the profile '{profile.ProfileName}'.");

        var attempt = await PromptExecutionEngine.RunSingleTransportAttemptAsync(
            client, profile, messages, isFallback: false, reasoningEffort, ct: ct, phaseName: phaseName);

        var answer = new StringBuilder();
        await foreach (var progress in attempt.ProgressReader.ReadAllAsync(CancellationToken.None))
        {
            if (progress.ReplacesContent)
            {
                answer.Clear().Append(progress.ContentSnapshot);
            }
            else if (!progress.IsReasoningChunk && !string.IsNullOrEmpty(progress.Chunk))
            {
                answer.Append(progress.Chunk);
            }
        }

        ct.ThrowIfCancellationRequested();
        if (!attempt.Succeeded) throw attempt.LastError ?? new InvalidOperationException("The model returned no answer.");
        return answer.ToString();
    }
}

public enum JournalCompactionResult
{
    Compacted,
    NoSession,
    NothingToCompact
}

/// <summary>
/// Compact Journal: the model summarises the journal's older slots (and an earlier summary), and the summary stands in
/// for them from the next prompt on. The latest slot stays as it is. History itself is not changed.
/// </summary>
public sealed class JournalCompactor
{
    private readonly ConversationJournalCoordinator _journal;
    private readonly SessionHistoryService _history;
    private readonly IPromptCatalog _prompts;
    private readonly IJournalCompactionModel _model;

    public JournalCompactor(
        ConversationJournalCoordinator journal, SessionHistoryService history, IPromptCatalog prompts, IJournalCompactionModel model)
    {
        _journal = journal ?? throw new ArgumentNullException(nameof(journal));
        _history = history ?? throw new ArgumentNullException(nameof(history));
        _prompts = prompts ?? throw new ArgumentNullException(nameof(prompts));
        _model = model ?? throw new ArgumentNullException(nameof(model));
    }

    public async Task<(JournalCompactionResult Result, int TaskCount)> CompactAsync(
        ModelProviderConfig profile, string? reasoningEffort, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(profile);
        if (_history.ActiveSession is not { } session) return (JournalCompactionResult.NoSession, 0);

        var source = await _journal.BuildCompactionSourceAsync(session.Id, ct);
        if (source == null) return (JournalCompactionResult.NothingToCompact, 0);

        var messages = new[]
        {
            new LlmChatMessage(LlmRole.System, _prompts.Get(PromptIds.AskJournalCompact)),
            new LlmChatMessage(LlmRole.User, source.Text)
        };
        string summary = (await _model.CompleteAsync(profile, reasoningEffort, messages, LlmDispatchPhases.JournalCompaction, ct)).Trim();
        if (summary.Length == 0) throw new InvalidOperationException("The model returned an empty summary.");

        // The summary already merges the one it replaces, so the earlier runs stay covered.
        var earlier = session.JournalCompaction?.TaskIds ?? Array.Empty<Guid>();
        var taskIds = earlier.Concat(source.TaskIds).Distinct().ToList();
        await _history.SetJournalCompactionAsync(session.Id, new JournalCompaction(summary, taskIds, DateTime.UtcNow), ct);
        return (JournalCompactionResult.Compacted, source.TaskIds.Count);
    }
}
