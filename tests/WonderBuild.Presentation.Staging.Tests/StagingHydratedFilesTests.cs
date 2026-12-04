using Microsoft.Extensions.DependencyInjection;
using WonderBuild.Core.Models;
using WonderBuild.Presentation.Staging.ViewModels.Components;
using WonderBuild.Presentation.Staging.ViewModels.Graph;

namespace WonderBuild.Presentation.Tests;

/// <summary>The files a run loaded, on its session (docs/ask-context-modes.md, AC-1 and AC-2).</summary>
public sealed class StagingHydratedFilesTests
{
    private static ChangeSet Plan(params string[] files) => new ChangeSet("Moderate", "notes", false, "", Array.Empty<PlanChallenge>(),
        Array.Empty<PlanAlternative>(), new[] { new MutationTarget("m1", "src/A.cs", "a", "Run", MutationAction.ReplaceBlock, "void Run()") })
    { HydratedFiles = files };

    [Fact]
    public void Files_loaded_after_the_change_set_arrived_reach_the_change_set_its_root_and_its_snapshot()
    {
        var staging = PresentationHost.Create().GetRequiredService<StagingAreaCoordinatorViewModel>();
        var run = staging.BeginRun(Guid.NewGuid(), null, inOwnSession: true);
        run.UpdateHydratedFiles(new[] { "src/A.cs" }); // no change set yet: nothing to update
        Assert.Null(run.CurrentChangeSet);

        staging.ForRun(run.RunId!.Value)!.AcceptPayload(new WonderBuild.Core.Orchestration.Schemas.TaskOutlineSchema(
            targetChanges: new[] { new WonderBuild.Core.Orchestration.Schemas.TargetChangeItem("m1", "src/A.cs", "a", "Run", MutationAction.ReplaceSymbol, string.Empty) }),
            new[] { "src/A.cs" });
        run.UpdateHydratedFiles(new[] { "src/A.cs", "src/B.cs" });

        Assert.Equal(new[] { "src/A.cs", "src/B.cs" }, run.CurrentChangeSet!.HydratedFiles);
        Assert.Equal(new[] { "src/A.cs", "src/B.cs" }, run.CaptureGraphSnapshot()!.ChangeSet.HydratedFiles);
    }

    [Fact]
    public void The_root_of_the_shown_change_set_lists_the_files_loaded_later()
    {
        var staging = PresentationHost.Create().GetRequiredService<StagingAreaCoordinatorViewModel>();
        var run = staging.BeginRun(Guid.NewGuid(), null, inOwnSession: false);
        staging.BuildInitialGraph(Plan("src/A.cs"));

        run.UpdateHydratedFiles(new[] { "src/A.cs", "src/B.cs" });

        var root = staging.StagingGraph!.Vertices.OfType<ChangeSetRootVertex>().Single();
        Assert.Equal(new[] { "src/A.cs", "src/B.cs" }, root.HydratedFiles);
    }

    [Fact]
    public void A_run_bound_to_a_session_drops_the_previous_runs_reported_files()
    {
        var staging = PresentationHost.Create().GetRequiredService<StagingAreaCoordinatorViewModel>();
        staging.SelectedDisplay.HydrationFiles = new[] { "src/previous.cs" };
        staging.SelectedDisplay.HasHydrationFiles = true;

        staging.BeginRun(Guid.NewGuid(), null, inOwnSession: false);

        Assert.Empty(staging.SelectedDisplay.HydrationFiles);
        Assert.False(staging.SelectedDisplay.HasHydrationFiles);
    }
}
