using System;
using System.Collections.Generic;
using System.Linq;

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

/// <summary>A named set of request settings for a kind of endpoint. Streaming and the thinking parameter stay separate.</summary>
public sealed record RequestPreset(
    string Name,
    string Description,
    StructuredOutputMode Mode,
    bool KeepProxyChats,
    bool CacheRunContext,
    bool CacheDiscoveryOutline);

/// <summary>
/// The request presets and structured-output modes the profile settings offer. Nothing new is saved: the preset and the
/// mode are read from the profile's flags each time, and choosing a preset writes those flags.
/// </summary>
public static class ProfileRequestPresets
{
    public const string CustomName = "Custom";

    public const string CustomDescription =
        "Your own combination: set each option under Advanced request options.";

    public static IReadOnlyList<RequestPreset> Presets { get; } = new[]
    {
        new RequestPreset("Tool calling",
            "Most APIs (OpenAI, Gemini, DeepSeek): structured output through a forced tool call.",
            StructuredOutputMode.ToolCall, KeepProxyChats: false, CacheRunContext: false, CacheDiscoveryOutline: false),
        new RequestPreset("Tool calling, not while thinking",
            "Models that reject tools combined with a thinking level (e.g. OpenAI gpt-6-luna): a tool call at None, the JSON schema otherwise.",
            StructuredOutputMode.ToolCallWithoutThinking, KeepProxyChats: false, CacheRunContext: false, CacheDiscoveryOutline: false),
        new RequestPreset("JSON schema, no tools",
            "Providers without forced tool calls (local Ollama, most proxies): the JSON schema in response_format and in the prompt.",
            StructuredOutputMode.SchemaApiAndPrompt, KeepProxyChats: false, CacheRunContext: false, CacheDiscoveryOutline: false),
        new RequestPreset("Prompt-only JSON",
            "Providers that support neither tools nor a response_format schema: the schema goes in the prompt only.",
            StructuredOutputMode.SchemaPromptOnly, KeepProxyChats: false, CacheRunContext: false, CacheDiscoveryOutline: false),
        new RequestPreset("Local proxy",
            "A local OpenAI-compatible proxy that keeps chats: the JSON schema without tools, kept proxy chats, and Phase 2 continuing the Phase 1 chat.",
            StructuredOutputMode.SchemaApiAndPrompt, KeepProxyChats: true, CacheRunContext: true, CacheDiscoveryOutline: false),
        new RequestPreset("Claude API (prompt cache)",
            "Claude through the native Anthropic client: tool calling, with the run context and the Phase 0 outline laid out for the prompt cache.",
            StructuredOutputMode.ToolCall, KeepProxyChats: false, CacheRunContext: true, CacheDiscoveryOutline: true)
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

    /// <summary>The preset whose settings the profile has, or null when none matches (custom settings).</summary>
    public static RequestPreset? Match(IAgentProfileModel profile)
    {
        ArgumentNullException.ThrowIfNull(profile);

        var mode = ModeOf(profile);
        return Presets.FirstOrDefault(p =>
            p.Mode == mode
            && p.KeepProxyChats == profile.KeepProxyChats
            && p.CacheRunContext == profile.CacheRunContext
            && p.CacheDiscoveryOutline == profile.CacheDiscoveryOutline);
    }

    public static void Apply(IAgentProfileModel profile, RequestPreset preset)
    {
        ArgumentNullException.ThrowIfNull(profile);
        ArgumentNullException.ThrowIfNull(preset);

        ApplyMode(profile, preset.Mode);
        profile.KeepProxyChats = preset.KeepProxyChats;
        profile.CacheRunContext = preset.CacheRunContext;
        profile.CacheDiscoveryOutline = preset.CacheDiscoveryOutline;
    }

    public static RequestPreset? FindPreset(string? name) =>
        Presets.FirstOrDefault(p => string.Equals(p.Name, name, StringComparison.OrdinalIgnoreCase));
}
