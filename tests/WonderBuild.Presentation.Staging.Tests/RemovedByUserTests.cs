using Microsoft.Extensions.DependencyInjection;
using WonderBuild.Core.Models;
using WonderBuild.Presentation.Abstractions;
using WonderBuild.Presentation.Staging.ViewModels.Components;
using WonderBuild.Presentation.Staging.ViewModels.Graph;
using Xunit;

namespace WonderBuild.Presentation.Tests;

/// <summary>
/// A card the user removes is announced on the graph shown (<see cref="StagingGraph.RemovedByUser"/>) while it is still
/// there, so the view can let it disintegrate; nothing else that takes cards away announces.
/// </summary>
public sealed class RemovedByUserTests
{
    private static StagingAreaCoordinatorViewModel CreateCoordinator()
    {
        var coordinator = PresentationHost.Create().GetRequiredService<StagingAreaCoordinatorViewModel>();
        coordinator.BuildInitialGraph(new PlanBuilder().WithDirectTargets(
            PlanBuilder.Target("m1", "FileA.cs", "A"),
            PlanBuilder.Target("m2", "FileA.cs", "B"),
            PlanBuilder.Target("m3", "FileB.cs", "C")).Build());
        return coordinator;
    }

    /// <summary>Each announcement, with whether every card in it was still on the graph then.</summary>
    private static List<(IReadOnlyList<IStagingVertex> Cards, bool StillShown)> Listen(StagingGraph graph)
    {
        var heard = new List<(IReadOnlyList<IStagingVertex>, bool)>();
        graph.RemovedByUser += cards => heard.Add((cards, cards.All(graph.ContainsVertex)));
        return heard;
    }

    [Fact]
    public void Rejecting_a_change_announces_its_card_while_it_is_still_on_the_graph()
    {
        var coordinator = CreateCoordinator();
        var graph = coordinator.StagingGraph!;
        var heard = Listen(graph);
        var change = coordinator.OrderedMutationQueue[1];

        coordinator.RejectMutation(change.ScopedId);

        var (cards, stillShown) = Assert.Single(heard);
        Assert.Same(change, Assert.Single(cards));
        Assert.True(stillShown);
        Assert.False(graph.ContainsVertex(change));
    }

    [Fact]
    public void Bringing_a_rejected_change_back_announces_nothing()
    {
        var coordinator = CreateCoordinator();
        var change = coordinator.OrderedMutationQueue[0];
        coordinator.RejectMutation(change.ScopedId);
        var heard = Listen(coordinator.StagingGraph!);

        coordinator.RejectMutation(change.ScopedId); // brought back

        Assert.Empty(heard);
        Assert.False(change.IsRejected);
    }

    [Fact]
    public void Rejecting_the_open_changes_announces_each_open_one_and_not_an_applied_one()
    {
        var coordinator = CreateCoordinator();
        var queue = coordinator.OrderedMutationQueue;
        queue[0].State = MutationState.Applied;
        var heard = Listen(coordinator.StagingGraph!);

        coordinator.RejectOpenMutations();

        Assert.Equal(new IStagingVertex[] { queue[1], queue[2] }, heard.SelectMany(h => h.Cards));
        Assert.All(heard, h => Assert.True(h.StillShown));
    }
}
