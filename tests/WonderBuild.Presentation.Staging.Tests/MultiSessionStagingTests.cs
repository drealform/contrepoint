using Microsoft.Extensions.DependencyInjection;
using WonderBuild.Presentation.Abstractions;
using WonderBuild.Core.Models;
using WonderBuild.Core.Orchestration.Schemas;
using WonderBuild.Presentation.Staging.Coordination;
using WonderBuild.Presentation.Staging.ViewModels.Components;
using WonderBuild.Presentation.Staging.ViewModels.Graph;

namespace WonderBuild.Presentation.Tests;

/// <summary>Step 2.4 (a): the staging layer with several live sessions (docs/plan-feature.md).</summary>
public sealed class MultiSessionStagingTests
{
    private static StagingSessions Sessions() => new(new TaskStagingSessionFactory(new FakeMutationStagingDispatcher()));

    private static ChangeSet Moderate() => new("Moderate", "notes", false, "", Array.Empty<PlanChallenge>(), Array.Empty<PlanAlternative>(),
        new[] { new MutationTarget("m1", "src/A.cs", "a", "Run", MutationAction.ReplaceBlock, "void Run()") });

    [Fact]
    public void Sessions_can_be_created_selected_and_removed_from_several_threads()
    {
        var sessions = Sessions();
        var shown = sessions.Selected;

        Parallel.For(0, 400, new ParallelOptions { MaxDegreeOfParallelism = 8 }, i =>
        {
            var session = sessions.Create();
            _ = sessions.All.Count;
            if (i % 2 == 0) Assert.True(sessions.Remove(session));
        });

        Assert.Same(shown, sessions.Selected);
        Assert.Equal(201, sessions.All.Count);
        Assert.Equal(sessions.All.Count, sessions.All.Distinct().Count());
    }

    [Fact]
    public async Task Each_sessions_direct_apply_limit_lifts_on_its_own_timer()
    {
        // The gate's clock is the test's: the limit lifts only when the test moves it, however slow the setup runs.
        long now = new DateTime(2026, 1, 1, 12, 0, 0, DateTimeKind.Utc).Ticks;
        var gate = new DirectApplyGate(() => new DateTime(Interlocked.Read(ref now), DateTimeKind.Utc));
        for (int i = 0; i < DirectApplyGate.ModerateTaskLimit; i++) gate.RecordApplied(new object(), "Moderate");
        Interlocked.Add(ref now, (DirectApplyGate.Window - TimeSpan.FromMilliseconds(500)).Ticks); // the five applies lift half a second from now
        var delays = new List<TaskCompletionSource>();
        Task Delay(TimeSpan _, CancellationToken ct)
        {
            var tcs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            ct.Register(() => tcs.TrySetCanceled(ct));
            lock (delays) delays.Add(tcs);
            return tcs.Task;
        }
        // Only a timer's continuation calls the dispatcher: its second Invoke is the second redecorate, done.
        var dispatcher = new CountingUiDispatcher(invokes: 2);
        using var decorator = new DirectApplyLimitDecorator(gate, dispatcher, () => true, Delay);
        var factory = new TaskStagingSessionFactory(new FakeMutationStagingDispatcher());
        var first = factory.Create();
        var second = factory.Create();
        var firstChange = new MutationVertex { Id = "m1" };
        var secondChange = new MutationVertex { Id = "m1" };
        first.ChangeSet = Moderate();
        second.ChangeSet = Moderate();
        first.Queue.SetActiveQueue(new[] { firstChange });
        second.Queue.SetActiveQueue(new[] { secondChange });

        decorator.Decorate(first);
        decorator.Decorate(second); // must not cancel the first session's timer
        Assert.NotNull(firstChange.DirectApplyBlockedReason);
        Assert.NotNull(secondChange.DirectApplyBlockedReason);

        Assert.Equal(2, delays.Count);
        Assert.All(delays, d => Assert.False(d.Task.IsCanceled)); // decorating the second session left the first's timer running

        Interlocked.Add(ref now, TimeSpan.FromSeconds(10).Ticks); // the limit window has now passed on the gate's clock
        foreach (var d in delays) d.TrySetResult(); // fire both timers; each redecorates on a pool thread
        await dispatcher.Reached.WaitAsync(TimeSpan.FromSeconds(30));

        Assert.Null(secondChange.DirectApplyBlockedReason);
        Assert.Null(firstChange.DirectApplyBlockedReason);
    }

