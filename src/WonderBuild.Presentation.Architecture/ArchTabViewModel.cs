using System;
using System.Collections.ObjectModel;
using System.Linq;
using WonderBuild.Architecture;
using WonderBuild.Architecture.Llm;
using WonderBuild.Architecture.Level0;
using WonderBuild.Architecture.Staleness;
using WonderBuild.Core.Attributes;
using WonderBuild.Core.Audio;
using WonderBuild.Core.Configuration;
using WonderBuild.Core.Ipc;
using WonderBuild.Core.Orchestration.PromptCache.Sources;
using WonderBuild.Core.Vcs;
using WonderBuild.Presentation.Abstractions;
using WonderBuild.Presentation.Architecture.Graph;
using WonderBuild.Presentation.Common;
using WonderBuild.Presentation.Common.Abstractions;
using WonderBuild.Presentation.Staging.ViewModels.Graph;

namespace WonderBuild.Presentation.Architecture;

public enum ArchViewLevel
{
    Level0,
    Level1,
    StructuralFiles,

    /// <summary>One Level 0 subsystem group opened: its members as subsystem cards plus portals for edges leaving it.</summary>
    Group
}

/// <summary>
/// ViewModel for the lazy-loaded Architecture workspace tab (shared by WPF and Godot shells): the bindable facade.
/// The work is done by its collaborators: <see cref="ArchRecordStore"/> (record, commits, saves),
/// <see cref="ArchRefreshCoordinator"/> (loads, refreshes, staleness), <see cref="ArchExactCheckCoordinator"/>
/// (L1-Exact), <see cref="ArchLlmActions"/> (paid actions and estimates), <see cref="ArchEditActions"/> (free edits and
/// picks), <see cref="ArchNavigation"/> (levels and selection), <see cref="ArchViewProjector"/> (the canvas) and the
/// builders of the shell state, inspector and issues. Strictly zero-cost when
/// <see cref="UserSettings.EnableArchitectureDag"/> is false; passive loads, filters, overlays, and divergence checks
/// spend 0 LLM tokens.
/// </summary>
[GenViewModel]
public sealed partial class ArchTabViewModel : ViewModelBase, IArchTabCoordinator, IArchTabView, IArchNodeActions
{
    private readonly IUiDispatcher _dispatcher;
    private readonly UserSettingsManager _settingsManager;
    private readonly IArchHostBridge _hostBridge;
    private readonly IClipboardService? _clipboard;
    private readonly IUserConfirmationService? _confirmation;
    /// <summary>Reads a card's or edge's text aloud from its menu; null (tests) leaves the Read item out.</summary>
    private readonly Narrator? _narrator;
    private readonly IWorkspaceGit? _git;
    private readonly IStagingAreaCoordinator _staging;

    private readonly ArchRecordStore _store;
    private readonly ArchExactCheckCoordinator _exact;
    private readonly ArchRefreshCoordinator _refresh;
    private readonly ArchLlmActions _llm;
    private readonly ArchEditActions _edit;
    private readonly ArchNavigation _navigation;
    private readonly ArchViewProjector _projector;
    private readonly ArchStagingLocator _stagingLocator;
    private readonly ArchIssuesBuilder _issuesBuilder;
    private readonly ArchInspectorBuilder _inspectorBuilder;
    private readonly ArchStepConnectionsBuilder _connections;
    private readonly ArchShellStateBuilder _shellBuilder;

    // The editor's unsaved-file pushes (workspace/dirtyFilesChanged): a revert writes nothing to disk, so only this
    // clears an "Unsaved" badge without another refresh.
    private readonly IEditorWorkspaceActions? _workspaceActions;

    private bool _disposed;

    public event Action? ActivationRequested;
    public event Action? JumpToStagingRequested;
    public event Action<string>? QuickAskNodeRequested;

    /// <summary>Model and reasoning-effort selector dedicated to user-confirmed Architecture LLM actions.</summary>
    public IModelChoice ExtractionModelChoice => _hostBridge.ExtractionModelChoice;

