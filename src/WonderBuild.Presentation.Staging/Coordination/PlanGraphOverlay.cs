using WonderBuild.Core.Configuration;
using QuikGraph;
using WonderBuild.Core.Models;
using WonderBuild.Presentation.Abstractions;
using WonderBuild.Presentation.Common;
using WonderBuild.Presentation.Staging.Services;
using WonderBuild.Presentation.Staging.ViewModels.Graph;

namespace WonderBuild.Presentation.Staging.Coordination;

/// <summary>
/// Puts a plan in the staging graph (docs/plan-feature.md, step 1.9): the plan root with its challenges, a node per
/// task with its <c>needs</c> as edges, and under a task's node its change set: a generating or staged task's live one
/// (the graph of its own staging session, followed as it changes; step 2.4) or a settled task's saved one, read-only.
/// The staging area keeps each session's own graph for its logic; this builds the graph the views show while a plan is
/// shown. A rebuild keeps the view state of the plan's own nodes (read marks, Show Minor, a task's expansion).
/// </summary>
internal sealed class PlanGraphOverlay
{
    private const string PlanEdgeColor = PlanColors.Accent;

    private readonly IPlanTaskSnapshotSource? _snapshots;
    private readonly IUiDispatcher _dispatcher;
    private readonly Action _displayChanged;
    private readonly Action<IPlanTaskNode> _openTask;
    private readonly Func<IPlanTaskNode, StagingGraph?> _liveGraphOf;
    private readonly Action<MutationVertex> _toggleBookmark;
    private readonly Action<MutationVertex>? _inspectMutation;

    // Expanded or collapsed by the user; a task with no entry shows its changes only while it is the active one.
    // INVARIANT: kept for the app's lifetime (task ids are unique across plans, and a revision keeps the ids of the
    // tasks it pins): hiding the plan or showing another one never resets the user's choice.
    private readonly Dictionary<Guid, bool> _expansion = new();
    private readonly Dictionary<Guid, StagingGraph> _settledRuns = new();
    private readonly HashSet<Guid> _loadingRuns = new();

    // Runs with no readable saved change set (none saved, or the read failed): not read again on every recompose.
    // Expanding the task tries once more.
    private readonly HashSet<Guid> _missingRuns = new();
    private readonly List<PlanTaskVertex> _taskVertices = new();

    // The change sets nested in the display (live sessions' and saved ones), followed while nested: a live one is edited
    // in place by its session, a saved one changes its view state (Show Minor adds the hidden challenges).
    private readonly List<StagingGraph> _nested = new();

    // Read marks on the plan's own nodes (root, its challenges hub and cards, task nodes), which every recompose builds
    // anew; reset when another plan is shown (S1).
    private readonly Dictionary<string, bool> _readMarks = new();

    private IPlanGraphSource? _plan;
    private StagingGraph? _display;
    private readonly IStagingGraphBuilder _graphBuilder;
    private readonly IUserSettingsSource _settings;

    // Show Minor on the plan's own challenges hub, which every recompose builds anew; reset when another plan is shown.
    private bool _rootShowMinor;

    /// <param name="liveGraphOf">The graph of a generating or staged task's own live staging session; null when none holds it.</param>
    /// <param name="toggleBookmark">Bookmarks a change of a settled task's saved change set (shown read-only).</param>
    public PlanGraphOverlay(
        IPlanTaskSnapshotSource? snapshots,
        IUiDispatcher dispatcher,
        Action displayChanged,
        Action<IPlanTaskNode> openTask,
        Func<IPlanTaskNode, StagingGraph?> liveGraphOf,
        Action<MutationVertex> toggleBookmark,
        IStagingGraphBuilder graphBuilder,
        IUserSettingsSource settings,
        Action<MutationVertex>? inspectMutation = null)
    {
        _settings = settings ?? throw new ArgumentNullException(nameof(settings));
        _graphBuilder = graphBuilder ?? throw new ArgumentNullException(nameof(graphBuilder));
        _toggleBookmark = toggleBookmark ?? throw new ArgumentNullException(nameof(toggleBookmark));
        _inspectMutation = inspectMutation;
        _openTask = openTask ?? throw new ArgumentNullException(nameof(openTask));
        _liveGraphOf = liveGraphOf ?? throw new ArgumentNullException(nameof(liveGraphOf));
        _snapshots = snapshots;
        _dispatcher = dispatcher ?? throw new ArgumentNullException(nameof(dispatcher));
        _displayChanged = displayChanged ?? throw new ArgumentNullException(nameof(displayChanged));
    }

