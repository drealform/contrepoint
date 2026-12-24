#nullable enable
using WonderBuild.Presentation.Segments;
using WonderBuild.Core.Configuration;
using WonderBuild.Core.History;
using WonderBuild.Core.Ipc;
using WonderBuild.Core.Ipc.Contracts;
using WonderBuild.Core.Llm;
using WonderBuild.Core.Llm.Schemas;
using WonderBuild.Core.Orchestration.Pipelines;
using WonderBuild.Core.Orchestration.Schemas;
using WonderBuild.Presentation.Common.Abstractions;
using WonderBuild.Presentation.Staging.Common;
using WonderBuild.Presentation.Staging.Coordination;
using WonderBuild.Presentation.Staging.Services;

namespace WonderBuild.Presentation.Staging.ViewModels.Components;

/// <summary>
/// The staging area the UI binds to. It owns the graph's lifecycle (loading, draft, build, restore, snapshot) and the
/// engine's events, and hands everything else to the collaborators in <c>Coordination/</c>: the task's state
/// (<see cref="TaskStagingSession"/>), user actions, synthesis results, alternative branches, Ask answers and node
/// decorations.
/// </summary>
public sealed partial class StagingAreaCoordinatorViewModel : ViewModelBase, IMutationGraphActionHandler, IStagingAreaCoordinator
{
    private readonly IUiDispatcher _dispatcher;
    private readonly IStagingGraphBuilder _graphBuilder;
    private readonly IStagingBranchSynthesisService _branchSynthesisService;
    private readonly IAgentProfileProvider _agentConfig;
    private readonly ITextViewerService? _textViewer;
    private readonly IClipboardService _clipboard;
    private readonly ICueSoundPlayer? _cueSounds;
    private readonly IDiagnosticsLogSink? _logSink;
    private readonly IMutationStagingDispatcher? _stagingDispatcher;
    private readonly WonderBuild.Presentation.Abstractions.IUserConfirmationService? _confirmation;

    private readonly DirectApplyLimitDecorator _directApplyLimit;
    private readonly IReadOnlyList<IVertexDecorator> _decorators;

    // Every session; only the selected one reaches the view (its graph, status line and queue-changed event).
    private readonly IStagingSessions _sessions;

    // The selected session, its collaborators and its events; the collaborators of every other session too.
    private readonly SelectedSessionTracker _selected;

    // The session's graph (the current change set, an answer, the spinner) is the one all staging logic works on.
    // The views show StagingGraph: that graph, or the plan graph while a plan is shown.
    private readonly PlanGraphOverlay _planOverlay;

    // Every session's own events, shown or not, with the run target each one is reported with (SessionStateChanged).
    private readonly Dictionary<TaskStagingSession, SessionWatch> _watched = new();
    private readonly object _watchLock = new();

    // Selected sessions no longer needed (RemoveRun), each with the run it held then: removed once another one is selected.
    private readonly Dictionary<TaskStagingSession, Guid> _removeWhenLeft = new();

    // Shows a live run's session the way opening its task does (set by the app; PlanGraphLink).
    private Func<Guid, Task>? _showLiveRun;

    public event Action? OnMutationQueueStateChanged;
    public event Action<IStagingRunTarget>? SessionStateChanged;
    public event Action? SelectedSessionChanged;
    /// <summary>The shown change set's Revise: the same task again, changed as the note says.</summary>
    public event Action<string>? RevisionRequested;

    /// <summary>
    /// The shown change set's Regenerate: the same task run again from the start, its change set made anew (with
    /// <c>true</c>, without the changes of the tasks it needs that are not on disk yet).
    /// </summary>
    public event Action<bool>? RegenerateRequested;

    /// <summary>Quick Ask about a change, or about the change set (null).</summary>
    public event Action<ScopedMutationId?>? QuickAskRequested;
    public event Action<string>? StatusReported;
    public event Action<IMutationVertexProjection>? MutationFocusRequested;
    public event Action<MutationItemState>? ItemStateChanged;
    public event Action<MutationItemState?>? ArmedItemChanged;
    public event Action<IReadOnlyList<string>>? HydrationFilesRequested;
    public event Action? ChangeSetSettled;
    public event Action? FixErrorsRequested;
    public event Action<IPlanTaskNode>? PlanTaskFocusRequested;

