using System;
using WonderBuild.Core.History;

namespace WonderBuild.Presentation.Services;

/// <summary>What the plan view needs from history: the active session, when it changes, and plans opened from it.</summary>
public interface IPlanHistorySource
{
    Guid? ActiveSessionId { get; }

    /// <summary>The active session changed (startup, switch): the view looks for a plan to resume.</summary>
    event Action? ActiveSessionChanged;

    /// <summary>A Plan tab was opened from history: the view shows that plan.</summary>
    event Action<Guid>? PlanOpenRequested;
}

/// <summary>Adapts <see cref="SessionHistoryService"/> and <see cref="TaskSnapshotCoordinator"/> for the plan view.</summary>
public sealed class PlanHistorySource : IPlanHistorySource, IDisposable
{
    private readonly SessionHistoryService _history;
    private readonly TaskSnapshotCoordinator _snapshots;

    public PlanHistorySource(SessionHistoryService history, TaskSnapshotCoordinator snapshots)
    {
        _history = history ?? throw new ArgumentNullException(nameof(history));
        _snapshots = snapshots ?? throw new ArgumentNullException(nameof(snapshots));
        _history.ActiveSessionChanged += OnActiveSessionChanged;
        _snapshots.PlanTaskOpened += OnPlanTaskOpened;
    }

    public Guid? ActiveSessionId => _history.ActiveSession?.Id;

    public event Action? ActiveSessionChanged;
    public event Action<Guid>? PlanOpenRequested;

    public void Dispose()
    {
        _history.ActiveSessionChanged -= OnActiveSessionChanged;
        _snapshots.PlanTaskOpened -= OnPlanTaskOpened;
    }

    private void OnActiveSessionChanged(SessionRecord? session) => ActiveSessionChanged?.Invoke();

    private void OnPlanTaskOpened(Guid planId) => PlanOpenRequested?.Invoke(planId);
}
