using Microsoft.Extensions.DependencyInjection;
using WonderBuild.Core.History;
using WonderBuild.Core.Models;
using WonderBuild.Presentation.Abstractions;
using WonderBuild.Presentation.Staging.ViewModels.Components;
using WonderBuild.Presentation.Staging.ViewModels.Graph;

namespace WonderBuild.Presentation.Tests;

/// <summary>While a plan is shown, one change across all its tasks is bookmarked, and the plan keeps it.</summary>
public sealed partial class PlanGraphTests
{
    private static MutationVertex ShownChange(StagingAreaCoordinatorViewModel coordinator, string id) =>
        Shown(coordinator).Vertices.OfType<MutationVertex>().Single(m => m.Id == id);

    private static string[] ShownBookmarks(StagingAreaCoordinatorViewModel coordinator) =>
        Shown(coordinator).Vertices.OfType<MutationVertex>().Where(m => m.IsBookmarked).Select(m => m.Id).ToArray();

    /// <summary>A plan with a settled task (change s1, its saved run expanded) and a running one (change m1).</summary>
    private static async Task<(StagingAreaCoordinatorViewModel Coordinator, FakePlan Plan, FakeTask Settled, FakeTask Running)> PlanWithTwoChangeSetsAsync()
    {
        var run = Guid.NewGuid();
        var snapshots = new FakeSnapshots(run, new PlanBuilder().WithDirectTargets(PlanBuilder.Target("s1", "src/Store.cs", "Store")).Build());
        var coordinator = PresentationHost.Create(s => s.AddSingleton<IPlanTaskSnapshotSource>(snapshots))
            .GetRequiredService<StagingAreaCoordinatorViewModel>();
        var settled = new FakeTask(1, "Store") { TaskRecordId = run, HasSettledRun = true };
        var running = new FakeTask(2, "Use", settled.Id) { IsActive = true };
        var plan = new FakePlan(settled, running);

        coordinator.ShowPlan(plan);
        Run(coordinator, running);
        coordinator.BuildInitialGraph(new PlanBuilder().WithDirectTargets(PlanBuilder.Target("m1", "src/Use.cs", "Use")).Build());
        Shown(coordinator).Vertices.OfType<PlanTaskVertex>().Single(v => v.Task == settled).ToggleChangesCommand!.Execute(null);
        for (int i = 0; i < 100 && !Shown(coordinator).Vertices.OfType<MutationVertex>().Any(m => m.Id == "s1"); i++) await Task.Delay(10);
        return (coordinator, plan, settled, running);
    }

    [Fact]
    public async Task One_change_is_bookmarked_across_the_plans_tasks_and_kept_on_the_plan()
    {
        var (coordinator, plan, settled, running) = await PlanWithTwoChangeSetsAsync();

        ShownChange(coordinator, "m1").ToggleBookmarkCommand!.Execute(null);
        Assert.Equal(PlanChangeBookmark.For(running.Id, ScopedMutationId.Direct("m1")), plan.BookmarkedChange);
        Assert.Equal(new[] { "m1" }, ShownBookmarks(coordinator));

        ShownChange(coordinator, "s1").ToggleBookmarkCommand!.Execute(null); // a settled (read-only) task's change too
        Assert.Equal(PlanChangeBookmark.For(settled.Id, ScopedMutationId.Direct("s1")), plan.BookmarkedChange);
        Assert.Equal(new[] { "s1" }, ShownBookmarks(coordinator));

        ShownChange(coordinator, "s1").ToggleBookmarkCommand!.Execute(null);
        Assert.Null(plan.BookmarkedChange);
        Assert.Empty(ShownBookmarks(coordinator));
    }

    [Fact]
    public async Task The_plans_bookmark_shows_only_with_the_plan_and_leaves_the_tasks_own_alone()
    {
        var (coordinator, plan, _, _) = await PlanWithTwoChangeSetsAsync();
        ShownChange(coordinator, "m1").ToggleBookmarkCommand!.Execute(null);

        coordinator.ShowPlan(null);
        Assert.Empty(ShownBookmarks(coordinator));
        Assert.Null(coordinator.CaptureGraphSnapshot()!.BookmarkedChange);

        coordinator.ShowPlan(plan);
        Assert.Equal(new[] { "m1" }, ShownBookmarks(coordinator));
    }
}
