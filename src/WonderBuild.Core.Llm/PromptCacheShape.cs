using System;
using System.Collections.Generic;

namespace WonderBuild.Core.Llm;

/// <summary>
/// Whether Phase 2's requests can reuse the prompt cache Phase 1 wrote (Cache B).
/// A provider's cache holds only for the same model, tools and thinking setting: OpenAI misses when tools or reasoning
/// effort differ (measured live, 2026-11-25), Claude drops the cached messages on a different
/// thinking or tool-choice setting. Phase 1 and Phase 2 also ask for different outputs, and where that difference sits
/// in the request settings the cache misses too: another JSON schema on OpenAI (luna_cache_probe.py, shape J1), another
/// forced tool on Gemini (gemini_cache_probe.py --confirm). Only the cases measured to hold count as a match; anything
/// else counts as a mismatch, which costs Phase 2 the reuse but never sends it a context it cannot use.
/// </summary>
public static class PromptCacheShape
{
    /// <summary>
    /// Why Phase 2 (on <paramref name="synthesis"/> at <paramref name="synthesisEffort"/>) cannot reuse Phase 1's cache
    /// (on <paramref name="design"/> at <paramref name="designEffort"/>); null when the two requests match.
    /// </summary>
    public static string? RunContextMismatch(
        ModelProviderConfig design, string? designEffort, ModelProviderConfig synthesis, string? synthesisEffort)
    {
        ArgumentNullException.ThrowIfNull(design);
        ArgumentNullException.ThrowIfNull(synthesis);

        if (!string.Equals(design.ProfileName, synthesis.ProfileName, StringComparison.OrdinalIgnoreCase))
        {
            return $"Phase 2 runs on another profile ({synthesis.ProfileName})";
        }

        string phase1 = Describe(design, designEffort);
        string phase2 = Describe(synthesis, synthesisEffort);
        if (!string.Equals(phase1, phase2, StringComparison.Ordinal))
        {
            return $"Phase 1 sends {phase1}, Phase 2 sends {phase2}";
        }

        return PerPhaseOutputSetting(design, designEffort);
    }

    /// <summary>
    /// Why the request settings of <paramref name="profile"/> at <paramref name="effort"/> differ between Phase 1 and
    /// Phase 2 although both phases use the same thinking and output mode; null where the difference is measured not
    /// to matter. Claude gets the same tool list with tool_choice auto in every phase. OpenAI's API ignores which tool
    /// is forced (shape S1 = S2). A strict JSON schema is each phase's own and travels in the request (OpenAI J1: 0;
    /// Gemini's native API always sends one). A forced tool misses on Gemini (T1/T2: 0) and is unmeasured elsewhere.
    /// </summary>
    public static string? PerPhaseOutputSetting(ModelProviderConfig profile, string? effort)
    {
        ArgumentNullException.ThrowIfNull(profile);
        if (IsClaude(profile) || ContinuesPhase1(profile, effort)) return null;

        if (profile.UsesForcedToolChoice(effort))
        {
            if (IsProvider(profile, "openai") && LlmServiceFactory.IsOpenAiApi(profile.BaseUrl)) return null;
            return IsProvider(profile, "gemini-openai")
                ? "each phase forces its own tool, which Gemini's cache counts; only the native `gemini` provider continues Phase 1 instead"
                : "each phase forces its own tool, which this provider's cache may count (Gemini's does)";
        }

        bool schemaInRequest = IsProvider(profile, "gemini") || (profile.UseStrictJsonSchema && !IsProvider(profile, "glm"));
        return schemaInRequest ? "each phase sends its own strict JSON schema, which the cache counts" : null;
    }

    /// <summary>
    /// Whether Phase 2 continues Phase 1's request over the API (RunChat over a resent conversation): Gemini's native
    /// API in tool mode with "Reuse the run context in Phase 2" on. Gemini reuses a cached request only for a later one
    /// with the same request settings that is at least as long (its caching docs: the full previous request only when
    /// the new one adds 2,050 tokens), so Phase 2 sends Phase 1's request, its answer and Phase 2's own message, and no
    /// call names its tool (LlmRequest.AnyTool; the prompt names it). Measured live, 2026-11.
    /// </summary>
    public static bool ContinuesPhase1(ModelProviderConfig profile, string? effort)
    {
        ArgumentNullException.ThrowIfNull(profile);
        return IsProvider(profile, "gemini") && profile.CacheRunContext && !profile.KeepProxyChats
            && profile.UsesForcedToolChoice(effort);
    }

