using System;
using System.Collections.Generic;
using System.Linq;
using WonderBuild.Architecture;
using WonderBuild.Architecture.Level1;
using WonderBuild.Architecture.Runs;
using WonderBuild.Core.Attributes;
using WonderBuild.Core.Configuration;
using WonderBuild.Core.Llm;
using WonderBuild.Presentation.Common;

namespace WonderBuild.Presentation.ViewModels.Components;

/// <summary>
/// The prompt bar's Architecture DAG scope: pinned nodes, Look around (Seeded) vs Only these (Strict Node), the focus Plan here
/// (or Task here) attached for the next Plan or Task run, and the pin suggestions from the prompt (B1). Hard-gated on
/// <c>UserSettings.EnableArchitectureDag</c>. Owned by <see cref="AgentConfigViewModel.ArchScope"/>.
/// </summary>
[GenViewModel]
public sealed partial class ArchScopeChipViewModel : ViewModelBase
{
    private readonly UserSettingsManager _settingsManager;
    private WorkspaceArchitectureRecord? _activeArchitecture;

    /// <summary>The workspace of the map the pins are on; null before a map is known.</summary>
    public string? MapWorkspaceKey => _activeArchitecture?.WorkspaceKey;

    private string? _archSuggestionPrompt;
    private readonly List<string> _pinnedArchNodeIds = new();
    private readonly List<string> _pinnedArchNodeLabels = new();
    private readonly List<string> _pendingFocusIds = new();
    private PromptType _pendingFocusRunType = PromptType.Plan;
    private ArchNodeScopeMode _archNodeScopeMode = ArchNodeScopeMode.Seeded;
    private string? _archScopeDowngradeWarning;

    /// <summary>Raised once after any pin, mode, or enable-flag change completes (avoids multiple reprojections per edit).</summary>
    public event Action? ScopeChanged;

    public ArchScopeChipViewModel(UserSettingsManager settingsManager)
    {
        ArchPinSuggestions = new ArchPinSuggestionsViewModel(Pin);
        _settingsManager = settingsManager ?? throw new ArgumentNullException(nameof(settingsManager));
        _dagEnabledAtLastRefresh = IsArchitectureDagEnabled;
    }

    /// <summary>The master switch as of the last <see cref="RefreshFromSettings"/>.</summary>
    private bool _dagEnabledAtLastRefresh;

    public bool IsArchitectureDagEnabled => _settingsManager.Current.EnableArchitectureDag;

    public IReadOnlyList<string> PinnedArchNodeIds => IsArchitectureDagEnabled ? _pinnedArchNodeIds : Array.Empty<string>();

    public bool HasPinnedArchNodes => IsArchitectureDagEnabled && _pinnedArchNodeIds.Count > 0;

    /// <summary>
    /// The node Plan here (or Task here) focused the next run of <see cref="PendingFocusRunType"/> on (one-shot): that run
    /// consumes it and treats it like a pin; clearing the focus or leaving that mode drops it. Never a pin, never stored.
    /// </summary>
    public IReadOnlyList<string> PendingFocusNodeIds => IsArchitectureDagEnabled ? _pendingFocusIds : Array.Empty<string>();

    public bool HasPendingFocus => IsArchitectureDagEnabled && _pendingFocusIds.Count > 0;

    /// <summary>The run the pending focus waits for: Plan or Task.</summary>
    public PromptType PendingFocusRunType => _pendingFocusRunType;

    /// <summary>The Arch scope chip shows while nodes are pinned or a focus waits for the next Plan or Task run.</summary>
    public bool HasArchScopeChip => HasPinnedArchNodes || HasPendingFocus;

    public ArchNodeScopeMode ArchNodeScopeMode
    {
        get => _archNodeScopeMode;
        set
        {
            if (SetProperty(ref _archNodeScopeMode, value))
            {
                OnPropertyChanged(nameof(IsStrictNodeScope));
                RecomputeOnlyThese();
                NotifyModeChanged();
                ScopeChanged?.Invoke();
            }
        }
    }

    public bool IsStrictNodeScope
    {
        get => _archNodeScopeMode == ArchNodeScopeMode.StrictNode;
        set => ArchNodeScopeMode = value ? ArchNodeScopeMode.StrictNode : ArchNodeScopeMode.Seeded;
    }

    public string? ArchScopeDowngradeWarning
    {
        get => IsArchitectureDagEnabled ? _archScopeDowngradeWarning : null;
        private set
        {
            if (SetProperty(ref _archScopeDowngradeWarning, value))
            {
                OnPropertyChanged(nameof(HasArchScopeDowngradeWarning));
            }
        }
    }

