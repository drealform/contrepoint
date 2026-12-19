using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Threading.Tasks;
using WonderBuild.Architecture;
using WonderBuild.Architecture.Runs;
using WonderBuild.Core.Attributes;
using WonderBuild.Core.Configuration;
using WonderBuild.Core.History;
using WonderBuild.Core.Ipc;
using WonderBuild.Core.Llm;
using WonderBuild.Core.Orchestration.PromptCache.Sources;
using WonderBuild.Presentation.Abstractions;
using WonderBuild.Presentation.Common;
using WonderBuild.Presentation.Services;

namespace WonderBuild.Presentation.ViewModels.Components;

public sealed class ScopeSelectionItemViewModel : ViewModelBase
{
    private readonly Action? _onChanged;
    private bool _isSelected;

    public string Name { get; }
    public IReadOnlyList<string> FolderPatterns { get; }

    public bool IsSelected
    {
        get => _isSelected;
        set
        {
            if (SetProperty(ref _isSelected, value))
            {
                _onChanged?.Invoke();
            }
        }
    }

    public ScopeSelectionItemViewModel(string name, IReadOnlyList<string> folderPatterns, bool isSelected, Action? onChanged = null)
    {
        Name = name;
        FolderPatterns = folderPatterns;
        _isSelected = isSelected;
        _onChanged = onChanged;
    }
}

/// <summary>One item of the prompt bar's "Tasks:" dropdown in Plan mode: how the plan writes each task's prompt.</summary>
public sealed class PlanTaskPromptStyleOption
{
    public PlanTaskPromptStyle Style { get; }
    public string Title { get; }
    public string Description { get; }

    public PlanTaskPromptStyleOption(PlanTaskPromptStyle style, string title, string description)
    {
        Style = style;
        Title = title;
        Description = description;
    }
}

/// <summary>One item of the Ask context dropdown: shown disabled, with the reason as its tooltip, while it cannot run.</summary>
public sealed class AskContextModeOption : ViewModelBase
{
    public AskContextMode Mode { get; }
    public string Title { get; }
    public string Description { get; }

    /// <summary>Why the mode cannot run now; null when it can.</summary>
    public string? UnavailableReason { get; private set; }

    public bool IsAvailable => UnavailableReason == null;
    public string ToolTip => UnavailableReason ?? Description;

    public AskContextModeOption(AskContextMode mode, string title, string description)
    {
        Mode = mode;
        Title = title;
        Description = description;
    }

    internal void SetUnavailableReason(string? reason)
    {
        if (string.Equals(UnavailableReason, reason, StringComparison.Ordinal)) return;
        UnavailableReason = reason;
        OnPropertyChanged(nameof(UnavailableReason));
        OnPropertyChanged(nameof(IsAvailable));
        OnPropertyChanged(nameof(ToolTip));
    }
}

[GenViewModel]
public sealed partial class AgentConfigViewModel : ViewModelBase, IModelChoice, IDisposable
{
    private readonly IWorkspaceExclusionRepository? _exclusionRepo;
    private readonly IPeripheralSyncCoordinator? _peripheralSync;
    private readonly UserSettingsManager _settingsManager;
    // INVARIANT: the profile and reasoning level live in the service (services read them there); this view model only
    // shows and edits them, so its properties read through and it raises their changes from the service's.
    private readonly AgentProfileService _profiles;
    private bool _suppressScopeSave;

    /// <summary>A profile switch was saved and is in use, or the settings were read again.</summary>
    public event Action? ActiveProfileChanged;

    /// <summary>The profile and reasoning level new prompts run with.</summary>
    public AgentProfileService Profiles => _profiles;

    public ObservableCollection<string> AvailableProfiles { get; } = new();
    public ObservableCollection<PromptType> AvailablePromptTypes { get; } = new()
    {
        PromptType.Plan,
        PromptType.Task,
        PromptType.Bug,
        PromptType.Ask
    };
    /// <summary>The levels the chosen profile's model takes, lowest first (follows the profile and its settings).</summary>
    public ObservableCollection<string> AvailableReasoningLevels { get; } = new(AgentProfileService.ReasoningLevels);

    /// <summary>The effort slider's last position: one less than the levels the chosen profile has.</summary>
    public int ReasoningSliderMaximum => Math.Max(0, AvailableReasoningLevels.Count - 1);
    public ObservableCollection<ScopeSelectionItemViewModel> AvailableScopes { get; } = new();

    /// <summary>Scope rows the Scope dropdown shows before its list scrolls (WPF and Godot).</summary>
    public const int VisibleScopeRows = 10;

    private string _selectedScopesDisplay = "Scope: ALL";
    public string SelectedScopesDisplay
    {
        get => _selectedScopesDisplay;
        private set => SetProperty(ref _selectedScopesDisplay, value);
    }

    /// <summary>The Architecture DAG prompt scope: pinned nodes and pin suggestions (gated on the master switch).</summary>
    public ArchScopeChipViewModel ArchScope { get; }

    /// <summary>The profile chosen; setting a name saves it and switches the LLM factory to it in the background.</summary>
    public string? SelectedProfileName
    {
        get => _profiles.ActiveProfileName;
        set => _profiles.SelectProfile(value);
    }