    [Fact]
    public void The_limit_setting_decides_the_hold_and_follows_a_change_of_the_setting()
    {
        bool limitOn = true;
        using var decorator = new DirectApplyLimitDecorator(new DirectApplyGate(() => DateTime.UtcNow), new ImmediateUiDispatcher(), () => limitOn);
        var session = new TaskStagingSessionFactory(new FakeMutationStagingDispatcher()).Create();
        var change = new MutationVertex { Id = "m1", ChallengeLevel = "high" };
        session.ChangeSet = Moderate();
        session.Queue.SetActiveQueue(new[] { change });

        decorator.Decorate(session);
        Assert.True(change.DirectApplyLimited);
        Assert.True(change.RequiresHoldToApply);

        limitOn = false; // the user turns Limit Direct Apply off: a settings change redecorates
        decorator.Decorate(session);
        Assert.False(change.DirectApplyLimited);
        Assert.False(change.RequiresHoldToApply);
        Assert.Null(change.DirectApplyBlockedReason);
    }

    [Fact]
    public void A_session_is_found_by_its_latest_run_and_the_newest_by_plan_task()
    {
        var sessions = Sessions();
        var planTask = Guid.NewGuid();
        var (older, newer) = (sessions.Create(), sessions.Create());
        older.BindRun(Guid.NewGuid(), planTask);
        newer.BindRun(Guid.NewGuid(), planTask);
        var typed = Guid.NewGuid();

        Assert.Same(newer, sessions.FindByPlanTask(planTask));
        older.BindRun(typed, null); // a later run replaces the tag
        Assert.Same(older, sessions.Find(typed));
        Assert.Null(older.PlanTaskId);
        Assert.Null(sessions.Find(Guid.NewGuid()));
        Assert.Throws<ArgumentException>(() => older.BindRun(Guid.Empty, null));
    }

    [Fact]
    public void The_tracker_gives_each_session_its_services_and_drops_them_on_remove()
    {
        var sessions = Sessions();
        var shown = sessions.Selected;
        var other = sessions.Create();
        var reported = new List<string>();
        using var tracker = new SelectedSessionTracker(sessions, session =>
            new StagingSessionServices(session, new StagingStatus(null),
                new DirectApplyLimitDecorator(new DirectApplyGate(() => DateTime.UtcNow), new ImmediateUiDispatcher(), () => true),
                new ImmediateUiDispatcher(), new DummyClipboardService(), TestSettings.NewManager(), null, () => { }, reported.Add));

        var otherServices = tracker.ServicesFor(other);
        Assert.Same(otherServices, tracker.ServicesFor(other));
        Assert.NotSame(tracker.Services, otherServices);
        Assert.Same(tracker.ServicesFor(shown), tracker.Services);

        otherServices.Status.Report("before");
        Assert.True(sessions.Remove(other));
        otherServices.Status.Report("after"); // dropped: no longer heard
        Assert.Equal("before", Assert.Single(reported)[11..]);
        Assert.Throws<ArgumentException>(() => tracker.ServicesFor(other));
    }

    private static TaskOutlineSchema Outline(string id, string file) =>
        new(targetChanges: new[] { new TargetChangeItem(id, file, "d", "Run", MutationAction.ReplaceSymbol, "") });

    [Fact]
    public void A_run_fills_an_unselected_session_without_touching_the_view()
    {
        var host = PresentationHost.Create();
        var staging = host.GetRequiredService<StagingAreaCoordinatorViewModel>();
        var sessions = host.GetRequiredService<IStagingSessions>();
        staging.BuildInitialGraph(Moderate());
        var shown = sessions.Selected;
        var shownGraph = staging.StagingGraph;
        var background = sessions.Create();
        var changed = new List<string?>();
        var statuses = new List<string>();
        int queueChanged = 0;
        staging.PropertyChanged += (_, e) => changed.Add(e.PropertyName);
        staging.StatusReported += statuses.Add;
        staging.OnMutationQueueStateChanged += () => queueChanged++;

        var run = staging.ForSession(background);
        run.Clear();
        run.ShowLoadingGraph();
        var plan = run.AcceptPayload(Outline("b1", "src/B.cs"));
        run.AcceptPayload(new MutationCodeResult("b1", ReplacementCode: "", Succeeded: false, ErrorMessage: "boom"));
        run.FinalizeExecution();

        Assert.Same(plan, run.CurrentChangeSet);
        Assert.Equal("b1", Assert.Single(background.Engine.Items).Id.MutationId);

        Assert.Same(shown, sessions.Selected);
        Assert.Same(shownGraph, staging.StagingGraph);
        Assert.Equal("m1", Assert.Single(shown.Engine.Items).Id.MutationId);
        Assert.Empty(changed);
        Assert.Empty(statuses);
        Assert.Equal(0, queueChanged);

        sessions.Select(background); // its status is shown with it
        Assert.Contains("boom", Assert.Single(statuses));
        Assert.Same(background.Graph, staging.StagingGraph);
    }