    public ObservableCollection<ArchSubsystemVertex> FoundationSubsystems { get; } = new();
    public ObservableCollection<ArchSubsystemVertex> TestSuiteSubsystems { get; } = new();
    public ObservableCollection<ArchLinearSpecItem> LinearSpecItems { get; } = new();
    public ObservableCollection<ArchDivergenceEdge> ActiveDivergences { get; } = new();

    /// <summary>Forbidden Level 0 rules nothing violates right now (violations are in <see cref="ActiveDivergences"/>).</summary>
    public ObservableCollection<ArchForbiddenRuleItem> ForbiddenRules { get; } = new();

    [GenProp]
    private StagingGraph? _architectureGraph;

    [GenProp]
    [AlsoNotify(nameof(IsLevel0))]
    [AlsoNotify(nameof(IsLevel1))]
    [AlsoNotify(nameof(IsStructuralView))]
    [AlsoNotify(nameof(IsGroupView))]
    [AlsoNotify(nameof(CanNavigateBack))]
    [AlsoNotify(nameof(HasFoundations))]
    [AlsoNotify(nameof(HasTestSuites))]
    [AlsoNotify(nameof(ShowsProjectStrip))]
    [AlsoNotify(nameof(ShowsLinksToggle))]
    private ArchViewLevel _viewLevel = ArchViewLevel.Level0;

    [GenProp]
    private string? _activeSubsystemId;

    /// <summary>The group shown by <see cref="ArchViewLevel.Group"/>.</summary>
    [GenProp]
    private string? _activeGroupId;

    [GenProp]
    private bool _canRefineSubsystems;

    /// <summary>"N projects ungrouped · Auto-group" when more than <see cref="ArchSubsystemGrouping.SuggestAutoGroupThreshold"/> are.</summary>
    [GenProp]
    [AlsoNotify(nameof(HasUngroupedHint))]
    private string? _ungroupedHintText;

    [GenProp]
    [AlsoNotify(nameof(IsFilterAll))]
    [AlsoNotify(nameof(IsFilterScope))]
    [AlsoNotify(nameof(IsFilterTask))]
    private ArchCanvasFilterMode _filterMode = ArchCanvasFilterMode.All;

    [GenProp]
    [AlsoNotify(nameof(IsGraphMode))]
    [AlsoNotify(nameof(ShowsLinksToggle))]
    private bool _isLinearSpecMode;

    /// <summary>Links › Busy hidden (the default) or All: whether busy cards' minor links are hidden (<see cref="ArchBusyLinks"/>).</summary>
    [GenProp]
    [AlsoNotify(nameof(IsLinksAll))]
    private bool _hideBusyLinks = true;

    public bool IsLinksAll => !HideBusyLinks;

    /// <summary>The Links toggle: on the canvas of Level 0, an opened group and Files, where links can crowd.</summary>
    public bool ShowsLinksToggle => IsGraphMode && (IsLevel0 || IsGroupView || IsStructuralView);

    [GenProp]
    private bool _isTestsExpanded;

    [GenProp]
    private bool _isBusy;

    /// <summary>The editor sent no files yet and is asked again shortly (the empty state says so, without a button).</summary>
    [GenProp]
    private bool _isWaitingForEditor;

    /// <summary>Set while a paid LLM call runs: what it does and on which model. Shells show it with a spinner.</summary>
    [GenProp]
    private string? _busyText;

    /// <summary>The subsystem a running Map flow call is for (its card shows it); null otherwise.</summary>
    [GenProp]
    private string? _mappingSubsystemId;

    /// <inheritdoc cref="IArchTabView.MappingScope"/>
    [GenProp]
    private ArchMappingScope? _mappingScope;

    partial void OnMappingSubsystemIdChanged(string? value) => ArchViewProjector.ApplyMapping(ArchitectureGraph, value, MappingScope);

    partial void OnMappingScopeChanged(ArchMappingScope? value) => ArchViewProjector.ApplyMapping(ArchitectureGraph, MappingSubsystemId, value);

    [GenProp]
    [AlsoNotify(nameof(IsStatusError))]
    private string _statusMessage = "Open this tab to build the workspace architecture map (0 LLM tokens).";

