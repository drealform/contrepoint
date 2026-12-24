#nullable enable
using WonderBuild.Core.Ipc;

namespace WonderBuild.Presentation.Staging.Coordination;

/// <summary>
/// The workflow engine of the selected staging session, for the parts of the app that act on what the user sees: the
/// editor (Hands) events, the arming HUD and the manuscript. They keep depending on <see cref="IMutationWorkflowEngine"/>
/// and need not know that each task has its own engine. When the selection changes, its events come from the newly
/// selected session's engine.
/// </summary>
public sealed class SelectedSessionWorkflowEngine : IMutationWorkflowEngine, IDisposable
{
    private readonly IStagingSessions _sessions;
    private IMutationWorkflowEngine _engine;

    public SelectedSessionWorkflowEngine(IStagingSessions sessions)
    {
        _sessions = sessions ?? throw new ArgumentNullException(nameof(sessions));
        _engine = sessions.Selected.Engine;
        Follow(_engine, true);
        _sessions.SelectedChanged += OnSelectedChanged;
    }

    public MutationItemState? CurrentlyArmedItem => _engine.CurrentlyArmedItem;
    public IReadOnlyList<MutationItemState> Items => _engine.Items;

    public event Action<MutationItemState>? ItemStateChanged;
    public event Action<MutationItemState?>? ArmedItemChanged;

    public Task<bool> ArmAsync(ScopedMutationId id, CancellationToken ct = default) => _engine.ArmAsync(id, ct);
    public Task<bool> ArmAsync(ScopedMutationId id, bool bringEditorForward, CancellationToken ct = default) => _engine.ArmAsync(id, bringEditorForward, ct);
    public Task<bool> DirectApplyAsync(ScopedMutationId id, CancellationToken ct = default) => _engine.DirectApplyAsync(id, ct);
    public string? LocateFailureReason(ScopedMutationId id) => _engine.LocateFailureReason(id);
    public bool IsArming => _engine.IsArming;
    public bool IsApplying => _engine.IsApplying;
    public void ForgetApplies() => _engine.ForgetApplies();
    public Task<bool> DisarmAsync(CancellationToken ct = default) => _engine.DisarmAsync(ct);
    public Task<bool> DisarmAsync(string? reason, CancellationToken ct = default) => _engine.DisarmAsync(reason, ct);
    public void DisarmImmediately(string? reason = null) => _engine.DisarmImmediately(reason);
    public Task MarkDoneAsync(ScopedMutationId id, CancellationToken ct = default) => _engine.MarkDoneAsync(id, ct);
    public Task DiscardAsync(ScopedMutationId id, CancellationToken ct = default) => _engine.DiscardAsync(id, ct);
    public Task LocateAgainAsync(CancellationToken ct = default) => _engine.LocateAgainAsync(ct);
    public void InitializeChangeSet(IEnumerable<MutationItemState> items) => _engine.InitializeChangeSet(items);
    public void HandleStatusEvent(MutationStatusEventPayload statusEvent) =>
        EngineHolding(statusEvent.ArmSessionToken).HandleStatusEvent(statusEvent);

    public void HandleDisarmEvent(MutationDisarmedEventPayload disarmEvent) =>
        EngineHolding(disarmEvent.ArmSessionToken).HandleDisarmEvent(disarmEvent);

    /// <summary>
    /// The engine an editor event goes to: the one whose change holds the event's arm token, which need not be the
    /// selected session's (a direct apply does not lock the selection, and mutation ids recur across sessions). An
    /// event without a token, or with one no session holds, goes to the selected engine, which decides.
    /// </summary>
    private IMutationWorkflowEngine EngineHolding(Guid? armSessionToken)
    {
        if (armSessionToken is not { } token || token == Guid.Empty) return _engine;

        foreach (var session in _sessions.All)
        {
            if (session.Engine.Items.Any(item => item.CurrentArmSessionToken == token)) return session.Engine;
        }

        return _engine;
    }

    public void Dispose()
    {
        _sessions.SelectedChanged -= OnSelectedChanged;
        Follow(_engine, false);
    }

    /// <summary>Listeners now hear the new session's engine; its armed change (none, since arming locks the selection) is announced.</summary>
    private void OnSelectedChanged(SessionSelectionChange change)
    {
        Follow(_engine, false);
        _engine = change.Current.Engine;
        Follow(_engine, true);
        ArmedItemChanged?.Invoke(_engine.CurrentlyArmedItem);
    }

    private void Follow(IMutationWorkflowEngine engine, bool on)
    {
        if (on)
        {
            engine.ItemStateChanged += OnItemStateChanged;
            engine.ArmedItemChanged += OnArmedItemChanged;
        }
        else
        {
            engine.ItemStateChanged -= OnItemStateChanged;
            engine.ArmedItemChanged -= OnArmedItemChanged;
        }
    }

    private void OnItemStateChanged(MutationItemState item) => ItemStateChanged?.Invoke(item);

    private void OnArmedItemChanged(MutationItemState? item) => ArmedItemChanged?.Invoke(item);
}
