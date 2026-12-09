#nullable enable

namespace WonderBuild.Presentation.Staging.Coordination;

/// <summary>The selection moved from <see cref="Previous"/> to <see cref="Current"/>.</summary>
public sealed record SessionSelectionChange(TaskStagingSession Previous, TaskStagingSession Current);

/// <summary>
/// The staging sessions of the app and the one shown (<see cref="Selected"/>): the single source of which sessions exist
/// and which one the user sees. The editor (Hands), the arming HUD and the manuscript act on the selected session
/// through <see cref="SelectedSessionWorkflowEngine"/>; the staging view through <see cref="SelectedSessionTracker"/>.
/// Safe to call from any thread; events are raised after the change, outside the registry's lock.
/// </summary>
public interface IStagingSessions
{
    TaskStagingSession Selected { get; }

    /// <summary>A snapshot of the sessions, in the order they were created.</summary>
    IReadOnlyList<TaskStagingSession> All { get; }

    /// <summary>Why the selection cannot change now (a change is armed, decision 36), or null when it can.</summary>
    string? SelectionLockReason { get; }

    event Action<SessionSelectionChange>? SelectedChanged;

    /// <summary>A session was added (it is not selected).</summary>
    event Action<TaskStagingSession>? Created;

    /// <summary>A session was removed; whatever was kept for it can go.</summary>
    event Action<TaskStagingSession>? Removed;

    /// <summary>Adds a new session; it is not selected.</summary>
    TaskStagingSession Create();

    /// <summary>The session tagged with <paramref name="runId"/>, or null.</summary>
    TaskStagingSession? Find(Guid runId);

    /// <summary>The newest session tagged with <paramref name="planTaskId"/>, or null.</summary>
    TaskStagingSession? FindByPlanTask(Guid planTaskId);

    /// <summary>Shows <paramref name="session"/>. False, with nothing changed, while the selection is locked.</summary>
    bool Select(TaskStagingSession session);

    /// <summary>Removes a session that is not shown. False for the selected session: select another one first.</summary>
    bool Remove(TaskStagingSession session);
}

public sealed class StagingSessions : IStagingSessions
{
    public const string ArmedLockReason = "A change is armed: disarm it before switching to another task.";
    public const string ArmingLockReason = "A change is being armed: wait for the editor before switching to another task.";

    private readonly ITaskStagingSessionFactory _factory;
    private readonly object _lock = new();
    private readonly List<TaskStagingSession> _all = new();
    private TaskStagingSession _selected;

    public StagingSessions(ITaskStagingSessionFactory factory)
    {
        _factory = factory ?? throw new ArgumentNullException(nameof(factory));
        _selected = _factory.Create();
        _all.Add(_selected);
    }

    public TaskStagingSession Selected
    {
        get { lock (_lock) return _selected; }
    }

    public IReadOnlyList<TaskStagingSession> All
    {
        get { lock (_lock) return _all.ToArray(); }
    }

    // Arming happens only in the selected session and holds it, so no other session ever has an armed change.
    public string? SelectionLockReason => LockReason(Selected);

    public event Action<SessionSelectionChange>? SelectedChanged;
    public event Action<TaskStagingSession>? Created;
    public event Action<TaskStagingSession>? Removed;

    public TaskStagingSession Create()
    {
        var session = _factory.Create();
        lock (_lock) _all.Add(session);
        Created?.Invoke(session);
        return session;
    }

    public TaskStagingSession? Find(Guid runId)
    {
        lock (_lock) return _all.FirstOrDefault(s => s.RunId == runId);
    }

    public TaskStagingSession? FindByPlanTask(Guid planTaskId)
    {
        lock (_lock) return _all.LastOrDefault(s => s.PlanTaskId == planTaskId);
    }

    public bool Select(TaskStagingSession session)
    {
        SessionSelectionChange change;
        lock (_lock)
        {
            EnsureKnown(session);
            if (ReferenceEquals(session, _selected)) return true;
            if (LockReason(_selected) != null) return false;

            change = new SessionSelectionChange(_selected, session);
            _selected = session;
        }

        SelectedChanged?.Invoke(change);
        return true;
    }

    public bool Remove(TaskStagingSession session)
    {
        lock (_lock)
        {
            EnsureKnown(session);
            if (ReferenceEquals(session, _selected)) return false;
            _all.Remove(session);
        }

        Removed?.Invoke(session);
        return true;
    }

    // INVARIANT: the session holding the editor's armed change is the selected one. A locate still in the editor
    // counts: its change becomes the armed one when the editor answers, and a switch meanwhile would leave it armed
    // in a session that is no longer selected.
    private static string? LockReason(TaskStagingSession selected) =>
        selected.Engine.CurrentlyArmedItem != null ? ArmedLockReason
        : selected.Engine.IsArming ? ArmingLockReason
        : null;

    private void EnsureKnown(TaskStagingSession session)
    {
        ArgumentNullException.ThrowIfNull(session);
        if (!_all.Contains(session)) throw new ArgumentException("The session is not one of these sessions.", nameof(session));
    }
}
