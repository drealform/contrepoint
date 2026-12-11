using System.Text.Json.Serialization;

namespace WonderBuild.Core.Llm
{
    /// <summary>
    /// The hidden kill switch for OpenAI's Responses API: <c>"UseOpenAiChatCompletions": true</c> in settings.json sends
    /// OpenAI API profiles through chat completions again (UserSettingsManager sets this when it reads the file).
    /// </summary>
    public static class OpenAiRouting
    {
        public static bool ForceChatCompletions { get; set; }
    }

    public enum PromptType
    {
        Ask,

        // Goal -> tasks (the Plan feature). Replaced the Markdown "Architecture" consultation; see PromptTypes.ParseStored.
        Plan,
        Task,
        Bug
    }

    /// <summary>What an Ask is given as context (docs/ask-context-modes.md).</summary>
    public enum AskContextMode
    {
        // The Phase 0 lean outline and the active editor file.
        Outline,

        // The files the selected task read, read from disk now, with their targeted outline.
        SelectedTaskContext,

        // A discovery call of the Ask's own picks the files for the question, read with their targeted outline.
        OwnHydration,

        // A kept proxy chat (gateway only) continued with just the question: the chat already holds the context.
        ContinueChat
    }

    /// <summary>
    /// The context an Ask runs on. <paramref name="Files"/> are used by <see cref="AskContextMode.SelectedTaskContext"/>
    /// only, <paramref name="Chat"/> by <see cref="AskContextMode.ContinueChat"/> only.
    /// </summary>
    public sealed record AskContextRequest(
        AskContextMode Mode,
        System.Collections.Generic.IReadOnlyList<string> Files,
        KeptChatHandle? Chat = null);

    /// <summary>
    /// A proxy chat the gateway kept for a call (docs/ask-context-modes.md, AC-3): <paramref name="Handle"/> is the
    /// gateway's <c>wbchat-</c> id, <paramref name="ProfileName"/> the profile that made the call (only it can continue
    /// the chat), <paramref name="PhaseId"/> who made it (Phase 1, Phase 2, Ask, QuickAsk) and <paramref name="ChangeKey"/>
    /// the change a Phase 2 chat synthesized (<c>TargetChangeItem.Id</c>), null otherwise.
    /// </summary>
    public sealed record KeptChatHandle(string Handle, string ProfileName, string PhaseId, string? ChangeKey)
    {
        /// <summary>The prefix of a kept chat's id in the gateway's responses.</summary>
        public const string HandlePrefix = "wbchat-";

        /// <summary>The staging scope of a synthesis chat. Older records carry only the local change key.</summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public string? ChangeScopeId { get; init; }

        public bool HasSameChange(KeptChatHandle other) =>
            string.Equals(ChangeKey, other.ChangeKey, System.StringComparison.OrdinalIgnoreCase)
            && string.Equals(ChangeScopeId, other.ChangeScopeId, System.StringComparison.OrdinalIgnoreCase);

        public static bool IsHandle(string? responseId) =>
            responseId != null && responseId.Length > HandlePrefix.Length && responseId.StartsWith(HandlePrefix, System.StringComparison.Ordinal);
    }

    public static class PromptTypes
    {
        /// <summary>
        /// Reads a prompt type saved in history. Records from before the Plan feature may say "Architecture": those are
        /// Markdown consultations, the same shape as Ask, so they read as Ask (no data is rewritten). Unknown or missing
        /// names read as Task, as before.
        /// </summary>
        public static PromptType ParseStored(string? stored)
        {
            if (string.Equals(stored?.Trim(), "Architecture", System.StringComparison.OrdinalIgnoreCase)) return PromptType.Ask;
            return System.Enum.TryParse<PromptType>(stored, ignoreCase: true, out var type) && !int.TryParse(stored, out _)
                ? type
                : PromptType.Task;
        }

        /// <summary>
        /// True for the types that run the task pipeline and produce a change set: Task, and Bug (a task with bug-fix
        /// prompts added). Ask and Plan are consultations.
        /// </summary>
        public static bool IsTaskLike(PromptType type) => type is PromptType.Task or PromptType.Bug;

        /// <summary><see cref="IsTaskLike(PromptType)"/> for a prompt type saved in history (read with <see cref="ParseStored"/>).</summary>
        public static bool IsTaskLike(string? stored) => IsTaskLike(ParseStored(stored));
    }

    // IsFinal marks the usage emitted once the provider's response completed; only then is CachedTokens the provider-reported value.
    public sealed record TokenUsageInfo(
        int InputTokens,
        int OutputTokens,
        int TotalTokens = 0,
        int CachedTokens = 0,
        bool IsFinal = false
    );