    public IPlanGraphSource? Plan => _plan;

    /// <summary>The graph to show; null when no plan is shown (the staging area's own graph is shown then).</summary>
    public StagingGraph? Display => _plan == null ? null : _display;

    /// <summary>Shows <paramref name="plan"/> (null hides the plan). Notifies the views.</summary>
    public void Show(IPlanGraphSource? plan)
    {
        if (!ReferenceEquals(_plan, plan))
        {
            if (_plan != null)
            {
                _plan.StructureChanged -= OnStructureChanged;
                _plan.TaskRemovedByUser -= OnTaskRemovedByUser;
            }
            if (plan == null || _plan?.PlanId != plan.PlanId)
            {
                _settledRuns.Clear();
                _loadingRuns.Clear();
                _missingRuns.Clear();
                _readMarks.Clear();
                _display = null; // its read marks are another plan's
                _rootShowMinor = false;
            }

            _plan = plan;
            if (_plan != null)
            {
                _plan.StructureChanged += OnStructureChanged;
                _plan.TaskRemovedByUser += OnTaskRemovedByUser;
            }
        }

        Recompose();
        _displayChanged();
    }

    /// <summary>
    /// A staging session replaced its graph (a run started, its change set arrived, a restore). Recomposes when the plan
    /// is shown and <paramref name="planTaskId"/> is one of its tasks, or always when <paramref name="planTaskId"/> is
    /// null; true when it did. The caller notifies the views.
    /// </summary>
    public bool LiveGraphReplaced(Guid? planTaskId)
    {
        if (_plan is not { } plan) return false;
        if (planTaskId is { } id && !plan.TaskNodes.Any(t => t.Id == id)) return false;

        Recompose();
        return true;
    }

    private void OnTaskRemovedByUser(Guid taskId)
    {
        if (_display is { } display && _taskVertices.FirstOrDefault(v => v.Task.Id == taskId) is { } vertex && display.ContainsVertex(vertex))
        {
            display.AnnounceRemovedByUser(new IStagingVertex[] { vertex });
        }
    }

    private void OnStructureChanged() => _dispatcher.Invoke(() =>
    {
        Recompose();
        _displayChanged();
    });

    // --- Composing ---