    [GenProp]
    private PromptType _selectedPromptType = PromptType.Task;

    public bool IsTaskSelected
    {
        get => SelectedPromptType == PromptType.Task;
        set
        {
            if (value && SelectedPromptType != PromptType.Task)
            {
                SelectedPromptType = PromptType.Task;
            }
        }
    }

    public bool IsBugSelected
    {
        get => SelectedPromptType == PromptType.Bug;
        set
        {
            if (value && SelectedPromptType != PromptType.Bug)
            {
                SelectedPromptType = PromptType.Bug;
            }
        }
    }

    public bool IsAskSelected
    {
        get => SelectedPromptType == PromptType.Ask;
        set
        {
            if (value && SelectedPromptType != PromptType.Ask)
            {
                SelectedPromptType = PromptType.Ask;
            }
        }
    }

    public bool IsPlanSelected
    {
        get => SelectedPromptType == PromptType.Plan;
        set
        {
            if (value && SelectedPromptType != PromptType.Plan)
            {
                SelectedPromptType = PromptType.Plan;
            }
        }
    }

    partial void OnSelectedPromptTypeChanged(PromptType value)
    {
        if (value is not (PromptType.Task or PromptType.Bug or PromptType.Ask or PromptType.Plan))
        {
            SelectedPromptType = PromptType.Task;
            return;
        }

        OnPropertyChanged(nameof(IsTaskSelected));
        OnPropertyChanged(nameof(IsBugSelected));
        OnPropertyChanged(nameof(IsAskSelected));
        OnPropertyChanged(nameof(IsPlanSelected));
        OnPropertyChanged(nameof(ShowCraftStubToggle));
        ArchScope.OnPromptTypeChanged(value);
        NotifyUnifiedScope();
        if (!_isRestoringPromptType) _ = SaveLastPromptTypeAsync(value);
    }

    private bool _isRestoringPromptType;

    /// <summary>The toggle's modes; anything else saved (or nothing) restores as Task.</summary>
    internal static PromptType RestoreLastPromptType(string? saved) =>
        Enum.TryParse<PromptType>(saved, ignoreCase: true, out var type)
            && type is (PromptType.Plan or PromptType.Task or PromptType.Bug or PromptType.Ask)
            ? type
            : PromptType.Task;

    private async Task SaveLastPromptTypeAsync(PromptType type)
    {
        try
        {
            // Only this view model reads the mode: no settings broadcast (which reloads the task tabs, among others).
            await _settingsManager.UpdateIfChangedAsync(settings =>
            {
                if (settings.LastPromptType == type.ToString()) return false;
                settings.LastPromptType = type.ToString();
                return true;
            }, notify: false);
        }
        catch (Exception ex)
        {
            Serilog.Log.Warning(ex, "Failed to save prompt mode '{PromptType}'", type);
        }
    }

    /// <summary>What an Ask is given (docs/ask-context-modes.md); saved like the prompt mode (AC-5).</summary>
    [GenProp]
    [AlsoNotify(nameof(AskContextModeUnavailableReason))]
    [AlsoNotify(nameof(IsAskContextModeUnavailable))]
    [AlsoNotify(nameof(AskContextChipToolTip))]
    private AskContextMode _selectedAskContextMode = AskContextMode.Outline;

    partial void OnSelectedAskContextModeChanged(AskContextMode value)
    {
        if (!Enum.IsDefined(value))
        {
            SelectedAskContextMode = AskContextMode.Outline;
            return;
        }

        if (_isApplyingAvailableAskContextMode) return;
        _preferredAskContextMode = value;
        if (!_isRestoringAskContextMode) _ = SaveLastAskContextModeAsync(value);
        ApplyAvailableAskContextMode();
    }

    private bool _isRestoringAskContextMode;
    private bool _isApplyingAvailableAskContextMode;

    /// <summary>The mode the user chose (or that was restored); saved, and selected again whenever it can run.</summary>
    private AskContextMode _preferredAskContextMode = AskContextMode.Outline;

    /// <summary>
    /// AC-7: the chosen mode is selected while it can run; otherwise the first mode that can (the outline always can),
    /// shown in the dropdown before sending, and the chosen one returns when it can run again. The fallback is not saved.
    /// </summary>
    private void ApplyAvailableAskContextMode()
    {
        AskContextMode target = AskContextModeOptions.First(o => o.Mode == _preferredAskContextMode).IsAvailable
            ? _preferredAskContextMode
            : AskContextModeOptions.First(o => o.IsAvailable).Mode;
        if (target == SelectedAskContextMode) return;

        _isApplyingAvailableAskContextMode = true;
        try
        {
            SelectedAskContextMode = target;
        }
        finally
        {
            _isApplyingAvailableAskContextMode = false;
        }
    }