    public StagingAreaCoordinatorViewModel(
        IUiDispatcher dispatcher,
        IStagingSessions sessions,
        IStagingGraphBuilder graphBuilder,
        IStagingBranchSynthesisService branchSynthesisService,
        IAgentProfileProvider agentConfig,
        IClipboardService clipboard,
        ICodeHighlightingService codeHighlighter,
        IUserSettingsSource settings,
        IDiagnosticsLogSink? logSink = null,
        ITextViewerService? textViewer = null,
        DirectApplyGate? directApplyGate = null,
        ICueSoundPlayer? cueSounds = null,
        IPlanTaskSnapshotSource? planSnapshots = null,
        IMutationStagingDispatcher? stagingDispatcher = null,
        WonderBuild.Presentation.Abstractions.IUserConfirmationService? confirmation = null)
    {
        _dispatcher = dispatcher ?? throw new ArgumentNullException(nameof(dispatcher));
        _settings = settings ?? throw new ArgumentNullException(nameof(settings));
        _graphBuilder = graphBuilder ?? throw new ArgumentNullException(nameof(graphBuilder));
        _branchSynthesisService = branchSynthesisService ?? throw new ArgumentNullException(nameof(branchSynthesisService));
        _agentConfig = agentConfig ?? throw new ArgumentNullException(nameof(agentConfig));
        _clipboard = clipboard ?? throw new ArgumentNullException(nameof(clipboard));
        ArgumentNullException.ThrowIfNull(codeHighlighter);
        _sessions = sessions ?? throw new ArgumentNullException(nameof(sessions));
        _textViewer = textViewer;
        _cueSounds = cueSounds;
        _logSink = logSink;
        _stagingDispatcher = stagingDispatcher;
        _confirmation = confirmation;

        _directApplyLimit = new DirectApplyLimitDecorator(directApplyGate ?? DirectApplyGate.Shared, _dispatcher,
            () => _settings.Current.LimitDirectApply);
        _decorators = new IVertexDecorator[] { new ToolChangeMarkerDecorator(), _directApplyLimit };
        // INVARIANT: a plan display change touches only the shown graph, never the queue, so it raises no queue event.
        _planOverlay = new PlanGraphOverlay(planSnapshots, _dispatcher, NotifyGraphChanged,
            OpenPlanTask, task => SessionOf(task)?.Graph, ToggleBookmark, _graphBuilder, _settings, InspectMutation);

        _selected = new SelectedSessionTracker(sessions, CreateServices);
        _selected.Switched += OnSelectedSessionSwitched;
        _selected.GraphReplaced += OnSessionGraphReplaced;
        _selected.Settled += OnSessionSettled;
        _selected.ArmedItemChanged += OnWorkflowArmedItemChanged;

        // Subscribed before the existing sessions are read, so a session created meanwhile is not missed (Watch skips repeats).
        _sessions.Created += Watch;
        _sessions.Removed += OnSessionRemoved;
        _sessions.SelectedChanged += OnSelectionLeft;
        foreach (var session in _sessions.All) Watch(session);
        _settings.SettingsChanged += OnSettingsChanged;
    }

    // ================= STATE =================

    public IMutationWorkflowEngine WorkflowEngine => Session.Engine;
    public IMutationQueueStore QueueStore => Session.Queue;
    public IReadOnlyList<MutationVertex> OrderedMutationQueue => Session.ActiveQueue;
    IReadOnlyList<IMutationVertexProjection> IStagingAreaCoordinator.OrderedMutationQueue => Session.ActiveQueue;
    public MutationVertex? GetNextPendingMutation() => Session.Queue.GetNextPending();
    IMutationVertexProjection? IStagingAreaCoordinator.GetNextPendingMutation() => Session.Queue.GetNextPending();
    public MutationItemState? CurrentlyArmedItem => Session.Engine.CurrentlyArmedItem;
    public ChangeSet? CurrentChangeSet => Session.ChangeSet;
    public bool IsEditorBusy => Session.Engine.IsArming || Session.Engine.IsApplying;
    public bool HasArmedMutations => OrderedMutationQueue.Any(m => m.State is MutationState.Active or MutationState.Copied);
    object? IStagingAreaCoordinator.StagingGraph => StagingGraph;
    object? IStagingAreaCoordinator.ChangeSetGraph => Session.Graph;

    /// <summary>What the views show: the plan graph while a plan is shown, otherwise the session's own graph.</summary>
    public StagingGraph? StagingGraph => _planOverlay.Display ?? Session.Graph;

    public IPlanGraphSource? ShownPlan => _planOverlay.Plan;

    public void ShowPlan(IPlanGraphSource? plan) => _dispatcher.Invoke(() => _planOverlay.Show(plan));