    private void Recompose()
    {
        KeepReadMarks();
        foreach (var vertex in _taskVertices) vertex.Unbind();
        _taskVertices.Clear();
        foreach (var nested in _nested) Follow(nested, false);
        _nested.Clear();
        if (_plan is not { } plan)
        {
            _display = null;
            return;
        }

        var graph = new StagingGraph();
        var root = new PlanGoalVertex(plan);
        graph.AddVertex(root);
        StagingGraphBuilder.BuildChallengesLayer(graph, root, plan.RootChallenges, challenge => new StagingGraphBuilder.ChallengeAction(
            new RelayCommand(() => plan.OnChallengeChosen(challenge)),
            IsAlternative(challenge) ? "Use this" : "Push back",
            IsAlternative(challenge)
                ? null
                : new StagingGraphBuilder.ChallengePassToTasks(
                    plan.IsPassedToTasks(challenge),
                    plan.CanPassChallengesToTasks,
                    pass => plan.SetPassedToTasks(challenge, pass))),
            _settings.Current,
            showMinor: _rootShowMinor,
            showMinorChanged: show => _rootShowMinor = show);

        var vertices = new Dictionary<Guid, PlanTaskVertex>();
        foreach (var task in plan.TaskNodes)
        {
            var vertex = new PlanTaskVertex(task) { IsExpanded = IsExpanded(task), ChangeSet = ChangeSetOf(task) };
            vertex.ToggleChangesCommand = new RelayCommand(() => _ = ToggleAsync(vertex), () => vertex.HasChanges);
            vertex.OpenCommand = new RelayCommand(() => _openTask(task));
            _taskVertices.Add(vertex);
            vertices[task.Id] = vertex;
            graph.AddVertex(vertex);
        }

        // A need already reached through another need is implied: hidden until a task it joins is pointed at, so a
        // plan whose tasks each need every earlier one reads as a chain.
        var implied = new List<StagingEdge>();
        var needsOf = vertices.ToDictionary(v => v.Key, v => v.Value.Task.NeedIds.Where(vertices.ContainsKey).Distinct().ToList());
        var reachedFrom = new Dictionary<Guid, HashSet<Guid>>();
        foreach (var vertex in _taskVertices)
        {
            var needs = needsOf[vertex.Task.Id];
            bool quiet = vertex.Task.HasSettledRun && !vertex.Task.IsActive;
            if (needs.Count == 0) graph.AddEdge(new StagingEdge(root, vertex) { AccentColor = PlanEdgeColor, IsQuiet = quiet });
            foreach (var need in needs)
            {
                bool isImplied = needs.Any(other => other != need && Reached(other, needsOf, reachedFrom).Contains(need));
                var edge = new StagingEdge(vertices[need], vertex)
                {
                    AccentColor = PlanEdgeColor, Kind = StagingEdgeKind.PlanNeed, IsImpliedNeed = isImplied, IsHidden = isImplied, IsQuiet = quiet
                };
                graph.AddEdge(edge);
                if (isImplied) implied.Add(edge);
            }
        }

        foreach (var vertex in _taskVertices)
        {
            var own = implied.Where(e => ReferenceEquals(e.Source, vertex) || ReferenceEquals(e.Target, vertex)).ToList();
            vertex.HoverCommand = own.Count == 0 ? null : new RelayCommand<bool>(pointed =>
            {
                foreach (var edge in own) edge.IsHidden = !pointed;
            });
        }

        foreach (var vertex in _taskVertices.Where(v => v.IsExpanded))
        {
            if (vertex.ChangeSet is not { } changes || _nested.Contains(changes) || !Nest(graph, vertex, changes)) continue;
            _nested.Add(changes);
            Follow(changes, true);
        }

        _display = graph;
        RestoreReadMarks();
        PreloadSettledRuns();
    }

    // --- Bookmark ---

    /// <summary>The plan task whose change set (live or saved) holds <paramref name="change"/>; null when none does.</summary>
    public IPlanTaskNode? TaskOf(MutationVertex change)
    {
        ArgumentNullException.ThrowIfNull(change);
        return _plan?.TaskNodes.FirstOrDefault(task => ChangeSetOf(task) is { } changes && ContainsChange(changes, change));
    }

    /// <summary>The change-set graph (live or settled snapshot) holding <paramref name="change"/>, or null.</summary>
    public StagingGraph? GraphContaining(MutationVertex change)
    {
        ArgumentNullException.ThrowIfNull(change);
        if (_plan == null) return null;
        foreach (var task in _plan.TaskNodes)
        {
            if (ChangeSetOf(task) is { } changes && ContainsChange(changes, change)) return changes;
        }
        return null;
    }

    private static bool ContainsChange(StagingGraph changes, MutationVertex change) =>
        ChangeBookmarks.ChangesOf(changes).Contains(change)
        || changes.Vertices.OfType<FileGroupVertex>().Any(fg => fg.RejectedMutations.Contains(change));

    /// <summary>
    /// Shows the plan's bookmark on the change sets of all its tasks (expanded or not: the Linear Codex lists them all);
    /// every other change is unmarked.
    /// </summary>
    public void ApplyBookmarks()
    {
        if (_plan is not { } plan) return;
        var bookmark = plan.BookmarkedChange;
        foreach (var task in plan.TaskNodes)
        {
            if (ChangeSetOf(task) is not { } changes) continue;
            ScopedMutationId? marked = bookmark is { } b && b.TaskId == task.Id && !string.IsNullOrWhiteSpace(b.MutationId)
                ? new ScopedMutationId(b.ScopeId, b.MutationId)
                : null;
            ChangeBookmarks.Mark(ChangeBookmarks.ChangesOf(changes), marked);
        }
    }

    /// <summary>A generating or staged task's own live session's graph; a settled task's saved one once loaded.</summary>
    private StagingGraph? ChangeSetOf(IPlanTaskNode task) =>
        task.IsActive ? _liveGraphOf(task)
        : task.TaskRecordId is { } run && _settledRuns.TryGetValue(run, out var saved) ? saved
        : null;