    /// <summary>The dropdown's modes, in its order.</summary>
    public IReadOnlyList<AskContextModeOption> AskContextModeOptions { get; } = new[]
    {
        new AskContextModeOption(AskContextMode.Outline, "AST", "The workspace outline and the active file. Cheapest."),
        new AskContextModeOption(AskContextMode.SelectedTaskContext, "Task files",
            "The files the selected task read, read again from disk, with their outline."),
        new AskContextModeOption(AskContextMode.OwnHydration, "Find files",
            "Finds the files for this question first (one extra model call), then answers."),
        new AskContextModeOption(AskContextMode.ContinueChat, "Chat",
            "Continues the selected task's proxy chat with just the question. Cheapest; needs a profile that keeps proxy chats.")
    };

    /// <summary>The "Tasks:" dropdown's styles (Plan mode), in its order.</summary>
    public IReadOnlyList<PlanTaskPromptStyleOption> PlanTaskPromptStyleOptions { get; } = new[]
    {
        new PlanTaskPromptStyleOption(PlanTaskPromptStyle.Direction, "Direction",
            "Each task's prompt gives its goal and the design choices that matter; the task finds and reads its files itself. Types, members and files are named only where another task relies on them."),
        new PlanTaskPromptStyleOption(PlanTaskPromptStyle.Exact, "Exact",
            "Each task's prompt names the types, members and files it relies on, including those an earlier task adds.")
    };

    /// <summary>How Plan mode writes each task's prompt; saved like the prompt mode. A plan keeps its own (a re-plan uses it).</summary>
    [GenProp]
    [AlsoNotify(nameof(PlanTaskPromptStyleToolTip))]
    private PlanTaskPromptStyle _selectedPlanTaskPromptStyle = PlanTaskPromptStyle.Direction;

    private bool _isRestoringPlanTaskPromptStyle;

    partial void OnSelectedPlanTaskPromptStyleChanged(PlanTaskPromptStyle value)
    {
        if (!Enum.IsDefined(value))
        {
            SelectedPlanTaskPromptStyle = PlanTaskPromptStyle.Direction;
            return;
        }

        if (!_isRestoringPlanTaskPromptStyle) _ = SaveLastPlanTaskPromptStyleAsync(value);
    }

    public string PlanTaskPromptStyleToolTip =>
        $"How this plan writes each task's prompt (Tasks: {PlanTaskPromptStyleOptions.First(o => o.Style == SelectedPlanTaskPromptStyle).Title}). " +
        $"{PlanTaskPromptStyleOptions.First(o => o.Style == SelectedPlanTaskPromptStyle).Description} " +
        "The plan keeps this choice: a re-plan writes its tasks the same way.";

    private async Task SaveLastPlanTaskPromptStyleAsync(PlanTaskPromptStyle style)
    {
        try
        {
            // Only this view model reads the style: no settings broadcast.
            await _settingsManager.UpdateIfChangedAsync(settings =>
            {
                if (settings.LastPlanTaskPromptStyle == style.ToString()) return false;
                settings.LastPlanTaskPromptStyle = style.ToString();
                return true;
            }, notify: false);
        }
        catch (Exception ex)
        {
            Serilog.Log.Warning(ex, "Failed to save the plan's task prompt style '{Style}'", style);
        }
    }

    /// <summary>Why the selected task's context cannot be sent now; null when it can (AC-7).</summary>
    public string? SelectedTaskContextUnavailableReason { get; private set; }

    /// <summary>Why own hydration cannot run now; null when it can (AC-7).</summary>
    public string? OwnHydrationUnavailableReason { get; private set; }

    /// <summary>Why the selected task's chat cannot be continued now; null when it can (AC-7).</summary>
    public string? ContinueChatUnavailableReason { get; private set; }

    /// <summary>Why the selected mode cannot run now; null when it can (only until the switch to a mode that can, AC-7).</summary>
    public string? AskContextModeUnavailableReason => SelectedAskContextMode switch
    {
        AskContextMode.SelectedTaskContext => SelectedTaskContextUnavailableReason,
        AskContextMode.OwnHydration => OwnHydrationUnavailableReason,
        AskContextMode.ContinueChat => ContinueChatUnavailableReason,
        _ => null
    };

    public bool IsAskContextModeUnavailable => AskContextModeUnavailableReason != null;

    public string AskContextChipToolTip =>
        AskContextModeUnavailableReason ?? AskContextModeOptions.First(o => o.Mode == SelectedAskContextMode).Description;

    /// <summary>Set by the prompt pipeline whenever the selected task, its files or the editor connection change.</summary>
    public void SetSelectedTaskContextUnavailableReason(string? reason)
    {
        if (string.Equals(SelectedTaskContextUnavailableReason, reason, StringComparison.Ordinal)) return;
        SelectedTaskContextUnavailableReason = reason;
        OnPropertyChanged(nameof(SelectedTaskContextUnavailableReason));
        OnModeAvailabilityChanged(AskContextMode.SelectedTaskContext, reason);
    }

    /// <summary>Set by the prompt pipeline whenever the editor connection changes.</summary>
    public void SetOwnHydrationUnavailableReason(string? reason)
    {
        if (string.Equals(OwnHydrationUnavailableReason, reason, StringComparison.Ordinal)) return;
        OwnHydrationUnavailableReason = reason;
        OnPropertyChanged(nameof(OwnHydrationUnavailableReason));
        OnModeAvailabilityChanged(AskContextMode.OwnHydration, reason);
    }

