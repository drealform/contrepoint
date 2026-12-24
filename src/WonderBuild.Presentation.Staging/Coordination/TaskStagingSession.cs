#nullable enable
using WonderBuild.Presentation.Staging.Common;
using WonderBuild.Presentation.Staging.Services;

namespace WonderBuild.Presentation.Staging.Coordination;

/// <summary>
/// One task's staging state: its change set (<see cref="ChangeSet"/>), its graph, its change queue, its workflow engine and
/// its model output, plus the few operations every part of staging needs (sync the engine, refresh completion,
/// announce a change). Each session owns all of it, so several tasks can be staged side by side
/// (docs/plan-feature.md, phase 2); <see cref="ITaskStagingSessionFactory"/> creates them.
/// </summary>
public sealed class TaskStagingSession
{
    private StagingGraph? _graph;
    private bool _wasSettled;

    // One reference, so a reader on another thread never sees a run id from one binding and a plan task from another.
    private volatile RunBinding? _binding;
    private volatile string? _applyBlockedReason;
    private volatile IReadOnlyDictionary<string, string>? _conflictHints;

    /// <param name="baselines">The change baselines the engine sends and refreshes; a session without one keeps its own.</param>
    public TaskStagingSession(IMutationQueueStore queue, IMutationWorkflowEngine engine, FileBaselineStore? baselines = null)
    {
        Queue = queue ?? throw new ArgumentNullException(nameof(queue));
        Engine = engine ?? throw new ArgumentNullException(nameof(engine));
        Baselines = baselines ?? new FileBaselineStore();
    }

    /// <summary>The run whose changes this session holds; null while no run was started in it.</summary>
    public Guid? RunId => _binding?.RunId;

    /// <summary>The plan task that run belongs to; null for a typed prompt or an unused session.</summary>
    public Guid? PlanTaskId => _binding?.PlanTaskId;

    /// <summary>
    /// Tags the session with the run started in it (and its plan task). A later run started in the same session (the
    /// selected session is reused by every typed prompt) replaces the tag.
    /// </summary>
    public void BindRun(Guid runId, Guid? planTaskId)
    {
        if (runId == Guid.Empty) throw new ArgumentException("A run id is required.", nameof(runId));
        if (RunId != runId) ReleaseRun();
        _binding = new RunBinding(runId, planTaskId);
        ForgetRunState();
    }

    /// <summary>Drops the tag: the session holds no run, so nobody takes it for the live session of the one it held.</summary>
    public void ReleaseRun()
    {
        if (_binding == null) return;
        Engine.ForgetApplies();
        _binding = null;
        ForgetRunState();
    }

    private void ForgetRunState()
    {
        _applyBlockedReason = null; // it was the previous run's
        _conflictHints = null;

        // The previous run's files; a restored task's are its change set's (docs/ask-context-modes.md, AC-1).
        Display.HydrationFiles = Array.Empty<string>();
        Display.HasHydrationFiles = false;
        Display.KeptChats = Array.Empty<WonderBuild.Core.Llm.KeptChatHandle>();
    }

    /// <summary>
    /// Why the run's changes may not be applied now (a plan task needing another task applied first, decision 37); null
    /// when they may. Set by the plan; a new run bound to the session clears it. The engine refuses to arm or apply.
    /// </summary>
    public string? ApplyBlockedReason
    {
        get => _applyBlockedReason;
        set => _applyBlockedReason = value;
    }

    /// <summary>
    /// Per file (forward slashes), what a failed apply there adds to the change's reason: the plan task received changes
    /// of the tasks it needs in that file (step 2.7). Set by the plan; a new run bound to the session clears it.
    /// </summary>
    public IReadOnlyDictionary<string, string>? ConflictHints
    {
        get => _conflictHints;
        set => _conflictHints = value;
    }

    /// <summary>The hint for a failed apply in <paramref name="filePath"/>, or null.</summary>
    public string? ConflictHint(string? filePath) =>
        filePath != null && _conflictHints is { } hints && hints.TryGetValue(filePath.Replace('\\', '/').TrimStart('/'), out var hint) ? hint : null;

    public IMutationQueueStore Queue { get; }
    public IMutationWorkflowEngine Engine { get; }
    public ModelOutputStore ModelOutput { get; } = new();
    public ChangeSet? ChangeSet { get; set; }

    /// <summary>The task's change baselines as they are now; <see cref="ChangeSet"/> holds them only as loaded.</summary>
    public FileBaselineStore Baselines { get; }

    /// <summary>The run's answer as last captured or restored, kept with its snapshot when the session is not shown.</summary>
    public string? LastAgentResponse { get; set; }

    /// <summary>What the panels show for the session's run while it is selected; written by the prompt pipeline.</summary>
    public RunDisplayState Display { get; } = new();

    /// <summary>The graph orientation the user picked for this task; null lets the view choose what fits.</summary>
    public StagingLayoutOrientation? PreferredOrientation { get; set; }

    /// <summary>The change the user bookmarked in this task (saved with its snapshot); null when none is.</summary>
    public ScopedMutationId? BookmarkedChange { get; set; }

    /// <summary>The task's graph: its change set, an Ask answer, or the loading spinner.</summary>
    public StagingGraph? Graph
    {
        get => _graph;
        set
        {
            if (ReferenceEquals(_graph, value)) return;
            _graph = value;
            GraphReplaced?.Invoke();
        }
    }

