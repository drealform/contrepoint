using System;
using System.Collections.Generic;
using System.Linq;
using WonderBuild.Core.Llm;

namespace WonderBuild.Presentation.ViewModels.Settings;

/// <summary>
/// How a profile asks for structured output. One choice stands for four profile flags
/// (<see cref="IAgentProfileModel.SupportsForcedToolChoice"/>, <see cref="IAgentProfileModel.ForcedToolChoiceOnlyWithoutReasoning"/>,
/// <see cref="IAgentProfileModel.UseStrictJsonSchema"/>, <see cref="IAgentProfileModel.SendJsonSchemaInPrompt"/>), most of whose
/// sixteen combinations mean nothing.
/// </summary>
public enum StructuredOutputMode
{
    ToolCall,
    ToolCallWithoutThinking,
    SchemaApiAndPrompt,
    SchemaApiOnly,
    SchemaPromptOnly
}

/// <summary>
/// A provider's request settings: every flag under Advanced in the profile editor. <see cref="AppliesTo"/> says which
/// endpoints the entry is meant for; <see cref="Detected"/> entries are chosen by themselves for a new profile or a new
/// provider or base URL, the others only by hand.
/// </summary>
public sealed record ProviderPreset(
    string Name,
    string Description,
    Func<string, string?, bool> AppliesTo,
    bool Detected,
    StructuredOutputMode Mode,
    bool KeepProxyChats = false,
    bool CacheRunContext = false,
    bool CacheDiscoveryOutline = false,
    bool WarmRunContextCache = false,
    bool HasNone = true,
    bool HasMinimal = true,
    bool UseStreaming = true,
    bool PassReasoningEffort = true);

/// <summary>
/// The provider catalog the profile settings offer. Nothing new is saved: the entry is read from the profile's flags each
/// time, a choice writes them, and flags no entry has read as Custom. The flags stay editable under Advanced, so a
/// provider the catalog gets wrong is fixed by hand.
/// </summary>
public static class ProviderPresets
{
    public const string CustomName = "Custom";

    public const string CustomDescription =
        "Your own combination: set each option under Advanced request options.";

    public const string MetaHost = "api.meta.ai";

    private static bool Is(string providerId, string id) => string.Equals(providerId, id, StringComparison.OrdinalIgnoreCase);

    private static string? HostOf(string? baseUrl) =>
        Uri.TryCreate(baseUrl?.Trim(), UriKind.Absolute, out var uri) ? uri.Host : null;

    private static bool IsLocal(string? baseUrl) => HostOf(baseUrl) is { } host
        && (string.Equals(host, "localhost", StringComparison.OrdinalIgnoreCase) || host == "127.0.0.1" || host == "[::1]" || host == "::1");

    private static bool IsMeta(string providerId, string? baseUrl) =>
        Is(providerId, "openai") && string.Equals(HostOf(baseUrl), MetaHost, StringComparison.OrdinalIgnoreCase);

    private static bool Any(string providerId, string? baseUrl) => true;

    public static IReadOnlyList<ProviderPreset> Presets { get; } = new[]
    {
        new ProviderPreset("OpenAI API",
            "OpenAI's own API: tool calling, the JSON schema while thinking (the model rejects tools then), and both prompt-cache layouts.",
            (p, url) => Is(p, "openai") && ModelProviderConfig.IsOpenAiHost(url), Detected: true,
            StructuredOutputMode.ToolCallWithoutThinking, CacheRunContext: true, CacheDiscoveryOutline: true),
        new ProviderPreset("Claude API",
            "Claude through the native Anthropic client: tool calling, with the run context and the Phase 0 outline laid out for the prompt cache.",
            (p, _) => Is(p, "anthropic"), Detected: true,
            StructuredOutputMode.ToolCall, CacheRunContext: true, CacheDiscoveryOutline: true),
        new ProviderPreset("Gemini API",
            "Gemini through the native client: tool calling, with Phase 2 continuing the Phase 1 request and the Phase 0 outline cached.",
            (p, _) => Is(p, "gemini"), Detected: true,
            StructuredOutputMode.ToolCall, CacheRunContext: true, CacheDiscoveryOutline: true),
        new ProviderPreset("Meta Model API",
            "Meta's API: the strict JSON schema (it accepts no forced tool call), no None level, and the Phase 0 outline cached.",
            IsMeta, Detected: true,
            StructuredOutputMode.SchemaApiOnly, CacheRunContext: true, CacheDiscoveryOutline: true, HasNone: false),
        new ProviderPreset("Meta Model API + cache",
            "Meta's API with plain JSON (the schema in the prompt only) and the prompt-cache warm-up: when Design and Coding use the same thinking level, Phase 1 and Phase 2 reuse one cached run context.",
            IsMeta, Detected: false,
            StructuredOutputMode.SchemaPromptOnly, CacheRunContext: true, CacheDiscoveryOutline: true, WarmRunContextCache: true, HasNone: false),
        new ProviderPreset("Local proxy (kept chats)",
            "A local OpenAI-compatible proxy that keeps chats: the JSON schema without tools, kept proxy chats, and Phase 2 continuing the Phase 1 chat.",
            (p, url) => Is(p, "openai") && IsLocal(url), Detected: true,
            StructuredOutputMode.SchemaApiAndPrompt, KeepProxyChats: true, CacheRunContext: true, HasNone: false, HasMinimal: false),
        new ProviderPreset("Local proxy",
            "A local OpenAI-compatible proxy without kept chats: the JSON schema without tools, every request sent whole.",
            (p, url) => Is(p, "openai") && IsLocal(url), Detected: false,
            StructuredOutputMode.SchemaApiAndPrompt, HasNone: false, HasMinimal: false),
        new ProviderPreset("Ollama",
            "A local Ollama server: the JSON schema in response_format and in the prompt, no tools.",
            (p, _) => Is(p, "ollama"), Detected: true,
            StructuredOutputMode.SchemaApiAndPrompt),
        new ProviderPreset("Other API (tool calling)",
            "Most other APIs (DeepSeek, GLM, Gemini's OpenAI-compatible endpoint): structured output through a forced tool call.",
            Any, Detected: true,
            StructuredOutputMode.ToolCall),
        new ProviderPreset("JSON schema, no tools",
            "Providers without forced tool calls: the JSON schema in response_format and in the prompt.",
            Any, Detected: false,
            StructuredOutputMode.SchemaApiAndPrompt),
        new ProviderPreset("Prompt-only JSON",
            "Providers that support neither tools nor a response_format schema: the schema goes in the prompt only.",
            Any, Detected: false,
            StructuredOutputMode.SchemaPromptOnly)
    };