    /// <inheritdoc cref="IArchTabView.LlmFailure"/>
    [GenProp]
    [AlsoNotify(nameof(HasLlmFailure))]
    [AlsoNotify(nameof(IsStatusError))]
    private ArchLlmFailure? _llmFailure;

    public bool HasLlmFailure => LlmFailure != null;

    /// <summary>The status line shows the failure (red in the shells) until another message replaces it.</summary>
    public bool IsStatusError => LlmFailure is { } failure && string.Equals(StatusMessage, failure.Text, StringComparison.Ordinal);

    partial void OnLlmFailureChanged(ArchLlmFailure? value) => RefreshShellState();

    [GenProp]
    [AlsoNotify(nameof(HasGitBaselineNotice))]
    [AlsoNotify(nameof(GitBaselineChipText))]
    private string? _gitBaselineNotice;

    /// <summary>
    /// True when the banner carries a git baseline notice (history rewritten, branch switch), which Re-sync fixes; a
    /// multi-root collision notice alone shows the banner without the Re-sync button.
    /// </summary>
    [GenProp]
    [AlsoNotify(nameof(GitBaselineChipText))]
    private bool _canResyncBaseline;

    [GenProp]
    private bool _isRunningExactCheck;

    public bool IsArchitectureDagEnabled => _settingsManager.Current.EnableArchitectureDag;
    public bool IsLevel0 => ViewLevel == ArchViewLevel.Level0;
    public bool IsLevel1 => ViewLevel == ArchViewLevel.Level1;
    public bool IsStructuralView => ViewLevel == ArchViewLevel.StructuralFiles;
    public bool IsGroupView => ViewLevel == ArchViewLevel.Group;
    public bool HasUngroupedHint => !string.IsNullOrWhiteSpace(UngroupedHintText);
    public bool IsGraphMode => !IsLinearSpecMode;
    public bool CanNavigateBack => ViewLevel != ArchViewLevel.Level0;
    public bool IsFilterAll => FilterMode == ArchCanvasFilterMode.All;
    public bool IsFilterScope => FilterMode == ArchCanvasFilterMode.Scope;
    public bool IsFilterTask => FilterMode == ArchCanvasFilterMode.Task;
    /// <summary>The strip under the canvas: the project map's foundations and test suites, or a group's foundations.</summary>
    public bool ShowsProjectStrip => IsLevel0 || IsGroupView;

    /// <summary>Foundations to list: all of them on the project map, the ones its projects use in a group.</summary>
    public bool HasFoundations => ShowsProjectStrip && FoundationSubsystems.Count > 0;
    public bool HasTestSuites => IsLevel0 && TestSuiteSubsystems.Count > 0;
    public string TestsPillText => $"Tests ({TestSuiteSubsystems.Count})";
    public bool HasGitBaselineNotice => !string.IsNullOrWhiteSpace(GitBaselineNotice);

    /// <summary>
    /// The header's chip for <see cref="GitBaselineNotice"/> (the whole notice is its tooltip, and the hints carry Refresh):
    /// "⚠ Baseline" when a flow was mapped on other history, "⚠ Notice" for a multi-root collision alone.
    /// </summary>
    public string GitBaselineChipText => CanResyncBaseline ? "⚠ Baseline" : "⚠ Notice";
    /// <summary>True when the divergence strip has anything to show: divergences or forbidden rules.</summary>
    public bool HasDivergences => ActiveDivergences.Count > 0 || ForbiddenRules.Count > 0;
    public WorkspaceArchitectureRecord? CurrentArchitecture => _store.Current;

    /// <summary>
    /// Set by the shell while the Architecture tab is the one shown. While it is false, changes that would redraw the
    /// canvas (active file, scopes, refreshes, navigation) only mark the view dirty; becoming active redraws it once.
    /// </summary>
    public bool IsTabActive
    {
        get => _projector.IsTabActive;
        set => _dispatcher.Invoke(() =>
        {
            if (_projector.IsTabActive == value) return;
            _projector.IsTabActive = value;
            OnPropertyChanged();
            if (value && _projector.IsViewDirty && !_disposed && IsArchitectureDagEnabled) _projector.ReprojectCurrentView();
        });
    }

