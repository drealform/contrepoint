using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Threading.Tasks;
using System.Windows.Input;
using WonderBuild.Architecture;
using WonderBuild.Presentation.Architecture.Graph;
using WonderBuild.Presentation.Staging.ViewModels.Graph;

namespace WonderBuild.Presentation.Architecture;

/// <summary>
/// What a running paid map call maps inside its project, so the cards for it in the flow view show the call (the project
/// card shows every map call). Map this area: <see cref="AreaId"/>. Remap this room: <see cref="RoomFlowId"/> (its door
/// or Flows overview card, the room step standing for it, and the room's own steps). Expand into a room: the step and
/// the neighbours taken in (<see cref="StepIds"/>). Map the rest and Map the called files: the files sent
/// (<see cref="Files"/>), shown on the unmapped-area cards that hold any of them.
/// </summary>
public sealed record ArchMappingScope(
    string? AreaId = null,
    string? RoomFlowId = null,
    IReadOnlyList<string>? StepIds = null,
    IReadOnlyCollection<string>? Files = null);

/// <summary>
/// What the Architecture tab's collaborators read and set on the bindable facade (<see cref="ArchTabViewModel"/>):
/// its view state, status, collections and commands, plus the few redraw and notification hooks. UI thread only.
/// </summary>
/// <summary>
/// The tab's navigation (<see cref="ArchNavigation"/>) as the code that runs commands sees it: the only way the shown
/// view (level, project, group, flow, focus) changes, so each change also cancels or starts what goes with it.
/// </summary>
internal interface IArchViewNavigator
{
    /// <summary>The flow (room) shown now.</summary>
    string? ActiveFlowId { get; }

    /// <summary>The selected node.</summary>
    string? SelectedNodeId { get; }

    /// <summary>Narrows the open project's map to one flow (null: all); redraws.</summary>
    void ShowFlow(string? flowId);

    /// <summary>
    /// Narrows the open project's map to <paramref name="flowId"/> with <paramref name="stepId"/> selected when drawn;
    /// <paramref name="blink"/> also brings the step into view and blinks it (Go to from a ghost step).
    /// </summary>
    void OpenRoom(string flowId, string? stepId, bool blink = false);

    /// <summary>Selects <paramref name="nodeId"/> (null: nothing) in the shown view.</summary>
    void SetSelection(string? nodeId);

    /// <summary>The project's flow (Level 1) becomes the shown view; the caller redraws (a paid call's result).</summary>
    void EnterFlow(string subsystemId);

    /// <summary>The workspace map (Level 0), nothing open; the caller redraws.</summary>
    void ShowWorkspace();
}

internal interface IArchTabView
{
    /// <summary>False once the tab is disposed or the feature is switched off.</summary>
    bool IsLive { get; }
    bool IsArchitectureDagEnabled { get; }
    bool IsTabActive { get; }

    /// <summary>True when a redraw was skipped while the tab was hidden.</summary>
    bool IsViewDirty { get; }

    ArchViewLevel ViewLevel { get; set; }
    string? ActiveSubsystemId { get; set; }
    string? ActiveGroupId { get; set; }
    ArchCanvasFilterMode FilterMode { get; }

    /// <summary>True while any refresh or paid call holds the busy flag (see <see cref="BeginBusy"/>).</summary>
    bool IsBusy { get; }

    /// <summary>
    /// Takes a hold on the busy flag (UI thread); every hold is released by one <see cref="EndBusy"/>. Counted, so a
    /// refresh that ends while a paid call runs does not clear the flag under it.
    /// </summary>
    void BeginBusy();

    void EndBusy();

    /// <summary>
    /// The editor answered with no files and is asked again shortly: the tab says it is waiting instead of offering a
    /// refresh, since nothing is built or saved from an empty answer anyway.
    /// </summary>
    bool IsWaitingForEditor { get; set; }