    /// <summary>
    /// Whether <paramref name="profile"/>'s provider reuses a cached request only for a later one at least as long:
    /// Gemini, on its native and its OpenAI-compatible API (one cache behind both). Its caching docs: the full previous
    /// request only when the new one adds 2,050 tokens, otherwise it minus its last 2,050; gemini_tool_choice_probe.py
    /// --pad-test. Phase 0 pads its last message to the last Phase 0's size for it (DiscoveryOutlineCacheTracker).
    /// </summary>
    public static bool CachesOnlyForLongerRequests(ModelProviderConfig profile)
    {
        ArgumentNullException.ThrowIfNull(profile);
        return (IsProvider(profile, "gemini") || IsProvider(profile, "gemini-openai")) && !profile.KeepProxyChats;
    }

    /// <summary>
    /// Why the prompt-cache warm-up (<see cref="ModelProviderConfig.WarmRunContextCache"/>) does not act for a run whose
    /// Phase 1 runs on <paramref name="design"/> at <paramref name="designEffort"/> and whose Phase 2 runs on
    /// <paramref name="codingProfileName"/> at <paramref name="codingEffort"/>; null when it acts. One warm-up has to serve
    /// both phases or it costs more than it saves: Meta's cache counts the thinking level and the response format
    /// (measured 2026-12-10), so both phases must send the same level and plain JSON. INVARIANT: never a warm-up that only
    /// one phase can reuse.
    /// </summary>
    public static string? WarmUpBlocker(ModelProviderConfig design, string? designEffort, string? codingProfileName, string? codingEffort)
    {
        ArgumentNullException.ThrowIfNull(design);
        if (!design.WarmRunContextCache) return "the warm-up is off";
        if (design.KeepProxyChats) return "kept proxy chats already continue the Phase 1 chat";
        if (!design.CacheRunContext) return "\"Reuse the run context in Phase 2\" is off";
        if (design.UsesForcedToolChoice(designEffort)) return "the profile asks for a tool call; the warm-up needs plain JSON";
        if (design.UseStrictJsonSchema) return "the strict JSON schema is on, so Design and Coding send different schemas";
        if (!string.IsNullOrWhiteSpace(codingProfileName)
            && !string.Equals(codingProfileName, design.ProfileName, StringComparison.OrdinalIgnoreCase))
        {
            return $"Coding runs on {codingProfileName}";
        }

        if (design.PassReasoningEffort && !string.Equals(Level(designEffort), Level(codingEffort), StringComparison.OrdinalIgnoreCase))
        {
            return $"Design ({Level(designEffort)}) and Coding ({Level(codingEffort)}) use different thinking levels";
        }

        return null;
    }

    private static string Level(string? effort) => string.IsNullOrWhiteSpace(effort) ? "default" : effort.Trim();

    /// <summary>
    /// The settings note for the warm-up, one line for Phase 0's outline and one for Design and Coding: when each is
    /// warmed, or why never. Null when the warm-up is off.
    /// </summary>
    public static string? WarmUpSettingsNote(ModelProviderConfig profile)
    {
        ArgumentNullException.ThrowIfNull(profile);
        if (!profile.WarmRunContextCache) return null;

        string phase0 = !profile.CacheDiscoveryOutline ? "Phase 0: never, \"Cache the Phase 0 outline across tasks\" is off."
            : profile.KeepProxyChats ? "Phase 0: never, kept proxy chats are on."
            : profile.UsesForcedToolChoice("none") && profile.UsesForcedToolChoice("low") ? "Phase 0: never, the profile asks for a tool call."
            : !string.IsNullOrWhiteSpace(profile.DiscoveryProfileName)
              && !string.Equals(profile.DiscoveryProfileName, profile.ProfileName, StringComparison.OrdinalIgnoreCase)
                ? $"Phase 0 runs on {profile.DiscoveryProfileName}: that profile's own warm-up setting applies."
            : "Phase 0: the outline is warmed once, and again only when it changes.";

        bool fixedCoding = !string.IsNullOrWhiteSpace(profile.SynthesisReasoningEffort);
        // A level both phases would send, so only the settings themselves can block it here.
        string probe = fixedCoding ? profile.SynthesisReasoningEffort! : "low";
        string? blocker = WarmUpBlocker(profile, probe, profile.SynthesisProfileName, probe);
        string design = blocker != null ? $"Design and Coding: never, {blocker}."
            : fixedCoding ? $"Design and Coding: warmed only while the prompt bar is at {profile.SynthesisReasoningEffort}, the Coding level set here."
            : "Design and Coding: warmed on every run, as both use the prompt bar's level.";
        return phase0 + "\n" + design;
    }

