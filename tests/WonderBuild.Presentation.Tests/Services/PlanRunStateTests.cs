using WonderBuild.Core.History;
using WonderBuild.Core.Plans;

namespace WonderBuild.Presentation.Tests.Services;

public sealed class PlanRunStateTests
{
    private static PlannedTask Task(PlanTaskStatus status, bool holdsForErrors = false) =>
        PlanTestData.Task(status: status, holdsForErrors: holdsForErrors);

    private static PlanRecord Plan(PlanState state, params PlannedTask[] tasks) => PlanTestData.Plan(tasks, state: state);

    [Theory]
    [InlineData(PlanTaskStatus.Pending, true)]
    [InlineData(PlanTaskStatus.Generating, true)]
    [InlineData(PlanTaskStatus.Staged, true)]
    [InlineData(PlanTaskStatus.Completed, true)]
    [InlineData(PlanTaskStatus.Paused, true)]
    [InlineData(PlanTaskStatus.Failed, true)]
    [InlineData(PlanTaskStatus.Applied, false)]
    [InlineData(PlanTaskStatus.Rejected, false)]
    [InlineData(PlanTaskStatus.Cancelled, false)]
    [InlineData(PlanTaskStatus.Dropped, false)]
    public void An_approved_plan_is_resumable_while_a_task_is_open(PlanTaskStatus status, bool resumable)
    {
        var plan = Plan(PlanState.Approved, Task(PlanTaskStatus.Applied), Task(status));

        Assert.Equal(resumable, PlanRunState.IsResumable(plan));
        Assert.Equal(resumable, PlanRunState.CanCancel(plan));
    }

    [Theory]
    [InlineData(PlanState.Draft)]
    [InlineData(PlanState.Corrected)]
    public void Only_an_approved_plan_resumes(PlanState state)
    {
        var plan = Plan(state, Task(PlanTaskStatus.Pending));

        Assert.False(PlanRunState.IsResumable(plan));
        Assert.False(PlanRunState.CanContinue(plan, isActivePlan: false));
    }

    [Theory]
    [InlineData(PlanTaskStatus.Generating)]
    [InlineData(PlanTaskStatus.Staged)]
    [InlineData(PlanTaskStatus.Completed)]
    public void A_running_or_staged_task_takes_the_plan(PlanTaskStatus status)
    {
        var plan = Plan(PlanState.Approved, Task(status), Task(PlanTaskStatus.Pending));

        Assert.True(PlanRunState.IsBusy(plan));
        Assert.False(PlanRunState.MayStartNextTask(plan));
        Assert.False(PlanRunState.IsIdleWithWork(plan));
        Assert.False(PlanRunState.CanRevise(plan));
        Assert.False(PlanRunState.CanContinue(plan, isActivePlan: true)); // it is already going on
        Assert.True(PlanRunState.CanContinue(plan, isActivePlan: false)); // left so by a restart
    }

    [Fact]
    public void New_errors_hold_the_next_task_but_continue_is_offered()
    {
        var plan = Plan(PlanState.Approved, Task(PlanTaskStatus.Applied, holdsForErrors: true), Task(PlanTaskStatus.Pending));

        Assert.False(PlanRunState.MayStartNextTask(plan));
        Assert.True(PlanRunState.IsIdleWithWork(plan));
        Assert.True(PlanRunState.CanContinue(plan, isActivePlan: true));
    }

    [Fact]
    public void A_running_plan_with_nothing_pending_offers_no_continue()
    {
        var plan = Plan(PlanState.Approved, Task(PlanTaskStatus.Applied), Task(PlanTaskStatus.Failed));

        Assert.False(PlanRunState.CanContinue(plan, isActivePlan: true)); // the failed task is retried, not continued
        Assert.True(PlanRunState.CanContinue(plan, isActivePlan: false));
    }

    [Theory]
    [InlineData(PlanTaskStatus.Failed)]
    [InlineData(PlanTaskStatus.Cancelled)]
    [InlineData(PlanTaskStatus.Paused)]
    public void A_running_plan_whose_pending_tasks_all_wait_on_the_user_offers_no_continue(PlanTaskStatus status)
    {
        var stopped = Task(status);
        var direct = PlanTestData.Task(order: 1, needs: new[] { stopped });
        var further = PlanTestData.Task(order: 2, needs: new[] { direct });

        Assert.False(PlanRunState.CanContinue(Plan(PlanState.Approved, stopped, direct, further), isActivePlan: true));
        Assert.True(PlanRunState.CanContinue(Plan(PlanState.Approved, stopped, direct, further, PlanTestData.Task(order: 3)), isActivePlan: true));
    }

    [Fact]
    public void A_draft_and_an_idle_approved_plan_can_be_revised_but_never_a_corrected_one()
    {
        Assert.True(PlanRunState.CanRevise(Plan(PlanState.Draft, Task(PlanTaskStatus.Pending))));
        Assert.True(PlanRunState.CanRevise(Plan(PlanState.Approved, Task(PlanTaskStatus.Applied), Task(PlanTaskStatus.Pending))));
        Assert.False(PlanRunState.CanRevise(Plan(PlanState.Corrected, Task(PlanTaskStatus.Pending))));
    }
}