    /// <summary>Bumped by every committed change to <see cref="CurrentArchitecture"/>.</summary>
    internal long ArchitectureVersion => _store.Version;

    /// <summary>The last applied staleness report (UI thread only).</summary>
    internal ArchEvaluationReport LastReport => _store.Report;


    public ArchTabViewModel(
        IUiDispatcher dispatcher,
        UserSettingsManager settingsManager,
        IArchHostBridge hostBridge,
        IStagingAreaCoordinator staging,
        IEditorPeripheral peripheral,
        WorkspaceSymbolContextSource symbolSource,
        IWorkspaceArchitectureRepository? architectureRepo = null,
        IWorkspaceGit? git = null,
        ArchStalenessEvaluator? stalenessEvaluator = null,
        ArchLevel1ExtractionService? extractionService = null,
        IDiagnosticsLogSink? logSink = null,
        IEditorWorkspaceActions? workspaceActions = null,
        ArchSubsystemRefineService? refineService = null,
        IClipboardService? clipboard = null,
        IHostDockingService? hostDocking = null,
        Narrator? narrator = null,
        IUserConfirmationService? confirmation = null)
    {
        _clipboard = clipboard;
        _confirmation = confirmation;
        _narrator = narrator;
        _git = git;
        _dispatcher = dispatcher ?? throw new ArgumentNullException(nameof(dispatcher));
        _settingsManager = settingsManager ?? throw new ArgumentNullException(nameof(settingsManager));
        _hostBridge = hostBridge ?? throw new ArgumentNullException(nameof(hostBridge));
        _staging = staging ?? throw new ArgumentNullException(nameof(staging));
        ArgumentNullException.ThrowIfNull(peripheral);
        ArgumentNullException.ThrowIfNull(symbolSource);

        var evaluator = stalenessEvaluator ?? new ArchStalenessEvaluator(git, peripheral);
        var level0Builder = new DeterministicLevel0Builder();
        // The Hands bridge is both the peripheral and the workspace-actions client.
        _workspaceActions = workspaceActions ?? peripheral as IEditorWorkspaceActions;
        var services = new ArchRefreshServices(
            hostBridge, staging, peripheral, symbolSource, architectureRepo, git,
            _workspaceActions, evaluator, logSink);

        _store = new ArchRecordStore(dispatcher, hostBridge, architectureRepo, () => !_disposed && IsArchitectureDagEnabled);
        _exact = new ArchExactCheckCoordinator(
            dispatcher, this, _store, evaluator, peripheral, token => _refresh!.ReevaluateOnFreshFilesAsync(token));
        _refresh = new ArchRefreshCoordinator(services, dispatcher, this, _store, _exact, level0Builder, () => ForgetWorkspace(), () => ForgetSymbolMap());
        _llm = new ArchLlmActions(dispatcher, this, _store, _refresh, _exact, hostBridge, extractionService, refineService);
        _edit = new ArchEditActions(dispatcher, this, _store, _refresh, hostBridge);
        _navigation = new ArchNavigation(this, _store, _exact, _edit, peripheral, hostDocking)
        {
            // Editor on a file moved outside the app: the map is read again to find it.
            RefreshMapAsync = () => _refresh.RefreshAsync(CancellationToken.None),
            ShowStatus = text => _ = dispatcher.InvokeAsync(() => StatusMessage = text)
        };
        _projector = new ArchViewProjector(this, _store, _navigation, _llm, hostBridge, staging, level0Builder, CreateCardCallbacks());
        _stagingLocator = new ArchStagingLocator(this, _store, hostBridge, staging, dispatcher, () => _projector.Overlays);
        _issuesBuilder = new ArchIssuesBuilder(this, _store, _navigation, _llm, () => _projector.ShownUpdateEstimate, this);
        _connections = new ArchStepConnectionsBuilder(
            _store, this, subsystemId => _exact.CollectCachedExactEdges().TryGetValue(subsystemId, out var edges) ? edges : null);
        _llm.CalledUncovered = _connections.CalledUncovered;
        // The navigation is the only code that changes the shown view; commands reach it through this one seam.
        _llm.Navigator = _navigation;
        _edit.Navigator = _navigation;
        _inspectorBuilder = new ArchInspectorBuilder(this, _store, _navigation, _llm, _issuesBuilder, () => _projector.ShownUpdateEstimate, this, _connections);
        _projector.CardActionProvider = _inspectorBuilder.CardActionFor;
        _projector.StagedFilesProvider = _stagingLocator.StagedFilesOf;
        // INVARIANT: positions are saved to the workspace they were laid out for. The save runs later on the UI thread,
        // and another workspace's record may be committed first; its projects can share ids with this one's.
        void SaveForShownWorkspace(Action save)
        {
            string? laidOutFor = _store.Current?.WorkspaceKey;
            _ = dispatcher.InvokeAsync(() =>
            {
                if (string.Equals(_store.Current?.WorkspaceKey, laidOutFor, StringComparison.OrdinalIgnoreCase)) save();
            });
        }

        _projector.PersistInitialPositions = positions => SaveForShownWorkspace(() => _edit.SaveInitialPositions(positions));
        _projector.PersistLevel1Layout = (subsystemId, positions) => SaveForShownWorkspace(() => _edit.SaveLevel1Layout(subsystemId, positions));
        _projector.PersistPlacedPositions = positions => SaveForShownWorkspace(() => _edit.SaveNodePositions(positions, reproject: false));
        _projector.PersistMovedPositions = positions => SaveForShownWorkspace(() => _edit.SaveNodePositions(positions, reproject: true));
        _shellBuilder = new ArchShellStateBuilder(this, _store, _navigation, _llm, () => _projector.ShownUpdateEstimate, this);

        _store.RecordChanged += OnRecordChanged;
        _store.Committed += OnCommitted;
        _hostBridge.ScopeSelectionChanged += OnHostScopeSelectionChanged;
        _hostBridge.WorkspaceChanged += OnHostWorkspaceChanged;
        if (_workspaceActions != null) _workspaceActions.DirtyFilesChanged += OnEditorDirtyFilesChanged;
        _settingsManager.SettingsChanged += OnSettingsChanged;
        ExtractionModelChoice.PropertyChanged += OnExtractionModelChoiceChanged;
        ArchFlowDeclutter.MinSteps = _settingsManager.Current.ArchitectureDeclutterMinSteps;
        ArchMapTuning.MapTokenBudget = _settingsManager.Current.ArchitectureMapTokenBudget;
        ArchMapTuning.RoomTokenBudget = _settingsManager.Current.ArchitectureRoomTokenBudget;
        ArchMapTuning.ReferenceRankedOutline = _settingsManager.Current.ArchitectureReferenceRankedOutline;
        ArchCardHeights.FontOffset = _settingsManager.Current.GetGlobalFontSizeOffset();
        RefreshShellState();
    }

