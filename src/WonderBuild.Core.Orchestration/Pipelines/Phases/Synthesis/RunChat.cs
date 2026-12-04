using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using WonderBuild.Core.Configuration;
using WonderBuild.Core.Llm;
using WonderBuild.Core.Llm.PromptCache;
using WonderBuild.Core.Orchestration.PromptCache;
using WonderBuild.Core.Prompts;

namespace WonderBuild.Core.Orchestration.Pipelines.Phases.Synthesis;

/// <summary>
/// The proxy chat of the Phase 1 pass whose plan the run uses, which Phase 2 continues instead of sending the run
/// context again (<see cref="ModelProviderConfig.CacheRunContext"/>). The chat already
/// holds the workspace knowledge, the run context (outline, editor file, loaded files), the history and the plan, so a
/// Phase 2 call sends only the files loaded since then and its own instructions. One failed continue stops further
/// ones; the caller then sends its fresh, complete request as before.
/// Over the API (<see cref="OverApi"/>) there is no kept chat: each Phase 2 call resends Phase 1's request and answer
/// before its follow-up, so the provider's prompt cache serves Phase 1's part (Gemini, PromptCacheShape.ContinuesPhase1).
/// </summary>
public sealed class RunChat
{
    private readonly object _gate = new();
    private readonly HashSet<string> _sentFiles;

    /// <param name="handle">The kept chat's handle (wbchat-...).</param>
    /// <param name="profileName">The profile whose chat it is; only that profile continues it.</param>
    /// <param name="sentFiles">The display paths of the files the chat already holds (<see cref="FilesIn"/>).</param>
    public RunChat(string handle, string profileName, IEnumerable<string> sentFiles)
        : this(profileName, sentFiles, handle, conversation: null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(handle);
    }