    /// <summary>The preset names in dropdown order, ending with <see cref="CustomName"/>.</summary>
    public static IReadOnlyList<string> PresetNames { get; } = Presets.Select(p => p.Name).Append(CustomName).ToArray();

    /// <summary>Every flag combination reads as exactly one mode.</summary>
    public static StructuredOutputMode ModeOf(IAgentProfileModel profile)
    {
        ArgumentNullException.ThrowIfNull(profile);
        if (profile.SupportsForcedToolChoice)
        {
            return profile.ForcedToolChoiceOnlyWithoutReasoning
                ? StructuredOutputMode.ToolCallWithoutThinking
                : StructuredOutputMode.ToolCall;
        }

        if (!profile.UseStrictJsonSchema) return StructuredOutputMode.SchemaPromptOnly;
        return profile.SendJsonSchemaInPrompt ? StructuredOutputMode.SchemaApiAndPrompt : StructuredOutputMode.SchemaApiOnly;
    }

    /// <summary>
    /// Writes the four flags for <paramref name="mode"/>. The tool-call modes keep the schema in response_format and in the
    /// prompt for the requests that fall back from the tool call (a thinking level, a continued proxy chat).
    /// </summary>
    public static void ApplyMode(IAgentProfileModel profile, StructuredOutputMode mode)
    {
        ArgumentNullException.ThrowIfNull(profile);
        bool strict = mode != StructuredOutputMode.SchemaPromptOnly;
        bool inPrompt = mode != StructuredOutputMode.SchemaApiOnly;
        // Strict first: turning it off forces the schema into the prompt, and the API-only mode then turns that off.
        profile.UseStrictJsonSchema = strict;
        profile.SendJsonSchemaInPrompt = inPrompt;
        profile.SupportsForcedToolChoice = mode is StructuredOutputMode.ToolCall or StructuredOutputMode.ToolCallWithoutThinking;
        profile.ForcedToolChoiceOnlyWithoutReasoning = mode == StructuredOutputMode.ToolCallWithoutThinking;
    }

    /// <summary>Whether <paramref name="profile"/> has exactly <paramref name="preset"/>'s flags.</summary>
    public static bool HasFlagsOf(IAgentProfileModel profile, ProviderPreset preset) =>
        preset.Mode == ModeOf(profile)
        && preset.KeepProxyChats == profile.KeepProxyChats
        && preset.CacheRunContext == profile.CacheRunContext
        && preset.CacheDiscoveryOutline == profile.CacheDiscoveryOutline
        && preset.WarmRunContextCache == profile.WarmRunContextCache
        && preset.HasNone == profile.HasNone
        && preset.HasMinimal == profile.HasMinimal
        && preset.UseStreaming == profile.UseStreaming
        && preset.PassReasoningEffort == profile.PassReasoningEffort;

    /// <summary>
    /// The entry whose flags the profile has, or null (Custom). An entry meant for the profile's provider and base URL wins
    /// over another with the same flags, so a Claude profile reads as Claude API rather than as Gemini API.
    /// </summary>
    public static ProviderPreset? Match(IAgentProfileModel profile)
    {
        ArgumentNullException.ThrowIfNull(profile);
        var same = Presets.Where(p => HasFlagsOf(profile, p)).ToList();
        return same.FirstOrDefault(p => p.AppliesTo(profile.ProviderId ?? string.Empty, profile.BaseUrl)) ?? same.FirstOrDefault();
    }

    /// <summary>The entry chosen by itself for <paramref name="providerId"/> at <paramref name="baseUrl"/>.</summary>
    public static ProviderPreset Detect(string? providerId, string? baseUrl) =>
        Presets.First(p => p.Detected && p.AppliesTo(providerId ?? string.Empty, baseUrl));

    public static void Apply(IAgentProfileModel profile, ProviderPreset preset)
    {
        ArgumentNullException.ThrowIfNull(profile);
        ArgumentNullException.ThrowIfNull(preset);
        ApplyMode(profile, preset.Mode);
        profile.KeepProxyChats = preset.KeepProxyChats;
        profile.CacheRunContext = preset.CacheRunContext;
        profile.CacheDiscoveryOutline = preset.CacheDiscoveryOutline;
        profile.WarmRunContextCache = preset.WarmRunContextCache;
        profile.HasNone = preset.HasNone;
        profile.HasMinimal = preset.HasMinimal;
        profile.UseStreaming = preset.UseStreaming;
        profile.PassReasoningEffort = preset.PassReasoningEffort;
    }

    public static ProviderPreset? FindPreset(string? name) =>
        Presets.FirstOrDefault(p => string.Equals(p.Name, name, StringComparison.OrdinalIgnoreCase));
}
