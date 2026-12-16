using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Threading.Tasks;
using System.Windows.Input;
using WonderBuild.Architecture;
using WonderBuild.Architecture.Anchors;
using WonderBuild.Architecture.Runs;
using WonderBuild.Core.Audio;
using WonderBuild.Presentation.Common;
using WonderBuild.Presentation.Staging.ViewModels.Graph;

namespace WonderBuild.Presentation.Architecture;

/// <summary>
/// The shell-facing layer of the Architecture tab (shared by WPF and Godot): where am I (breadcrumb, level badge,
/// caption), the one primary action, the overflow menu, the Issues list that replaces the banners, selection with an
/// inspector (which replaces the buttons on the cards), pick mode for Connect / Forbid, the legend and empty states.
/// Everything here is derived on the UI thread from the record, the last report and the last projection; nothing here
/// writes the record except through the store's commit funnel. Paid actions only ever run on a click.
/// </summary>
public sealed partial class ArchTabViewModel
{
    private IReadOnlyList<ArchBreadcrumbItem> _breadcrumb = Array.Empty<ArchBreadcrumbItem>();
    private ArchGraphKindBadge _graphKind = ArchGraphKindBadge.None;
    private string _viewCaptionText = string.Empty;
    private ArchActionItem? _primaryAction;
    private IReadOnlyList<ArchActionItem> _menuActions = Array.Empty<ArchActionItem>();
    private IReadOnlyList<ArchActionItem> _followUpActions = Array.Empty<ArchActionItem>();
    private IReadOnlyList<ArchLegendItem> _legend = Array.Empty<ArchLegendItem>();
    private ArchEmptyState _emptyState;
    private ArchInspectorModel _inspector = ArchInspectorModel.Empty;

    private RelayCommand? _goUpCommand;
    private RelayCommand? _showGraphCommand;
    private RelayCommand? _showListCommand;
    private RelayCommand? _cancelPickCommand;
    private RelayCommand? _showFlowCommand;
    private RelayCommand? _showFilesCommand;


    // ------------------------------------------------------------------ Where am I

    /// <summary><c>Workspace › Core › CoreKernel</c>; every crumb but the current one navigates.</summary>
    public IReadOnlyList<ArchBreadcrumbItem> Breadcrumb => _breadcrumb;

    /// <summary>The graph kind beside the level badge ("Dependencies · DAG", "Call flow · 1 loop"), empty when none.</summary>
    public string GraphKindText => _graphKind.Text;

    /// <summary>What the graph kind means and, when it has loops, each loop as a path.</summary>
    public string GraphKindToolTip => _graphKind.ToolTip;

    /// <summary>The graph has cycles (Level 0) or loops (Level 1): the chip is shown in the warning colour.</summary>
    public bool GraphKindHasLoops => _graphKind.HasLoops;

    /// <summary>
    /// The shells call this while the pointer is over the graph-kind chip: its loops' cards stay lit and every other card
    /// dims (the task lens comes back on leave). Nothing happens for a chip without loops.
    /// </summary>
    public void HighlightGraphKindLoops(bool on) =>
        _projector.ApplyLoopHighlightInPlace(on && _graphKind.HasLoops ? _graphKind.SafeLoopNodeIds : null);

    /// <summary>What is shown and how to read it ("3 groups · 2 projects · arrows = code dependencies").</summary>
    public string ViewCaptionText => _viewCaptionText;

    /// <summary>The caption's counts alone ("6 projects"), for a header too narrow for the whole caption (its tooltip keeps it).</summary>
    public string ViewCaptionShortText => ArchShellStateBuilder.ShortCaption(_viewCaptionText);

    public bool CanGoUp => ViewLevel != ArchViewLevel.Level0;

    /// <summary>One level up (Esc / Backspace): Files or Flow → the subsystem's group or Level 0; a group → Level 0.</summary>
    public ICommand GoUpCommand => _goUpCommand ??= new RelayCommand(GoUp, () => CanGoUp);

    // ------------------------------------------------------------------ View switches

    public ICommand ShowGraphCommand => _showGraphCommand ??= new RelayCommand(() => IsLinearSpecMode = false, () => IsLinearSpecMode);
    public ICommand ShowListCommand => _showListCommand ??= new RelayCommand(() => IsLinearSpecMode = true, () => !IsLinearSpecMode);

