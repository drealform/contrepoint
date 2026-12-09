using System;
using System.Collections.Generic;
using System.Linq;
using WonderBuild.Core.Attributes;
using WonderBuild.Core.Configuration;
using WonderBuild.Core.Llm;
using WonderBuild.Presentation.Common;

namespace WonderBuild.Presentation.ViewModels.Settings;

[GenViewModel]
public sealed partial class AgentProfileItemViewModel : ViewModelBase, IAgentProfileModel
{
    [GenProp]
    [AlsoNotify(nameof(CacheShapeNote))]
    [AlsoNotify(nameof(HasCacheShapeNote))]
    [AlsoNotify(nameof(ApiKeyNote))]
    private string _profileName = string.Empty;

    [GenProp]
    [AlsoNotify(nameof(CacheShapeNote))]
    [AlsoNotify(nameof(HasCacheShapeNote))]
    private string _providerId = "ollama";

    [GenProp]
    private string _modelName = string.Empty;

    [GenProp]
    [AlsoNotify(nameof(ApiKeyNote))]
    private string _apiKey = string.Empty;

    /// <summary>Why the stored key could not be read when Settings opened; null when it could.</summary>
    [GenProp]
    [AlsoNotify(nameof(ApiKeyNote))]
    private string? _apiKeyReadError;

    /// <summary>
    /// Shown under the key box: where a typed key is kept, the environment variable the key comes from, or the one to
    /// set (named by <see cref="ProfileApiKeyNames"/>, as the Brain reads it).
    /// </summary>
    public string ApiKeyNote
    {
        get
        {
            if (!string.IsNullOrWhiteSpace(ApiKey))
            {
                if (OperatingSystem.IsWindows()) return "Kept encrypted for your Windows user, never in settings.json.";
                return OperatingSystem.IsMacOS()
                    ? "Kept in your macOS Keychain, never in settings.json."
                    : "Kept in your keyring (GNOME Keyring or KWallet), never in settings.json.";
            }

            if (ApiKeyReadError != null)
                return $"The stored key cannot be read: {ApiKeyReadError} Or enter it again here.";

            string name = ProfileApiKeyNames.Stored(ProfileName);
            string? variable = UserSettingsManager.FindSecretEnvironmentVariable(name)
                               ?? UserSettingsManager.FindSecretEnvironmentVariable(ProfileApiKeyNames.Legacy(ProfileName));
            return variable != null
                ? $"Using the {variable} environment variable. A key entered here takes precedence."
                : $"Or set the {name} environment variable and restart your editor.";
        }
    }

    [GenProp]
    private string? _baseUrl;

    [GenProp]
    private int _contextWindow = 16384;

    [GenProp]
    private double _temperature = 0.2;

    [GenProp]
    private int? _maxOutputTokens;

    [GenProp]
    [AlsoNotify(nameof(RequestPresetName))]
    [AlsoNotify(nameof(RequestPresetDescription))]
    private bool _useStrictJsonSchema = true;

    [GenProp]
    private bool _useStreaming = true;

    [GenProp]
    [AlsoNotify(nameof(RequestPresetName))]
    [AlsoNotify(nameof(RequestPresetDescription))]
    private bool _supportsForcedToolChoice = true;

    [GenProp]
    [AlsoNotify(nameof(RequestPresetName))]
    [AlsoNotify(nameof(RequestPresetDescription))]
    private bool _forcedToolChoiceOnlyWithoutReasoning;

    [GenProp]
    [AlsoNotify(nameof(RequestPresetName))]
    [AlsoNotify(nameof(RequestPresetDescription))]
    private bool _sendJsonSchemaInPrompt = true;

    [GenProp]
    private bool _passReasoningEffort = true;

    /// <summary>The model can run with thinking off; unchecked, None leaves the effort pickers while this profile is chosen.</summary>
    [GenProp]
    private bool _hasNone = true;

    /// <summary>The model takes the Minimal level; unchecked, Minimal leaves the effort pickers while this profile is chosen.</summary>
    [GenProp]
    private bool _hasMinimal = true;

    /// <summary>What the Phase 0 thinking dropdown offers: the levels of the profile Phase 0 runs on (set by the section).</summary>
    public IReadOnlyList<string> DiscoveryThinkingLevels { get; private set; } = AgentProfilesSettingsSectionViewModel.ThinkingLevelChoices;

    /// <summary>What the Phase 2 thinking dropdown offers: the levels of the profile Phase 2 runs on (set by the section).</summary>
    public IReadOnlyList<string> SynthesisThinkingLevels { get; private set; } = AgentProfilesSettingsSectionViewModel.ThinkingLevelChoices;

