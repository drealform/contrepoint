#nullable enable

namespace WonderBuild.Presentation.Staging.Coordination;

/// <summary>
/// What the staging view needs of the selected session: the session, its collaborators and its events. Listeners
/// subscribe once; when the selection changes, the events come from the newly selected session and
/// <see cref="Switched"/> is raised. The collaborators are kept per session (created on first use, dropped when the
/// session is removed), so a session keeps its own set while another one is shown; <see cref="ServicesFor"/> is safe
/// from any thread.
/// </summary>
internal sealed class SelectedSessionTracker : IDisposable
{
    private readonly IStagingSessions _sessions;
    private readonly Func<TaskStagingSession, StagingSessionServices> _createServices;
    private readonly Dictionary<TaskStagingSession, StagingSessionServices> _services = new();
    private readonly object _lock = new();

    public SelectedSessionTracker(IStagingSessions sessions, Func<TaskStagingSession, StagingSessionServices> createServices)
    {
        _sessions = sessions ?? throw new ArgumentNullException(nameof(sessions));
        _createServices = createServices ?? throw new ArgumentNullException(nameof(createServices));

        Follow(Session, true);
        _sessions.SelectedChanged += OnSelectedChanged;
        _sessions.Removed += OnRemoved;
    }

    public TaskStagingSession Session => _sessions.Selected;

    public StagingSessionServices Services => ServicesFor(Session);

    /// <summary>The collaborators of <paramref name="session"/>, shown or not; created on first use.</summary>
    public StagingSessionServices ServicesFor(TaskStagingSession session)
    {
        ArgumentNullException.ThrowIfNull(session);
        lock (_lock)
        {
            if (_services.TryGetValue(session, out var services)) return services;

            if (!_sessions.All.Contains(session)) throw new ArgumentException("The session is not one of the staging sessions.", nameof(session));
            services = _createServices(session);
            _services[session] = services;
            return services;
        }
    }

    /// <summary>Another session is now selected; the events below already come from it.</summary>
    public event Action? Switched;

    public event Action? GraphReplaced;
    public event Action? Changed;
    public event Action? Settled;
    public event Action<MutationItemState>? ItemStateChanged;
    public event Action<MutationItemState?>? ArmedItemChanged;

    public void Dispose()
    {
        _sessions.SelectedChanged -= OnSelectedChanged;
        _sessions.Removed -= OnRemoved;
        Follow(Session, false);
        lock (_lock)
        {
            foreach (var services in _services.Values) services.Dispose();
            _services.Clear();
        }
    }

    private void OnSelectedChanged(SessionSelectionChange change)
    {
        Follow(change.Previous, false);
        Follow(change.Current, true);
        Switched?.Invoke();
    }

    private void OnRemoved(TaskStagingSession session)
    {
        StagingSessionServices? services;
        lock (_lock)
        {
            if (!_services.Remove(session, out services)) return;
        }
        services.Dispose();
    }

    private void Follow(TaskStagingSession session, bool on)
    {
        if (on)
        {
            session.GraphReplaced += OnGraphReplaced;
            session.Changed += OnChanged;
            session.Settled += OnSettled;
            session.Engine.ItemStateChanged += OnItemStateChanged;
            session.Engine.ArmedItemChanged += OnArmedItemChanged;
        }
        else
        {
            session.GraphReplaced -= OnGraphReplaced;
            session.Changed -= OnChanged;
            session.Settled -= OnSettled;
            session.Engine.ItemStateChanged -= OnItemStateChanged;
            session.Engine.ArmedItemChanged -= OnArmedItemChanged;
        }
    }

    private void OnGraphReplaced() => GraphReplaced?.Invoke();
    private void OnChanged() => Changed?.Invoke();
    private void OnSettled() => Settled?.Invoke();
    private void OnItemStateChanged(MutationItemState item) => ItemStateChanged?.Invoke(item);
    private void OnArmedItemChanged(MutationItemState? item) => ArmedItemChanged?.Invoke(item);
}
