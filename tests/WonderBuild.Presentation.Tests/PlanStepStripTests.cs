using Microsoft.Extensions.DependencyInjection;
using WonderBuild.Core.History;
using WonderBuild.Core.Orchestration.Schemas;
using WonderBuild.Core.Orchestration.Tasks;
using WonderBuild.Presentation.Services;
using WonderBuild.Presentation.Staging.Services;
using WonderBuild.Presentation.Staging.ViewModels.Components;
using WonderBuild.Presentation.ViewModels.Components;

namespace WonderBuild.Presentation.Tests;

/// <summary>
/// The strip above the prompt offers the shown plan's next step (Approve and run, or Continue), and Ctrl+Shift+Space
/// runs it: the plan's own card moves and shrinks with the graph. Over the real Presentation container.
/// </summary>
[Collection("SystemHealthTelemetryTests")]
public sealed class PlanStepStripTests
{
    private static readonly IntentShortcut PlanStepKey = new(AppKey.Space, KeyModifier.Ctrl | KeyModifier.Shift);

    private readonly EphemeralInMemorySessionRepository _store = new();
    private readonly RecordingExecutor _executor = new();
    private readonly IServiceProvider _services;
    private readonly Guid _session = Guid.NewGuid();

    public PlanStepStripTests()
    {
        _services = PresentationHost.Create(
            services => services.AddSingleton<ISessionRepository>(_store),
            services =>
            {
                services.AddSingleton<IPlanTaskExecutor>(_executor);
                services.AddSingleton<IMutationStagingDispatcher>(new FakeMutationStagingDispatcher());
            });
        _ = _services.GetRequiredService<PlanGraphLink>(); // the app creates it with the window
    }

    private ActiveArmingHudViewModel Strip => _services.GetRequiredService<ActiveArmingHudViewModel>();
    private PlanViewModel Plan => _services.GetRequiredService<PlanViewModel>();
    private StagingAreaCoordinatorViewModel Staging => _services.GetRequiredService<StagingAreaCoordinatorViewModel>();
    private IUserIntentRouter Keys => _services.GetRequiredService<IUserIntentRouter>();

    /// <summary>The app started on a session whose latest tab is <paramref name="plan"/>, so the graph shows it.</summary>
    private async Task ShowAsync(PlanRecord plan)
    {
        var tab = new TaskRecord
        {
            Id = Guid.NewGuid(), SessionId = _session, Sequence = 1, UserPrompt = plan.Goal, PromptType = "Plan",
            PlanId = plan.Id, Status = TaskRunStatus.Completed, StartedAtUtc = DateTime.UtcNow
        };
        await _store.SavePlanAsync(plan);
        await _store.SaveTaskAsync(tab);
        await _store.SaveSessionAsync(new SessionRecord(_session, "Plans", null, null, DateTime.UtcNow, DateTime.UtcNow,
            1, tab.Id, 2, SessionTokenTotals.Empty, SessionContextState.Empty));
        await _store.SetCurrentSessionIdAsync(_session);
        _ = Strip;

        await _services.GetRequiredService<SessionHistoryViewModel>().InitializeAsync();
        await Plan.WhenSettledAsync().WaitAsync(TimeSpan.FromSeconds(30));
        Assert.Equal(plan.Id, Staging.ShownPlan?.PlanId);
    }

    private PlanRecord Draft(params string[] titles) =>
        PlanTestData.Plan(titles.Select((t, i) => PlanTestData.Task(i, t, title: t)).ToArray(), sessionId: _session) with { ChallengeLevel = "Moderate" };

    [Fact]
    public async Task A_shown_draft_is_offered_on_the_strip_and_the_key_approves_and_runs_it()
    {
        await ShowAsync(Draft("Cache store", "Use it", "Tests"));

        Assert.True(Strip.IsShown);
        Assert.Equal("PLAN DRAFT", Strip.PlanStepBadge);
        Assert.Equal("3 tasks · Moderate", Strip.PlanStepSummary);
        Assert.Equal("Approve and run", Strip.PlanStepAction);
        Assert.False(Strip.IsPlanStepBlocked);

        // The prompt box usually has the focus right after planning: the key is not typing, so it works from there.
        Assert.True(Keys.TryExecuteShortcut(PlanStepKey, textFieldFocused: true));
        await _executor.Started.WaitAsync(TimeSpan.FromSeconds(30));

        Assert.True(Plan.IsApproved);
        Assert.False(Strip.HasPlanStep);
    }