    public record class ModelProviderConfig
    {
        public string ProfileName { get; init; } = "Default Agent";
        public string ProviderId { get; init; } = "ollama";
        public string ModelName { get; init; } = "";
        /// <summary>
        /// INVARIANT: never read from or written to settings.json; keys live in the secret store
        /// (<c>UserSettingsManager.SetSecret</c>) and are filled in only on the config a client is built from.
        /// </summary>
        [JsonIgnore]
        public string ApiKey { get; init; } = "";
        public string? BaseUrl { get; init; } = null;
        public int ContextWindow { get; init; } = 16384;
        public double Temperature { get; init; } = 0.2;
        public int? MaxOutputTokens { get; init; } = null;
        public bool UseStrictJsonSchema { get; init; } = true;

        // Streaming vs non-streaming completions. Disabled is useful for providers/models
        // (e.g. GLM-5.3-flash) that do not reliably honor JSON mode while streaming.
        public bool UseStreaming { get; init; } = true;

        // When false (e.g. Kimi/DeepSeek thinking models reject tool_choice="required"),
        // structured output falls back to response_format instead of a forced tool call.
        public bool SupportsForcedToolChoice { get; init; } = true;

        // When true, the forced tool call is used only at the None thinking level; any other level falls back to
        // response_format (e.g. OpenAI gpt-6-luna rejects function tools combined with reasoning_effort on chat completions).
        public bool ForcedToolChoiceOnlyWithoutReasoning { get; init; } = false;

        // When structured output falls back to response_format (JSON Schema mode instead of tool calling),
        // controls whether the JSON schema is also appended to the prompt text in addition to the API response_format.
        public bool SendJsonSchemaInPrompt { get; init; } = true;

        // When false, reasoning_effort or thinking parameters are completely omitted
        // from API requests (useful for models or providers rejecting reasoning_effort).
        public bool PassReasoningEffort { get; init; } = true;

        // The model takes the None and Minimal thinking levels; a level it lacks is left out of every effort picker
        // while this profile is chosen (ThinkingLevels.For). On by default, so a saved profile keeps every level.
        public bool HasNone { get; init; } = true;
        public bool HasMinimal { get; init; } = true;

        // The endpoint is a local proxy, which keeps a call's proxy chat and continues it later
        // (wb_keep_chat / wb_continue_chat). Only then are those fields sent: real OpenAI-compatible APIs reject them.
        public bool KeepProxyChats { get; init; } = false;

        // Reuse the run context across Phase 1 and Phase 2 instead of sending it again. On a KeepProxyChats profile,
        // Phase 1's rebound and Phase 2 continue the Phase 1 chat with just their new part; when a continue fails, the complete request is sent.
        // On an API profile, the run context goes in its own message that Phase 1 and Phase 2 send byte-identical, and
        // Phase 2 keeps the whole outline, so the provider's prompt cache covers it (Cache B).
        // Off keeps every request as before.
        public bool CacheRunContext { get; init; } = false;

        // API profiles: Phase 0 sends its lean outline in chunks, each its own message, so the next task's Phase 0 reuses
        // the provider's prompt cache up to the first chunk that changed (Cache A).
        // No effect on KeepProxyChats profiles. Off keeps every request as before.
        public bool CacheDiscoveryOutline { get; init; } = false;

        // Providers that reuse an earlier request only up to where it ended (Meta's API, measured 2026-12-10): before
        // Phase 1, a 1-output-token request of the shared start (system, knowledge, run context) is sent and waited for
        // (about 2 s), so Phase 1 and every Phase 2 call extend it. Acts only when PromptCacheShape.WarmUpBlocker finds nothing in the
        // way (same thinking level and format in both phases). Off keeps every request as before.
        public bool WarmRunContextCache { get; init; } = false;

        // Fallback Configuration
        public string? FallbackProfileName { get; init; } = null;
        public int MaxErrorRetriesBeforeFallback { get; init; } = 2; // X consecutive failures

        public const int DefaultMaxConcurrentRequests = 3;

        // How many code-generation requests (batches, or single changes) this profile sends at once; 1 sends them one
        // after another, for endpoints that reject bursts of parallel requests.
        public int MaxConcurrentRequests { get; init; } = DefaultMaxConcurrentRequests;

        // Streaming only: an attempt with no first chunk (text, reasoning or status) within this many seconds fails,
        // and the stage goes straight to the fallback profile. 0 waits for the network timeout.
        public int StallTimeoutSeconds { get; init; } = 0;

        [System.Text.Json.Serialization.JsonIgnore]
        internal TimeSpan? StallTimeoutOverride { get; init; }