    public bool HasArchScopeDowngradeWarning => !string.IsNullOrWhiteSpace(ArchScopeDowngradeWarning);

    public string PinnedArchScopeChipText
    {
        get
        {
            string target = FocusRunWord;
            if (!HasPinnedArchNodes) return HasPendingFocus ? $"Focus: ▣ {PendingFocusLabel} · for {target}" : string.Empty;

            string primary = _pinnedArchNodeLabels.Count > 0 ? _pinnedArchNodeLabels[0] : _pinnedArchNodeIds[0];
            string extra = _pinnedArchNodeIds.Count > 1 ? $" +{_pinnedArchNodeIds.Count - 1}" : string.Empty;
            string modeTag = ScopeModeLabel;
            string focusTail = HasPendingFocus ? $" · focus ▣ {PendingFocusLabel} for {target}" : string.Empty;
            return $"Scope: ▣ {primary}{extra} ({modeTag}){focusTail}";
        }
    }

    public void SetPinnedArchNodes(
        WorkspaceArchitectureRecord? architecture,
        IReadOnlyList<string>? nodeIds,
        IReadOnlyList<string>? nodeLabels = null,
        ArchNodeScopeMode? mode = null)
    {
        // Another workspace's map: a focus picked on the previous map names that workspace's nodes, so it is dropped
        // (NotifyArchScopeChanged below raises the focus properties).
        if (_activeArchitecture != null && architecture != null &&
            !string.Equals(_activeArchitecture.WorkspaceKey, architecture.WorkspaceKey, StringComparison.OrdinalIgnoreCase))
        {
            _pendingFocusIds.Clear();
        }

        _activeArchitecture = architecture;
        _pinnedArchNodeIds.Clear();
        _pinnedArchNodeLabels.Clear();

        if (IsArchitectureDagEnabled && nodeIds != null)
        {
            foreach (var id in nodeIds.Where(x => !string.IsNullOrWhiteSpace(x)).Distinct(StringComparer.OrdinalIgnoreCase))
            {
                _pinnedArchNodeIds.Add(id);
            }

            if (nodeLabels != null)
            {
                _pinnedArchNodeLabels.AddRange(nodeLabels);
            }
            else if (architecture != null)
            {
                foreach (var id in _pinnedArchNodeIds)
                {
                    // A pinned room is one entry: "CoreHaven ▸ Plan drafting (room)".
                    if (ArchRoomPins.IsRoomPin(id)) { _pinnedArchNodeLabels.Add(ArchRoomPins.Label(architecture, id)); continue; }
                    var sub = architecture.Subsystems.FirstOrDefault(s => string.Equals(s.Id, id, StringComparison.OrdinalIgnoreCase));
                    if (sub != null) { _pinnedArchNodeLabels.Add(sub.Title); continue; }
                    var step = architecture.Subsystems.SelectMany(s => s.Level1Graph?.Steps ?? Array.Empty<ArchStepNode>())
                        .FirstOrDefault(st => string.Equals(st.Id, id, StringComparison.OrdinalIgnoreCase));
                    _pinnedArchNodeLabels.Add(step?.Title ?? id);
                }
            }
        }

        if (mode.HasValue)
        {
            _archNodeScopeMode = mode.Value;
        }

        RebuildPinnedItems();
        RecomputeOnlyThese();
        NotifyArchScopeChanged();
    }

    /// <summary>Clears the pins (the chip's ×); a pending focus stays: it has its own ×.</summary>
    [GenCommand(Name = "ClearPinnedArchNodesCommand")]
    public void ClearPinnedArchNodes()
    {
        _pinnedArchNodeIds.Clear();
        _pinnedArchNodeLabels.Clear();
        RebuildPinnedItems();
        RecomputeOnlyThese();
        NotifyArchScopeChanged();
    }

    /// <summary>Drops the pending focus (its ×); the pins stay.</summary>
    [GenCommand(Name = "ClearPendingFocusCommand")]
    public void ClearPendingFocus()
    {
        if (_pendingFocusIds.Count == 0) return;
        _pendingFocusIds.Clear();
        NotifyPendingFocusChanged();
    }

