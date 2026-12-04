using Microsoft.Extensions.DependencyInjection;
using WonderBuild.Core.History;
using WonderBuild.Core.Models;
using WonderBuild.Presentation.Staging.ViewModels.Components;
using WonderBuild.Presentation.Staging.ViewModels.Graph;

namespace WonderBuild.Presentation.Tests;

/// <summary>The bookmark on a change while no plan is shown: one per task, saved with its snapshot.</summary>
public sealed class ChangeBookmarkTests
{
    private static StagingAreaCoordinatorViewModel CreateCoordinator() =>
        PresentationHost.Create().GetRequiredService<StagingAreaCoordinatorViewModel>();

    private static ChangeSet PlanOf(params string[] targetIds) => new PlanBuilder()
        .WithDirectTargets(targetIds.Select(id => PlanBuilder.Target(id, "Worker.cs", "Run" + id)).ToArray())
        .Build();

    private static StagingAreaCoordinatorViewModel WithChanges(params string[] ids)
    {
        var coordinator = CreateCoordinator();
        coordinator.BuildInitialGraph(PlanOf(ids));
        return coordinator;
    }

    private static MutationVertex Change(StagingAreaCoordinatorViewModel coordinator, string id) =>
        coordinator.StagingGraph!.Vertices.OfType<MutationVertex>().Single(m => m.Id == id);

    private static string[] Bookmarked(StagingAreaCoordinatorViewModel coordinator) =>
        coordinator.StagingGraph!.Vertices.OfType<MutationVertex>().Where(m => m.IsBookmarked).Select(m => m.Id).ToArray();

    [Fact]
    public void Bookmarking_marks_the_change_moves_from_another_and_toggles_off()
    {
        var coordinator = WithChanges("m1", "m2");

        Change(coordinator, "m1").ToggleBookmarkCommand!.Execute(null);
        Assert.Equal(new[] { "m1" }, Bookmarked(coordinator));
        Assert.Equal("Remove bookmark", Change(coordinator, "m1").BookmarkMenuText);

        Change(coordinator, "m2").ToggleBookmarkCommand!.Execute(null);
        Assert.Equal(new[] { "m2" }, Bookmarked(coordinator));

        Change(coordinator, "m2").ToggleBookmarkCommand!.Execute(null);
        Assert.Empty(Bookmarked(coordinator));
        Assert.Equal("Bookmark", Change(coordinator, "m2").BookmarkMenuText);
    }

    [Fact]
    public void Bookmarking_saves_the_task()
    {
        var coordinator = WithChanges("m1");
        int queueChanges = 0;
        coordinator.OnMutationQueueStateChanged += () => queueChanges++;

        Change(coordinator, "m1").ToggleBookmarkCommand!.Execute(null);

        Assert.True(queueChanges >= 1);
        Assert.Equal(ScopedMutationId.Direct("m1"), coordinator.CaptureGraphSnapshot()!.BookmarkedChange);
    }

    [Fact]
    public void A_restored_snapshot_shows_its_bookmark_and_one_without_clears_it()
    {
        var coordinator = CreateCoordinator();
        var snapshot = new SnapshotBuilder(PlanOf("m1", "m2")).Build();

        coordinator.RestoreGraphSnapshot(snapshot with { BookmarkedChange = ScopedMutationId.Direct("m2") });
        Assert.Equal(new[] { "m2" }, Bookmarked(coordinator));

        coordinator.RestoreGraphSnapshot(snapshot);
        Assert.Empty(Bookmarked(coordinator));
        Assert.Null(coordinator.CaptureGraphSnapshot()!.BookmarkedChange);
    }

    [Fact]
    public void A_new_change_set_starts_without_a_bookmark()
    {
        var coordinator = WithChanges("m1");
        Change(coordinator, "m1").ToggleBookmarkCommand!.Execute(null);

        coordinator.BuildInitialGraph(PlanOf("m1"));

        Assert.Empty(Bookmarked(coordinator));
        Assert.Null(coordinator.CaptureGraphSnapshot()!.BookmarkedChange);
    }
}