    /// <summary>Inside a subsystem: switch to its flow (Level 1, mapped or not).</summary>
    public ICommand ShowFlowCommand => _showFlowCommand ??= new RelayCommand(
        () => OpenFlow(ActiveSubsystemId!),
        () => ViewLevel == ArchViewLevel.StructuralFiles && !string.IsNullOrWhiteSpace(ActiveSubsystemId));

    /// <summary>Inside a subsystem: switch to its files (0 tok).</summary>
    public ICommand ShowFilesCommand => _showFilesCommand ??= new RelayCommand(
        () => OpenStructuralView(ActiveSubsystemId!),
        () => ViewLevel == ArchViewLevel.Level1 && !string.IsNullOrWhiteSpace(ActiveSubsystemId));

    // ------------------------------------------------------------------ Actions, issues, selection, pick mode

    /// <summary>The one prominent action of the current view, or null.</summary>
    public ArchActionItem? PrimaryAction => _primaryAction;

    /// <summary>The overflow menu of the current level.</summary>
    public IReadOnlyList<ArchActionItem> MenuActions => _menuActions;

    /// <summary>The paid follow-ups (and Auto-group) in a dropdown on the primary button; empty for none.</summary>
    public IReadOnlyList<ArchActionItem> FollowUpActions => _followUpActions;

    /// <summary>The dropdown's text: "▾" beside a primary button, "Map ▾" / "Groups ▾" standing alone.</summary>
    public string FollowUpButtonText => _primaryAction != null ? "▾" : $"{_shellBuilder.FollowUpMenuLabel} ▾";

    public bool HasFollowUpActions => _followUpActions.Count > 0;

    public ObservableCollection<ArchIssueItem> Issues { get; } = new();
    public int IssueCount => Issues.Count;
    public bool HasIssues => Issues.Count > 0;

    /// <summary>"2 hints", "1 hint" or empty: suggestions about the map, never blockers.</summary>
    public string IssuesChipText => Issues.Count == 0 ? string.Empty : ArchGraphProjector.Plural(Issues.Count, "hint");

    public string? SelectedNodeId => _navigation.SelectedNodeId;

    /// <summary>
    /// The workspace of the shown map. The views read it on each redraw (no change notice) so a workspace switch fits
    /// the camera again even when the level stays the same.
    /// </summary>
    public string? ShownWorkspaceKey => _store.Current?.WorkspaceKey;

    /// <summary>
    /// The flow the map shows: a flow id, the Flows overview's id, or null for All flows. Read on each redraw like
    /// <see cref="ShownWorkspaceKey"/>: each flow is a lane at its own place, so moving to another fits the camera again.
    /// </summary>
    public string? ShownFlowId => _navigation.ActiveFlowId;

    /// <summary>The view shown now; a canvas fits its camera again when it changes, and keeps it on a redraw of the same view.</summary>
    public ArchViewIdentity ViewIdentity =>
        new(ShownWorkspaceKey, ViewLevel, ActiveSubsystemId, ActiveGroupId, ShownFlowId, _navigation.FocusStepId);

    /// <summary>
    /// How the view changed with the last redraw (in, out, sideways, the same), with the card entered or left: set just
    /// before <see cref="ArchitectureGraph"/> changes, so a canvas animates the move without guessing it.
    /// </summary>
    public ArchViewTransition? ViewTransition { get; set; }

    /// <summary>The selected edge's id (a dependency, a hint or a flow transition); null when a node or nothing is selected.</summary>
    public string? SelectedEdgeId => _navigation.SelectedEdgeId;


    /// <summary>The selected node's inspector, or the current view's overview when nothing is selected.</summary>
    public ArchInspectorModel Inspector => _inspector;

    /// <summary>True while a Connect or Forbid waits for its target: the next <see cref="SelectNode"/> completes it.</summary>
    public bool IsPickMode => _edit.IsPickMode;

    /// <summary>"Pick the subsystem Core must not depend on · Esc to cancel".</summary>
    public string PickModeText => _edit.PickModeText;

    public ICommand CancelPickCommand => _cancelPickCommand ??= new RelayCommand(_edit.ClearPick, () => IsPickMode);

