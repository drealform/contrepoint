using System;
using System.Threading;
using System.Threading.Tasks;

namespace WonderBuild.Presentation.Services;

/// <summary>The armed-change hold (decision 36): the plan waits instead of starting a task over an armed change.</summary>
public sealed partial class PlanCoordinator
{
    /// <summary>The text shown on a plan held by an armed change in the selected session.</summary>
    public const string ArmedChangeHoldReason = "Waiting: a change is armed in this session. Apply, discard or disarm it to continue.";

    // The prompt pipeline is both the executor and the hold in the app (null in tests that do not stand one in).
    private readonly IPlanTaskExecutor? _startHold;

    // The active plan waits for the hold to end before its next task starts. INVARIANT: set and cleared under the gate
    // (read by the view outside it, hence one reference); a hold set or cleared is announced through PlanChanged.
    private volatile Hold? _held;

    private sealed record Hold(Guid PlanId, string Reason);

    /// <summary>Why <paramref name="planId"/> does not start its next task now (an armed change); null when nothing holds it.</summary>
    public string? StartHeldReason(Guid planId) =>
        _held is { } held && held.PlanId == planId && ActivePlan?.Id == planId ? held.Reason : null;

    /// <summary>Under the gate: the hold ends; a plan that showed it is announced, so its view drops the reason.</summary>
    private void ClearHold()
    {
        if (_held == null) return;
        _held = null;
        if (ActivePlan is { } plan) _unannounced.Enqueue(plan);
    }

    // The armed change ended: the plan asks for its next task again. Nothing to do when no plan waits for it. Read under
    // the gate: a release raised while the step that sets the hold still runs is seen once that step has set it.
    // Counts releases, so a start refused by a hold that ended before the refusal was recorded is tried again.
    private int _holdReleases;

    private void OnHoldReleased() => _ = Guard(async () =>
    {
        Interlocked.Increment(ref _holdReleases);
        if (await WithGateAsync(() => Task.FromResult(_held != null))) await RunNextAsync();
    });
}
