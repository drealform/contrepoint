using System;
using System.Collections.Generic;
using System.Collections.Specialized;
using System.Linq;
using System.Threading.Tasks;
using WonderBuild.Core.History;
using WonderBuild.Core.Plans;
using WonderBuild.Presentation.Abstractions;
using WonderBuild.Presentation.ViewModels.Components;

namespace WonderBuild.Presentation.Services;

/// <summary>
/// Keeps each plan tab's view of its plan current: the plan's state (<see cref="TaskTabViewModel.PlanState"/>: draft,
/// approved, replaced) and its task statuses (<see cref="TaskTabViewModel.PlanTaskStatuses"/>, drawn as the progress
/// beads of its node). Read from the saved plan when the tab appears, then followed as the plan is edited (the plan
/// view) and as it runs or is replaced (<see cref="PlanCoordinator"/>). A plan task's own tab gets its stale mark
/// (<see cref="TaskTabViewModel.StaleReason"/>, decision 43) the same way.
/// </summary>
public sealed class PlanTabProgress : IDisposable
{
    private readonly SessionHistoryViewModel _history;
    private readonly IPlanRepository _plans;
    private readonly PlanCoordinator _coordinator;
    private readonly PlanViewModel _planView;
    private readonly IUiDispatcher _dispatcher;
    private readonly IDiagnosticsLogSink? _log;

    // The last state, statuses, stale marks (by task record) and current runs seen per plan, so tabs rebuilt by a history
    // refresh show them at once.
    private readonly Dictionary<Guid, Known> _known = new();

    private sealed record Known(
        PlanState State, IReadOnlyList<PlanTaskStatus> Statuses, IReadOnlyDictionary<Guid, string> StaleByRun, IReadOnlySet<Guid> CurrentRuns);

    public PlanTabProgress(
        SessionHistoryViewModel history,
        IPlanRepository plans,
        PlanCoordinator coordinator,
        PlanViewModel planView,
        IUiDispatcher dispatcher,
        IDiagnosticsLogSink? log = null)
    {
        _history = history ?? throw new ArgumentNullException(nameof(history));
        _plans = plans ?? throw new ArgumentNullException(nameof(plans));
        _coordinator = coordinator ?? throw new ArgumentNullException(nameof(coordinator));
        _planView = planView ?? throw new ArgumentNullException(nameof(planView));
        _dispatcher = dispatcher ?? throw new ArgumentNullException(nameof(dispatcher));
        _log = log;

        _history.TaskTabs.CollectionChanged += OnTabsChanged;
        _coordinator.PlanChanged += OnPlanChanged;
        _planView.StructureChanged += OnPlanViewChanged;
        foreach (var tab in _history.TaskTabs) Track(tab);
    }

    public void Dispose()
    {
        _history.TaskTabs.CollectionChanged -= OnTabsChanged;
        _coordinator.PlanChanged -= OnPlanChanged;
        _planView.StructureChanged -= OnPlanViewChanged;
    }

    private void OnTabsChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        IEnumerable<TaskTabViewModel> added = e.Action == NotifyCollectionChangedAction.Reset
            ? _history.TaskTabs
            : e.NewItems?.OfType<TaskTabViewModel>() ?? Enumerable.Empty<TaskTabViewModel>();
        foreach (var tab in added.ToList()) Track(tab);
    }

    /// <summary>A plan's tabs show what is known for their plan, read from history the first time.</summary>
    private void Track(TaskTabViewModel tab)
    {
        if (tab.PlanId is not { } planId) return;
        if (_known.TryGetValue(planId, out var known))
        {
            Show(tab, known);
            return;
        }

        _ = LoadAsync(planId);
    }

    private async Task LoadAsync(Guid planId)
    {
        try
        {
            if (await _plans.GetPlanAsync(planId) is { } plan) await _dispatcher.InvokeAsync(() => Publish(plan.Id, KnownOf(plan)));
        }
        catch (Exception ex)
        {
            _log?.AppendLog($"[PLAN] Could not read plan {planId} for its timeline node: {ex.Message}");
        }
    }

    private void OnPlanChanged(PlanRecord plan) => _ = _dispatcher.InvokeAsync(() => Publish(plan.Id, KnownOf(plan)));

    /// <summary>The plan being edited or watched in the plan view: its tasks as they are now (added, removed, run).</summary>
    private void OnPlanViewChanged()
    {
        if (_planView.PlanId is not { } planId) return;
        var stale = _planView.Tasks
            .Where(t => t.IsStale && t.TaskRecordId != null)
            .ToDictionary(t => t.TaskRecordId!.Value, t => string.Join("\n", t.StaleCauses));
        var current = _planView.Tasks.Select(t => t.TaskRecordId).OfType<Guid>().ToHashSet();
        _dispatcher.Invoke(() => Publish(planId, new Known(_planView.State, _planView.Tasks.Select(t => t.Status).ToList(), stale, current)));
    }

    private void Publish(Guid planId, Known known)
    {
        _known[planId] = known;
        foreach (var tab in _history.TaskTabs.Where(t => t.PlanId == planId)) Show(tab, known);
    }

    private static void Show(TaskTabViewModel tab, Known known)
    {
        if (tab.IsPlanHead)
        {
            tab.PlanTaskStatuses = known.Statuses;
            tab.PlanState = known.State;
            return;
        }

        tab.StaleReason = known.StaleByRun.TryGetValue(tab.Id, out var reason) ? reason : null;
        // A running tab may not be bound to its planned task yet; it is never shown as replaced.
        tab.IsReplacedRun = !tab.IsRunning && !known.CurrentRuns.Contains(tab.Id);
    }

    private static Known KnownOf(PlanRecord plan) => new(
        plan.State,
        plan.Tasks.OrderBy(t => t.Order).Select(t => t.Status).ToList(),
        plan.Tasks.Where(t => PlanRunState.IsStale(t) && t.TaskRecordId != null).ToDictionary(t => t.TaskRecordId!.Value, t => t.StaleReason!),
        plan.Tasks.Select(t => t.TaskRecordId).OfType<Guid>().ToHashSet());
}