    private ICommand? _stopModelCallCommand;
    /// <summary>Stops the running paid model call (Map flow, Update, Refine, rooms): the header's Stop, shown while one runs.</summary>
    public ICommand StopModelCallCommand => _stopModelCallCommand ??= new RelayCommand(_llm.StopPaidCall);

    // ------------------------------------------------------------------ Legend and empty state

    public IReadOnlyList<ArchLegendItem> Legend => _legend;

    public string? EmptyStateTitle => _emptyState.Title;
    public string? EmptyStateText => _emptyState.Text;
    public ArchActionItem? EmptyStateAction => _emptyState.Action;

    /// <summary>A second, free way out of the empty state (the Files view next to Map flow).</summary>
    public ArchActionItem? EmptyStateSecondaryAction => _emptyState.SecondaryAction;

    public bool HasEmptyState => !string.IsNullOrEmpty(_emptyState.Title);

    // ================================================================== Navigation and selection

    public void GoUp() => _navigation.GoUp();

    /// <summary>Shows <paramref name="subsystemId"/>'s flow (Level 1); an unmapped flow shows the Map flow empty state.</summary>
    public void OpenFlow(string subsystemId) => _navigation.OpenFlow(subsystemId);

    /// <summary>
    /// Double-click: a group opens; a subsystem opens its flow when mapped, else its files; a step is selected and its
    /// first anchor located in the editor; a link (portal) goes where it points; a file opens in the editor. Ignored
    /// while a pick is pending (the click that selects the target completes it).
    /// </summary>
    public void OpenNode(string nodeId) => _navigation.OpenNode(nodeId);

    /// <summary>
    /// Click: selects a node (null clears). While a pick is pending the click names its target instead and completes
    /// the Connect / Forbid (an invalid target keeps the pick and says why). A node of the record that is not in the
    /// current view (a grouped subsystem, a step) is navigated to first.
    /// </summary>
    public void SelectNode(string? nodeId) => _navigation.SelectNode(nodeId);

    /// <summary>The card under the mouse (null when none): its hidden links are drawn while it is hovered.</summary>
    public string? HoveredNodeId => _navigation.HoveredNodeId;

    public void HoverNode(string? nodeId) => _navigation.HoverNode(nodeId);

    private ICommand? _showAllLinksCommand;
    private ICommand? _hideBusyLinksCommand;
    public ICommand ShowAllLinksCommand => _showAllLinksCommand ??= new RelayCommand(() => HideBusyLinks = false);
    public ICommand HideBusyLinksCommand => _hideBusyLinksCommand ??= new RelayCommand(() => HideBusyLinks = true);

    /// <summary>The selected node's actions, for a right-click menu: the list the inspector shows, its Rules action, plus Read.</summary>
    public IReadOnlyList<ArchActionItem> GetNodeActions(string nodeId)
    {
        if (_disposed || !IsArchitectureDagEnabled || _store.Current is not { } arch || string.IsNullOrWhiteSpace(nodeId))
        {
            return Array.Empty<ArchActionItem>();
        }
        _navigation.ShownVertices.TryGetValue(nodeId, out var shown);
        var model = _inspectorBuilder.Build(nodeId);
        var actions = model.AddRuleAction is { } addRule
            ? model.Actions.Append(addRule).OrderBy(a => a.EffectiveSection).ToList()
            : model.Actions;
        return WithReadItem(actions, ArchReadAloudText.ForNode(arch, nodeId, shown));
    }

    /// <summary>Click on an edge (by its ArchEdgeId): selects it; null clears. Ignored during a pick.</summary>
    public void SelectEdge(string? edgeId) => _navigation.SelectEdge(edgeId);

    /// <summary>An edge's actions, for its right-click menu: the list its inspector shows, plus Read.</summary>
    public IReadOnlyList<ArchActionItem> GetEdgeActions(string edgeId)
    {
        if (_disposed || !IsArchitectureDagEnabled || _store.Current is not { } arch || !ArchEdgeIds.IsEdgeId(edgeId))
        {
            return Array.Empty<ArchActionItem>();
        }
        return WithReadItem(_inspectorBuilder.BuildEdge(edgeId).Actions, ArchReadAloudText.ForEdge(arch, edgeId, ActiveSubsystemId));
    }