    /// <summary>Set by the prompt pipeline whenever the selected task, its kept chats or the active profile change.</summary>
    public void SetContinueChatUnavailableReason(string? reason)
    {
        if (string.Equals(ContinueChatUnavailableReason, reason, StringComparison.Ordinal)) return;
        ContinueChatUnavailableReason = reason;
        OnPropertyChanged(nameof(ContinueChatUnavailableReason));
        OnModeAvailabilityChanged(AskContextMode.ContinueChat, reason);
    }

    private void OnModeAvailabilityChanged(AskContextMode mode, string? reason)
    {
        AskContextModeOptions.First(o => o.Mode == mode).SetUnavailableReason(reason);
        ApplyAvailableAskContextMode();
        OnPropertyChanged(nameof(AskContextModeUnavailableReason));
        OnPropertyChanged(nameof(IsAskContextModeUnavailable));
        OnPropertyChanged(nameof(AskContextChipToolTip));
    }

    /// <summary>The dropdown's modes; anything else saved (or nothing) restores as the outline.</summary>
    internal static AskContextMode RestoreLastAskContextMode(string? saved) =>
        Enum.TryParse<AskContextMode>(saved, ignoreCase: true, out var mode) && Enum.IsDefined(mode) && !int.TryParse(saved, out _)
            ? mode
            : AskContextMode.Outline;

    private async Task SaveLastAskContextModeAsync(AskContextMode mode)
    {
        try
        {
            // Only this view model reads the mode: no settings broadcast.
            await _settingsManager.UpdateIfChangedAsync(settings =>
            {
                if (settings.LastAskContextMode == mode.ToString()) return false;
                settings.LastAskContextMode = mode.ToString();
                return true;
            }, notify: false);
        }
        catch (Exception ex)
        {
            Serilog.Log.Warning(ex, "Failed to save Ask context mode '{AskContextMode}'", mode);
        }
    }

    /// <summary>The next mode for the 1-click shortcut (Ctrl+M), in the toggle's order: Plan, Task, Bug, Ask, then Plan again.</summary>
    public static PromptType NextPromptType(PromptType current) => current switch
    {
        PromptType.Task => PromptType.Bug,
        PromptType.Bug => PromptType.Ask,
        PromptType.Ask => PromptType.Plan,
        _ => PromptType.Task
    };

    public void CyclePromptType() => SelectedPromptType = NextPromptType(SelectedPromptType);

    [GenCommand(Name = "SelectTaskModeCommand")]
    public void SelectTaskMode()
    {
        SelectedPromptType = PromptType.Task;
    }

    [GenCommand(Name = "SelectBugModeCommand")]
    public void SelectBugMode()
    {
        SelectedPromptType = PromptType.Bug;
    }

    [GenCommand(Name = "SelectAskModeCommand")]
    public void SelectAskMode()
    {
        SelectedPromptType = PromptType.Ask;
    }

    [GenCommand(Name = "SelectPlanModeCommand")]
    public void SelectPlanMode()
    {
        SelectedPromptType = PromptType.Plan;
    }

    /// <summary>The reasoning level chosen; a change is saved in the background.</summary>
    public string SelectedReasoningLevel
    {
        get => _profiles.SelectedReasoningLevel;
        set => _profiles.SelectReasoningLevel(value);
    }

    public int ReasoningSliderIndex
    {
        get
        {
            int idx = AvailableReasoningLevels.IndexOf(SelectedReasoningLevel);
            return idx >= 0 ? idx : 0;
        }
        set
        {
            int clamped = Math.Clamp(value, 0, Math.Max(0, AvailableReasoningLevels.Count - 1));
            if (clamped < AvailableReasoningLevels.Count)
            {
                SelectedReasoningLevel = AvailableReasoningLevels[clamped];
            }
        }
    }

    System.Windows.Input.ICommand IModelChoice.CycleReasoningLevelCommand => CycleReasoningLevelCommand;

    [GenCommand(Name = "CycleReasoningLevelCommand")]
    public void CycleReasoningLevel()
    {
        if (AvailableReasoningLevels.Count == 0) return;
        ReasoningSliderIndex = (ReasoningSliderIndex + 1) % AvailableReasoningLevels.Count;
    }

    [GenProp]
    private bool _isQuickMode;

    partial void OnIsQuickModeChanged(bool value)
    {
        _ = SaveQuickModeAsync(value);
    }

    /// <summary>Master Craft Mode switch mirrored from General settings.</summary>
    [GenProp(isPrivateSet: true)]
    [AlsoNotify(nameof(ShowCraftStubToggle))]
    private bool _isCraftModeEnabled;

    /// <summary>One-shot Craftsman's Stub checkbox for standalone Task mode; off by default and reset after a completed run.</summary>
    [GenProp]
    private bool _isCraftStubEnabled;

    /// <summary>Shown in the prompt bar only in Task mode while Craft Mode is enabled.</summary>
    public bool ShowCraftStubToggle => IsCraftModeEnabled && IsTaskSelected;

