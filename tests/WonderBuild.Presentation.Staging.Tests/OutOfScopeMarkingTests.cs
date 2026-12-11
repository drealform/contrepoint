using WonderBuild.Core.Llm.Schemas;
using WonderBuild.Core.Models;
using WonderBuild.Core.Orchestration.Schemas;
using WonderBuild.Presentation.Staging.Coordination;
using WonderBuild.Presentation.Staging.Services;
using WonderBuild.Presentation.Staging.ViewModels.Graph;

namespace WonderBuild.Presentation.Tests;

/// <summary>Changes in files outside the run's scope are recorded on the change set and marked on their file card.</summary>
public sealed class OutOfScopeMarkingTests
{
    private static TaskOutlineSchema Outline() => new(
        ChallengeLevel.Low,
        "Notes",
        null,
        null,
        new[]
        {
            new TargetChangeItem("m1", "src/Core/Engine.cs", "Change the engine", "Engine", MutationAction.InsertBefore, "}"),
            new TargetChangeItem("m2", "src/Ui/Main.cs", "Show it", "Main", MutationAction.InsertBefore, "}")
        });

    [Fact]
    public void The_change_set_lists_the_out_of_scope_files_and_their_cards_are_marked()
    {
        var target = new CapturingTarget();

        var plan = StagingPayloadDispatcher.Dispatch(Outline(), target, isOutsideScope: f => f.StartsWith("src/Ui/", StringComparison.Ordinal));

        Assert.Equal(new[] { "src/Ui/Main.cs" }, plan!.OutOfScopeFiles);
        Assert.Same(plan, target.Built);

        var (graph, _) = new StagingGraphBuilder(TestSettings.NewManager()).BuildGraph(plan, ReadOnlyGraphActions.Instance);
        var files = graph.Vertices.OfType<FileGroupVertex>().ToDictionary(f => f.FilePath);
        Assert.True(files["src/Ui/Main.cs"].IsOutsideScope);
        Assert.False(files["src/Core/Engine.cs"].IsOutsideScope);
    }

    [Fact]
    public void Without_a_scope_nothing_is_recorded_or_marked()
    {
        var plan = StagingPayloadDispatcher.Dispatch(Outline(), new CapturingTarget());

        Assert.Null(plan!.OutOfScopeFiles);
        var (graph, _) = new StagingGraphBuilder(TestSettings.NewManager()).BuildGraph(plan, ReadOnlyGraphActions.Instance);
        Assert.All(graph.Vertices.OfType<FileGroupVertex>(), f => Assert.False(f.IsOutsideScope));
    }

    private sealed class CapturingTarget : IStagingPayloadTarget
    {
        public ChangeSet? Built { get; private set; }
        public void MountDraftChangeSetRoot(DraftChangeSetRootPayload draft) { }
        public void BuildInitialGraph(ChangeSet plan) => Built = plan;
        public void RecordModelOutput(WonderBuild.Core.History.ModelOutputEvent modelEvent, string? scopeId = null) { }
        public void UpdateMutationResult(MutationCodeResult result) { }
    }
}
