using System.Collections.Generic;
using WonderBuild.Core.Configuration;
using WonderBuild.Core.History;
using WonderBuild.Core.Models;
using WonderBuild.Presentation.Abstractions;
using WonderBuild.Presentation.Staging.Services;
using WonderBuild.Presentation.Staging.ViewModels.Graph;

namespace WonderBuild.Presentation.Tests;

/// <summary>A change card is compact until it is expanded, or until its state needs the detail (armed, conflict, error).</summary>
public sealed class MutationVertexDetailTests
{
    private static List<string?> RecordChanges(MutationVertex vertex)
    {
        var names = new List<string?>();
        vertex.PropertyChanged += (_, e) => names.Add(e.PropertyName);
        return names;
    }

    [Fact]
    public void A_new_change_is_compact()
    {
        var vertex = new MutationVertex();

        Assert.False(vertex.IsDetailExpanded);
        Assert.False(vertex.ShowsDetail);
        Assert.Equal("▸", vertex.ToggleDetailText);
    }

    [Fact]
    public void The_toggle_command_expands_and_collapses_the_detail_and_notifies()
    {
        var vertex = new MutationVertex();
        var changes = RecordChanges(vertex);

        vertex.ToggleDetailCommand.Execute(null);

        Assert.True(vertex.IsDetailExpanded);
        Assert.True(vertex.ShowsDetail);
        Assert.Equal("▾", vertex.ToggleDetailText);
        Assert.Contains(nameof(MutationVertex.ShowsDetail), changes);
        Assert.Contains(nameof(MutationVertex.ToggleDetailText), changes);

        changes.Clear();
        vertex.ToggleDetailCommand.Execute(null);

        Assert.False(vertex.IsDetailExpanded);
        Assert.False(vertex.ShowsDetail);
        Assert.Equal("▸", vertex.ToggleDetailText);
        Assert.Contains(nameof(MutationVertex.ShowsDetail), changes);
    }

    [Theory]
    [InlineData(MutationState.Active, true)]
    [InlineData(MutationState.Copied, true)]
    [InlineData(MutationState.Conflict, true)]
    [InlineData(MutationState.Error, true)]
    [InlineData(MutationState.Pending, false)]
    [InlineData(MutationState.Applied, false)]
    [InlineData(MutationState.Skipped, false)]
    public void Armed_conflict_and_error_states_show_the_detail_without_the_toggle(MutationState state, bool shows)
    {
        var vertex = new MutationVertex();
        var changes = RecordChanges(vertex);

        vertex.State = state;

        Assert.False(vertex.IsDetailExpanded);
        Assert.Equal(shows, vertex.ShowsDetail);
        if (state != MutationState.Pending) Assert.Contains(nameof(MutationVertex.ShowsDetail), changes);
    }

    [Fact]
    public void Holding_apply_does_not_notify_a_detail_change()
    {
        var vertex = new MutationVertex();
        var changes = RecordChanges(vertex);

        vertex.IsHoldingApply = true;
        vertex.HoldApplyProgress = 0.5;
        vertex.HoldApplyProgress = 1.0;
        vertex.IsHoldingApply = false;

        Assert.NotEmpty(changes);
        Assert.DoesNotContain(nameof(MutationVertex.ShowsDetail), changes);
    }

    [Fact]
    public void BuildGraph_AutoExpandsByMutationKindThreshold_AndRestoreCollapsesSettled()
    {
        var original = UserSettingsManager.Instance.Current.DefaultMutationExpandThreshold;
        try
        {
            UserSettingsManager.Instance.Current.DefaultMutationExpandThreshold = MutationExpandThreshold.Presentation;

            var plan = new ChangeSet(
                ChallengeLevel: "Moderate",
                ArchitecturalNotes: "notes",
                HasIncompleteContext: false,
                MissingFilesSummary: string.Empty,
                Challenges: Array.Empty<PlanChallenge>(),
                Alternatives: Array.Empty<PlanAlternative>(),
                DirectTargets: new[]
                {
                    new MutationTarget("m-core", "src/A.cs", "Core", "Run", MutationAction.ReplaceSymbol, "void Run()", Kind: MutationKind.CoreLogic),
                    new MutationTarget("m-test", "tests/ATests.cs", "Test", "TestRun", MutationAction.ReplaceSymbol, "void TestRun()", Kind: MutationKind.Test),
                    new MutationTarget("m-null", "src/B.cs", "Legacy", "Old", MutationAction.ReplaceSymbol, "void Old()")
                });

            var builder = new StagingGraphBuilder();
            var handler = new StubActionHandler();
            var (graph, mutations) = builder.BuildGraph(plan, handler);

            var core = mutations.Single(m => m.Id == "m-core");
            var test = mutations.Single(m => m.Id == "m-test");
            var legacy = mutations.Single(m => m.Id == "m-null");

            Assert.True(core.IsDetailExpanded);
            Assert.False(test.IsDetailExpanded);
            Assert.False(legacy.IsDetailExpanded);

            var snapshot = new TaskGraphSnapshot(
                ChangeSet: plan,
                RawAgentResponse: string.Empty,
                SelectedAlternativeId: null,
                ExpandedAlternativeIds: Array.Empty<string>(),
                IsAlternativesHubExpanded: false,
                Mutations: new[]
                {
                    new MutationOverlay(ScopedMutationId.DirectScope, "m-core", MutationState.Applied, MutationAction.ReplaceSymbol, "void Run()", "code", false, null)
                },
                ActiveQueue: Array.Empty<ScopedMutationId>());

            StagingGraphSnapshotHandler.Restore(graph, snapshot, new MutationQueueStore());
            Assert.False(core.IsDetailExpanded);
        }
        finally
        {
            UserSettingsManager.Instance.Current.DefaultMutationExpandThreshold = original;
        }
    }

    private sealed class StubActionHandler : IMutationGraphActionHandler
    {
        public bool IsReadOnly => false;
        public Task ApplyMutationAsync(ScopedMutationId id) => Task.CompletedTask;
        public Task DirectApplyMutationAsync(ScopedMutationId id) => Task.CompletedTask;
        public Task DisarmMutationAsync() => Task.CompletedTask;
        public Task DisarmMutationAsync(ScopedMutationId id) => Task.CompletedTask;
        public Task MarkDoneMutationAsync(ScopedMutationId id) => Task.CompletedTask;
        public void RejectMutation(ScopedMutationId id) { }
        public Task RetryMutationAsync(ScopedMutationId id) => Task.CompletedTask;
        public void RequestQuickAsk(ScopedMutationId? id) { }
        public void ToggleBookmark(MutationVertex vertex) { }
        public void RequestRevision(string note) { }
        public void ShowHydrationFiles(IReadOnlyList<string> files) { }
        public void ShowRawOutput(ScopedMutationId id) { }
        public Task LoadAlternativeBranchAsync(AlternativeVertex alt, PlanAlternative branch) => Task.CompletedTask;
        public Task LoadUnloadedActiveMutationsAsync() => Task.CompletedTask;
        public Task RetryFailedMutationsAsync() => Task.CompletedTask;
        public void RequestRegenerate(bool withoutEarlierChanges) { }
        public Task SynthesizeAlternativeAsync(string alternativeId) => Task.CompletedTask;
        public void SelectAlternativeBranch(string alternativeId) { }
        public void RequestFixErrors() { }
    }
}
