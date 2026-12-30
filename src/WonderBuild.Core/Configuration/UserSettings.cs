using System.Collections.Generic;
using System.Text.Json;
using System.Text.Json.Serialization;
using WonderBuild.Core.Audio;
using WonderBuild.Core.Llm;
using WonderBuild.Core.Llm.Schemas;

namespace WonderBuild.Core.Configuration;

[JsonConverter(typeof(JsonStringEnumConverter<MutationSynthesisMode>))]
public enum MutationSynthesisMode
{
    Parallel,
    Batch
}

public enum TaskCircleDecoratorStyle
{
    Plain,
    AstrolabeRings,
    SacredGeometry,
    LissajousCurve
}

[JsonConverter(typeof(JsonStringEnumConverter<CelestialGraphTheme>))]
public enum CelestialGraphTheme
{
    CopernicanHeliocentric,
    CellariusHarmoniaMacrocosmica,
    BrassAstrolabePlanisphere,
    // The persisted identifier for Spinoza's Conatus.
    RenaissanceCodexDrafting,
    TabulaRasa,
    AquinasNaturalLaw
}

public class UserSettings
{
    public const int MinimumGlobalFontSizeOffset = -4;
    public const int MaximumGlobalFontSizeOffset = 4;

    public const int MinimumAudioVolumePercent = 0;
    public const int MaximumAudioVolumePercent = 100;
    public const int DefaultReadingVolumePercent = 100;
    public const int DefaultEffectsVolumePercent = 100;

    public string ActiveProfileName { get; set; } = string.Empty;
    public string LastReasoningLevel { get; set; } = "None";

    /// <summary>
    /// The Model Benchmark leaderboard counts only runs saved after this point (its Reset); null counts every saved run.
    /// The earlier runs stay saved, so clearing it counts them again.
    /// </summary>
    public DateTime? BenchmarkLeaderboardSinceUtc { get; set; }

    public bool IsQuickMode { get; set; } = false;

    // The prompt mode (Task, Ask or Plan) used last; restored at start (docs/plan-feature.md, decision 26).
    public string LastPromptType { get; set; } = "Task";

    // What an Ask is given (AskContextMode: Outline, SelectedTaskContext or OwnHydration); docs/ask-context-modes.md, AC-5.
    public string LastAskContextMode { get; set; } = "Outline";

    // How Plan mode writes task prompts (PlanTaskPromptStyle: Direction or Exact), chosen in the prompt bar in Plan mode.
    public string LastPlanTaskPromptStyle { get; set; } = nameof(PlanTaskPromptStyle.Direction);

    // The prompt typed and not sent, shown again at start; null when there is none (SettingsPromptDraftStore).
    public string? PromptDraft { get; set; }

    // Celestial Graph Theme. The default is a free theme: Copernican Heliocentric and Conatus are key benefits
    // (Presentation's KeyBenefits.FreeGraphTheme names this same default).
    public CelestialGraphTheme GraphTheme { get; set; } = CelestialGraphTheme.CellariusHarmoniaMacrocosmica;

    // With a scope selected, the project file inventory sent to planning and code generation lists only in-scope
    // files, so the model cannot ask for files outside the scope by reading them off the list.
    public bool LimitFileInventoryToScope { get; set; } = true;

    // Master switch for the Architecture DAG tab, chips, and node-scoped orchestration (docs/reference.md, Architecture),
    // for every workspace (Settings > General). On by default; off means zero LiteDB reads/writes and zero extra IPC calls.
    public bool EnableArchitectureDag { get; set; } = true;

    // A Level 1 map with at least this many steps in two or more flows gets flow colours, opens on the Flows overview,
    // and in All flows hides the links between flows and the condition labels until a step is selected
    // (Settings > General). 0 turns this off.
    public int ArchitectureDeclutterMinSteps { get; set; } = 12;

    // The outline budget, in tokens, of one Map flow, Map the rest / Map called files or Update call (Settings > General).
    public int ArchitectureMapTokenBudget { get; set; } = 20000;

    // The outline budget, in tokens, of one room call (Expand into a room, Remap this room) (Settings > General).
    public int ArchitectureRoomTokenBudget { get; set; } = 8000;

