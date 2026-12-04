using Microsoft.Extensions.DependencyInjection;
using WonderBuild.Core.Models;
using WonderBuild.Presentation.Staging.ViewModels.Components;

namespace WonderBuild.Presentation.Tests;

/// <summary>
/// The change queue (focus view, Linear Codex) follows the execution order: it stays in one file only while no change
/// there waits for another file's change. The graph still groups the changes under their file.
/// </summary>
public sealed class MutationQueueOrderTests
{
    private static StagingAreaCoordinatorViewModel CoordinatorWith(params MutationTarget[] targets)
    {
        var coordinator = PresentationHost.Create().GetRequiredService<StagingAreaCoordinatorViewModel>();
        coordinator.BuildInitialGraph(new ChangeSet("Moderate", "notes", false, "", Array.Empty<PlanChallenge>(), Array.Empty<PlanAlternative>(), targets));
        return coordinator;
    }

    private static string[] QueueOf(params MutationTarget[] targets) =>
        CoordinatorWith(targets).QueueStore.OrderedQueue.Select(m => m.Id).ToArray();

    private static MutationTarget Change(string id, string file, int order, params string[] dependsOn) =>
        new(id, file, id, id, MutationAction.ReplaceBlock, $"void {id}()", ExecutionOrder: order, DependsOn: dependsOn);

    [Theory]
    [InlineData(true, new[] { "a1", "b1", "a2" })]  // a2 needs b1: grouping by file would have put a2 first
    [InlineData(false, new[] { "a1", "a2", "b1" })] // no such dependency: the queue finishes a file first
    public void A_change_waiting_for_another_files_change_comes_after_it(bool a2DependsOnB1, string[] expected)
    {
        Assert.Equal(expected, QueueOf(
            Change("a1", "src/A.cs", 1),
            Change("b1", "src/B.cs", 2),
            Change("a2", "src/A.cs", 3, a2DependsOnB1 ? new[] { "b1" } : Array.Empty<string>())));
    }

    [Fact]
    public void Each_card_shows_its_place_in_the_queue()
    {
        var coordinator = CoordinatorWith(
            Change("a1", "src/A.cs", 1),
            Change("b1", "src/B.cs", 2),
            Change("a2", "src/A.cs", 3, "b1"));

        var positions = coordinator.QueueStore.OrderedQueue.ToDictionary(m => m.Id, m => m.QueuePosition);
        Assert.Equal(new Dictionary<string, int> { ["a1"] = 1, ["b1"] = 2, ["a2"] = 3 }, positions);

        coordinator.QueueStore.SetActiveQueue(new[] { coordinator.QueueStore.OrderedQueue[2] });
        Assert.Equal(1, coordinator.QueueStore.Find("a2")!.QueuePosition);
        Assert.Equal(0, coordinator.QueueStore.Find("a1")!.QueuePosition); // no longer queued: no number
    }
}