    /// <param name="profiles">The app's profile service, the one <see cref="IAgentProfileProvider"/> consumers read.</param>
    public AgentConfigViewModel(
        AgentProfileService profiles,
        UserSettingsManager settingsManager,
        IWorkspaceExclusionRepository? exclusionRepo = null,
        IPeripheralSyncCoordinator? peripheralSync = null)
    {
        ArgumentNullException.ThrowIfNull(profiles);
        _exclusionRepo = exclusionRepo;
        _peripheralSync = peripheralSync;
        _settingsManager = settingsManager ?? throw new ArgumentNullException(nameof(settingsManager));
        _isCraftModeEnabled = _settingsManager.Current.EnableCraftMode;
        ArchScope = new ArchScopeChipViewModel(_settingsManager);
        ArchScope.PropertyChanged += OnArchScopeChanged;
        _profiles = profiles;
        _profiles.SelectionChanged += OnProfileSelectionChanged;
        _profiles.ActiveProfileChanged += OnActiveProfileSwitched;
        ReasoningLevelCollection.Sync(AvailableReasoningLevels, _profiles.AvailableReasoningLevels);

        if (_peripheralSync != null)
        {
            _peripheralSync.PropertyChanged += OnPeripheralPropertyChanged;
        }
    }

    public void Dispose()
    {
        _profiles.SelectionChanged -= OnProfileSelectionChanged;
        _profiles.ActiveProfileChanged -= OnActiveProfileSwitched;
        ArchScope.PropertyChanged -= OnArchScopeChanged;
        if (_outlineEstimator != null) _outlineEstimator.Changed -= OnOutlineEstimatorChanged;
        if (_peripheralSync != null)
        {
            _peripheralSync.PropertyChanged -= OnPeripheralPropertyChanged;
        }
    }

    private void OnProfileSelectionChanged()
    {
        ReasoningLevelCollection.Sync(AvailableReasoningLevels, _profiles.AvailableReasoningLevels);
        OnPropertyChanged(nameof(SelectedProfileName));
        // The slider's range before its position, so the position always fits the range it is set in.
        OnPropertyChanged(nameof(ReasoningSliderMaximum));
        OnPropertyChanged(nameof(SelectedReasoningLevel));
        OnPropertyChanged(nameof(ReasoningSliderIndex));
    }

    private void OnActiveProfileSwitched() => ActiveProfileChanged?.Invoke();