    // Master switch for Craft Mode: flags algorithmic slices with [Craft] in Plan mode and offers the Craftsman's Stub
    // option in Task mode and on planned tasks. Off by default: zero prompt changes and zero UI clutter.
    public bool EnableCraftMode { get; set; } = false;

    // A plan task starts as soon as the tasks it needs have generated their changes, and gets those changes in its
    // prompt (docs/plan-feature.md, decision 41); off, it waits until they are applied. Read at each start.
    public bool StartPlanTasksBeforeApply { get; set; } = true;

    // Typography settings. Graph descriptions use DefaultGraphDescriptionFontSize plus the global offset; a saved
    // GraphDescriptionFontSize key from an older version lands in LegacyFields and is ignored.
    public const int DefaultGraphDescriptionFontSize = 14;
    public string GraphDescriptionFontFamily { get; set; } = "Segoe UI";
    public int GlobalFontSizeOffset { get; set; }

    public int GetGlobalFontSizeOffset() => Math.Clamp(GlobalFontSizeOffset, MinimumGlobalFontSizeOffset, MaximumGlobalFontSizeOffset);

    /// <summary>Off until the user picks a voice: the online ones send the text away, and the Windows ones are not in every app.</summary>
    public NarratorType SelectedNarrator { get; set; } = NarratorType.Disabled;
    public string EdgeNarratorVoice { get; set; } = "en-US-ChristopherNeural";
    public string PhononVoice { get; set; } = WonderBuild.Core.Audio.Phonon.PhononFiles.DefaultVoice;

    /// <summary>
    /// The OpenAI-compatible speech service of the LlmAudioApi narrator. Its key is never here: it is in the system's key
    /// store (<see cref="UserSettingsManager.SetSpeechApiKey"/>).
    /// </summary>
    public string SpeechApiBaseUrl { get; set; } = DefaultSpeechApiBaseUrl;
    public string SpeechApiModel { get; set; } = DefaultSpeechApiModel;
    public string SpeechApiVoice { get; set; } = DefaultSpeechApiVoice;

    // OpenRouter's own names for the model and one of its voices (openrouter.ai/api/v1/audio/speech/models, 2026-12-29).
    public const string DefaultSpeechApiBaseUrl = "https://openrouter.ai/api/v1";
    public const string DefaultSpeechApiModel = "mistralai/voxtral-mini-tts-3-1";
    public const string DefaultSpeechApiVoice = "en_paul_neutral";

    public int ReadingVolumePercent { get; set; } = DefaultReadingVolumePercent;
    public int EffectsVolumePercent { get; set; } = DefaultEffectsVolumePercent;

    public int GetReadingVolumePercent() => Math.Clamp(ReadingVolumePercent, MinimumAudioVolumePercent, MaximumAudioVolumePercent);

    public int GetEffectsVolumePercent() => Math.Clamp(EffectsVolumePercent, MinimumAudioVolumePercent, MaximumAudioVolumePercent);

    public double SpinnerIntensity { get; set; } = 1.0;
    public TaskCircleDecoratorStyle TaskCircleDecorator { get; set; } = TaskCircleDecoratorStyle.AstrolabeRings;
    public bool EnableTelemetryCorona { get; set; } = true;
    public bool DisableVisualEffects { get; set; } = false;

    /// <summary>
    /// The graph's edges stay still: no moving dots or electricity along them (the canvas menu's "Edge effects"). The
    /// other effects follow <see cref="DisableVisualEffects"/>.
    /// </summary>
    public bool DisableEdgeEffects { get; set; } = false;

    /// <summary>
    /// No Cathode Ray Sunshine when a task's last change is applied or the plan is done (the canvas menu's "Cathode Ray
    /// Sunshine"). The other effects follow <see cref="DisableVisualEffects"/>.
    /// </summary>
    public bool DisableCathodeRaySunshine { get; set; } = false;

    /// <summary>
    /// Linux (Wayland): when the desktop does not let the app bring the editor forward, the app minimizes itself so the
    /// editor below it gets the focus. Off: the app stays where it is and the user switches to the editor.
    /// </summary>
    public bool MinimizeToShowEditor { get; set; } = true;

