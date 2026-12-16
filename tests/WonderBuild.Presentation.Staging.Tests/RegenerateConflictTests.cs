using Microsoft.Extensions.DependencyInjection;
using WonderBuild.Core.Models;
using WonderBuild.Core.Orchestration.Schemas;
using WonderBuild.Presentation.Abstractions;
using WonderBuild.Presentation.Staging.Abstractions;
using WonderBuild.Presentation.Staging.ViewModels.Components;
using WonderBuild.Presentation.Staging.ViewModels.Graph;

namespace WonderBuild.Presentation.Tests;

/// <summary>
/// A change in conflict (its target was edited after it was generated) can be regenerated from the current code, after
/// a warning that the task's plan was made from the old code.
/// </summary>
public sealed class RegenerateConflictTests
{
    private sealed class RecordingSynthesis : IStagingBranchSynthesisService
    {
        public List<(ScopedMutationId Id, bool ReadFilesAgain)> Retries { get; } = new();
        public bool IsBusy => false;
        public event Action? BusyChanged { add { } remove { } }

        public Task RetryMutationSynthesisAsync(ScopedMutationId targetId, IStagingSynthesisTarget coordinator, IAgentProfileProvider agentConfig,
            CancellationToken ct = default, IReadOnlyList<string>? contextFiles = null, bool readFilesAgain = false)
        {
            Retries.Add((targetId, readFilesAgain));
            coordinator.UpdateMutationResult(new MutationCodeResult(targetId.ToString(), "void RunA() { /* new */ }"));
            return Task.CompletedTask;
        }

        public Task SynthesizeMutationsBatchAsync(IReadOnlyList<MutationVertex> mutations, string taskTitle, IStagingSynthesisTarget coordinator,
            IAgentProfileProvider agentConfig, CancellationToken ct = default, IReadOnlyList<string>? contextFiles = null) => Task.CompletedTask;

        public Task SynthesizeAlternativeBranchAsync(PlanAlternative option, IStagingSynthesisTarget coordinator, IAgentProfileProvider agentConfig,
            CancellationToken ct = default) => Task.CompletedTask;
    }

    private static (StagingAreaCoordinatorViewModel Coordinator, RecordingSynthesis Synthesis, FakeConfirmationService Confirm) Create(bool confirm)
    {
        var synthesis = new RecordingSynthesis();
        var confirmation = new FakeConfirmationService { ResultToReturn = confirm };
        var coordinator = PresentationHost.Create(replace: s =>
            {
                s.AddSingleton<IStagingBranchSynthesisService>(synthesis);
                s.AddSingleton<IUserConfirmationService>(confirmation);
            })
            .GetRequiredService<StagingAreaCoordinatorViewModel>();
        coordinator.BuildInitialGraph(new PlanBuilder().WithDirectTargets(PlanBuilder.Target("a", "Worker.cs", "RunA")).Build());
        coordinator.UpdateMutationResult(new MutationCodeResult("a", "void RunA() { }"));
        return (coordinator, synthesis, confirmation);
    }

    private static MutationVertex Change(StagingAreaCoordinatorViewModel coordinator) => coordinator.OrderedMutationQueue.Single(m => m.Id == "a");

    [Fact]
    public void A_change_in_conflict_offers_to_regenerate_from_the_current_code()
    {
        var (coordinator, _, _) = Create(confirm: true);
        Assert.False(Change(coordinator).CanRetry);

        coordinator.UpdateMutationState(ScopedMutationId.Direct("a"), MutationState.Conflict);

        Assert.True(Change(coordinator).CanRetry);
        Assert.Equal("↻ Regenerate from current code", Change(coordinator).RetryButtonText);
    }

    [Fact]
    public async Task Regenerating_asks_first_then_reads_the_file_again_and_the_change_is_pending()
    {
        var (coordinator, synthesis, confirm) = Create(confirm: true);
        coordinator.UpdateMutationState(ScopedMutationId.Direct("a"), MutationState.Conflict);

        await coordinator.RetryMutationAsync(ScopedMutationId.Direct("a"));

        Assert.Equal(1, confirm.CallCount);
        Assert.Equal((ScopedMutationId.Direct("a"), true), Assert.Single(synthesis.Retries));
        Assert.Equal(MutationState.Pending, Change(coordinator).State);
        Assert.Contains("/* new */", Change(coordinator).ReplacementCode);
    }

    [Fact]
    public async Task Declining_the_warning_leaves_the_change_in_conflict()
    {
        var (coordinator, synthesis, confirm) = Create(confirm: false);
        coordinator.UpdateMutationState(ScopedMutationId.Direct("a"), MutationState.Conflict);

        await coordinator.RetryMutationAsync(ScopedMutationId.Direct("a"));

        Assert.Equal(1, confirm.CallCount);
        Assert.Empty(synthesis.Retries);
        Assert.Equal(MutationState.Conflict, Change(coordinator).State);
    }

    [Fact]
    public async Task A_failed_change_is_retried_without_a_warning_from_the_runs_context()
    {
        var (coordinator, synthesis, confirm) = Create(confirm: false);
        coordinator.UpdateMutationResult(new MutationCodeResult("a", string.Empty, Succeeded: false, ErrorMessage: "HTTP 429"));

        await coordinator.RetryMutationAsync(ScopedMutationId.Direct("a"));

        Assert.Equal(0, confirm.CallCount);
        Assert.Equal((ScopedMutationId.Direct("a"), false), Assert.Single(synthesis.Retries));
    }
}