    private ArchCardActionCallbacks CreateCardCallbacks() => new(
        ZoomInSubsystem: ZoomInSubsystem,
        OpenStructuralView: OpenStructuralView,
        MapLevel1Async: id => MapLevel1Async(id),
        TogglePinScope: TogglePinScope,
        AddPortalToScope: AddPortalToScope,
        NavigateToNode: (id, subId) => NavigateToNode(id, subId, activateTab: false),
        QuickAskNode: id => QuickAskNodeRequested?.Invoke(id),
        UpdateNodeMetadata: UpdateNodeMetadata,
        ToggleFoundationTier: ToggleFoundationTier,
        JumpToStaging: id => _stagingLocator.LocateNode(id),
        LocateAnchorAsync: _navigation.LocateAnchorInEditorAsync,
        UpdateStepAsync: _ => UpdateDriftedStepsAsync(),
        BeginForbidFromNode: _edit.HandleForbidClick,
        OpenGroup: OpenGroup,
        TogglePinGroup: TogglePinGroup,
        RenameGroup: RenameGroup,
        Ungroup: Ungroup);

    /// <summary>A commit changed the record (UI thread, before the prompt bar hears of it).</summary>
    private void OnRecordChanged(WorkspaceArchitectureRecord? before, WorkspaceArchitectureRecord after)
    {
        _exact.EvictExactEdgesOfChangedFlows(before, after);

        // Another workspace's map: nothing shown for the previous one carries over. Its failure's Try again would make
        // a paid call on a same-named project here, its task lens would dim these cards, its open flow is not here.
        if (before != null && !string.Equals(before.WorkspaceKey, after.WorkspaceKey, StringComparison.OrdinalIgnoreCase))
        {
            LlmFailure = null;
            if (_taskLens != null) SetTaskLens(null);
            _navigation.ResetForAnotherWorkspace();
        }
    }