    /// <summary>
    /// Focuses the next <paramref name="runType"/> run (Plan or Task) on <paramref name="nodeIds"/>, replacing any earlier
    /// focus (several clicks never add up).
    /// </summary>
    public void SetPendingFocus(IReadOnlyList<string>? nodeIds, PromptType runType)
    {
        if (runType is not (PromptType.Plan or PromptType.Task))
        {
            throw new ArgumentOutOfRangeException(nameof(runType), runType, "A focus rides along with a Plan or Task run.");
        }

        _pendingFocusIds.Clear();
        _pendingFocusRunType = runType;
        if (IsArchitectureDagEnabled && nodeIds != null)
        {
            _pendingFocusIds.AddRange(nodeIds
                .Where(id => !string.IsNullOrWhiteSpace(id))
                .Distinct(StringComparer.OrdinalIgnoreCase));
        }
        NotifyPendingFocusChanged();
    }

    /// <summary>
    /// Returns the pending focus and clears it when it waits for a <paramref name="runType"/> run (that run owns it);
    /// otherwise returns none and leaves it pending.
    /// </summary>
    public IReadOnlyList<string> ConsumePendingFocus(PromptType runType)
    {
        if (_pendingFocusIds.Count == 0 || runType != _pendingFocusRunType) return Array.Empty<string>();
        var ids = IsArchitectureDagEnabled ? _pendingFocusIds.ToList() : new List<string>();
        _pendingFocusIds.Clear();
        NotifyPendingFocusChanged();
        return ids;
    }

    /// <summary>Called by the prompt-mode owner: a pending focus belongs to its run's mode; leaving that mode drops it.</summary>
    public void OnPromptTypeChanged(PromptType promptType)
    {
        if (promptType == _pendingFocusRunType || _pendingFocusIds.Count == 0) return;
        _pendingFocusIds.Clear();
        NotifyPendingFocusChanged();
    }

    /// <summary>
    /// The settings were read again: when the master switch flipped, every gated value is raised. Nothing else here
    /// comes from the settings, so any other save changes nothing; raising <see cref="ScopeChanged"/> anyway made the
    /// Architecture tab reproject and rebuild its graph on every Save &amp; Apply.
    /// </summary>
    public void RefreshFromSettings()
    {
        bool enabled = IsArchitectureDagEnabled;
        if (enabled == _dagEnabledAtLastRefresh) return;
        _dagEnabledAtLastRefresh = enabled;
        NotifyArchScopeChanged();
    }

    /// <summary>"Core ▸ Engine" (a step with its project), "Core" (a project), "+1" for each further node.</summary>
    public string PendingFocusLabel
    {
        get
        {
            if (_pendingFocusIds.Count == 0) return string.Empty;
            string first = FocusLabelOf(_activeArchitecture, _pendingFocusIds[0]);
            return _pendingFocusIds.Count > 1 ? $"{first} +{_pendingFocusIds.Count - 1}" : first;
        }
    }

    /// <summary>
    /// The title of a node as Plan here names it: "Core" for a project, "Core ▸ Engine" for a step, "Core ▸ Retry loop
    /// (room)" for a room.
    /// </summary>
    public static string FocusLabelOf(WorkspaceArchitectureRecord? architecture, string nodeId)
    {
        if (architecture == null) return nodeId;
        if (ArchRoomPins.IsRoomPin(nodeId)) return ArchRoomPins.Label(architecture, nodeId);
        foreach (var sub in architecture.Subsystems)
        {
            if (string.Equals(sub.Id, nodeId, StringComparison.OrdinalIgnoreCase)) return sub.Title;
            var step = sub.Level1Graph?.Steps.FirstOrDefault(st => string.Equals(st.Id, nodeId, StringComparison.OrdinalIgnoreCase));
            if (step != null) return $"{sub.Title} ▸ {step.Title}";
        }
        return nodeId;
    }

    private string FocusRunWord => _pendingFocusRunType == PromptType.Task ? "task" : "plan";

    // A pending focus is not a pin: only the chip changes, so the Architecture tab is not told the scope moved.
    private void NotifyPendingFocusChanged()
    {
        // The focus can make Only these impossible (or possible again): the picker shows it, never a silent downgrade.
        RecomputeOnlyThese();
        NotifyModeChanged();
        OnPropertyChanged(nameof(PendingFocusNodeIds));
        OnPropertyChanged(nameof(HasPendingFocus));
        OnPropertyChanged(nameof(PendingFocusRunType));
        OnPropertyChanged(nameof(PendingFocusLabel));
        OnPropertyChanged(nameof(HasArchScopeChip));
        OnPropertyChanged(nameof(PinnedArchScopeChipText));
        OnPropertyChanged(nameof(PendingFocusText));
    }

    // The Scope picker's Look around / Only these switch (ArchScopeChipViewModel.Unified.cs); the generator wants
    // every command of the class in one declaration.
    [GenCommand(Name = "UseLookAroundCommand")]
    public void UseLookAround() => ArchNodeScopeMode = ArchNodeScopeMode.Seeded;