    /// <summary>What the plan thinking dropdown offers: this profile's levels (set by the section).</summary>
    public IReadOnlyList<string> PlanningThinkingLevels { get; private set; } = AgentProfilesSettingsSectionViewModel.ThinkingLevelChoices;

    internal void SetThinkingLevelChoices(IReadOnlyList<string> discovery, IReadOnlyList<string> synthesis, IReadOnlyList<string> planning)
    {
        if (!DiscoveryThinkingLevels.SequenceEqual(discovery))
        {
            DiscoveryThinkingLevels = discovery;
            OnPropertyChanged(nameof(DiscoveryThinkingLevels));
        }
        if (!SynthesisThinkingLevels.SequenceEqual(synthesis))
        {
            SynthesisThinkingLevels = synthesis;
            OnPropertyChanged(nameof(SynthesisThinkingLevels));
        }
        if (!PlanningThinkingLevels.SequenceEqual(planning))
        {
            PlanningThinkingLevels = planning;
            OnPropertyChanged(nameof(PlanningThinkingLevels));
        }
    }

    /// <summary>The endpoint is a local proxy that keeps chats (wb_keep_chat / wb_continue_chat).</summary>
    [GenProp]
    [AlsoNotify(nameof(RequestPresetName))]
    [AlsoNotify(nameof(RequestPresetDescription))]
    [AlsoNotify(nameof(ShowsChatConcurrencyWarning))]
    [AlsoNotify(nameof(CacheShapeNote))]
    [AlsoNotify(nameof(HasCacheShapeNote))]
    private bool _keepProxyChats;

    /// <summary>Phase 2 reuses Phase 1's run context: the Phase 1 proxy chat, or the API prompt cache.</summary>
    [GenProp]
    [AlsoNotify(nameof(RequestPresetName))]
    [AlsoNotify(nameof(RequestPresetDescription))]
    [AlsoNotify(nameof(ShowsChatConcurrencyWarning))]
    [AlsoNotify(nameof(CacheShapeNote))]
    [AlsoNotify(nameof(HasCacheShapeNote))]
    private bool _cacheRunContext;

    /// <summary>API profiles: Phase 0 sends its outline in chunks so the next task's Phase 0 hits the prompt cache.</summary>
    [GenProp]
    [AlsoNotify(nameof(RequestPresetName))]
    [AlsoNotify(nameof(RequestPresetDescription))]
    [AlsoNotify(nameof(CacheShapeNote))]
    [AlsoNotify(nameof(HasCacheShapeNote))]
    private bool _cacheDiscoveryOutline;

    [GenProp]
    private string? _fallbackProfileName;

    [GenProp]
    [AlsoNotify(nameof(CacheShapeNote))]
    [AlsoNotify(nameof(HasCacheShapeNote))]
    private string? _discoveryProfileName;

    [GenProp]
    private string? _discoveryReasoningEffort;

    [GenProp]
    [AlsoNotify(nameof(CacheShapeNote))]
    [AlsoNotify(nameof(HasCacheShapeNote))]
    private string? _synthesisProfileName;

    [GenProp]
    [AlsoNotify(nameof(CacheShapeNote))]
    [AlsoNotify(nameof(HasCacheShapeNote))]
    private string? _synthesisReasoningEffort;

    /// <summary>The planning call's thinking level; "use selected" plans on the prompt bar's level.</summary>
    [GenProp]
    private string? _planningReasoningEffort;

    /// <summary>Code-generation requests sent at once; 1 sends them one after another.</summary>
    [GenProp]
    [AlsoNotify(nameof(ShowsChatConcurrencyWarning))]
    private int _maxConcurrentRequests = ModelProviderConfig.DefaultMaxConcurrentRequests;

    /// <summary>Seconds without a first streamed chunk before the attempt fails over; 0 is off.</summary>
    [GenProp]
    private int _stallTimeoutSeconds;

    [GenProp]
    private double _phase0LatencyWarningSeconds = ModelProviderConfig.DefaultPhase0LatencyWarningSeconds;

    [GenProp]
    private double _phase0LatencyDangerSeconds = ModelProviderConfig.DefaultPhase0LatencyDangerSeconds;

    [GenProp]
    private double _phase1LatencyWarningSeconds = ModelProviderConfig.DefaultPhase1LatencyWarningSeconds;

    [GenProp]
    private double _phase1LatencyDangerSeconds = ModelProviderConfig.DefaultPhase1LatencyDangerSeconds;

    [GenProp]
    private double _phase2LatencyWarningSeconds = ModelProviderConfig.DefaultPhase2LatencyWarningSeconds;

    [GenProp]
    private double _phase2LatencyDangerSeconds = ModelProviderConfig.DefaultPhase2LatencyDangerSeconds;

