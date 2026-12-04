using Microsoft.Extensions.DependencyInjection;
using WonderBuild.Core.History;
using WonderBuild.Core.Models;
using WonderBuild.Presentation.Staging.ViewModels.Components;

namespace WonderBuild.Presentation.Tests;

public sealed class StagingGraphSnapshotRestoreTests
{
    private static StagingAreaCoordinatorViewModel CreateCoordinator() =>
        PresentationHost.Create().GetRequiredService<StagingAreaCoordinatorViewModel>();

    private static ChangeSet CreateTestPlan(params string[] targetIds) => new PlanBuilder()
        .WithDirectTargets(targetIds.Select(id => PlanBuilder.Target(id, "Worker.cs", "Run")).ToArray())
        .Build();

    // Historical snapshots must never restore as Active or Copied (that would lock the interaction gate);
    // finished states are kept.
    [Theory]
    [InlineData(MutationState.Active, MutationState.Copied, MutationState.Pending, MutationState.Pending)]
    [InlineData(MutationState.Applied, MutationState.Skipped, MutationState.Applied, MutationState.Skipped)]
    public void Restore_DegradesInFlightStatesAndKeepsFinishedOnes(
        MutationState savedM1, MutationState savedM2, MutationState expectedM1, MutationState expectedM2)
    {
        var coordinator = CreateCoordinator();
        var plan = CreateTestPlan("m1", "m2");

        static MutationOverlay Overlay(string id, MutationState state) => new(
            ScopeId: ScopedMutationId.DirectScope,
            MutationId: id,
            State: state,
            Action: MutationAction.ReplaceSymbol,
            SearchAnchor: "Run()",
            ReplacementCode: "Run();",
            IsRejected: false,
            ErrorMessage: null);

        var snapshot = new TaskGraphSnapshot(
            ChangeSet: plan,
            RawAgentResponse: "Plan generated.",
            SelectedAlternativeId: null,
            ExpandedAlternativeIds: Array.Empty<string>(),
            IsAlternativesHubExpanded: false,
            Mutations: new[] { Overlay("m1", savedM1), Overlay("m2", savedM2) },
            ActiveQueue: new[] { ScopedMutationId.Direct("m1"), ScopedMutationId.Direct("m2") }
        );

        coordinator.RestoreGraphSnapshot(snapshot);

        var restoredM1 = coordinator.QueueStore.Find(ScopedMutationId.Direct("m1"));
        var restoredM2 = coordinator.QueueStore.Find(ScopedMutationId.Direct("m2"));

        Assert.NotNull(restoredM1);
        Assert.NotNull(restoredM2);
        Assert.Equal(expectedM1, restoredM1.State);
        Assert.Equal(expectedM2, restoredM2.State);
    }

    [Fact]
    public void Restore_KeepsTheSavedQueueOrder()
    {
        var coordinator = CreateCoordinator();
        var plan = CreateTestPlan("m1", "m2");

        var snapshot = new TaskGraphSnapshot(
            ChangeSet: plan,
            RawAgentResponse: "Agent response text",
            SelectedAlternativeId: null,
            ExpandedAlternativeIds: Array.Empty<string>(),
            IsAlternativesHubExpanded: false,
            Mutations: Array.Empty<MutationOverlay>(),
            ActiveQueue: new[] { ScopedMutationId.Direct("m2"), ScopedMutationId.Direct("m1") }
        );

        coordinator.RestoreGraphSnapshot(snapshot);

        Assert.Equal(2, coordinator.OrderedMutationQueue.Count);
        Assert.Equal("m2", coordinator.OrderedMutationQueue[0].Id);
        Assert.Equal("m1", coordinator.OrderedMutationQueue[1].Id);
    }
}