    public void SetLiveRunSelector(Func<Guid, Task> showRun) => _showLiveRun = showRun ?? throw new ArgumentNullException(nameof(showRun));

    /// <summary>What the models produced for the current Task and what the tool changed in it.</summary>
    public TaskModelOutput CurrentModelOutput => Session.ModelOutput.Current;

    /// <summary>
    /// The graph orientation the user picked for the shown plan, or for the shown task when no plan is shown; null lets
    /// the view choose what fits. A view reads it whenever <see cref="StagingGraph"/> changes; a change notification is
    /// raised only for the user's own pick.
    /// </summary>
    public StagingLayoutOrientation? PreferredGraphOrientation =>
        _planOverlay.Plan is { } plan ? ParseOrientation(plan.GraphLayoutOrientation) : Session.PreferredOrientation;

    /// <summary>
    /// The user picked an orientation: while a plan is shown it is the plan's (kept across its tasks and saved on the
    /// plan); otherwise it is kept for the task and saved with its snapshot.
    /// </summary>
    public void SetPreferredGraphOrientation(StagingLayoutOrientation? orientation) =>
        _dispatcher.Invoke(() =>
        {
            if (PreferredGraphOrientation == orientation) return;

            if (_planOverlay.Plan is { } plan)
            {
                plan.SetGraphLayoutOrientation(orientation?.ToString());
                OnPropertyChanged(nameof(PreferredGraphOrientation));
                return;
            }

            Session.PreferredOrientation = orientation;
            OnPropertyChanged(nameof(PreferredGraphOrientation));
            OnMutationQueueStateChanged?.Invoke();
            RaiseSessionStateChanged(Session);
        });

    /// <summary>
    /// Bookmarks <paramref name="change"/>, moving the bookmark from any other change, or removes it when it is the
    /// bookmarked one. Like the graph direction: while a plan is shown there is one across all its tasks, kept on the
    /// plan; otherwise one in the task, saved with its snapshot.
    /// </summary>
    public void ToggleBookmark(MutationVertex change)
    {
        ArgumentNullException.ThrowIfNull(change);
        _dispatcher.Invoke(() =>
        {
            if (_planOverlay.Plan is { } plan)
            {
                if (_planOverlay.TaskOf(change) is not { } task) return;
                bool isMarked = plan.BookmarkedChange?.Marks(task.Id, change.ScopedId) == true;
                plan.SetBookmarkedChange(isMarked ? null : PlanChangeBookmark.For(task.Id, change.ScopedId));
                _planOverlay.ApplyBookmarks();
                return;
            }

            if (!Session.AllMutationVertices().Contains(change)) return;
            Session.BookmarkedChange = Session.BookmarkedChange == change.ScopedId ? null : change.ScopedId;
            RefreshBookmarks();
            OnMutationQueueStateChanged?.Invoke();
            RaiseSessionStateChanged(Session);
        });
    }

    /// <summary>Shows on the cards the bookmark of what is shown: the plan's, or the shown task's own.</summary>
    private void RefreshBookmarks()
    {
        if (_planOverlay.Plan != null) _planOverlay.ApplyBookmarks();
        else ChangeBookmarks.Mark(Session.AllMutationVertices(), Session.BookmarkedChange);
    }

    /// <summary>A saved orientation name (any case); null, empty, unknown text or an undefined number give null.</summary>
    private static StagingLayoutOrientation? ParseOrientation(string? saved) =>
        Enum.TryParse(saved, ignoreCase: true, out StagingLayoutOrientation parsed) && Enum.IsDefined(parsed) ? parsed : null;

    // ================= GRAPH LIFECYCLE =================

    /// <summary>
    /// Addresses one session for a run: the pipeline's calls, landing in <paramref name="session"/> whether or not it is
    /// shown. The members of the same name on this view model are the selected session's.
    /// </summary>
    public IStagingRunTarget ForSession(TaskStagingSession session)
    {
        ArgumentNullException.ThrowIfNull(session);
        if (!_sessions.All.Contains(session)) throw new ArgumentException("The session is not one of the staging sessions.", nameof(session));
        return new SessionRunTarget(this, session);
    }

    public Guid? SelectedRunId => Session.RunId;

    public RunDisplayState SelectedDisplay => Session.Display;

    public IStagingRunTarget BeginRun(Guid runId, Guid? planTaskId, bool inOwnSession)
    {
        var session = inOwnSession ? _sessions.Create() : Session;
        session.BindRun(runId, planTaskId);
        return ForSession(session);
    }