    private IReadOnlyList<ArchActionItem> WithReadItem(IReadOnlyList<ArchActionItem> actions, string? text) =>
        _narrator is not { } narrator
            ? actions
            : ArchReadAloudText.WithReadItem(actions, text, narrator.IsReading, t => SpeakAloud(narrator, t), narrator.Stop);

    private static void SpeakAloud(Narrator narrator, string text) =>
        _ = narrator.SpeakAsync(text).ContinueWith(
            t => Serilog.Log.Warning(t.Exception, "[Architecture] Reading aloud failed."),
            TaskContinuationOptions.OnlyOnFaulted);

    /// <summary>True when <paramref name="edgeId"/> is a transition of the shown flow, whose label can be edited (F2).</summary>
    public bool CanEditEdgeLabel(string? edgeId) => edgeId != null && _edit.FindFlowEdge(edgeId) != null;

    /// <summary>The current label of a flow transition (for the label editor); null when it has none or is gone.</summary>
    public string? GetEdgeLabel(string edgeId) => _edit.FindFlowEdge(edgeId)?.Edge.ConditionLabel;

    /// <summary>Saves a hand-edited label on a flow transition (empty clears it); an Update keeps it.</summary>
    public void SetEdgeLabel(string edgeId, string? label) => _edit.SetFlowEdgeLabel(edgeId, label);

    /// <summary>The focus text of a focus id (<see cref="ArchMapFocus.IdFor"/>): a project's or a room's; null when none.</summary>
    public string? GetMapFocus(string focusId) => ArchMapFocus.Get(CurrentArchitecture, focusId);

    /// <summary>"CoreHaven" or "CoreHaven ▸ Plan drafting": what a focus id's text is for.</summary>
    public string GetMapFocusTitle(string focusId) => ArchMapFocus.TitleOf(CurrentArchitecture, focusId);

    /// <summary>Saves the focus text the next mapping calls of that project (or room) send (blank clears it). 0 tok.</summary>
    public void SetMapFocus(string focusId, string? text)
    {
        if (!IsArchitectureDagEnabled || _store.Current == null) return;
        _store.Commit(current => current == null ? null : ArchMapFocus.Set(current, focusId, text));
        StatusMessage = string.IsNullOrWhiteSpace(text)
            ? "Map focus cleared: the next map is fully automatic."
            : "Map focus saved: the next Map, Remap and Map the rest of it follow it.";
    }

    /// <summary>Starts a Forbid from subsystem <paramref name="sourceId"/>: the next selected subsystem is what it must not depend on.</summary>
    public void BeginForbid(string sourceId) => _edit.BeginForbid(sourceId);

    /// <summary>Starts a "Group with…" from project <paramref name="projectId"/>: the next project or group card is its partner.</summary>
    public void BeginGroupWith(string projectId) => _edit.BeginGroupWith(projectId);

    /// <summary>Takes project <paramref name="projectId"/> out of its group (a group left with one project dissolves).</summary>
    public void RemoveFromGroup(string projectId) => _edit.RemoveFromGroup(projectId);

    // ================================================================== Shell state

    private void RaiseShellCommandStates()
    {
        OnPropertyChanged(nameof(CanGoUp));
        _goUpCommand?.RaiseCanExecuteChanged();
        _showGraphCommand?.RaiseCanExecuteChanged();
        _showListCommand?.RaiseCanExecuteChanged();
        _showFlowCommand?.RaiseCanExecuteChanged();
        _showFilesCommand?.RaiseCanExecuteChanged();
    }