    [Fact]
    public async Task A_draft_that_cannot_be_approved_says_why_and_the_key_does_nothing()
    {
        await ShowAsync(Draft("Cache store", "Use it"));

        Plan.Tasks[1].Title = string.Empty;

        Assert.True(Strip.HasPlanStep);
        Assert.Equal("Task 2 needs a title and a prompt.", Strip.PlanStepBlockedReason);
        Assert.False(Strip.RunPlanStepCommand.CanExecute(null));
        Assert.False(Keys.TryExecuteShortcut(PlanStepKey));
        Assert.True(Plan.IsDraft);

        Plan.Tasks[1].Title = "Use it";

        Assert.False(Strip.IsPlanStepBlocked);
        Assert.True(Strip.RunPlanStepCommand.CanExecute(null));
    }

    [Fact]
    public async Task A_stopped_plan_is_offered_to_continue()
    {
        var done = PlanTestData.Task(0, "Cache store", PlanTaskStatus.Applied, title: "Cache store");
        var left = PlanTestData.Task(1, "Use it", title: "Use it");
        await ShowAsync(PlanTestData.Plan(new[] { done, left }, sessionId: _session, state: PlanState.Approved));

        Assert.Equal("PLAN STOPPED", Strip.PlanStepBadge);
        Assert.Equal("1 of 2 tasks applied", Strip.PlanStepSummary);
        Assert.Equal("Continue", Strip.PlanStepAction);

        Assert.True(Keys.TryExecuteShortcut(PlanStepKey));
        await _executor.Started.WaitAsync(TimeSpan.FromSeconds(30));

        Assert.False(Strip.HasPlanStep);
    }

    [Fact]
    public async Task The_step_goes_with_the_plan_when_the_graph_shows_something_else()
    {
        await ShowAsync(Draft("Cache store"));
        Assert.Equal("1 task · Moderate", Strip.PlanStepSummary);

        Staging.ShowPlan(null);

        Assert.True(Plan.HasPlan);
        Assert.False(Strip.IsShown);
        Assert.False(Keys.TryExecuteShortcut(PlanStepKey));
        Assert.True(Plan.IsDraft);

        Staging.ShowPlan(Plan);

        Assert.True(Strip.HasPlanStep);
    }

    [Fact]
    public async Task A_change_to_arm_comes_before_Continue()
    {
        await ShowAsync(PlanTestData.Plan(new[] { PlanTestData.Task(0, "Use it", title: "Use it") }, sessionId: _session, state: PlanState.Approved));
        Assert.True(Strip.HasPlanStep);

        StageOneChange();

        Assert.NotNull(Staging.NextToApply);
        Assert.True(Plan.CanResume);
        Assert.False(Strip.HasPlanStep);
    }

    [Fact]
    public async Task The_plan_step_and_an_armed_or_offered_change_are_never_on_the_strip_together()
    {
        await ShowAsync(Draft("Cache store"));
        StageOneChange();
        Assert.True(Strip.HasPlanStep); // a draft in front, nothing armed
        int together = 0, seenArmed = 0;
        Strip.PropertyChanged += (_, _) =>
        {
            if (Strip.IsArmed) seenArmed++;
            if (Strip.HasPlanStep && (Strip.IsArmed || Strip.IsNextReady)) together++;
        };

        Assert.True(await Staging.ArmNextAsync());

        Assert.True(Strip.IsArmed);
        Assert.False(Strip.HasPlanStep);
        Assert.False(Strip.RunPlanStepCommand.CanExecute(null));
        Keys.TryExecuteShortcut(PlanStepKey); // goes to the armed change, as before
        Assert.True(Plan.IsDraft);

        await Staging.DisarmMutationAsync();

        Assert.False(Strip.IsArmed);
        Assert.True(Strip.HasPlanStep);

        Strip.IsNextReady = true; // Arm next is offered after an apply

        Assert.False(Strip.HasPlanStep);
        Assert.True(seenArmed > 0);
        Assert.Equal(0, together);
    }

    private void StageOneChange()
    {
        Staging.AcceptPayload(new TaskOutlineSchema(targetChanges: new[]
        {
            new TargetChangeItem("m1", "src/A.cs", "d", "Run1", MutationAction.ReplaceSymbol, "void Run1()")
        }));
        Staging.AcceptPayload(new MutationCodeResult("m1", ReplacementCode: "void Run1() { }", Succeeded: true));
    }

    /// <summary>Its run never ends, so the plan stays running once a task started.</summary>
    private sealed class RecordingExecutor : IPlanTaskExecutor
    {
        private readonly TaskCompletionSource _started = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public Task Started => _started.Task;

        public Task<TaskOutcome?> RunPlanTaskAsync(PlanTaskRun run, CancellationToken ct)
        {
            _started.TrySetResult();
            return new TaskCompletionSource<TaskOutcome?>().Task;
        }

        public Task<bool> ConfirmLargeOutlineAsync(int tokens, int threshold, CancellationToken ct) => Task.FromResult(true);

        public int StagedItemCount(Guid runId) => 0;
    }
}