    [GenProp]
    private double _generalLatencyWarningSeconds = ModelProviderConfig.DefaultGeneralLatencyWarningSeconds;

    [GenProp]
    private double _generalLatencyDangerSeconds = ModelProviderConfig.DefaultGeneralLatencyDangerSeconds;

    public AgentProfileItemViewModel(ModelProviderConfig config)
    {
        AgentProfileMapper.ApplyConfigToViewModel(config, this);
        if (!_useStrictJsonSchema)
        {
            _sendJsonSchemaInPrompt = true;
        }
        ApiKey = config.ApiKey;
    }

    partial void OnUseStrictJsonSchemaChanged(bool value)
    {
        if (!value)
        {
            SendJsonSchemaInPrompt = true;
        }
    }

    partial void OnSendJsonSchemaInPromptChanged(bool value)
    {
        if (!_useStrictJsonSchema && !value)
        {
            SendJsonSchemaInPrompt = true;
        }
    }

    // Custom was picked in this dialog: the selector keeps showing Custom even while the checkboxes still match a preset.
    // Not saved; reopening the settings reads the preset from the flags again.
    private bool _customChosen;

    /// <summary>
    /// The request preset these settings match, or <see cref="ProfileRequestPresets.CustomName"/>. Setting a preset writes
    /// its flags; setting Custom keeps the flags and opens the advanced options, where each one is a checkbox.
    /// </summary>
    public string RequestPresetName
    {
        get => _customChosen
            ? ProfileRequestPresets.CustomName
            : ProfileRequestPresets.Match(this)?.Name ?? ProfileRequestPresets.CustomName;
        set
        {
            var preset = ProfileRequestPresets.FindPreset(value);
            _customChosen = preset == null;
            if (preset != null)
            {
                ProfileRequestPresets.Apply(this, preset);
            }
            else
            {
                ShowAdvancedRequestOptions = true;
            }
            OnPropertyChanged();
            OnPropertyChanged(nameof(RequestPresetDescription));
        }
    }

    public string RequestPresetDescription => _customChosen
        ? ProfileRequestPresets.CustomDescription
        : ProfileRequestPresets.Match(this)?.Description ?? ProfileRequestPresets.CustomDescription;

    /// <summary>Whether the advanced request options (the checkboxes a preset sets) are unfolded. Not saved.</summary>
    [GenProp]
    private bool _showAdvancedRequestOptions;

    public const string ChatConcurrencyWarning =
        "With kept proxy chats and the run context reused, only the first Phase 2 call to start continues the Phase 1 "
        + "chat; the others run at the same time in fresh chats with the full context. Set 1 to have every Phase 2 call "
        + "continue the chat, one after another.";

    /// <summary>Phase 2 continues the Phase 1 proxy chat, but more than one request at once means only the first call does.</summary>
    public bool ShowsChatConcurrencyWarning => KeepProxyChats && CacheRunContext && MaxConcurrentRequests > 1;

    // One text for both front ends (WPF binds them with x:Static, Godot reads them).
    public const string KeepProxyChatsToolTip =
        "For a local OpenAI-compatible proxy that keeps chats: keeps the Phase 1 and Phase 2 chats so an Ask can continue them. "
        + "Leave off for real APIs, which reject the extra fields.";

    public const string CacheRunContextToolTip =
        "With \"Keep proxy chats\": Phase 1's rebound and Phase 2 continue the Phase 1 proxy chat with only their new "
        + "part; a failed continue falls back to a fresh request. On an API profile: the run context goes in its own "
        + "message that Phase 1 and Phase 2 send unchanged, and Phase 2 keeps the whole outline, so the provider's prompt "
        + "cache covers it (Claude, and OpenAI's own API). Phase 2 can reuse Phase 1's cache only on the same profile with "
        + "the same thinking level; a note below says when the settings prevent it.";

    public const string CacheDiscoveryOutlineToolTip =
        "API profiles only. Phase 0 sends its outline in chunks, each its own message, so the next task's Phase 0 reuses "
        + "the provider's prompt cache up to the first chunk that changed (Claude, and OpenAI's own API). Files changed "
        + "since the last Phase 0 are listed last, so the rest stays cached.";

    /// <summary>Why this profile's settings keep Phase 2 (or Phase 0) from the prompt cache; empty when nothing does.</summary>
    public string CacheShapeNote => string.Join("\n", PromptCacheShape.SettingsNotes(ToConfig()));

    public bool HasCacheShapeNote => CacheShapeNote.Length > 0;

    public ModelProviderConfig ToConfig() => AgentProfileMapper.ToConfig(this);
}