    /// <summary>Recomputes everything the shells show around the canvas (UI thread; after projections and commits).</summary>
    private void RefreshShellState()
    {
        if (!IsArchitectureDagEnabled || _disposed)
        {
            _breadcrumb = Array.Empty<ArchBreadcrumbItem>();
            _graphKind = ArchGraphKindBadge.None;
            _viewCaptionText = string.Empty;
            _primaryAction = null;
            _menuActions = Array.Empty<ArchActionItem>();
            _followUpActions = Array.Empty<ArchActionItem>();
            _legend = Array.Empty<ArchLegendItem>();
            Issues.Clear();
            _emptyState = new ArchEmptyState("Architecture map is off", "Turn on 'Enable Architecture DAG' in Settings to map this workspace.", null, null);
            RaiseShellProperties();
            SetInspector(ArchInspectorModel.Empty);
            return;
        }

        _breadcrumb = _navigation.BuildBreadcrumb();
        _graphKind = _shellBuilder.BuildGraphKindBadge();
        _viewCaptionText = _shellBuilder.BuildViewCaption();
        _primaryAction = _shellBuilder.BuildPrimaryAction();
        _menuActions = _shellBuilder.BuildMenuActions();
        _followUpActions = _shellBuilder.BuildFollowUpActions(_primaryAction);
        _legend = _shellBuilder.BuildLegend();
        var issues = _issuesBuilder.Build();
        Issues.Clear();
        foreach (var issue in issues) Issues.Add(issue);
        _emptyState = _shellBuilder.BuildEmptyState();
        RaiseShellProperties();
        SetInspector(BuildSelectionInspector());
    }

    private void RaiseShellProperties()
    {
        OnPropertyChanged(nameof(Breadcrumb));
        OnPropertyChanged(nameof(TaskLensText));
        OnPropertyChanged(nameof(GraphKindText));
        OnPropertyChanged(nameof(GraphKindToolTip));
        OnPropertyChanged(nameof(GraphKindHasLoops));
        OnPropertyChanged(nameof(ViewCaptionText));
        OnPropertyChanged(nameof(ViewCaptionShortText));
        OnPropertyChanged(nameof(PrimaryAction));
        OnPropertyChanged(nameof(MenuActions));
        OnPropertyChanged(nameof(FollowUpActions));
        OnPropertyChanged(nameof(FollowUpButtonText));
        OnPropertyChanged(nameof(HasFollowUpActions));
        OnPropertyChanged(nameof(Legend));
        OnPropertyChanged(nameof(IssueCount));
        OnPropertyChanged(nameof(HasIssues));
        OnPropertyChanged(nameof(IssuesChipText));
        OnPropertyChanged(nameof(EmptyStateTitle));
        OnPropertyChanged(nameof(EmptyStateText));
        OnPropertyChanged(nameof(EmptyStateAction));
        OnPropertyChanged(nameof(EmptyStateSecondaryAction));
        OnPropertyChanged(nameof(HasEmptyState));
        RaiseShellCommandStates();
    }

    private void SetInspector(ArchInspectorModel model)
    {
        model.ReadAloudText = _store.Current is not { } arch ? null
            : _navigation.SelectedEdgeId is { } edgeId ? ArchReadAloudText.ForEdge(arch, edgeId, ActiveSubsystemId)
            : _navigation.SelectedNodeId is { } nodeId
                ? ArchReadAloudText.ForNode(arch, nodeId, _navigation.ShownVertices.TryGetValue(nodeId, out var shown) ? shown : null)
                : null;
        _inspector = model;
        OnPropertyChanged(nameof(Inspector));
    }

    // ================================================================== Collaborator contracts

    bool IArchTabView.IsLive => !_disposed && IsArchitectureDagEnabled;
    bool IArchTabView.IsViewDirty => _projector.IsViewDirty;
    void IArchTabView.Notify(string propertyName) => OnPropertyChanged(propertyName);
    void IArchTabView.RequestReproject()
    {
        AnnounceRemoval(); // before the redraw replaces the cards
        _projector.RequestReproject();
    }
    void IArchTabView.RefreshShellState() => RefreshShellState();
    void IArchTabView.RefreshInspector() => SetInspector(BuildSelectionInspector());

    /// <summary>The selected edge's inspector, else the selected node's, else the view's overview.</summary>
    private ArchInspectorModel BuildSelectionInspector() =>
        _navigation.SelectedEdgeId is { } edgeId
            ? _inspectorBuilder.BuildEdge(edgeId)
            : _inspectorBuilder.Build(_navigation.SelectedNodeId);
    void IArchTabView.RaiseActivationRequested() => ActivationRequested?.Invoke();
    void IArchTabView.RaiseJumpToStaging() => JumpToStagingRequested?.Invoke();

    void IArchTabView.OnPickModeChanged()
    {
        OnPropertyChanged(nameof(PickModeText));
        OnPropertyChanged(nameof(IsPickMode));
        _cancelPickCommand?.RaiseCanExecuteChanged();
    }

