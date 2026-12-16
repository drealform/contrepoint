using System;
using System.Linq;
using Microsoft.Extensions.DependencyInjection;
using WonderBuild.Core.Ipc;
using WonderBuild.Core.Models;
using WonderBuild.Presentation;
using WonderBuild.Presentation.Abstractions;
using WonderBuild.Presentation.Staging;
using WonderBuild.Presentation.Staging.ViewModels.Components;
using WonderBuild.Presentation.Staging.ViewModels.Graph;
using Xunit;

namespace WonderBuild.Presentation.Tests;

public sealed class CorrectionDisplayTests
{
    private static StagingAreaCoordinatorViewModel CreateCoordinatorWithPlan()
    {
        var coordinator = PresentationHost.Create().GetRequiredService<StagingAreaCoordinatorViewModel>();

        coordinator.BuildInitialGraph(new ChangeSet("Moderate", "notes", false, "", Array.Empty<PlanChallenge>(), Array.Empty<PlanAlternative>(),
            new[]
            {
                new MutationTarget("m1", "src/A.cs", "a", "Run", MutationAction.ReplaceBlock, "void Run()"),
                new MutationTarget("m2", "src/B.cs", "b", "Stop", MutationAction.ReplaceBlock, "void Stop()")
            }));
        return coordinator;
    }

    private static ChangeSetRootVertex Root(StagingAreaCoordinatorViewModel c) => c.StagingGraph!.Vertices.OfType<ChangeSetRootVertex>().Single();

    [Fact]
    public void PlanSettled_FiresWhenNothingIsLeftToApply_IncludingConflicts_AndAgainAfterReSettling()
    {
        var coordinator = CreateCoordinatorWithPlan();
        int settled = 0;
        coordinator.ChangeSetSettled += () => settled++;
        var queue = coordinator.QueueStore.OrderedQueue;

        queue[0].State = MutationState.Conflict;
        coordinator.RefreshCompletionState();
        Assert.Equal(0, settled);

        queue[1].State = MutationState.Applied;
        coordinator.RefreshCompletionState();
        coordinator.RefreshCompletionState();
        Assert.Equal(1, settled);

        queue[0].State = MutationState.Pending;
        coordinator.RefreshCompletionState();
        queue[0].State = MutationState.Applied;
        coordinator.RefreshCompletionState();
        Assert.Equal(2, settled);
    }

    [Fact]
    public void PlanSettled_DoesNotFireWhenNothingWasApplied()
    {
        var coordinator = CreateCoordinatorWithPlan();
        int settled = 0;
        coordinator.ChangeSetSettled += () => settled++;
        foreach (var v in coordinator.QueueStore.OrderedQueue) v.State = MutationState.Skipped;

        coordinator.RefreshCompletionState();

        Assert.Equal(0, settled);
    }

    [Fact]
    public void DoneBanner_CountsHowTheChangesSettled_AndIsNeutralWhenNoneWasApplied()
    {
        var coordinator = CreateCoordinatorWithPlan();
        var root = Root(coordinator);
        var queue = coordinator.QueueStore.OrderedQueue;

        foreach (var v in queue) v.IsRejected = true;
        coordinator.RefreshCompletionState();
        Assert.True(root.IsDone);
        Assert.True(root.IsDoneNothingApplied);
        Assert.False(root.IsDoneApplied);
        Assert.Equal("DESIGN CLOSED — NO CHANGE APPLIED (2 REJECTED)", root.DoneBannerText);

        queue[0].IsRejected = false;
        queue[0].State = MutationState.Applied;
        coordinator.RefreshCompletionState();
        Assert.True(root.IsDoneApplied);
        Assert.False(root.IsDoneNothingApplied);
        Assert.Equal("✓ DESIGN COMPLETED — 1 APPLIED · 1 REJECTED", root.DoneBannerText);

        queue[1].IsRejected = false;
        queue[1].State = MutationState.Applied;
        coordinator.RefreshCompletionState();
        Assert.Equal("✓ DESIGN COMPLETED — ALL 2 CHANGES APPLIED", root.DoneBannerText);

        queue[1].State = MutationState.Skipped;
        coordinator.RefreshCompletionState();
        Assert.Equal("✓ DESIGN COMPLETED — 1 APPLIED · 1 SKIPPED", root.DoneBannerText);
    }

    [Fact]
    public void ShowCorrection_OffersTheFix_AndMarksOnlyMutationsInFilesWithNewErrors()
    {
        var coordinator = CreateCoordinatorWithPlan();
        bool fixRequested = false;
        coordinator.FixErrorsRequested += () => fixRequested = true;

        coordinator.ShowCorrection(new CorrectionStatus(CorrectionState.ErrorsFound, new[]
        {
            new WorkspaceDiagnostic("src/A.cs", 12, "CS0103", "The name 'x' does not exist in the current context"),
            new WorkspaceDiagnostic("src/A.cs", 20, "CS1002", "; expected")
        }));

        var root = Root(coordinator);
        Assert.True(root.CanFixErrors);
        Assert.Contains("2", root.FixErrorsButtonText);
        Assert.Contains("A.cs:12  CS0103", root.NewErrorsToolTip);

        var queue = coordinator.QueueStore.OrderedQueue;
        Assert.Equal("⚠ 2 new error(s) in file", queue.Single(v => v.Id == "m1").NewErrorsBadgeText);
        Assert.False(queue.Single(v => v.Id == "m2").HasNewErrors);

        root.FixErrorsCommand!.Execute(null);
        Assert.True(fixRequested);
    }

    [Fact]
    public void ShowCorrection_ForAFollowUpTask_ShowsRemainingErrorsWithoutAnotherFix()
    {
        var coordinator = CreateCoordinatorWithPlan();
        coordinator.ShowCorrection(new CorrectionStatus(CorrectionState.ErrorsRemaining, new[] { new WorkspaceDiagnostic("src/B.cs", 3, "CS0029", "Cannot convert") }));

        var root = Root(coordinator);
        Assert.True(root.HasNewErrors);
        Assert.False(root.CanFixErrors);
        Assert.False(string.IsNullOrWhiteSpace(root.CorrectionBannerText));

        coordinator.ShowCorrection(CorrectionStatus.Hidden);
        Assert.False(root.HasNewErrors);
        Assert.All(coordinator.QueueStore.OrderedQueue, v => Assert.False(v.HasNewErrors));
    }
}
