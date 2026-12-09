using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using System.Threading;
using WonderBuild.Core.Llm;
using WonderBuild.Core.Orchestration;
using WonderBuild.Core.Telemetry;

namespace WonderBuild.Presentation.Services;

/// <summary>
/// A piece of a streamed Quick Ask answer: text to append, or with <paramref name="ReplacesAnswer"/> the whole answer,
/// which replaces what was streamed (the provider corrected its streamed text). With <paramref name="CutAtOutputLimit"/>
/// it carries no text: the model stopped at its output limit, so the answer streamed so far is cut off.
/// </summary>
public sealed record QuickAskChunk(string Text, bool ReplacesAnswer = false, bool CutAtOutputLimit = false);

/// <summary>One streamed, free-text model call for a Quick Ask; yields the answer's text as it arrives.</summary>
public interface IQuickAskTransport
{
    /// <summary>Throws when the call fails; ends early when <paramref name="ct"/> is cancelled.</summary>
    IAsyncEnumerable<QuickAskChunk> StreamAsync(
        ModelProviderConfig profile, string? reasoningEffort, IReadOnlyList<LlmChatMessage> messages, CancellationToken ct);

    /// <summary>
    /// Sends <paramref name="messages"/> into the kept proxy <paramref name="chat"/> (<see cref="ChatContinuation.AskAsync"/>):
    /// the transport's progress, then one closing item with the answer and the chat to continue next, or an
    /// <c>Error:</c> status.
    /// </summary>
    IAsyncEnumerable<PromptExecutionProgress> ContinueChatAsync(
        KeptChatHandle chat, ModelProviderConfig profile, string? reasoningEffort, IReadOnlyList<LlmChatMessage> messages, string phaseName,
        CancellationToken ct);
}

/// <summary>
/// The call through the shared transport, under the <see cref="LlmDispatchPhases.QuickAsk"/> phase: it is in the prompt
/// log and Health (QA-2), and the prompt pipeline leaves it out of a running task's calls. One attempt, no fallback.
/// </summary>
public sealed class LlmQuickAskTransport : IQuickAskTransport
{
    private readonly LlmServiceFactory _clients;

    public LlmQuickAskTransport(LlmServiceFactory clients) => _clients = clients ?? throw new ArgumentNullException(nameof(clients));

    public async IAsyncEnumerable<QuickAskChunk> StreamAsync(
        ModelProviderConfig profile, string? reasoningEffort, IReadOnlyList<LlmChatMessage> messages, [EnumeratorCancellation] CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(profile);
        var client = _clients.CreateClientForProfile(profile)
            ?? throw new InvalidOperationException($"No client could be made for the profile '{profile.ProfileName}'.");

        var attempt = await PromptExecutionEngine.RunSingleTransportAttemptAsync(
            client, profile, messages, isFallback: false, reasoningEffort, ct: ct, phaseName: LlmDispatchPhases.QuickAsk);

        await foreach (var progress in attempt.ProgressReader.ReadAllAsync(CancellationToken.None))
        {
            if (progress.ReplacesContent) yield return new QuickAskChunk(progress.ContentSnapshot, ReplacesAnswer: true);
            else if (!progress.IsReasoningChunk && !string.IsNullOrEmpty(progress.Chunk)) yield return new QuickAskChunk(progress.Chunk);
        }

        if (ct.IsCancellationRequested) yield break;
        if (!attempt.Succeeded) throw attempt.LastError ?? new InvalidOperationException("The model returned no answer.");
        if (attempt.CutAtOutputLimit) yield return new QuickAskChunk(string.Empty, CutAtOutputLimit: true);
    }

    public IAsyncEnumerable<PromptExecutionProgress> ContinueChatAsync(
        KeptChatHandle chat, ModelProviderConfig profile, string? reasoningEffort, IReadOnlyList<LlmChatMessage> messages, string phaseName,
        CancellationToken ct) =>
        new ChatContinuation(_clients).AskAsync(chat, profile, reasoningEffort, messages, phaseName, ct);
}