    void IArchNodeActions.UseSeededScope() => _edit.UseSeededScope();

    void IArchNodeActions.MarkStepsStillCorrect(string subsystemId, IReadOnlyList<string> stepIds) =>
        _edit.MarkStepsStillCorrect(subsystemId, stepIds);
    void IArchNodeActions.MarkFilesNotInFlow(string subsystemId, IReadOnlyList<string> files) =>
        _edit.MarkFilesNotInFlow(subsystemId, files);

    private ArchTaskLens? _taskLens;
    private ICommand? _clearTaskLensCommand;

    /// <summary>The open task lens; see <see cref="ArchTaskLens"/>.</summary>
    public ArchTaskLens? TaskLens => _taskLens;
    public bool HasTaskLens => _taskLens != null;

    /// <summary>
    /// "Task 3 · Add buff intents: 2 steps lit here", "4 uncommitted files: 3 projects lit here", or, with nothing lit in
    /// the shown view, why (<see cref="ArchTaskLens.BannerText"/>). Raised again after every redraw.
    /// </summary>
    public string TaskLensText => _taskLens?.BannerText(ArchitectureGraph, _store.Current, ViewLevel, ActiveSubsystemId) ?? string.Empty;

    public ICommand ClearTaskLensCommand => _clearTaskLensCommand ??= new RelayCommand(() => SetTaskLens(null), () => HasTaskLens);

    public void ShowTaskLens(ArchTaskLens lens) => SetTaskLens(lens);

    private void SetTaskLens(ArchTaskLens? lens)
    {
        _taskLens = lens;
        OnPropertyChanged(nameof(TaskLens));
        OnPropertyChanged(nameof(HasTaskLens));
        OnPropertyChanged(nameof(TaskLensText));
        (ClearTaskLensCommand as RelayCommand)?.RaiseCanExecuteChanged();
        _projector.ApplyTaskLensInPlace();
    }
    void IArchNodeActions.OpenStepFiles(string stepId) => _navigation.OpenStepFiles(stepId);
    void IArchNodeActions.LocateInStaging(string nodeId) => _stagingLocator.LocateNode(nodeId);
    void IArchNodeActions.LocateStagedFile(string relativeFile) => _stagingLocator.LocateFile(relativeFile);

    void IArchNodeActions.ShowPlanTask(int taskNumber) => ShowPlanTask(taskNumber);

    /// <summary>
    /// The lens of the active plan's task <paramref name="taskNumber"/> (its footprint and its ghost cards lit), then its
    /// card in the Staging Area.
    /// </summary>
    internal void ShowPlanTask(int taskNumber)
    {
        if (_store.Current is { } arch && _hostBridge.GetActivePlanRecord() is { } plan &&
            plan.Tasks.FirstOrDefault(t => t.Order + 1 == taskNumber) is { } task)
        {
            var index = _store.ReverseIndexFor(arch);
            var perFile = (task.ExpectedFiles ?? Array.Empty<string>())
                .Concat(task.NewFiles ?? Array.Empty<string>())
                .Select(f => ArchSymbolUtilities.NormalizeRelativePath(f))
                .Where(f => f.Length > 0)
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .Select(f => (File: f, Chips: index.ResolveChipsForFile(f)))
                .ToList();
            var lit = new HashSet<string>(ArchTaskLens.Footprint(perFile), StringComparer.OrdinalIgnoreCase);
            foreach (var project in ArchPlannedProjects.From(plan, index).Where(p => p.TaskNumbers.Contains(taskNumber)))
            {
                lit.Add(Graph.ArchGhostVertex.IdPrefix + project.RootPath);
            }
            SetTaskLens(new ArchTaskLens(taskNumber, task.Title ?? $"Task {taskNumber}", lit, perFile));
        }
        _stagingLocator.LocatePlanTask(taskNumber);
    }
    IReadOnlyList<string> IArchNodeActions.StagedFilesOf(string nodeId) => _stagingLocator.StagedFilesOf(nodeId);
    Task IArchNodeActions.CopyMarkdownAsync() => CopyMarkdownAsync();

