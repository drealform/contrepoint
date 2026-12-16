using Microsoft.Extensions.DependencyInjection;
using WonderBuild.Core.Models;
using WonderBuild.Core.Orchestration.Schemas;
using WonderBuild.Presentation.Abstractions;
using WonderBuild.Presentation.Staging.Abstractions;
using WonderBuild.Presentation.Staging.ViewModels.Components;
using WonderBuild.Presentation.Staging.ViewModels.Graph;

namespace WonderBuild.Presentation.Tests;

/// <summary>"Retry Failed (N)" on the change set: shown only while some code generation failed, retried in one batch.</summary>
public sealed class RetryFailedMutationsTests
{
    private sealed class RecordingSynthesis : IStagingBranchSynthesisService
    {
        public List<string[]> Batches { get; } = new();
        public Func<MutationVertex, MutationCodeResult>? Answer { get; set; }
        public bool IsBusy => false;
        public event Action? BusyChanged { add { } remove { } }

        public Task SynthesizeMutationsBatchAsync(IReadOnlyList<MutationVertex> mutations, string taskTitle, IStagingSynthesisTarget coordinator, IAgentProfileProvider agentConfig, CancellationToken ct = default, IReadOnlyList<string>? contextFiles = null)
        {
            Batches.Add(mutations.Select(m => m.Id).ToArray());
            if (Answer != null)
            {
                foreach (var m in mutations) coordinator.UpdateMutationResult(Answer(m));
            }
            return Task.CompletedTask;
        }

        public Task RetryMutationSynthesisAsync(ScopedMutationId targetId, IStagingSynthesisTarget coordinator, IAgentProfileProvider agentConfig, CancellationToken ct = default, IReadOnlyList<string>? contextFiles = null, bool readFilesAgain = false) => Task.CompletedTask;
        public Task SynthesizeAlternativeBranchAsync(PlanAlternative option, IStagingSynthesisTarget coordinator, IAgentProfileProvider agentConfig, CancellationToken ct = default) => Task.CompletedTask;
    }

    private static (StagingAreaCoordinatorViewModel Coordinator, RecordingSynthesis Synthesis) Create()
    {
        var synthesis = new RecordingSynthesis();
        var coordinator = PresentationHost.Create(replace: s => s.AddSingleton<IStagingBranchSynthesisService>(synthesis))
            .GetRequiredService<StagingAreaCoordinatorViewModel>();
        coordinator.BuildInitialGraph(new PlanBuilder().WithDirectTargets(
            PlanBuilder.Target("a", "Worker.cs", "RunA"),
            PlanBuilder.Target("b", "Worker.cs", "RunB"),
            PlanBuilder.Target("c", "Worker.cs", "RunC")).Build());
        return (coordinator, synthesis);
    }

    private static ChangeSetRootVertex Root(StagingAreaCoordinatorViewModel coordinator) =>
        coordinator.StagingGraph!.Vertices.OfType<ChangeSetRootVertex>().Single();

    private static MutationVertex Change(StagingAreaCoordinatorViewModel coordinator, string id) =>
        coordinator.OrderedMutationQueue.Single(m => m.Id == id);

    private static void Fail(StagingAreaCoordinatorViewModel coordinator, string id) =>
        coordinator.UpdateMutationResult(new MutationCodeResult(id, string.Empty, Succeeded: false, ErrorMessage: "HTTP 429"));

    [Fact]
    public async Task Failed_changes_are_counted_on_the_change_set_and_retried_together_in_one_batch()
    {
        var (coordinator, synthesis) = Create();
        Assert.False(Root(coordinator).CanRetryFailed);

        Fail(coordinator, "a");
        Fail(coordinator, "c");
        coordinator.UpdateMutationResult(new MutationCodeResult("b", "void RunB() { }"));
        Assert.Equal(2, Root(coordinator).FailedMutationsCount);
        Assert.True(Root(coordinator).CanRetryFailed);
        Assert.Equal("↻ Retry Failed (2)", Root(coordinator).FailedMutationsButtonText);

        // One request for both; "a" now succeeds, "c" fails again with its new reason.
        synthesis.Answer = m => m.Id == "a"
            ? new MutationCodeResult("a", "void RunA() { }")
            : new MutationCodeResult(m.Id, string.Empty, Succeeded: false, ErrorMessage: "HTTP 500");
        await coordinator.RetryFailedMutationsAsync();

        Assert.Equal(new[] { "a", "c" }, Assert.Single(synthesis.Batches).OrderBy(id => id));
        Assert.Equal(MutationState.Pending, Change(coordinator, "a").State);
        Assert.True(Change(coordinator, "a").IsLoaded);
        Assert.Equal(MutationState.Error, Change(coordinator, "c").State);
        Assert.Equal("HTTP 500", Change(coordinator, "c").ErrorMessage);
        Assert.Equal(1, Root(coordinator).FailedMutationsCount);
    }

    [Fact]
    public async Task A_rejected_failed_change_is_neither_counted_nor_retried_and_nothing_failed_sends_nothing()
    {
        var (coordinator, synthesis) = Create();
        await coordinator.RetryFailedMutationsAsync();
        Assert.Empty(synthesis.Batches);

        Fail(coordinator, "a");
        coordinator.RejectMutation(Change(coordinator, "a").ScopedId);
        Assert.Equal(0, Root(coordinator).FailedMutationsCount);
        Assert.False(Root(coordinator).CanRetryFailed);

        await coordinator.RetryFailedMutationsAsync();
        Assert.Empty(synthesis.Batches);
    }
}