        // The clock the stall timer runs on; the system clock unless a test sets its own, so the timer fires where the
        // test says rather than with the runner's speed.
        [System.Text.Json.Serialization.JsonIgnore]
        internal TimeProvider? StallClock { get; init; }

        public TimeProvider GetStallClock() => StallClock ?? TimeProvider.System;

        public int GetMaxConcurrentRequests() => Math.Max(1, MaxConcurrentRequests);

        public TimeSpan? GetStallTimeout() =>
            StallTimeoutOverride ?? (StallTimeoutSeconds > 0 ? TimeSpan.FromSeconds(StallTimeoutSeconds) : null);

        // Health gauge thresholds (seconds) for this profile's calls, per pass.
        public const double DefaultPhase0LatencyWarningSeconds = 10.0;
        public const double DefaultPhase0LatencyDangerSeconds = 15.0;
        public const double DefaultPhase1LatencyWarningSeconds = 10.0;
        public const double DefaultPhase1LatencyDangerSeconds = 20.0;
        public const double DefaultPhase2LatencyWarningSeconds = 12.0;
        public const double DefaultPhase2LatencyDangerSeconds = 22.0;
        public const double DefaultGeneralLatencyWarningSeconds = 12.0;
        public const double DefaultGeneralLatencyDangerSeconds = 18.0;

        public double Phase0LatencyWarningSeconds { get; init; } = DefaultPhase0LatencyWarningSeconds;
        public double Phase0LatencyDangerSeconds { get; init; } = DefaultPhase0LatencyDangerSeconds;
        public double Phase1LatencyWarningSeconds { get; init; } = DefaultPhase1LatencyWarningSeconds;
        public double Phase1LatencyDangerSeconds { get; init; } = DefaultPhase1LatencyDangerSeconds;
        public double Phase2LatencyWarningSeconds { get; init; } = DefaultPhase2LatencyWarningSeconds;
        public double Phase2LatencyDangerSeconds { get; init; } = DefaultPhase2LatencyDangerSeconds;
        public double GeneralLatencyWarningSeconds { get; init; } = DefaultGeneralLatencyWarningSeconds;
        public double GeneralLatencyDangerSeconds { get; init; } = DefaultGeneralLatencyDangerSeconds;

        /// <summary>The warning and danger thresholds for a call of <paramref name="phaseName"/>; a value of 0 or less reads as its default.</summary>
        public (double Warning, double Danger) GetLatencyThresholds(string? phaseName)
        {
            static double Or(double value, double fallback) => value > 0 ? value : fallback;

            return LatencyPassOf(phaseName) switch
            {
                0 => (Or(Phase0LatencyWarningSeconds, DefaultPhase0LatencyWarningSeconds), Or(Phase0LatencyDangerSeconds, DefaultPhase0LatencyDangerSeconds)),
                1 => (Or(Phase1LatencyWarningSeconds, DefaultPhase1LatencyWarningSeconds), Or(Phase1LatencyDangerSeconds, DefaultPhase1LatencyDangerSeconds)),
                2 => (Or(Phase2LatencyWarningSeconds, DefaultPhase2LatencyWarningSeconds), Or(Phase2LatencyDangerSeconds, DefaultPhase2LatencyDangerSeconds)),
                _ => (Or(GeneralLatencyWarningSeconds, DefaultGeneralLatencyWarningSeconds), Or(GeneralLatencyDangerSeconds, DefaultGeneralLatencyDangerSeconds))
            };
        }

        private static int LatencyPassOf(string? phaseName)
        {
            if (string.IsNullOrWhiteSpace(phaseName)) return -1;
            if (phaseName.Contains("0", StringComparison.OrdinalIgnoreCase)
                || phaseName.Contains("Discovery", StringComparison.OrdinalIgnoreCase)
                || phaseName.Contains("Hydration", StringComparison.OrdinalIgnoreCase)) return 0;
            if (phaseName.Contains("1", StringComparison.OrdinalIgnoreCase)
                || phaseName.Contains("Plan", StringComparison.OrdinalIgnoreCase)) return 1;
            if (phaseName.Contains("2", StringComparison.OrdinalIgnoreCase)
                || phaseName.Contains("Mutation", StringComparison.OrdinalIgnoreCase)
                || phaseName.Contains("Synthesis", StringComparison.OrdinalIgnoreCase)) return 2;
            return -1;
        }

        // Phase 0 (Discovery) configuration
        // When null or empty, Phase 0 runs on this profile itself.
        // When set to another profile name (e.g. "Gemini Flash-Lite"), the orchestrator
        // uses that profile for fast context triage and file discovery prior to Phase 1.
        [JsonPropertyName("HydrationProfileName")] // saved settings use the old name; keep it
        public string? DiscoveryProfileName { get; init; } = null;