    /// <summary>The graph was replaced by another one (edits inside a graph raise the graph's own events).</summary>
    public event Action? GraphReplaced;

    /// <summary>The queue or graph changed; the UI refreshes.</summary>
    public event Action? Changed;

    /// <summary>Every change is now applied, rejected, skipped or failed, with at least one applied.</summary>
    public event Action? Settled;

    public IReadOnlyList<MutationVertex> ActiveQueue => Queue.OrderedQueue;

    /// <summary>
    /// The change armed or applied last: the next change to apply is the first open one after it (ApplyCursor). Null
    /// for a change set just loaded, which starts at its first open change.
    /// </summary>
    public ScopedMutationId? ApplyCursorAfter { get; private set; }

    /// <summary>A change was armed or applied: the next change to apply is looked for after it.</summary>
    public void NoteHandled(ScopedMutationId id) => ApplyCursorAfter = id;

    /// <summary>The change Arm next arms and the graph marks Next (never the armed one), or null when none is left.</summary>
    public MutationVertex? NextToApply => ActiveQueue.FirstOrDefault(m => m.IsNextToApply);

    public void NotifyChanged() => Changed?.Invoke();

    /// <summary>The alternative branches on the graph.</summary>
    public IReadOnlyList<AlternativeVertex> Alternatives()
    {
        if (Graph == null) return Array.Empty<AlternativeVertex>();
        var hub = Graph.Vertices.OfType<AlternativesHubVertex>().FirstOrDefault();
        return hub?.AllAlternatives ?? Graph.Vertices.OfType<AlternativeVertex>().ToList();
    }

    /// <summary>Every change node of the task: the active plan's, the alternatives' and the queue's.</summary>
    public IEnumerable<MutationVertex> AllMutationVertices()
    {
        if (Graph == null) return ActiveQueue;

        var hub = Graph.Vertices.OfType<AlternativesHubVertex>().FirstOrDefault();
        return Graph.Vertices.OfType<MutationVertex>()
            .Concat(hub?.AllAlternatives.SelectMany(a => a.MutationVertices) ?? Enumerable.Empty<MutationVertex>())
            .Concat(ActiveQueue)
            .Distinct();
    }

    /// <summary>Finds a change by its scoped id, or by its plain id in the active queue.</summary>
    public MutationVertex? Find(ScopedMutationId id) =>
        ActiveQueue.FirstOrDefault(m => m.ScopedId.Equals(id) || string.Equals(m.Id, id.MutationId, StringComparison.OrdinalIgnoreCase))
        ?? Queue.Find(id);

    /// <summary>
    /// Starts over with <paramref name="plan"/>: builds its graph, makes the graph's queue active and registers its
    /// branches. A new plan starts unsettled; a restored one keeps the settled state it was shown with.
    /// </summary>
    public StagingGraph? Load(ChangeSet plan, Func<(StagingGraph? Graph, IEnumerable<MutationVertex> Changes)> build, bool restoring = false)
    {
        ChangeSet = plan;
        Baselines.Reset(plan.FileBaselines);
        ApplyCursorAfter = null;
        if (!restoring)
        {
            _wasSettled = false;
            PreferredOrientation = null;
            BookmarkedChange = null;
        }
        Queue.Clear();

        var (graph, changes) = build();
        Queue.SetActiveQueue(changes);
        if (graph?.Vertices.OfType<AlternativesHubVertex>().FirstOrDefault() is { } hub)
        {
            foreach (var alt in hub.AllAlternatives) Queue.Register(alt.MutationVertices);
        }

        return graph;
    }

    /// <summary>Empties the queue and the engine, for a graph that has no changes (loading, Ask).</summary>
    public void ClearQueue()
    {
        Queue.Clear();
        Engine.InitializeChangeSet(Array.Empty<MutationItemState>());
    }

    public void Reset()
    {
        ChangeSet = null;
        Baselines.Reset(null);
        LastAgentResponse = null;
        ApplyCursorAfter = null;
        _wasSettled = false;
        PreferredOrientation = null;
        BookmarkedChange = null;
        ModelOutput.Set(null);
        ClearQueue();
    }

    public void SyncEngine() => Engine.InitializeChangeSet(StagingGraphEvaluator.ProjectToDomain(ActiveQueue));

    /// <summary>Refreshes prerequisite locks, completion and the next change to apply, and announces when the task has just settled.</summary>
    public void RefreshCompletion()
    {
        var queue = ActiveQueue;
        StagingGraphEvaluator.RefreshPrerequisiteLocks(queue);
        StagingGraphEvaluator.RefreshCompletion(Graph, queue);
        StagingGraphEvaluator.RefreshNextToApply(Graph, queue, AllMutationVertices(), Engine.CurrentlyArmedItem?.Id ?? ApplyCursorAfter);

        bool settled = ActiveQueue.Any(m => m.IsApplied) &&
                       ActiveQueue.All(m => m.IsApplied || m.IsRejected || m.State is MutationState.Skipped or MutationState.Conflict or MutationState.Error);
        bool becameSettled = settled && !_wasSettled;
        _wasSettled = settled;
        if (becameSettled) Settled?.Invoke();
    }

    private sealed record RunBinding(Guid RunId, Guid? PlanTaskId);
}