    private void OnPeripheralPropertyChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (string.Equals(e.PropertyName, nameof(IPeripheralSyncCoordinator.WorkspaceKey), StringComparison.Ordinal))
        {
            _ = RefreshScopesAsync();
        }
    }

    public void RefreshFromSettings()
    {
        var settings = _settingsManager.Current;

        // In place: every model or effort pick saves the settings and comes back here, and a Clear and refill collapsed
        // the open picker's list (its popup shrank and redrew on each step of the effort slider).
        OrderedListSync.Sync(AvailableProfiles, settings.AgentProfiles.Select(p => p.ProfileName).ToList());

        _profiles.RefreshFromSettings();

        _isQuickMode = settings.IsQuickMode;
        OnPropertyChanged(nameof(IsQuickMode));

        IsCraftModeEnabled = settings.EnableCraftMode;
        if (!settings.EnableCraftMode && IsCraftStubEnabled)
        {
            IsCraftStubEnabled = false;
        }

        _isRestoringPromptType = true;
        try
        {
            SelectedPromptType = RestoreLastPromptType(settings.LastPromptType);
        }
        finally
        {
            _isRestoringPromptType = false;
        }

        _isRestoringAskContextMode = true;
        try
        {
            SelectedAskContextMode = RestoreLastAskContextMode(settings.LastAskContextMode);
        }
        finally
        {
            _isRestoringAskContextMode = false;
        }

        _isRestoringPlanTaskPromptStyle = true;
        try
        {
            SelectedPlanTaskPromptStyle = PlanTaskPromptStyles.ParseOrDefault(settings.LastPlanTaskPromptStyle);
        }
        finally
        {
            _isRestoringPlanTaskPromptStyle = false;
        }

        ActiveProfileChanged?.Invoke();
        ArchScope.RefreshFromSettings();
        _ = RefreshScopesAsync();
    }

    public async Task RefreshScopesAsync(CancellationToken ct = default)
    {
        if (_exclusionRepo == null) return;

        string wsKey = _peripheralSync?.WorkspaceKey ?? "default";
        string? wsPath = _peripheralSync?.WorkspaceRootPath;

        try
        {
            var record = await _exclusionRepo.GetExclusionsAsync(wsKey, wsPath, ct);
            AvailableScopes.Clear();
            if (record.Scopes != null)
            {
                var selectedSet = new HashSet<string>(
                    record.SelectedScopeNames ?? (IEnumerable<string>)Array.Empty<string>(),
                    StringComparer.OrdinalIgnoreCase);

                foreach (var s in record.Scopes)
                {
                    AvailableScopes.Add(new ScopeSelectionItemViewModel(
                        s.Name,
                        s.FolderPatterns ?? (IReadOnlyList<string>)Array.Empty<string>(),
                        isSelected: selectedSet.Contains(s.Name),
                        onChanged: OnScopeSelectionChanged));
                }
            }
            UpdateScopesDisplay();
        }
        catch (Exception ex)
        {
            Serilog.Log.Warning(ex, "[AgentConfig] Failed to load workspace scopes for '{Key}'", wsKey);
        }
    }

    private void OnScopeSelectionChanged()
    {
        UpdateScopesDisplay();
        if (!_suppressScopeSave)
        {
            _ = SaveSelectedScopesAsync();
        }
    }

    public async Task SaveSelectedScopesAsync(CancellationToken ct = default)
    {
        if (_exclusionRepo == null) return;

        string wsKey = _peripheralSync?.WorkspaceKey ?? "default";
        string? wsPath = _peripheralSync?.WorkspaceRootPath;

        try
        {
            var selectedNames = AvailableScopes
                .Where(s => s.IsSelected)
                .Select(s => s.Name)
                .ToList();

            // One writer of the workspace's record at a time: the other fields are saved as read under the same lock.
            await _exclusionRepo.UpdateExclusionsAsync(wsKey, wsPath, record =>
            {
                var existingNames = record.SelectedScopeNames ?? new List<string>();
                return existingNames.SequenceEqual(selectedNames, StringComparer.OrdinalIgnoreCase)
                    ? null
                    : record with
                    {
                        SelectedScopeNames = selectedNames,
                        UpdatedAtUtc = DateTime.UtcNow
                    };
            }, ct);
        }
        catch (Exception ex)
        {
            Serilog.Log.Warning(ex, "[AgentConfig] Failed to save selected scopes for '{Key}'", wsKey);
        }
    }

    private void UpdateScopesDisplay()
    {
        var selected = AvailableScopes.Where(s => s.IsSelected).ToList();
        if (selected.Count == 0)
        {
            SelectedScopesDisplay = "Scope: ALL";
        }
        else if (selected.Count == AvailableScopes.Count && AvailableScopes.Count > 2)
        {
            SelectedScopesDisplay = $"Scope: All Defined ({selected.Count})";
        }
        else
        {
            SelectedScopesDisplay = $"Scope: {string.Join(", ", selected.Select(s => s.Name))}";
        }

        NotifyUnifiedScope();
    }

    // ------------------------------------------------------------------ One Scope (folders + map pins)

    /// <summary>
    /// What the Scope chip shows before its text while Quick mode is on (amber, in both front ends): Quick mode changes
    /// how the run behaves, so it is named in a word rather than by a sign.
    /// </summary>
    public const string QuickChipLead = "Quick · ";

    /// <summary>
    /// The one Scope chip: the ticked folder scopes and the pinned map nodes, Only these when chosen (Look around is the
    /// default and not named), and the planned nodes waiting for the next run ("Scope: Core + CoreHaven · Only these").
    /// "Scope: ALL" with neither. Short on purpose: the shells cut it, and the mode must stay visible.
    /// </summary>
    public string ScopeChipText
    {
        get
        {
            string folders = FolderScopesPhrase(chip: true);
            string pins = ArchScope.PinnedSummary;
            string what = folders.Length > 0 && pins.Length > 0 ? $"{folders} + {pins}"
                : folders.Length > 0 ? folders
                : pins.Length > 0 ? pins
                : "ALL";
            // Only these chosen but not possible now (a Broken anchor, too many files): said on the chip, not just in the picker.
            string mode = ArchScope.IsOnlyThese ? $" · {ArchScope.ScopeModeLabel}"
                : ArchScope.HasArchScopeDowngradeWarning ? $" · {ArchScopeChipViewModel.OnlyTheseLabel} off"
                : string.Empty;
            string focus = ArchScope.HasPendingFocus ? $" · focus {ArchScope.PendingFocusLabel}" : string.Empty;
            return $"Scope: {what}{mode}{focus}";
        }
    }

    /// <summary>
    /// The ticked folder scopes in a few words: up to two by name, then a count ("All 19 folders" when every one is).
    /// Empty when none is ticked.
    /// </summary>
    private string FolderScopesPhrase(bool chip)
    {
        var selected = AvailableScopes.Where(s => s.IsSelected).ToList();
        if (selected.Count == 0) return string.Empty;
        if (selected.Count <= 2) return string.Join(", ", selected.Select(s => s.Name));
        bool all = selected.Count == AvailableScopes.Count;
        return chip
            ? (all ? $"All {selected.Count} folders" : $"{selected.Count} folders")
            : (all ? $"all {selected.Count} folder scopes" : $"{selected.Count} folder scopes");
    }

    /// <summary>
    /// What the next Task or Plan run will read, from the record alone (no workspace I/O; the run re-checks the files):
    /// where the model searches and which pinned files it points the search at, or the pinned files alone under Only these.
    /// </summary>
    public string RunScopePreviewText
    {
        get
        {
            var pendingFocus = ArchScope.PendingFocusRunType == SelectedPromptType ? ArchScope.PendingFocusNodeIds : null;
            var selection = ArchScope.BuildActiveArchSelection(pendingFocus);
            var userNames = GetActiveScopeNames();
            var (patterns, names) = ArchRunScopeBuilder.FolderScopeFor(selection, GetActiveScopePatterns(), userNames);
            var scope = ArchRunScopeBuilder.Resolve(selection, symbolMap: null);
            int full = scope?.SeededFilePaths.Count ?? 0;
            string files = $"{full} pinned file{(full == 1 ? string.Empty : "s")}";
            string folders = FolderScopesPhrase(chip: false);

            string text;
            if (scope is { EffectiveMode: ArchNodeScopeMode.StrictNode })
            {
                string read = scope.TrimmedFileCount > 0
                    ? $"{full} of {full + scope.TrimmedFileCount} pinned files in full ({scope.TrimmedFileCount} as outlines only)"
                    : $"{files} in full";
                text = $"Reads only {read}, plus outlines of their neighbors · no search"
                    + (folders.Length > 0 ? " (the ticked folders are not used)" : string.Empty);
            }
            else
            {
                // Pinned projects with no flow yet add their folders to the search (FolderScopeFor names them "▣ X").
                var pinnedFolders = names.Where(n => !userNames.Contains(n, StringComparer.Ordinal))
                    .Select(n => n.StartsWith("▣ ", StringComparison.Ordinal) ? n[2..] : n)
                    .ToList();
                string where = patterns == null ? "the whole workspace"
                    : folders.Length > 0 && pinnedFolders.Count > 0 ? $"{folders} and the folders of {string.Join(", ", pinnedFolders)}"
                    : pinnedFolders.Count > 0 ? $"the folders of {string.Join(", ", pinnedFolders)}"
                    : folders;
                // A pin is a folder scope: the search picks the files; mapped steps only point it at theirs. Every
                // pinned file is named to the search, so the count is all of them (Only these' full-text cap is not used).
                int pinnedFiles = full + (scope?.TrimmedFileCount ?? 0);
                text = $"Searches {where}"
                    + (pinnedFiles > 0 ? $" · points the search at {pinnedFiles} pinned file{(pinnedFiles == 1 ? string.Empty : "s")}"
                        : ArchScope.HasPinnedArchNodes || ArchScope.HasPendingFocus ? " · map its flow to point the search at its steps" : string.Empty);
            }
            if (ArchScope.PendingFocusText is { } focus) text += $" · {focus}";
            return SelectedPromptType == PromptType.Ask ? $"Task and Plan runs: {text}" : $"Next run: {text}";
        }
    }

    private void NotifyUnifiedScope()
    {
        OnPropertyChanged(nameof(ScopeChipText));
        OnPropertyChanged(nameof(RunScopePreviewText));
        OnPropertyChanged(nameof(RunScopeToolTip));
        if (_outlineEstimator != null)
        {
            if (PreviewOutlineScope() is { Searches: true } outline) _outlineEstimator.Track(outline.Patterns);
            RefreshOutlineEstimate();
        }
    }

    // ------------------------------------------------------------------ Outline size (the picker's last line)

    private ScopeOutlineEstimator? _outlineEstimator;
    private IUiDispatcher? _outlineDispatcher;
    private ScopeOutlineEstimate? _outlineEstimate;

    /// <summary>
    /// Shows the discovery outline's size for the chosen scope after <see cref="RunScopePreviewText"/>, from
    /// <paramref name="estimator"/>'s tables; <paramref name="dispatcher"/> brings its background updates to the UI thread.
    /// </summary>
    public void AttachOutlineEstimator(ScopeOutlineEstimator estimator, IUiDispatcher? dispatcher = null)
    {
        ArgumentNullException.ThrowIfNull(estimator);
        if (_outlineEstimator != null) _outlineEstimator.Changed -= OnOutlineEstimatorChanged;
        _outlineEstimator = estimator;
        _outlineDispatcher = dispatcher;
        estimator.Changed += OnOutlineEstimatorChanged;
        RefreshOutlineEstimate();
    }

    /// <summary>
    /// " · outline ≈ 18k tokens" after the picker's last line: the discovery outline the next Task or Plan run reads for
    /// the chosen scope ("≥" while only a lower bound is known). Empty under Only these (no search outline) and while no
    /// size is known.
    /// </summary>
    public string OutlineEstimateText => FormatOutlineEstimate(_outlineEstimate);

    /// <summary>The outline is over the size a run asks about before it starts (amber in both front ends).</summary>
    public bool IsOutlineEstimateLarge =>
        _outlineEstimate is { } e && _outlineEstimator != null && e.Tokens > _outlineEstimator.LargeOutlineThreshold;

    /// <summary>The Scope chip's tooltip: the picker's last line with the outline size.</summary>
    public string RunScopeToolTip => RunScopePreviewText + OutlineEstimateText;

    /// <summary>The picker opened: a missing or stale size is fetched in the background (never waited for).</summary>
    public void OnScopePickerOpened()
    {
        if (_outlineEstimator != null && PreviewOutlineScope() is { Searches: true } outline)
        {
            _outlineEstimator.EnsureFresh(outline.Patterns);
        }
    }

    /// <summary>"≈ 18k" (k rounding, one decimal under 10k, exact under 1,000); "≥" for a lower bound, rounded down.</summary>
    internal static string FormatOutlineEstimate(ScopeOutlineEstimate? estimate)
    {
        if (estimate is not { } e) return string.Empty;
        var inv = System.Globalization.CultureInfo.InvariantCulture;
        string amount;
        if (e.Tokens < 1000)
        {
            amount = e.Tokens.ToString(inv);
        }
        else
        {
            double k = e.Tokens / 1000d;
            double shown = k < 10
                ? (e.IsLowerBound ? Math.Floor(k * 10) / 10 : Math.Round(k, 1, MidpointRounding.AwayFromZero))
                : (e.IsLowerBound ? Math.Floor(k) : Math.Round(k, MidpointRounding.AwayFromZero));
            amount = (shown >= 10 ? Math.Round(shown) : shown).ToString("0.#", inv) + "k";
        }
        return $" · outline {(e.IsLowerBound ? "≥" : "≈")} {amount} tokens";
    }

    /// <summary>Whether the next Task or Plan run searches (not Only these), and the folder patterns it sends.</summary>
    private (bool Searches, IReadOnlyList<string>? Patterns) PreviewOutlineScope()
    {
        var pendingFocus = ArchScope.PendingFocusRunType == SelectedPromptType ? ArchScope.PendingFocusNodeIds : null;
        var selection = ArchScope.BuildActiveArchSelection(pendingFocus);
        var (patterns, _) = ArchRunScopeBuilder.FolderScopeFor(selection, GetActiveScopePatterns(), GetActiveScopeNames());
        var scope = ArchRunScopeBuilder.Resolve(selection, symbolMap: null);
        return scope is { EffectiveMode: ArchNodeScopeMode.StrictNode } ? (false, null) : (true, patterns);
    }

    private void RefreshOutlineEstimate()
    {
        var next = _outlineEstimator != null && PreviewOutlineScope() is { Searches: true } outline
            ? _outlineEstimator.Estimate(outline.Patterns)
            : null;
        _outlineEstimate = next;
        OnPropertyChanged(nameof(OutlineEstimateText));
        OnPropertyChanged(nameof(IsOutlineEstimateLarge));
        OnPropertyChanged(nameof(RunScopeToolTip));
    }

    private void OnOutlineEstimatorChanged()
    {
        if (_outlineDispatcher != null) _ = _outlineDispatcher.InvokeAsync(RefreshOutlineEstimate);
        else RefreshOutlineEstimate();
    }

    private void OnArchScopeChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(ArchScopeChipViewModel.PinnedSummary) or nameof(ArchScopeChipViewModel.ScopeModeLabel)
            or nameof(ArchScopeChipViewModel.PendingFocusText) or nameof(ArchScopeChipViewModel.HasPendingFocus)
            or nameof(ArchScopeChipViewModel.PinnedItems) or nameof(ArchScopeChipViewModel.HasArchScopeDowngradeWarning)
            or nameof(ArchScopeChipViewModel.OnlyTheseNote))
        {
            NotifyUnifiedScope();
        }
    }

    /// <summary>Names of the selected scopes; empty when the whole workspace is in scope.</summary>
    public IReadOnlyList<string> GetActiveScopeNames() =>
        AvailableScopes.Where(s => s.IsSelected).Select(s => s.Name).ToList();

    public IReadOnlyList<string>? GetActiveScopePatterns()
    {
        if (AvailableScopes.Count == 0) return null;

        var selected = AvailableScopes.Where(s => s.IsSelected).ToList();
        if (selected.Count == 0)
        {
            return null;
        }

        return selected
            .SelectMany(s => s.FolderPatterns)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    [GenCommand(Name = "SelectAllScopesCommand")]
    public void SelectAllScopes()
    {
        _suppressScopeSave = true;
        try
        {
            foreach (var s in AvailableScopes)
            {
                s.IsSelected = true;
            }
        }
        finally
        {
            _suppressScopeSave = false;
        }

        UpdateScopesDisplay();
        _ = SaveSelectedScopesAsync();
    }

    [GenCommand(Name = "ClearAllScopesCommand")]
    public void ClearAllScopes()
    {
        _suppressScopeSave = true;
        try
        {
            foreach (var s in AvailableScopes)
            {
                s.IsSelected = false;
            }
        }
        finally
        {
            _suppressScopeSave = false;
        }

        UpdateScopesDisplay();
        _ = SaveSelectedScopesAsync();
    }

    /// <inheritdoc cref="AgentProfileService.GetActiveProfileConfig"/>
    public ModelProviderConfig? GetActiveProfileConfig() => _profiles.GetActiveProfileConfig();

    private async Task SaveQuickModeAsync(bool isQuick)
    {
        try
        {
            await _settingsManager.UpdateIfChangedAsync(settings =>
            {
                if (settings.IsQuickMode == isQuick) return false;
                settings.IsQuickMode = isQuick;
                return true;
            }, notify: true);
        }
        catch (Exception ex)
        {
            Serilog.Log.Warning(ex, "Failed to save quick mode '{IsQuick}'", isQuick);
        }
    }
}