    /// <summary>Copies the shown view (Level 0, the open group or the open flow) as Markdown + Mermaid.</summary>
    internal async Task CopyMarkdownAsync()
    {
        if (_store.Current is not { } arch) return;
        string? text = ViewLevel switch
        {
            ArchViewLevel.Level1 => ActiveSubsystemId is { } sid ? ArchMarkdownExporter.ExportLevel1(arch, sid) : null,
            ArchViewLevel.Group => ArchMarkdownExporter.ExportLevel0(arch, ActiveGroupId),
            ArchViewLevel.Level0 => ArchMarkdownExporter.ExportLevel0(arch),
            _ => null
        };
        if (text == null) return;
        if (_clipboard == null)
        {
            StatusMessage = "Copy failed: no clipboard available.";
            return;
        }

        try
        {
            await _clipboard.SetTextAsync(text);
            StatusMessage = "Copied this view as Markdown + Mermaid.";
        }
        catch (Exception ex)
        {
            StatusMessage = $"Copy failed: {ex.Message}";
        }
    }
    Task IArchNodeActions.ShowUncommittedChangesAsync() => ShowUncommittedChangesAsync();

    /// <summary>
    /// Opens a lens on the files with uncommitted changes (staged, unstaged and untracked; 0 tok): the parts of the map
    /// they belong to stay lit, the rest dims, so after a session one glance shows where the work landed.
    /// </summary>
    internal async Task ShowUncommittedChangesAsync()
    {
        if (_disposed || _store.Current is not { } arch) return;
        string workspaceKey = arch.WorkspaceKey;
        string? root = arch.WorkspaceRoot ?? _hostBridge.WorkspaceRootPath;
        if (_git == null || string.IsNullOrWhiteSpace(root))
        {
            StatusMessage = "No git workspace to read the changes from.";
            return;
        }

        IReadOnlyList<string>? files = null;
        string? error = null;
        try
        {
            files = await _git.GetChangedFilesSinceAsync(root, baseCommitSha: null).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            error = $"Could not read the uncommitted changes: {ex.Message}";
        }

        // Back on the UI thread; the tab may be gone or showing another workspace by now.
        await _dispatcher.InvokeAsync(() =>
        {
            if (_disposed || _store.Current is not { } current ||
                !string.Equals(current.WorkspaceKey, workspaceKey, StringComparison.OrdinalIgnoreCase))
            {
                return;
            }
            if (error != null)
            {
                StatusMessage = error;
                return;
            }

            var index = _store.ReverseIndexFor(current);
            var perFile = files!
                .Select(f => ArchSymbolUtilities.NormalizeRelativePath(f))
                .Where(f => f.Length > 0)
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .Select(f => (File: f, Chips: index.ResolveChipsForFile(f)))
                .ToList();
            if (perFile.Count == 0)
            {
                // Nothing to light: an earlier lens would show a state that no longer exists.
                SetTaskLens(null);
                StatusMessage = "No uncommitted changes.";
                return;
            }
            SetTaskLens(new ArchTaskLens(0, ArchGraphProjector.Plural(perFile.Count, "uncommitted file"), ArchTaskLens.Footprint(perFile), perFile));
        });
    }

    void IArchNodeActions.RequestEdit(string nodeId)
    {
        if (EditRequestFor(nodeId) is { } request) EditRequested?.Invoke(request);
    }
    void IArchNodeActions.RequestQuickAsk(string nodeId) => QuickAskNodeRequested?.Invoke(nodeId);
    void IArchNodeActions.ForbidEdge(string sourceId, string targetId) => _edit.ForbidEdge(sourceId, targetId);
    void IArchNodeActions.RequestEdgeLabelEdit(string edgeId)
    {
        if (EdgeLabelEditRequestFor(edgeId) is { } request) EditRequested?.Invoke(request);
    }
    void IArchNodeActions.ToggleFlowEdgeErrorBranch(string edgeId) => _edit.ToggleFlowEdgeErrorBranch(edgeId);
    void IArchNodeActions.ToggleFlowEdgeParallel(string edgeId) => _edit.ToggleFlowEdgeParallel(edgeId);
    Task IArchNodeActions.DeleteFlowEdgeAsync(string edgeId) => DeleteFlowEdgeAsync(edgeId);
    Task IArchNodeActions.LocateAnchorAsync(string relativeFilePath, string symbolPath) =>
        _navigation.LocateAnchorInEditorAsync(relativeFilePath, symbolPath);
}