    /// <summary>The last step of a commit: redraw, or only refresh the shell state when the canvas is kept as it is.</summary>
    private void OnCommitted(bool reproject)
    {
        AnnounceRemoval(); // before the redraw replaces the cards
        if (reproject) _projector.RequestReproject();
        else if (_projector.IsTabActive) RefreshShellState();
    }

    partial void OnIsLinearSpecModeChanged(bool value) => RaiseShellCommandStates();

    partial void OnHideBusyLinksChanged(bool value) => _projector?.RequestReproject();

    partial void OnViewLevelChanged(ArchViewLevel value)
    {
        // A pick started on one level cannot end on another.
        _edit.ClearPick();
        RaiseCommandStates();
        RaiseShellCommandStates();
    }

    partial void OnActiveSubsystemIdChanged(string? value)
    {
        RaiseCommandStates();
        RaiseShellCommandStates();
    }

    private int _busyHolds;

    void IArchTabView.BeginBusy()
    {
        _busyHolds++;
        IsBusy = true;
    }

    void IArchTabView.EndBusy()
    {
        if (_busyHolds > 0) _busyHolds--;
        IsBusy = _busyHolds > 0;
    }

    /// <summary>
    /// A paid model call runs (Map flow, Update steps, Refine names): the shells show the blue spinner only then. A
    /// refresh (the editor's file list, 0 tok) shows its text muted, without a spinner.
    /// </summary>
    public bool IsModelBusy => IsBusy && BusyText != null && BusyText != ArchRefreshCoordinator.RefreshBusyText;

    partial void OnBusyTextChanged(string? value) => OnPropertyChanged(nameof(IsModelBusy));

    partial void OnIsBusyChanged(bool value)
    {
        OnPropertyChanged(nameof(IsModelBusy));
        // The "building the map" empty state follows the busy flag until there is a record.
        if (_store.Current == null) RefreshShellState();
    }

    partial void OnIsWaitingForEditorChanged(bool value) => RefreshShellState();