    /// <summary>
    /// After a change is applied (or rejected), the task's next change is armed at once: copied and selected in the
    /// editor, which stays behind the app (the Arm Chain, 2026-12-07). Off (the default since 2026-12-19): the next change
    /// is only shown; Space (Arm next) arms it, so the editor's selection and the clipboard change only when you ask.
    /// </summary>
    public bool ArmNextChangeAtOnce { get; set; } = false;

    /// <summary>The architecture map's legend is folded to its "Legend" button (kept as the user last left it).</summary>
    public bool IsArchLegendCollapsed { get; set; } = false;
    public bool IsTimelineCollapsed { get; set; } = false;

    // Codex & Workspace View Settings
    public double CodexZoomScale { get; set; } = 1.0;

    // Font zoom of the full-window inspect dialogs (Ctrl + wheel, Ctrl + / -, Ctrl + 0), kept per dialog.
    public double PlanTaskEditorZoomScale { get; set; } = 1.0;
    public double FocusSpotlightZoomScale { get; set; } = 1.0;
    /// <summary>Legacy: the selected workspace tab by position in the old order; read only when <see cref="SelectedWorkspaceTab"/> is unset.</summary>
    public int SelectedWorkspaceTabIndex { get; set; } = 0;

    /// <summary>The selected workspace tab by name (e.g. "Graph", "Architecture"), so reordering tabs never changes a saved choice.</summary>
    public string? SelectedWorkspaceTab { get; set; }

    // Challenge Sparring Default Collapse Threshold (e.g. Major = Minor & Major collapsed by default)
    public ChallengeSeverity DefaultCollapseSeverityThreshold { get; set; } = ChallengeSeverity.Major;

    // Staging graph change card auto-expand threshold (expands changes at or above this priority rank)
    public MutationExpandThreshold DefaultMutationExpandThreshold { get; set; } = MutationExpandThreshold.Presentation;

    // Phase 2 Mutation Code Generation Strategy
    public MutationSynthesisMode MutationSynthesisMode { get; set; } = MutationSynthesisMode.Batch;

    // Hidden kill switch, no UI: true sends OpenAI API profiles through chat completions instead of the Responses API
    // (Llm.OpenAiRouting). Read when the file is loaded.
    public bool UseOpenAiChatCompletions { get; set; } = false;

    // Direct Apply off for Complex tasks, and for Moderate tasks after 5 were applied in the last 30 minutes
    public bool LimitDirectApply { get; set; } = true;

    // Arm & Locate refuses code edited since its change was generated; off, it selects the code and warns
    public bool RefuseToArmEditedCode { get; set; } = false;

    // Short cue sounds, e.g. a distinct one when Arm & Locate selects code to delete
    public bool UseSounds { get; set; } = true;

    // The instrument every cue sound is played with
    public CueSoundTheme SoundTheme { get; set; } = CueSoundTheme.MusicaUniversalis;

    // Flash the taskbar button when a Task's Phase 2 (coding) finishes while the Brain is not focused
    public bool FlashOnTaskSynthesized { get; set; } = true;

    // Show a desktop notification with the task name when a Task's Phase 2 (coding) finishes while the Brain is not focused
    public bool NotifyOnTaskSynthesized { get; set; } = true;

    // The errors pill below the prompt also copies warnings (its "Warns" checkbox)
    public bool IncludeWarningsInProblemsPill { get; set; } = false;

    // --- Sessions & History Settings ---
    public string? HistoryDatabasePath { get; set; } = null;
    public int HistoryMaxSessions { get; set; } = 50;
    public int HistoryRetentionDays { get; set; } = 90;

    public List<ModelProviderConfig> AgentProfiles { get; set; } = new();

    /// <summary>Which phases get the attachments: the prompt's attachment tray keeps its last choice here.</summary>
    public AttachmentPhases DefaultAttachmentPhases { get; set; } = AttachmentPhases.Default;

    /// <summary>
    /// Keys of a settings file written before they moved onto each profile (ParallelSynthesisBatches and the latency
    /// thresholds), plus any other key this version no longer has. Read once by <see cref="MigrateLegacyProfileSettings"/>
    /// and never written back.
    /// </summary>
    [JsonExtensionData]
    public Dictionary<string, JsonElement>? LegacyFields { get; set; }