    public IStagingRunTarget? ForRun(Guid runId) => _sessions.Find(runId) is { } session ? ForSession(session) : null;

    public bool SelectRun(Guid runId) =>
        _sessions.Select(_sessions.Find(runId) ?? throw new InvalidOperationException($"No live staging session holds run {runId}."));

    public void RemoveRun(Guid runId)
    {
        if (_sessions.Find(runId) is not { } session) return;
        if (_sessions.Remove(session)) return;

        // The selected session stays on screen until the user moves away from it.
        lock (_watchLock) _removeWhenLeft[session] = runId;
    }

    /// <summary>A session left behind that was no longer needed goes, unless a new run took it over meanwhile.</summary>
    private void OnSelectionLeft(SessionSelectionChange change)
    {
        Guid run;
        lock (_watchLock)
        {
            if (!_removeWhenLeft.Remove(change.Previous, out run)) return;
        }

        if (change.Previous.RunId is not { } held || held == run) _sessions.Remove(change.Previous);
    }

    public void Clear() => Clear(Session);

    public void ClearAndReleaseRun()
    {
        // Released first, so the cleared state is never announced as the run's own.
        Session.ReleaseRun();
        Clear(Session);
    }

    public void ShowLoadingGraph() => ShowLoadingGraph(Session);

    private readonly IUserSettingsSource _settings;

    /// <summary>Shows the plan's root (challenge level and notes) while the plan is still streaming.</summary>
    public void MountDraftChangeSetRoot(DraftChangeSetRootPayload draft) => MountDraftChangeSetRoot(Session, draft);

    public void BuildInitialGraph(TaskOutlineSchema outline) => BuildInitialGraph(ChangeSetMapper.ToDomain(outline));

    public void BuildInitialGraph(ChangeSet plan) => BuildInitialGraph(Session, plan);

    public void RestoreGraphSnapshot(TaskGraphSnapshot snapshot)
    {
        ArgumentNullException.ThrowIfNull(snapshot);

        _dispatcher.Invoke(() =>
        {
                var graph = Session.Load(snapshot.ChangeSet, () => _graphBuilder.BuildGraph(snapshot.ChangeSet, ActionsFor(Session)), restoring: true);
            StagingGraphSnapshotHandler.Restore(graph, snapshot, Session.Queue);
            Session.ModelOutput.Set(snapshot.ModelOutput);
            Session.LastAgentResponse = snapshot.RawAgentResponse;
            Session.PreferredOrientation = ParseOrientation(snapshot.LayoutOrientation);
            Session.BookmarkedChange = snapshot.BookmarkedChange;
            Show(Session, graph);
        });
    }

    public TaskGraphSnapshot? CaptureGraphSnapshot(string? rawAgentResponse = null) => CaptureGraphSnapshot(Session, rawAgentResponse);

    /// <summary>Ends a run: a run that never produced a plan clears the graph; otherwise nothing is left generating.</summary>
    public void FinalizeExecution() => FinalizeExecution(Session);

    public ChangeSet? AcceptPayload(
        object payload,
        IReadOnlyList<string>? hydratedFiles = null,
        IReadOnlyList<KeptChatHandle>? keptChats = null,
        Func<string, bool>? isOutsideScope = null) =>
        ForSession(Session).AcceptPayload(payload, hydratedFiles, keptChats, isOutsideScope);

    /// <summary>Shows the correction pass result on the plan root and marks the changes whose files gained errors.</summary>
    public void ShowCorrection(CorrectionStatus status)
    {
        ArgumentNullException.ThrowIfNull(status);
        _dispatcher.Invoke(() =>
        {
            if (Session.Graph?.Vertices.OfType<ChangeSetRootVertex>().FirstOrDefault() is not { } root) return;

            root.FixErrorsCommand ??= new RelayCommand(() => FixErrorsRequested?.Invoke());
            root.NewErrorCount = status.Errors.Count;
            root.NewErrorsToolTip = string.Join(Environment.NewLine, status.Errors.Take(8).Select(FormatError))
                                    + (status.Errors.Count > 8 ? $"{Environment.NewLine}(+{status.Errors.Count - 8} more)" : string.Empty);
            root.CorrectionState = status.State;

            foreach (var vertex in OrderedMutationQueue)
            {
                vertex.NewErrorsText = string.Join("\n", status.Errors.Where(e => SamePath(e.FilePath, vertex.FilePath)).Select(FormatError));
            }
        });
    }

}
