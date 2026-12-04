namespace WonderBuild.Core.Tests.Models;

public sealed class TaskSettlementTests
{
    private static MutationItemState Item(MutationLifecycleState state) => new()
    {
        Id = new ScopedMutationId(ScopedMutationId.DirectScope, Guid.NewGuid().ToString("N")),
        FilePath = "src/A.cs",
        Action = MutationAction.ReplaceSymbol,
        TargetSymbol = "A",
        Anchor = "class A",
        State = state
    };

    [Theory]
    [InlineData(MutationLifecycleState.Pending)]
    [InlineData(MutationLifecycleState.Ready)]
    [InlineData(MutationLifecycleState.Armed)]
    [InlineData(MutationLifecycleState.Conflict)]
    public void A_change_still_waiting_on_the_user_keeps_the_task_open(MutationLifecycleState waiting)
    {
        var items = new[] { Item(MutationLifecycleState.Applied), Item(waiting) };

        Assert.Equal(TaskSettlementResult.NotSettled, TaskSettlement.Evaluate(items));
    }

    [Fact]
    public void Applied_and_discarded_changes_settle_the_task_as_applied()
    {
        var items = new[] { Item(MutationLifecycleState.Applied), Item(MutationLifecycleState.Discarded) };

        Assert.Equal(TaskSettlementResult.Applied, TaskSettlement.Evaluate(items));
    }

    [Fact]
    public void Discarding_every_change_rejects_the_task()
    {
        var items = new[] { Item(MutationLifecycleState.Discarded), Item(MutationLifecycleState.Discarded) };

        Assert.Equal(TaskSettlementResult.Rejected, TaskSettlement.Evaluate(items));
    }

    [Fact]
    public void A_change_blocked_by_a_discarded_prerequisite_still_waits_for_the_user()
    {
        var blocked = Item(MutationLifecycleState.Ready) with { IsBlockedByDiscardedPrerequisite = true };

        Assert.Equal(TaskSettlementResult.NotSettled, TaskSettlement.Evaluate(new[] { Item(MutationLifecycleState.Discarded), blocked }));
    }

    [Fact]
    public void No_changes_is_not_a_settlement()
    {
        Assert.Equal(TaskSettlementResult.NotSettled, TaskSettlement.Evaluate(Array.Empty<MutationItemState>()));
    }
}
