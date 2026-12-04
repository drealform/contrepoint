using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using System.Threading;
using WonderBuild.Core.Llm;
using WonderBuild.Core.Llm.Transport;

namespace WonderBuild.Core.Orchestration;

/// <summary>
/// One question in a proxy chat the gateway kept (docs/ask-context-modes.md, Continue chat): the chat already holds
/// the context, so only the given messages are sent. Used by an Ask in <see cref="AskContextMode.ContinueChat"/> and by
/// Quick Ask.
/// </summary>
public sealed class ChatContinuation
{
    public const string ChatGoneError = "The proxy chat is no longer available.";

    /// <summary>The <see cref="KeptChatHandle.PhaseId"/> of a chat an Ask continued.</summary>
    public const string AskPhaseId = "Ask";

    private readonly LlmServiceFactory _clients;

    public ChatContinuation(LlmServiceFactory clients)
    {
        _clients = clients ?? throw new ArgumentNullException(nameof(clients));
    }

    /// <summary>Why <paramref name="profile"/> cannot continue <paramref name="chat"/>; null when it can (AC-7: no silent switch).</summary>
    public static string? UnavailableReason(KeptChatHandle chat, ModelProviderConfig profile)
    {
        ArgumentNullException.ThrowIfNull(chat);
        ArgumentNullException.ThrowIfNull(profile);
        if (!string.Equals(chat.ProfileName, profile.ProfileName, StringComparison.OrdinalIgnoreCase))
        {
            return $"The chat belongs to profile {chat.ProfileName}; choose it to continue the chat.";
        }

        return profile.KeepProxyChats ? null : $"Profile {profile.ProfileName} does not keep proxy chats.";
    }

    /// <summary>The reason a continue call failed, as the user reads it; a gone chat (HTTP 404) says so.</summary>
    public static string DescribeFailure(Exception? error) => error switch
    {
        LlmProviderRequestException { StatusCode: 404 } gone => $"{ChatGoneError} ({gone.ProviderMessage ?? gone.Message})",
        null => "The model returned no answer.",
        _ => error.Message
    };

    /// <summary>
    /// Sends <paramref name="messages"/> into <paramref name="chat"/> and streams the transport's progress, then one
    /// closing item: on success the answer, with <see cref="PromptExecutionProgress.KeptChat"/> the chat to continue
    /// next (its <see cref="KeptChatHandle.PhaseId"/> is <paramref name="phaseName"/>, or <see cref="AskPhaseId"/>);
    /// on failure a status <c>Error: ...</c>. One attempt, no retry and no fallback: a retry could ask the question
    /// twice in the chat. <paramref name="phaseName"/> names the call in telemetry (Quick Ask passes
    /// <c>LlmDispatchPhases.QuickAsk</c>).
    /// </summary>
    public async IAsyncEnumerable<PromptExecutionProgress> AskAsync(
        KeptChatHandle chat,
        ModelProviderConfig profile,
        string? reasoningEffort,
        IReadOnlyList<LlmChatMessage> messages,
        string? phaseName,
        [EnumeratorCancellation] CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(messages);
        if (UnavailableReason(chat, profile) is { } reason)
        {
            yield return new PromptExecutionProgress(string.Empty, StatusMessage: $"Error: {reason}");
            yield break;
        }

        var client = _clients.CreateClientForProfile(profile)
            ?? throw new InvalidOperationException($"Could not initialize client for profile '{profile.ProfileName}'.");

        var result = await PromptExecutionEngine.RunSingleTransportAttemptAsync(
            client, profile, messages, isFallback: false, reasoningEffort, ct: ct, phaseName: phaseName, keepChat: true, continueChat: chat.Handle);

        TokenUsageInfo? lastUsage = null;
        while (await result.ProgressReader.WaitToReadAsync(ct))
        {
            while (result.ProgressReader.TryRead(out var progress))
            {
                if (progress.Usage != null) lastUsage = progress.Usage;
                yield return progress;
            }
        }

        if (!result.Succeeded || result.LastError != null)
        {
            yield return new PromptExecutionProgress(string.Empty, StatusMessage: $"Error: {DescribeFailure(result.LastError)}");
            yield break;
        }

        // The gateway answers a continued chat with its handle; without one the next question cannot continue it.
        KeptChatHandle? next = result.ChatHandle is { } handle
            ? new KeptChatHandle(handle, profile.ProfileName, phaseName ?? AskPhaseId, ChangeKey: null)
            : null;
        yield return new PromptExecutionProgress(
            result.Content,
            Usage: lastUsage,
            KeptChat: next,
            LogMessage: next == null
                ? $"[{DateTime.Now:HH:mm:ss.fff}] [WARN] The continued chat's answer carried no chat handle; a follow-up cannot continue it."
                : null);
    }
}
