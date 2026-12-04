using Microsoft.Extensions.DependencyInjection;
using WonderBuild.Core.Models;
using WonderBuild.Core.Orchestration.Schemas;
using WonderBuild.Presentation.Staging.ViewModels.Components;

namespace WonderBuild.Presentation.Tests;

/// <summary>A finished run's change baselines reach its session's change set and snapshot, and come back with a restore.</summary>
public sealed class StagingFileBaselinesTests
{
    private static readonly FileBaseline A = new("C:/W/src/A.cs", "class A {}");

    private static TaskOutlineSchema Outline() =>
        new(targetChanges: new[] { new TargetChangeItem("m1", "src/A.cs", "a", "Run", MutationAction.ReplaceSymbol, string.Empty) });

    [Fact]
    public void Baselines_reach_the_change_set_and_its_snapshot_only_once_it_exists()
    {
        var staging = PresentationHost.Create().GetRequiredService<StagingAreaCoordinatorViewModel>();
        var run = staging.BeginRun(Guid.NewGuid(), null, inOwnSession: true);
        run.UpdateFileBaselines(new[] { A });
        Assert.Null(run.CurrentChangeSet);

        run.AcceptPayload(Outline());
        Assert.Null(run.CurrentChangeSet!.FileBaselines);

        run.UpdateFileBaselines(new[] { A });

        Assert.Equal(new[] { A }, run.CurrentChangeSet!.FileBaselines);
        Assert.Equal(new[] { A }, run.CaptureGraphSnapshot()!.ChangeSet.FileBaselines);
    }

    [Fact]
    public void A_restored_snapshot_brings_its_baselines_back_to_the_session()
    {
        var staging = PresentationHost.Create().GetRequiredService<StagingAreaCoordinatorViewModel>();
        var run = staging.BeginRun(Guid.NewGuid(), null, inOwnSession: false);
        run.AcceptPayload(Outline());
        run.UpdateFileBaselines(new[] { A });
        var snapshot = run.CaptureGraphSnapshot()!;

        staging.Clear();
        staging.RestoreGraphSnapshot(snapshot);

        Assert.Equal(new[] { A }, staging.CaptureGraphSnapshot()!.ChangeSet.FileBaselines);
    }
}