    /// <summary>What a running paid call is doing and on which model ("Mapping Core flow · Fast-Model"); null otherwise.</summary>
    string? BusyText { get; set; }

    /// <summary>The subsystem a running Map flow call is for; null otherwise.</summary>
    string? MappingSubsystemId { get; set; }

    /// <summary>What inside that subsystem the running map call maps, so the flow view's cards for it show the call; null otherwise.</summary>
    ArchMappingScope? MappingScope { get; set; }

    /// <summary>
    /// The last paid call that failed or timed out (a red hint at the top of the Hints list, the chip and the status line
    /// in red); cleared when the next paid call starts or the hint is dismissed.
    /// </summary>
    ArchLlmFailure? LlmFailure { get; set; }

    /// <summary>The open task lens (one plan task's footprint lit, the rest dimmed); null when none.</summary>
    ArchTaskLens? TaskLens { get; }

    void ShowTaskLens(ArchTaskLens lens);
    string StatusMessage { get; set; }
    string? GitBaselineNotice { get; set; }
    bool CanResyncBaseline { get; set; }
    bool IsRunningExactCheck { get; set; }
    bool CanRefineSubsystems { get; set; }
    string? UngroupedHintText { get; set; }

    StagingGraph? ArchitectureGraph { get; set; }

    /// <summary>The view shown now (<see cref="ArchTabViewModel.ViewIdentity"/>).</summary>
    ArchViewIdentity ViewIdentity { get; }

    /// <summary>How the view changed with the last redraw; set with <see cref="ArchitectureGraph"/>.</summary>
    ArchViewTransition? ViewTransition { get; set; }
    ObservableCollection<ArchSubsystemVertex> FoundationSubsystems { get; }
    ObservableCollection<ArchSubsystemVertex> TestSuiteSubsystems { get; }
    ObservableCollection<ArchLinearSpecItem> LinearSpecItems { get; }
    ObservableCollection<ArchDivergenceEdge> ActiveDivergences { get; }
    ObservableCollection<ArchForbiddenRuleItem> ForbiddenRules { get; }

    IReadOnlyList<ArchBreadcrumbItem> Breadcrumb { get; }
    string ViewCaptionText { get; }
    ArchActionItem? PrimaryAction { get; }
    ObservableCollection<ArchIssueItem> Issues { get; }
    string IssuesChipText { get; }

    ICommand NavigateToLevel0Command { get; }
    ICommand RefreshCommand { get; }
    ICommand ResetLayoutCommand { get; }
    ICommand AutoGroupCommand { get; }
    ICommand RefineSubsystemsCommand { get; }
    ICommand SetFilterAllCommand { get; }

    /// <summary>Raises PropertyChanged for <paramref name="propertyName"/>.</summary>
    void Notify(string propertyName);
    void RaiseCommandStates();

    /// <summary>Redraws the canvas now, or marks it dirty while the tab is hidden.</summary>
    void RequestReproject();

    /// <summary>Links › Busy hidden: the projection hides busy cards' minor links (<see cref="ArchBusyLinks"/>).</summary>
    bool HideBusyLinks { get; }

    /// <summary>Recomputes everything the shells show around the canvas.</summary>
    void RefreshShellState();

    /// <summary>Rebuilds the inspector of the selected node.</summary>
    void RefreshInspector();

    /// <summary>The pick-mode text or source changed.</summary>
    void OnPickModeChanged();

    void PopulateStagingArchChips(StagingGraph? stagingGraph);
    void RaiseActivationRequested();
    void RaiseJumpToStaging();
}

/// <summary>The user operations the inspector, issues and menus bind their actions to (implemented by the facade).</summary>
internal interface IArchNodeActions
{
    /// <summary>"Still correct" (0 tok): the steps' code as it is now becomes their baseline.</summary>
    void MarkStepsStillCorrect(string subsystemId, IReadOnlyList<string> stepIds);