    // INVARIANT: these names are the persisted keys of older settings files; do not rename.
    private static readonly string[] LegacyLatencyKeys =
    {
        nameof(ModelProviderConfig.Phase0LatencyWarningSeconds), nameof(ModelProviderConfig.Phase0LatencyDangerSeconds),
        nameof(ModelProviderConfig.Phase1LatencyWarningSeconds), nameof(ModelProviderConfig.Phase1LatencyDangerSeconds),
        nameof(ModelProviderConfig.Phase2LatencyWarningSeconds), nameof(ModelProviderConfig.Phase2LatencyDangerSeconds),
        nameof(ModelProviderConfig.GeneralLatencyWarningSeconds), nameof(ModelProviderConfig.GeneralLatencyDangerSeconds)
    };

    private const string LegacyParallelSynthesisBatchesKey = "ParallelSynthesisBatches";

    /// <summary>
    /// Copies the global settings an older file kept (parallel batches, latency thresholds) onto every profile, then
    /// drops the unknown keys so the next save writes only current ones. Legacy keys exist only in a file saved before
    /// the profiles had these fields, so overwriting the profiles' defaults loses nothing. Returns whether anything moved.
    /// </summary>
    public bool MigrateLegacyProfileSettings()
    {
        var legacy = LegacyFields;
        LegacyFields = null;
        if (legacy == null || legacy.Count == 0) return false;

        bool moved = false;
        for (int i = 0; i < AgentProfiles.Count; i++)
        {
            var profile = AgentProfiles[i];
            if (legacy.TryGetValue(LegacyParallelSynthesisBatchesKey, out var parallel) && parallel.ValueKind == JsonValueKind.False)
            {
                profile = profile with { MaxConcurrentRequests = 1 };
            }

            profile = ApplyLegacyLatency(profile, legacy);
            moved |= !Equals(profile, AgentProfiles[i]);
            AgentProfiles[i] = profile;
        }
        return moved;
    }

    /// <summary>
    /// Sets the default on profiles saved with 0 concurrent requests. No one chose 0 (the setting's least is 1): until
    /// the settings file read profiles through reflection, a file without the key read as 0 and was saved back so, and
    /// code generation ran one request at a time.
    /// Returns whether any profile changed.
    /// </summary>
    public bool RepairProfileConcurrency()
    {
        bool repaired = false;
        for (int i = 0; i < AgentProfiles.Count; i++)
        {
            if (AgentProfiles[i].MaxConcurrentRequests >= 1) continue;
            AgentProfiles[i] = AgentProfiles[i] with { MaxConcurrentRequests = ModelProviderConfig.DefaultMaxConcurrentRequests };
            repaired = true;
        }
        return repaired;
    }

    private static ModelProviderConfig ApplyLegacyLatency(ModelProviderConfig profile, IReadOnlyDictionary<string, JsonElement> legacy)
    {
        double? Read(string key) =>
            legacy.TryGetValue(key, out var value) && value.ValueKind == JsonValueKind.Number && value.GetDouble() > 0
                ? value.GetDouble()
                : null;

        return profile with
        {
            Phase0LatencyWarningSeconds = Read(LegacyLatencyKeys[0]) ?? profile.Phase0LatencyWarningSeconds,
            Phase0LatencyDangerSeconds = Read(LegacyLatencyKeys[1]) ?? profile.Phase0LatencyDangerSeconds,
            Phase1LatencyWarningSeconds = Read(LegacyLatencyKeys[2]) ?? profile.Phase1LatencyWarningSeconds,
            Phase1LatencyDangerSeconds = Read(LegacyLatencyKeys[3]) ?? profile.Phase1LatencyDangerSeconds,
            Phase2LatencyWarningSeconds = Read(LegacyLatencyKeys[4]) ?? profile.Phase2LatencyWarningSeconds,
            Phase2LatencyDangerSeconds = Read(LegacyLatencyKeys[5]) ?? profile.Phase2LatencyDangerSeconds,
            GeneralLatencyWarningSeconds = Read(LegacyLatencyKeys[6]) ?? profile.GeneralLatencyWarningSeconds,
            GeneralLatencyDangerSeconds = Read(LegacyLatencyKeys[7]) ?? profile.GeneralLatencyDangerSeconds
        };
    }
}
