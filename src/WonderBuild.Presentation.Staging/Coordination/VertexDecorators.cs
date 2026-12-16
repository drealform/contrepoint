#nullable enable
using WonderBuild.Core.Configuration;

namespace WonderBuild.Presentation.Staging.Coordination;

/// <summary>
/// Sets one property on every change node from the task's state. The staging view model runs them all
/// whenever the graph is built, restored or changes state; a new kind of node marker is a new decorator.
/// </summary>
public interface IVertexDecorator
{
    void Decorate(TaskStagingSession session);
}

/// <summary>The "≈" marker: the reasons the tool changed what the model meant for that node.</summary>
public sealed class ToolChangeMarkerDecorator : IVertexDecorator
{
    public void Decorate(TaskStagingSession session)
    {
        if (session.Graph == null) return;

        var output = session.ModelOutput.Current;
        foreach (var vertex in session.AllMutationVertices())
        {
            var changes = output.MeaningChangesFor(vertex.ScopedId, vertex.IsBranchActive);
            vertex.AdjustmentNote = changes.Count == 0
                ? string.Empty
                : string.Join("\n", changes.Select(c => $"{c.Stage}: {c.Reason}").Distinct());
        }
    }
}

/// <summary>
/// The "Limit Direct Apply" setting: turns direct Apply off on every node while the task is held back, makes harder
/// changes take the two-second hold (off, Apply is one click), and redecorates when a paused Moderate limit lifts.
/// </summary>
public sealed class DirectApplyLimitDecorator : IVertexDecorator, IDisposable
{
    private readonly DirectApplyGate _gate;
    private readonly IUiDispatcher _dispatcher;
    private readonly Func<bool> _limitEnabled;
    private readonly Func<TimeSpan, CancellationToken, Task> _delay;

    // One re-enable timer per session, so decorating one task never cancels another's.
    private readonly Dictionary<TaskStagingSession, CancellationTokenSource> _reopen = new();
    private readonly object _lock = new();

    /// <param name="limitEnabled">Whether the user's "Limit Direct Apply" setting is on.</param>
    /// <param name="delay">How the re-enable wait is scheduled; defaults to <see cref="Task.Delay(TimeSpan, CancellationToken)"/>. Tests pass a controllable one.</param>
    public DirectApplyLimitDecorator(DirectApplyGate gate, IUiDispatcher dispatcher, Func<bool> limitEnabled,
        Func<TimeSpan, CancellationToken, Task>? delay = null)
    {
        _gate = gate ?? throw new ArgumentNullException(nameof(gate));
        _dispatcher = dispatcher ?? throw new ArgumentNullException(nameof(dispatcher));
        _limitEnabled = limitEnabled ?? throw new ArgumentNullException(nameof(limitEnabled));
        _delay = delay ?? Task.Delay;
    }

    /// <summary>Why direct Apply is off for the task, or null when it is allowed.</summary>
    public string? BlockReason(TaskStagingSession session) =>
        _gate.BlockReason(session.ChangeSet?.ChallengeLevel, _limitEnabled());

    /// <summary>Counts the task once its first change is applied.</summary>
    public void RecordApplied(TaskStagingSession session)
    {
        if (session.ChangeSet is { } plan) _gate.RecordApplied(plan, plan.ChallengeLevel);
    }

    public void Decorate(TaskStagingSession session)
    {
        // One read of the setting for both: the block and the two-second hold on harder changes.
        bool limited = _limitEnabled();
        string? reason = _gate.BlockReason(session.ChangeSet?.ChallengeLevel, limited);
        foreach (var vertex in session.AllMutationVertices())
        {
            vertex.DirectApplyBlockedReason = reason;
            vertex.DirectApplyLimited = limited;
        }

        DateTime? reopensUtc = reason == null ? null : _gate.ReopensUtc;
        var cts = reopensUtc == null ? null : new CancellationTokenSource();
        lock (_lock)
        {
            if (_reopen.Remove(session, out var previous)) previous.Cancel();
            if (cts != null) _reopen[session] = cts;
        }
        if (cts == null) return;

        var wait = reopensUtc!.Value - DateTime.UtcNow + TimeSpan.FromSeconds(1);
        _ = _delay(wait > TimeSpan.Zero ? wait : TimeSpan.Zero, cts.Token).ContinueWith(
            t =>
            {
                if (t.IsCanceled) return;
                lock (_lock)
                {
                    if (!_reopen.TryGetValue(session, out var current) || !ReferenceEquals(current, cts)) return;
                    _reopen.Remove(session);
                }
                _dispatcher.Invoke(() => Decorate(session));
            },
            TaskScheduler.Default);
    }

    public void Dispose()
    {
        lock (_lock)
        {
            foreach (var cts in _reopen.Values) cts.Cancel();
            _reopen.Clear();
        }
    }
}
