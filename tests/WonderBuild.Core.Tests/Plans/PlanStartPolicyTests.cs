using WonderBuild.Core.History;
using WonderBuild.Core.Plans;

namespace WonderBuild.Core.Tests.Plans;

/// <summary>When a plan's next task may start: one after another, or chained one layer ahead (decision 41).</summary>
public sealed class PlanStartPolicyTests
{
    private static readonly IPlanStartPolicy Sequential = new SequentialStartPolicy();
    private static readonly IPlanStartPolicy Chained = new ChainedStartPolicy();

    private static PlannedTask Task(int order, PlanTaskStatus status, params PlannedTask[] needs) =>
        new(Guid.NewGuid(), order, $"task {order}", null, null, needs.Select(n => n.Id).ToList(), false, null, null, status, null);

    private static PlanRecord Plan(params PlannedTask[] tasks) =>
        new(Guid.NewGuid(), Guid.NewGuid(), "Goal", DateTime.UtcNow, DateTime.UtcNow, null, null, false, tasks, State: PlanState.Approved);

    private static PlannedTask With(PlannedTask task, PlanTaskStatus status) => task with { Status = status };

    // --- Sequential: today's rule ---

    [Fact]
    public void Sequential_starts_the_first_pending_task_whose_needs_are_applied_in_the_selected_session()
    {
        var a = Task(0, PlanTaskStatus.Applied);
        var b = Task(1, PlanTaskStatus.Pending, a);
        var c = Task(2, PlanTaskStatus.Pending, b);

        var start = Sequential.Next(Plan(a, b, c));

        Assert.Equal(b.Id, start?.Task.Id);
        Assert.False(start!.InOwnSession);
    }

    [Theory]
    [InlineData(PlanTaskStatus.Generating)]
    [InlineData(PlanTaskStatus.Staged)]
    [InlineData(PlanTaskStatus.Completed)]
    public void Sequential_starts_nothing_while_a_task_is_generating_or_staged(PlanTaskStatus busy)
    {
        var a = Task(0, busy);
        var b = Task(1, PlanTaskStatus.Pending, a);
        var unrelated = Task(2, PlanTaskStatus.Pending);

        Assert.False(Sequential.MayStart(Plan(a, b, unrelated)));
        Assert.Null(Sequential.Next(Plan(a, b, unrelated)));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void An_error_hold_blocks_every_start(bool chained)
    {
        var policy = chained ? Chained : Sequential;
        var held = Task(0, PlanTaskStatus.Applied) with { HoldsForErrors = true };
        var b = Task(1, PlanTaskStatus.Applied);
        var c = Task(2, PlanTaskStatus.Pending, b);

        Assert.False(policy.MayStart(Plan(held, b, c)));
        Assert.Null(policy.Next(Plan(held, b, c)));
        Assert.Equal(c.Id, policy.Next(Plan(held with { HoldsForErrors = false }, b, c))?.Task.Id);
    }

    // --- Chained: decision 41 ---

    [Theory]
    [InlineData(PlanTaskStatus.Staged)]
    [InlineData(PlanTaskStatus.Completed)]
    public void Chained_A_B_C_B_starts_on_a_generated_A_in_its_own_session_and_C_waits_until_A_is_applied(PlanTaskStatus generated)
    {
        var a = Task(0, generated);
        var b = Task(1, PlanTaskStatus.Pending, a);
        var c = Task(2, PlanTaskStatus.Pending, b);

        var start = Chained.Next(Plan(a, b, c));
        Assert.Equal(b.Id, start?.Task.Id);
        Assert.True(start!.InOwnSession);

        // B staged too: C needs B (generated), but B needs A, which is not on disk yet.
        var bStaged = With(b, PlanTaskStatus.Staged);
        Assert.Null(Chained.Next(Plan(a, bStaged, c)));

        // A applied: C starts on B, in its own session since B is staged.
        var afterApply = Chained.Next(Plan(With(a, PlanTaskStatus.Applied), bStaged, c));
        Assert.Equal(c.Id, afterApply?.Task.Id);
        Assert.True(afterApply!.InOwnSession);
        Assert.Equal(new[] { bStaged.Id }, PlanRunState.NeedsNotOnDisk(Plan(With(a, PlanTaskStatus.Applied), bStaged, c), c).Select(t => t.Id));
    }

    [Fact]
    public void Chained_an_unrelated_task_waits_while_another_is_staged()
    {
        var a = Task(0, PlanTaskStatus.Staged);
        var unrelated = Task(1, PlanTaskStatus.Pending);

        Assert.Null(Chained.Next(Plan(a, unrelated)));

        var start = Chained.Next(Plan(With(a, PlanTaskStatus.Applied), unrelated));
        Assert.Equal(unrelated.Id, start?.Task.Id);
        Assert.False(start!.InOwnSession); // nothing staged: the selected session, as before
    }

    [Fact]
    public void Chained_a_revised_task_may_start_while_another_is_staged()
    {
        var a = Task(0, PlanTaskStatus.Pending);
        var b = Task(1, PlanTaskStatus.Staged);

        var start = Chained.Next(Plan(a, b), preferred: a.Id);

        Assert.Equal(a.Id, start?.Task.Id);
        Assert.True(start!.InOwnSession);
    }

    [Fact]
    public void Chained_nothing_starts_while_a_task_is_generating()
    {
        var a = Task(0, PlanTaskStatus.Staged);
        var generating = Task(1, PlanTaskStatus.Generating, a);
        var c = Task(2, PlanTaskStatus.Pending, a);

        Assert.Null(Chained.Next(Plan(a, generating, c)));
    }

    // --- Apply order (decision 37) ---

    [Fact]
    public void A_staged_task_may_not_be_applied_before_the_tasks_it_needs()
    {
        var a = Task(0, PlanTaskStatus.Staged);
        var x = Task(1, PlanTaskStatus.Staged);
        var b = Task(2, PlanTaskStatus.Staged, a, x);

        Assert.Equal("Apply tasks 1 and 2 first: this task's changes are written against their changes.", PlanRunState.ApplyBlockedReason(Plan(a, x, b), b));
        Assert.Equal("Apply task 2 first: this task's changes are written against its changes.",
            PlanRunState.ApplyBlockedReason(Plan(With(a, PlanTaskStatus.Applied), x, b), b));
        Assert.Null(PlanRunState.ApplyBlockedReason(Plan(With(a, PlanTaskStatus.Applied), With(x, PlanTaskStatus.Rejected), b), b));
        Assert.Null(PlanRunState.ApplyBlockedReason(Plan(a, x, b), a));
    }
}