    private RunChat(string profileName, IEnumerable<string> sentFiles, string? handle, IReadOnlyList<LlmChatMessage>? conversation)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(profileName);
        Handle = handle;
        Conversation = conversation;
        ProfileName = profileName;
        _sentFiles = new HashSet<string>(sentFiles ?? Array.Empty<string>(), StringComparer.OrdinalIgnoreCase);
    }

    /// <summary>
    /// Phase 1's request as the transport sent it (<paramref name="sentMessages"/>) and its answer, which every Phase 2
    /// call of <paramref name="profileName"/> resends before its follow-up.
    /// </summary>
    public static RunChat OverApi(IReadOnlyList<LlmChatMessage> sentMessages, string answer, string profileName, IEnumerable<string> sentFiles)
    {
        ArgumentNullException.ThrowIfNull(sentMessages);
        ArgumentException.ThrowIfNullOrWhiteSpace(answer);
        var conversation = sentMessages.Append(new LlmChatMessage(LlmRole.Assistant, answer)).ToList();
        return new RunChat(profileName, sentFiles, handle: null, conversation);
    }

    /// <summary>The kept proxy chat's handle (wbchat-...); null over the API.</summary>
    public string? Handle { get; }

    /// <summary>Over the API: Phase 1's request and answer, resent before each follow-up; null for a proxy chat.</summary>
    public IReadOnlyList<LlmChatMessage>? Conversation { get; }

    public string ProfileName { get; }

    /// <summary>Why continuing stopped (the first failed continue); null while it is in use.</summary>
    public string? FailedReason
    {
        get { lock (_gate) return _failedReason; }
    }

    private string? _failedReason;

    /// <summary>Whether a Phase 1 pass of <paramref name="profile"/> leaves a chat for Phase 2 to continue.</summary>
    public static bool IsEnabled(ModelProviderConfig profile) => profile.KeepProxyChats && profile.CacheRunContext;

    /// <summary>
    /// Whether calls of <paramref name="profile"/> may continue this chat: the setting is on for it, it is the chat's own
    /// profile, and no continue failed yet. <see cref="TryClaim"/> decides which call does.
    /// </summary>
    public bool CanContinue(ModelProviderConfig profile)
    {
        ArgumentNullException.ThrowIfNull(profile);
        return (Conversation != null ? profile.CacheRunContext && !profile.KeepProxyChats : IsEnabled(profile))
            && string.Equals(profile.ProfileName, ProfileName, StringComparison.OrdinalIgnoreCase)
            && FailedReason == null;
    }

    /// <summary>
    /// Whether this call continues the chat. A proxy chat answers one request at a time: with the profile's calls run
    /// one after another (<see cref="ModelProviderConfig.MaxConcurrentRequests"/> 1) every call continues it in turn;
    /// with more at once only the first call to start does, and the others send their complete request in fresh chats,
    /// in parallel as before.
    /// </summary>
    public bool TryClaim(ModelProviderConfig profile)
    {
        if (!CanContinue(profile)) return false;
        if (Conversation != null || profile.GetMaxConcurrentRequests() == 1) return true;   // the API has no chat to share
        lock (_gate)
        {
            if (_claimed) return false;
            _claimed = true;
            return true;
        }
    }

    private bool _claimed;

    /// <summary>The display paths of the loaded-file blocks in <paramref name="runContext"/>.</summary>
    public static IReadOnlyList<string> FilesIn(string? runContext) =>
        Phase2ContextUsageAnalyzer.SplitFileBlocks(runContext ?? string.Empty).Select(b => b.Path).ToList();

    /// <summary>
    /// The one message a Phase 2 call sends into the chat: the continue note, the files of <paramref name="segment"/>'s
    /// run context the chat has not seen yet (under the files header, so the gateway attaches a large section as a
    /// file), then the call's own tail as the composer renders it. NewFiles are the paths to mark sent when it succeeds.
    /// </summary>
    public (IReadOnlyList<LlmChatMessage> Messages, IReadOnlyList<string> NewFiles) FollowUp(
        IPromptCatalog prompts,
        LedgerSnapshot ledger,
        RunSegment segment,
        PhaseTail tail,
        bool supportsForcedTools,
        string phaseId,
        string phaseName)
    {
        ArgumentNullException.ThrowIfNull(prompts);
        ArgumentNullException.ThrowIfNull(ledger);
        ArgumentNullException.ThrowIfNull(segment);
        ArgumentNullException.ThrowIfNull(tail);

        List<(string Path, string Text)> newBlocks;
        lock (_gate)
        {
            newBlocks = Phase2ContextUsageAnalyzer.SplitFileBlocks(segment.R0_BaseContext ?? string.Empty)
                .Where(b => !_sentFiles.Contains(b.Path))
                .ToList();
        }

        var context = new StringBuilder(prompts.Get(PromptIds.TaskSynthesisContinueChat).Trim());
        if (newBlocks.Count > 0)
        {
            context.Append("\n\n").AppendLine(RunContextSections.RequisitionedFilesHeader);
            foreach (var (_, text) in newBlocks)
            {
                context.Append(text.TrimEnd()).Append("\n\n");
            }
            context.Append("=====================================");
        }

        var followSegment = segment with
        {
            R0_BaseContext = context.ToString(),
            R1_ReboundContext = null,
            H0_ConversationJournal = null,
            CacheParts = null,   // parts would leave the continue note and new files out of the follow-up
        };
        var composed = PromptLayoutComposer.Compose(ledger, followSegment, tail, supportsForcedTools,
            actualCachedTokens: 0, phaseId: phaseId, phaseName: phaseName);
        var followUp = composed.Messages[^1];
        return (Conversation == null ? new[] { followUp } : Conversation.Append(followUp).ToList(), newBlocks.Select(b => b.Path).ToList());
    }

    /// <summary>
    /// The tokens a continue of this proxy chat leaves out because the chat already holds them: the complete request
    /// (<paramref name="fresh"/>) against the follow-up sent instead, by Brain's estimator. The transport counts them as
    /// cached input. 0 over the API, where the provider reports its own cache.
    /// </summary>
    public int ReusedTokens(IReadOnlyList<LlmChatMessage> followUp, IReadOnlyList<LlmChatMessage> fresh)
    {
        ArgumentNullException.ThrowIfNull(followUp);
        ArgumentNullException.ThrowIfNull(fresh);
        return Conversation != null ? 0 : Math.Max(0, TokenEstimator.EstimateTokens(fresh) - TokenEstimator.EstimateTokens(followUp));
    }

    /// <summary>Records files the chat now holds after a successful continue.</summary>
    public void Sent(IEnumerable<string> files)
    {
        if (Conversation != null) return;   // over the API every call resends what Phase 1 held, and nothing more
        lock (_gate)
        {
            foreach (var file in files) _sentFiles.Add(file);
        }
    }

    /// <summary>Stops further continues of this chat (the first failure wins).</summary>
    public void MarkFailed(string reason)
    {
        lock (_gate)
        {
            _failedReason ??= string.IsNullOrWhiteSpace(reason) ? "The continued chat returned no answer." : reason;
        }
    }

    /// <summary>The log line of a call that continues the chat.</summary>
    public string DescribeContinue(int newFileCount, int sentChars, int freshChars) => Conversation == null
        ? $"Continuing the Phase 1 chat {Handle} ({newFileCount} newly loaded file(s), ~{sentChars:N0} chars sent instead of ~{freshChars:N0})."
        : $"Continuing Phase 1's request over the API ({newFileCount} file(s) loaded since, ~{sentChars:N0} chars, Phase 1's part from the prompt cache, instead of ~{freshChars:N0}).";
}