    /// <summary>
    /// The settings of <paramref name="profile"/> that keep Phase 2 from reusing Phase 1's cache, or that the cache
    /// settings override, as short notes for the settings dialog. Empty when nothing stands in the way.
    /// </summary>
    public static IReadOnlyList<string> SettingsNotes(ModelProviderConfig profile)
    {
        ArgumentNullException.ThrowIfNull(profile);
        var notes = new List<string>();
        if (WarmUpSettingsNote(profile) is { } warm) notes.Add(warm);
        if (profile.KeepProxyChats) return notes;

        if (profile.CacheRunContext)
        {
            // The output settings, at thinking off and on (the prompt bar picks one per run).
            string? off = PerPhaseOutputSetting(profile, "none");
            string? on = profile.PassReasoningEffort ? PerPhaseOutputSetting(profile, "low") : off;
            string? output = off != null && on != null ? off
                : on != null ? $"with thinking on, {on}"
                : off != null ? $"with thinking off, {off}"
                : null;
            if (output != null)
            {
                notes.Add($"Phase 2 cannot reuse Phase 1's cache here: {output}. Phase 2 narrows its outline and caches its own calls instead.");
            }

            if (IsProvider(profile, "gemini") && (off != null || on != null))
            {
                notes.Add("On Gemini, Phase 2 continues Phase 1's request only in tool mode: turn on forced tool choice, for thinking on as well.");
            }

            if (!string.IsNullOrWhiteSpace(profile.SynthesisProfileName)
                && !string.Equals(profile.SynthesisProfileName, profile.ProfileName, StringComparison.OrdinalIgnoreCase))
            {
                notes.Add($"Phase 2 runs on {profile.SynthesisProfileName}, so it cannot reuse Phase 1's cache; Phase 2 calls still share theirs.");
            }
            else if (!string.IsNullOrWhiteSpace(profile.SynthesisReasoningEffort))
            {
                notes.Add(IsClaude(profile) || ContinuesPhase1(profile, effort: null) || profile.UsesOpenAiResponses
                    ? $"Phase 2 thinking ({profile.SynthesisReasoningEffort}) is not used while the run context is reused: Phase 2 keeps Phase 1's thinking so the cache holds."
                    : $"Phase 2 thinking is fixed at {profile.SynthesisReasoningEffort}: when the prompt bar is set to another level, Phase 2 cannot reuse Phase 1's cache.");
            }
        }

        if (profile.CacheDiscoveryOutline
            && !string.IsNullOrWhiteSpace(profile.DiscoveryProfileName)
            && !string.Equals(profile.DiscoveryProfileName, profile.ProfileName, StringComparison.OrdinalIgnoreCase))
        {
            notes.Add($"Phase 0 runs on {profile.DiscoveryProfileName}: that profile's own outline cache setting applies.");
        }

        return notes;
    }

    private static bool IsClaude(ModelProviderConfig profile) =>
        IsProvider(profile, "anthropic") || IsProvider(profile, "claude");

    private static bool IsProvider(ModelProviderConfig profile, string providerId) =>
        string.Equals(profile.ProviderId, providerId, StringComparison.OrdinalIgnoreCase);

    private static string Describe(ModelProviderConfig profile, string? effort)
    {
        string thinking = !profile.PassReasoningEffort ? "no thinking setting"
            : ModelProviderConfig.IsReasoningOff(effort) ? "thinking None"
            : $"thinking {effort!.Trim().ToLowerInvariant()}";
        return $"{thinking} + {(profile.UsesForcedToolChoice(effort) ? "tools" : "JSON")}";
    }
}