    // The token labels on the Map / Update buttons depend on the chosen model and effort: redraw them when either moves.
    private void OnExtractionModelChoiceChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (_disposed || !IsArchitectureDagEnabled || _store.Current == null) return;
        if (e.PropertyName is nameof(IModelChoice.SelectedProfileName) or nameof(IModelChoice.SelectedReasoningLevel))
        {
            _dispatcher.Invoke(_projector.RequestReproject);
        }
    }

    /// <summary>
    /// Folder scopes, pins or the scope mode changed in the prompt bar (e.g. the chip's clear or Seeded/Strict
    /// toggle). Pin and mode changes are committed into the record so the record and the prompt bar never disagree;
    /// the echo of the store's own push to the prompt bar is ignored.
    /// </summary>
    private void OnHostScopeSelectionChanged()
    {
        if (_store.IsPushingToHostBridge || _disposed || !IsArchitectureDagEnabled) return;
        _dispatcher.Invoke(() =>
        {
            if (_store.IsPushingToHostBridge || _store.Current == null) return;

            var before = _store.Current;
            var hostPins = _hostBridge.PinnedArchNodeIds.ToList();
            var hostMode = _hostBridge.PinnedArchScopeMode;
            var after = _store.CommitOnUiThread(
                current =>
                {
                    if (current == null) return null;
                    bool samePins = (current.SelectedNodeIds ?? Array.Empty<string>())
                        .SequenceEqual(hostPins, StringComparer.OrdinalIgnoreCase);
                    return samePins && current.NodeScopeMode == hostMode
                        ? current
                        : current with { SelectedNodeIds = hostPins, NodeScopeMode = hostMode, UpdatedAtUtc = DateTime.UtcNow };
                },
                reproject: true,
                persist: true);

            if (ReferenceEquals(before, after))
            {
                _projector.RequestReproject();
            }
        });
    }

    /// <summary>The re-evaluation the editor's last unsaved-file push started (tests await it).</summary>
    internal Task PendingUnsavedRefresh { get; private set; } = Task.CompletedTask;

    private void OnEditorDirtyFilesChanged(IReadOnlyList<string> files)
    {
        if (_disposed || !IsArchitectureDagEnabled) return;
        PendingUnsavedRefresh = _refresh.OnUnsavedFilesChangedAsync(files);
    }

    private void OnHostWorkspaceChanged()
    {
        if (_disposed) return;
        _dispatcher.Invoke(_llm.ForgetWorkspace);
        if (!IsArchitectureDagEnabled) return;
        _ = _refresh.OnWorkspaceChangedAsync();
    }

    // Another workspace's record was committed: every cache keyed by subsystem id goes (a project of the new workspace may
    // share an id), and none may keep the old map alive.
    private void ForgetWorkspace()
    {
        _llm.ForgetWorkspace();
        _exact.ForgetWorkspace();
        _connections.ForgetWorkspace();
    }

    // A refresh replaced the symbol map: the caches built from the old one go, or a subsystem not shown again keeps it alive.
    private void ForgetSymbolMap()
    {
        _llm.ForgetSymbolMap();
        _connections.ForgetSymbolMap();
    }

    private void OnSettingsChanged(UserSettings settings)
    {
        // Any of these moves what the map shows or a paid button's estimate: redraw once when one changed.
        // The setters clamp, so the values are compared as set, not as saved.
        var before = (ArchMapTuning.MapTokenBudget, ArchMapTuning.RoomTokenBudget, ArchMapTuning.ReferenceRankedOutline, ArchFlowDeclutter.MinSteps, ArchCardHeights.FontOffset);
        ArchMapTuning.MapTokenBudget = settings.ArchitectureMapTokenBudget;
        ArchMapTuning.RoomTokenBudget = settings.ArchitectureRoomTokenBudget;
        ArchMapTuning.ReferenceRankedOutline = settings.ArchitectureReferenceRankedOutline;
        ArchFlowDeclutter.MinSteps = settings.ArchitectureDeclutterMinSteps;
        // The font size moves the room cards, ghosts and jumps (their reserved height).
        ArchCardHeights.FontOffset = settings.GetGlobalFontSizeOffset();
        if (before != (ArchMapTuning.MapTokenBudget, ArchMapTuning.RoomTokenBudget, ArchMapTuning.ReferenceRankedOutline, ArchFlowDeclutter.MinSteps, ArchCardHeights.FontOffset) &&
            settings.EnableArchitectureDag && !_disposed)
        {
            _dispatcher.Invoke(() => _projector.RequestReproject());
        }
        if (settings.EnableArchitectureDag) return;
        _exact.Cancel();
        _refresh.CancelLoad();
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _store.RecordChanged -= OnRecordChanged;
        _store.Committed -= OnCommitted;
        _hostBridge.ScopeSelectionChanged -= OnHostScopeSelectionChanged;
        _hostBridge.WorkspaceChanged -= OnHostWorkspaceChanged;
        if (_workspaceActions != null) _workspaceActions.DirtyFilesChanged -= OnEditorDirtyFilesChanged;
        _settingsManager.SettingsChanged -= OnSettingsChanged;
        ExtractionModelChoice.PropertyChanged -= OnExtractionModelChoiceChanged;
        _exact.Dispose();
        _refresh.Dispose();
        _store.Dispose();
    }
}

/// <summary>A forbidden Level 0 rule shown in the divergence strip (<see cref="Key"/> is the edge key to un-forbid).</summary>
public sealed record ArchForbiddenRuleItem(string Key, string Text);