    /// <summary>Loads every settled task's saved change set in the background, for the Linear Codex (which lists them
    /// all); the graph still nests one only when its task is expanded. Recomposes as each one arrives.</summary>
    private void PreloadSettledRuns()
    {
        if (_snapshots == null) return;
        foreach (var task in _plan?.TaskNodes ?? Array.Empty<IPlanTaskNode>())
        {
            if (task.IsActive || !task.HasSettledRun || task.TaskRecordId is not { } run) continue;
            if (_settledRuns.ContainsKey(run) || _missingRuns.Contains(run) || !_loadingRuns.Add(run)) continue;
            _ = PreloadAsync(run);
        }
    }

    private async Task PreloadAsync(Guid run)
    {
        var saved = await LoadSettledRunAsync(run);
        _dispatcher.Invoke(() =>
        {
            if (!_loadingRuns.Remove(run)) return; // the plan changed meanwhile
            if (saved == null)
            {
                _missingRuns.Add(run);
                return;
            }

            _settledRuns[run] = saved;
            Recompose();
            _displayChanged();
        });
    }

    private bool IsExpanded(IPlanTaskNode task) =>
        _expansion.TryGetValue(task.Id, out bool expanded) ? expanded && (task.IsActive || task.HasSettledRun) : task.IsActive;

    /// <summary>
    /// Copies a change set's nodes and edges under <paramref name="parent"/>; the loading spinner stays out (its orbit
    /// layout would take over the whole graph). False when there is no change set to show.
    /// </summary>
    /// <summary>Every task <paramref name="task"/> builds on, directly or through other needs (memoised; a cycle stops).</summary>
    private static HashSet<Guid> Reached(Guid task, IReadOnlyDictionary<Guid, List<Guid>> needsOf, Dictionary<Guid, HashSet<Guid>> reachedFrom)
    {
        if (reachedFrom.TryGetValue(task, out var known)) return known;
        var reached = new HashSet<Guid>();
        reachedFrom[task] = reached; // a cycle meets this set while it is filled, never loops
        foreach (var need in needsOf[task])
        {
            if (reached.Add(need)) reached.UnionWith(Reached(need, needsOf, reachedFrom));
        }
        return reached;
    }

    private static bool Nest(StagingGraph graph, PlanTaskVertex parent, StagingGraph changes)
    {
        var roots = changes.Vertices.OfType<ChangeSetRootVertex>().ToList();
        if (roots.Count == 0) return false;

        foreach (var vertex in changes.Vertices.Where(v => v is not LoadingNodeVertex)) graph.AddVertex(vertex);
        foreach (var edge in changes.Edges.Where(e => graph.ContainsVertex(e.Source) && graph.ContainsVertex(e.Target))) graph.AddEdge(edge);
        foreach (var root in roots) graph.AddEdge(new StagingEdge(parent, root) { AccentColor = PlanEdgeColor });
        return true;
    }

    private async Task ToggleAsync(PlanTaskVertex vertex)
    {
        bool expand = !vertex.IsExpanded;
        _expansion[vertex.Task.Id] = expand;
        Guid? planId = _plan?.PlanId;
        Guid? loadedRun = null;
        StagingGraph? saved = null;
        if (expand && !vertex.Task.IsActive && vertex.Task.TaskRecordId is { } run && !_settledRuns.ContainsKey(run))
        {
            _missingRuns.Remove(run); // asked for by the user: read it again
            saved = await LoadSettledRunAsync(run);
            loadedRun = run;
        }

        _dispatcher.Invoke(() =>
        {
            if (_plan?.PlanId != planId) return; // the plan changed meanwhile: its caches were cleared
            if (loadedRun is { } loaded)
            {
                if (saved != null) _settledRuns[loaded] = saved;
                else _missingRuns.Add(loaded);
            }

            Recompose();
            _displayChanged();
        });
    }

    /// <summary>
    /// A settled run's change set from its saved snapshot, with every action disabled. Null when none was saved or it
    /// cannot be read (a damaged snapshot): the task then shows without its changes, and the plan graph stays usable.
    /// </summary>
    private async Task<StagingGraph?> LoadSettledRunAsync(Guid taskRecordId)
    {
        if (_snapshots == null) return null;
        try
        {
            var snapshot = await _snapshots.LoadAsync(taskRecordId);
            if (snapshot?.ChangeSet is not { } plan) return null;

            var (graph, mutations) = _graphBuilder.BuildGraph(plan, new ReadOnlyGraphActions(_toggleBookmark, _inspectMutation));
            var queue = new MutationQueueStore();
            queue.SetActiveQueue(mutations);
            StagingGraphSnapshotHandler.Restore(graph, snapshot, queue);
            return graph;
        }
        catch (Exception ex)
        {
            Serilog.Log.Warning(ex, "[Plan] The saved change set of task run {TaskRecordId} could not be read.", taskRecordId);
            return null;
        }
    }