        // When null or empty, Phase 0 reuses the currently selected thinking level from the prompt bar.
        // When set (one of ThinkingLevels.All), Phase 0 overrides the thinking level.
        [JsonPropertyName("HydrationReasoningEffort")] // saved settings use the old name; keep it
        public string? DiscoveryReasoningEffort { get; init; } = null;

        // Phase 2 (Synthesis) configuration
        // When null or empty, Phase 2 runs on the primary profile (or Phase 1's resolved profile).
        // When set to another profile name (e.g. "Claude 3.7 Sonnet"), the orchestrator
        // uses that profile for mutation code synthesis.
        [JsonPropertyName("CodeGenerationProfileName")] // saved settings use the old name; keep it
        public string? SynthesisProfileName { get; init; } = null;

        // When null or empty, Phase 2 reuses the currently selected thinking level from the prompt bar.
        // When set (one of ThinkingLevels.All), Phase 2 overrides the thinking level.
        [JsonPropertyName("CodeGenerationReasoningEffort")] // saved settings use the old name; keep it
        public string? SynthesisReasoningEffort { get; init; } = null;

        // Plan drafting: when null or empty, the planning call reuses the thinking level selected in the prompt bar.
        // When set, the planning call uses it instead; the plan's tasks still default to the selected level, so a plan
        // can be thought through on High while its tasks generate on Medium.
        [JsonPropertyName("PlanningReasoningEffort")] // saved settings use the old name; keep it
        public string? PlanReasoningEffort { get; init; } = null;

        // Single source of truth for prompt composition and the transport request, so the output instruction always
        // matches what is actually sent.
        public bool UsesForcedToolChoice(string? reasoningEffort)
        {
            return SupportsForcedToolChoice
                && (!ForcedToolChoiceOnlyWithoutReasoning || IsReasoningOff(reasoningEffort) || UsesOpenAiResponses);
        }

        /// <summary>
        /// Whether requests go to OpenAI's Responses API instead of chat completions: OpenAI's own API (no base URL, or
        /// api.openai.com), not a local proxy, with <see cref="CacheRunContext"/> on, unless
        /// <see cref="OpenAiRouting.ForceChatCompletions"/>. Otherwise requests stay on chat completions as before
        /// Responses (JSON schema while thinking): the Luna comparison of 2026-11-25 found the same quality on both
        /// routes, and the Phase 0 outline cache works on chat completions too, so Responses earns its place only for
        /// Phase 2 reusing Phase 1. Responses
        /// allows tools with reasoning (chat completions refuses them on newer models, so
        /// <see cref="ForcedToolChoiceOnlyWithoutReasoning"/> does not apply), and there Phase 2 reuses Phase 1's prompt
        /// cache with each phase forcing its own tool (measured live, 2026-11-25).
        /// </summary>
        [JsonIgnore]
        public bool UsesOpenAiResponses => UsesOpenAiResponsesWhen(OpenAiRouting.ForceChatCompletions);

        /// <summary><see cref="UsesOpenAiResponses"/> with the kill switch given (tests).</summary>
        public bool UsesOpenAiResponsesWhen(bool forceChatCompletions) =>
            !forceChatCompletions
            && string.Equals(ProviderId, "openai", StringComparison.OrdinalIgnoreCase)
            && !KeepProxyChats
            && CacheRunContext
            && IsOpenAiHost(BaseUrl);

        /// <summary>OpenAI's own API: no base URL, or one on api.openai.com (not a gateway or another compatible API).</summary>
        public static bool IsOpenAiHost(string? baseUrl) =>
            string.IsNullOrWhiteSpace(baseUrl)
            || (Uri.TryCreate(baseUrl, UriKind.Absolute, out var uri)
                && string.Equals(uri.Host, "api.openai.com", StringComparison.OrdinalIgnoreCase));

        public static bool IsReasoningOff(string? reasoningEffort)
        {
            if (string.IsNullOrWhiteSpace(reasoningEffort)) return true;

            string level = reasoningEffort.Trim();
            return level.Equals("none", StringComparison.OrdinalIgnoreCase)
                || level.Equals("off", StringComparison.OrdinalIgnoreCase);
        }
    }
}

namespace WonderBuild.Core.Llm.Schemas
{
    public interface IStructuredPayload { }

    [JsonConverter(typeof(JsonStringEnumConverter<ChallengeSeverity>))]
    public enum ChallengeSeverity
    {
        Minor,
        Major,
        Critical
    }
}