    [GenCommand(nameof(CanUseOnlyThese), Name = "UseOnlyTheseCommand")]
    public void UseOnlyThese()
    {
        if (CanUseOnlyThese) ArchNodeScopeMode = ArchNodeScopeMode.StrictNode;
    }

    [GenCommand(Name = "ToggleArchNodeScopeModeCommand")]
    public void ToggleArchNodeScopeMode()
    {
        ArchNodeScopeMode = ArchNodeScopeMode == ArchNodeScopeMode.Seeded
            ? ArchNodeScopeMode.StrictNode
            : ArchNodeScopeMode.Seeded;
    }

    /// <summary>
    /// What is pinned for the next Task or Plan run, as an <see cref="ArchScopeSelection"/> the pipeline resolves
    /// against its own symbol map. Null when <c>UserSettings.EnableArchitectureDag</c> is false or nothing is pinned.
    /// </summary>
    public ArchScopeSelection? BuildActiveArchSelection(IReadOnlyList<string>? focusNodeIds = null)
    {
        if (!IsArchitectureDagEnabled || _activeArchitecture == null)
        {
            return null;
        }

        var focus = focusNodeIds ?? Array.Empty<string>();
        // Forbidden Level 0 dependencies and invariant notes apply to every run, so they make a selection even with
        // nothing pinned (the pipeline turns that into code-generation rule lines only: every rule, and the invariants
        // of the nodes the changes touch).
        bool hasRules = _activeArchitecture.ForbiddenLevel0Edges is { Count: > 0 };
        if (_pinnedArchNodeIds.Count == 0 && focus.Count == 0 && !hasRules && !ArchRunScopeBuilder.HasAnyInvariant(_activeArchitecture))
        {
            return null;
        }

        // Only these that is not possible now runs as Look around, and the picker shows it so (never a silent downgrade).
        return new ArchScopeSelection(_activeArchitecture, _pinnedArchNodeIds.ToList(), EffectiveScopeMode, focus);
    }

    /// <summary>"Pin X?" chips for nodes the prompt names (B1); see <see cref="UpdateArchPinSuggestions"/>.</summary>
    public ArchPinSuggestionsViewModel ArchPinSuggestions { get; }

    /// <summary>Re-matches the prompt against the map (called by the prompt owner on every prompt edit; 0 tok).</summary>
    public void UpdateArchPinSuggestions(string? prompt)
    {
        _archSuggestionPrompt = prompt;
        RefreshArchPinSuggestions();
    }

    // A pinned room stands for its steps: they are pinned already and not suggested again.
    private void RefreshArchPinSuggestions() =>
        ArchPinSuggestions?.Update(IsArchitectureDagEnabled, _activeArchitecture, ArchRoomPins.Expand(_activeArchitecture, _pinnedArchNodeIds), _archSuggestionPrompt);

    /// <summary>Adds one pin: a suggestion taken, or a pin put back in the terminal's /scope.</summary>
    public void Pin(string nodeId)
    {
        if (!IsArchitectureDagEnabled || _activeArchitecture == null) return;
        SetPinnedArchNodes(_activeArchitecture, _pinnedArchNodeIds.Append(nodeId).ToList(), mode: _archNodeScopeMode);
    }

    private void NotifyArchScopeChanged()
    {
        RefreshArchPinSuggestions();
        OnPropertyChanged(nameof(IsArchitectureDagEnabled));
        OnPropertyChanged(nameof(PinnedArchNodeIds));
        OnPropertyChanged(nameof(HasPinnedArchNodes));
        OnPropertyChanged(nameof(PendingFocusNodeIds));
        OnPropertyChanged(nameof(HasPendingFocus));
        OnPropertyChanged(nameof(PendingFocusRunType));
        OnPropertyChanged(nameof(PendingFocusLabel));
        OnPropertyChanged(nameof(HasArchScopeChip));
        OnPropertyChanged(nameof(ArchNodeScopeMode));
        OnPropertyChanged(nameof(IsStrictNodeScope));
        OnPropertyChanged(nameof(PinnedArchScopeChipText));
        OnPropertyChanged(nameof(ArchScopeDowngradeWarning));
        OnPropertyChanged(nameof(HasArchScopeDowngradeWarning));
        OnPropertyChanged(nameof(PinnedItems));
        OnPropertyChanged(nameof(PinnedSummary));
        OnPropertyChanged(nameof(PendingFocusText));
        NotifyModeChanged();
        ScopeChanged?.Invoke();
    }
}
