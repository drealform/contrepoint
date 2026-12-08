using WonderBuild.Presentation.Staging.ViewModels.Graph;
using Xunit;

namespace WonderBuild.Presentation.Tests;

/// <summary>Cards the user removes from the plan graph are announced on it while still there (they may disintegrate).</summary>
public sealed partial class PlanGraphTests
{
    [Fact]
    public void A_removed_task_is_announced_on_the_plan_graph_before_the_graph_is_built_without_it()
    {
        var coordinator = CreateCoordinator();
        var first = new FakeTask(1, "Cache store");
        var second = new FakeTask(2, "Use it", first.Id);
        var plan = new FakePlan(first, second);
        coordinator.ShowPlan(plan);
        var graph = Shown(coordinator);
        var card = NodeOf(graph, second);
        IReadOnlyList<IStagingVertex>? heard = null;
        bool stillShown = false;
        graph.RemovedByUser += cards => (heard, stillShown) = (cards, cards.All(graph.ContainsVertex));

        plan.Remove(second);

        Assert.Same(card, Assert.Single(heard!));
        Assert.True(stillShown);
        Assert.DoesNotContain(Shown(coordinator).Vertices.OfType<PlanTaskVertex>(), v => ReferenceEquals(v.Task, second));
    }

    [Fact]
    public void A_change_removed_in_a_tasks_own_session_is_announced_on_the_plan_graph_that_shows_it()
    {
        var t = TwoLive.Start(aSelected: true);
        var graph = Shown(t.Staging);
        var change = t.SessionB.ActiveQueue.Single();
        IReadOnlyList<IStagingVertex>? heard = null;
        graph.RemovedByUser += cards => heard = cards;

        t.SessionB.Graph!.AnnounceRemovedByUser(new IStagingVertex[] { change });

        Assert.Same(change, Assert.Single(heard!));
    }
}