    /// <summary>"Not part of the flow" (0 tok): the project's new files stop counting as unmapped.</summary>
    void MarkFilesNotInFlow(string subsystemId, IReadOnlyList<string> files);

    void OpenNode(string nodeId);
    void OpenGroup(string groupId);
    void ZoomInSubsystem(string subsystemId);
    void OpenStructuralView(string subsystemId);
    void TogglePinGroup(string groupId);
    void TogglePinScope(string nodeId);

    /// <summary>Pins every step of a room into the run scope, or unpins them all when all are pinned.</summary>
    void TogglePinRoom(string subsystemId, string flowId);

    /// <summary>Goes into a room of the open project (<paramref name="stepId"/> selected when drawn).</summary>
    void OpenRoom(string flowId, string? stepId);

    /// <summary>Remove this room: asks in a dialog, then removes it.</summary>
    Task RemoveRoomAsync(string subsystemId, string flowId);

    /// <summary>Remove flow map: asks in a dialog, then unmaps the project.</summary>
    Task RemoveFlowMapAsync(string subsystemId);

    /// <summary>Plan here / Task here: focuses the next Plan (or Task) run on the node (one-shot, never stored).</summary>
    void FocusNextRunOn(string nodeId, bool asTask);
    void Ungroup(string groupId);
    void ToggleFoundationTier(string subsystemId);
    void BeginForbid(string sourceId);
    void BeginGroupWith(string projectId);
    void RemoveFromGroup(string projectId);
    void AllowDivergenceEdge(ArchDivergenceEdge divergence);
    void ForbidDivergenceEdge(ArchDivergenceEdge divergence);
    void UnforbidEdge(string edgeKey);
    void UseSeededScope();

    /// <summary>Opens the Files view focused on a step: its files plus the files they use or are used by.</summary>
    void OpenStepFiles(string stepId);

    /// <summary>Opens the Staging Area on the node's staged files (outlined for a few seconds, the view brought to them).</summary>
    void LocateInStaging(string nodeId);

    /// <summary>Opens the Staging Area on one staged file (workspace-relative).</summary>
    void LocateStagedFile(string relativeFile);

    /// <summary>
    /// Show task (a ghost card): the active plan's task <paramref name="taskNumber"/> gets its lens on the map and its
    /// card in the Staging Area is brought into view.
    /// </summary>
    void ShowPlanTask(int taskNumber);

    /// <summary>The staged files that land on the node (a group: on any of its members), sorted.</summary>
    IReadOnlyList<string> StagedFilesOf(string nodeId);

    /// <summary>Copies the current view as Markdown + Mermaid to the clipboard (0 tok).</summary>
    Task CopyMarkdownAsync();

    /// <summary>Opens a lens on the files with uncommitted changes (0 tok).</summary>
    Task ShowUncommittedChangesAsync();

    /// <summary>Asks the shell to open its editor for the node (inspector "Rename / edit note…").</summary>
    void RequestEdit(string nodeId);

    /// <summary>Asks the host to open Quick Ask about the node (or an edge, by its <see cref="ArchEdgeIds"/> id).</summary>
    void RequestQuickAsk(string nodeId);

    /// <summary>Marks the Level 0 dependency as one to avoid (a hint, never a block).</summary>
    void ForbidEdge(string sourceId, string targetId);

    /// <summary>Asks the shell to open its label editor for a flow transition.</summary>
    void RequestEdgeLabelEdit(string edgeId);

    void ToggleFlowEdgeErrorBranch(string edgeId);

    /// <summary>Flips whether the transition runs in parallel (<see cref="WonderBuild.Architecture.ArchStepEdge.IsParallel"/>).</summary>
    void ToggleFlowEdgeParallel(string edgeId);

    /// <summary>Remove edge: asks in a dialog, then removes the transition.</summary>
    Task DeleteFlowEdgeAsync(string edgeId);

    Task LocateAnchorAsync(string relativeFilePath, string symbolPath);
}