    [Fact]
    public async Task A_session_whose_task_needs_another_applied_first_refuses_to_arm_or_apply_until_a_new_run_binds_it()
    {
        var session = new TaskStagingSessionFactory(new FakeMutationStagingDispatcher()).Create();
        session.BindRun(Guid.NewGuid(), Guid.NewGuid());
        var change = new MutationItemState
        {
            Id = ScopedMutationId.Direct("b1"), FilePath = "src/B.cs", Action = MutationAction.ReplaceSymbol, TargetSymbol = "Run",
            Anchor = "void Run()", ReplacementCode = "void Run() { }"
        };
        session.Engine.InitializeChangeSet(new[] { change });
        session.ApplyBlockedReason = "Apply task 1 first: this task's changes are written against its changes.";

        Assert.False(await session.Engine.ArmAsync(change.Id));
        Assert.False(await session.Engine.DirectApplyAsync(change.Id));
        await session.Engine.MarkDoneAsync(change.Id); // marking done settles the task too: it waits for the order as well
        Assert.Null(session.Engine.CurrentlyArmedItem);
        Assert.NotEqual(MutationLifecycleState.Applied, Assert.Single(session.Engine.Items).State);

        session.BindRun(Guid.NewGuid(), null); // the reason was the previous run's
        Assert.Null(session.ApplyBlockedReason);
        Assert.True(await session.Engine.ArmAsync(change.Id));
    }

    [Fact]
    public void A_run_session_no_longer_needed_goes_now_or_once_the_user_leaves_it()
    {
        var host = PresentationHost.Create();
        var staging = host.GetRequiredService<StagingAreaCoordinatorViewModel>();
        var sessions = host.GetRequiredService<IStagingSessions>();
        var (shownRun, backgroundRun, otherRun) = (Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid());
        var shown = sessions.Selected;
        staging.BeginRun(shownRun, Guid.NewGuid(), inOwnSession: false);
        var background = sessions.Find(staging.BeginRun(backgroundRun, Guid.NewGuid(), inOwnSession: true).RunId!.Value)!;
        var other = sessions.Find(staging.BeginRun(otherRun, Guid.NewGuid(), inOwnSession: true).RunId!.Value)!;

        // Not shown: removed at once.
        staging.RemoveRun(backgroundRun);
        Assert.DoesNotContain(background, sessions.All);
        Assert.Null(staging.ForRun(backgroundRun));

        // Shown: kept on screen, removed once another session is selected.
        staging.RemoveRun(shownRun);
        Assert.Contains(shown, sessions.All);
        Assert.True(staging.SelectRun(otherRun));
        Assert.DoesNotContain(shown, sessions.All);

        // Shown, then taken over by a new run before the user left it: it stays.
        staging.RemoveRun(otherRun);
        var next = Guid.NewGuid();
        staging.BeginRun(next, null, inOwnSession: false);
        var third = sessions.Create();
        third.BindRun(Guid.NewGuid(), null);
        Assert.True(sessions.Select(third));
        Assert.Contains(other, sessions.All);
        Assert.NotNull(staging.ForRun(next));

        // Shown, then cleared for an empty history session before the user left it: nobody needs it, so it goes.
        staging.RemoveRun(third.RunId!.Value);
        staging.ClearAndReleaseRun();
        Assert.Null(third.RunId);
        Assert.True(staging.SelectRun(next));
        Assert.DoesNotContain(third, sessions.All);

        staging.RemoveRun(Guid.NewGuid()); // no live session: nothing happens
    }

    /// <summary>Runs work at once, like <see cref="ImmediateUiDispatcher"/>, and completes <see cref="Reached"/> after
    /// the given number of <see cref="Invoke(Action)"/> calls have run.</summary>
    private sealed class CountingUiDispatcher(int invokes) : IUiDispatcher
    {
        private readonly ImmediateUiDispatcher _inner = new();
        private readonly TaskCompletionSource _reached = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private int _count;

        public Task Reached => _reached.Task;

        public void Invoke(Action action)
        {
            _inner.Invoke(action);
            if (Interlocked.Increment(ref _count) == invokes) _reached.TrySetResult();
        }

        public T Invoke<T>(Func<T> callback) => _inner.Invoke(callback);
        public Task InvokeAsync(Action action) => _inner.InvokeAsync(action);
        public Task<T> InvokeAsync<T>(Func<T> callback) => _inner.InvokeAsync(callback);
    }
}