    private static bool IsAlternative(PlanChallenge challenge) =>
        string.Equals(challenge.Category, "Alternative", StringComparison.OrdinalIgnoreCase);

    // --- View state kept across recomposes (S1) ---

    /// <summary>The read marks of the plan's own nodes in the display about to be replaced.</summary>
    private void KeepReadMarks()
    {
        if (_display == null) return;
        foreach (var vertex in _display.Vertices)
        {
            if (ReadMarkKey(vertex) is { } key) _readMarks[key] = vertex.IsRead;
        }
    }

    private void RestoreReadMarks()
    {
        if (_display == null || _readMarks.Count == 0) return;
        foreach (var vertex in _display.Vertices)
        {
            if (ReadMarkKey(vertex) is { } key && _readMarks.TryGetValue(key, out bool read)) vertex.IsRead = read;
        }
    }

    // A nested change set's own nodes are the session's (or the saved graph's) objects and keep their state themselves.
    private string? ReadMarkKey(IStagingVertex vertex) => vertex switch
    {
        PlanGoalVertex => "goal",
        PlanTaskVertex task => $"task:{task.Task.Id}",
        ChallengesHubVertex hub when IsPlanHub(hub) => "hub",
        ChallengeVertex challenge when IsPlanChallenge(challenge) => $"challenge:{challenge.Index}:{challenge.Category}:{challenge.Description}",
        _ => null
    };

    private bool IsPlanHub(ChallengesHubVertex hub) => _display?.InEdges(hub).Any(e => e.Source is PlanGoalVertex) == true;

    private bool IsPlanChallenge(ChallengeVertex challenge) =>
        _display?.InEdges(challenge).Any(e => e.Source is ChallengesHubVertex hub && IsPlanHub(hub)) == true;

    // --- Following the nested change sets ---

    /// <summary>A nested change set changes in place (a live session's edits, a saved one's Show Minor); the display follows.</summary>
    private void Follow(StagingGraph graph, bool on)
    {
        if (on)
        {
            graph.VertexAdded += AddToDisplay;
            graph.VertexRemoved += RemoveFromDisplay;
            graph.EdgeAdded += AddToDisplay;
            graph.EdgeRemoved += RemoveFromDisplay;
            graph.RemovedByUser += ForwardRemovedByUser;
        }
        else
        {
            graph.VertexAdded -= AddToDisplay;
            graph.VertexRemoved -= RemoveFromDisplay;
            graph.EdgeAdded -= AddToDisplay;
            graph.EdgeRemoved -= RemoveFromDisplay;
            graph.RemovedByUser -= ForwardRemovedByUser;
        }
    }

    /// <summary>A change rejected in a task's change set shown under its plan task: the plan graph's view shows its card.</summary>
    private void ForwardRemovedByUser(IReadOnlyList<IStagingVertex> vertices)
    {
        if (_display is not { } display) return;
        display.AnnounceRemovedByUser(vertices.Where(display.ContainsVertex).ToList());
    }

    private void AddToDisplay(IStagingVertex vertex)
    {
        if (_display != null && vertex is not LoadingNodeVertex && !_display.ContainsVertex(vertex)) _display.AddVertex(vertex);
    }

    private void RemoveFromDisplay(IStagingVertex vertex)
    {
        if (_display?.ContainsVertex(vertex) == true) _display.RemoveVertex(vertex);
    }

    private void AddToDisplay(Edge<IStagingVertex> edge)
    {
        if (_display != null && _display.ContainsVertex(edge.Source) && _display.ContainsVertex(edge.Target) && !_display.ContainsEdge(edge))
        {
            _display.AddEdge(edge);
        }
    }

    private void RemoveFromDisplay(Edge<IStagingVertex> edge)
    {
        if (_display?.ContainsEdge(edge) == true) _display.RemoveEdge(edge);
    }
}
