using WonderBuild.Architecture;
using WonderBuild.Architecture.Level1;
using WonderBuild.Presentation.Architecture;
using WonderBuild.Presentation.Architecture.Graph;
using WonderBuild.Presentation.Staging.ViewModels.Graph;

namespace WonderBuild.Architecture.Tests.Presentation;

/// <summary>The Start badge on a flow's first steps, and edges that run in parallel (the step does not wait).</summary>
public sealed partial class ArchTabFlowLayoutTests : ArchTabTestBase
{
    private static ArchStepNode FlowStep(string id, string? flow = null) => new(id, "sub", id, "s", FlowId: flow);

    private static HashSet<string> Starts(ArchLevel1Graph graph, ArchRoomTree? rooms = null, ArchRoom? room = null) =>
        ArchGraphProjector.StartStepsOf(graph, _ => true, rooms, room);

    [Fact]
    public void Start_goes_on_each_step_nothing_in_its_flow_leads_to_and_a_loop_starts_at_its_first_step()
    {
        // Two starting points (a, x) into one chain; a lone step (z) starts nothing.
        var twoEntries = new ArchLevel1Graph("sub",
            new[] { FlowStep("a"), FlowStep("b"), FlowStep("c"), FlowStep("x"), FlowStep("z") },
            new[] { new ArchStepEdge("e1", "a", "b"), new ArchStepEdge("e2", "b", "c"), new ArchStepEdge("e3", "x", "b") });
        Assert.Equal(new[] { "a", "x" }, Starts(twoEntries).OrderBy(s => s));

        // Every step is led to: the first step.
        var loop = new ArchLevel1Graph("sub",
            new[] { FlowStep("a"), FlowStep("b") },
            new[] { new ArchStepEdge("e1", "a", "b"), new ArchStepEdge("e2", "b", "a") });
        Assert.Equal(new[] { "a" }, Starts(loop));

        // A loop beside a lone step: the loop's first step, never the lone one listed before it.
        var loopAndLone = new ArchLevel1Graph("sub",
            new[] { FlowStep("lone"), FlowStep("a"), FlowStep("b") },
            new[] { new ArchStepEdge("e1", "a", "b"), new ArchStepEdge("e2", "b", "a") });
        Assert.Equal(new[] { "a" }, Starts(loopAndLone));

        // A flow of one step starts there.
        Assert.Equal(new[] { "only" }, Starts(new ArchLevel1Graph("sub", new[] { FlowStep("only") }, Array.Empty<ArchStepEdge>())));
    }

    [Fact]
    public void Start_is_worked_out_per_flow_so_a_side_flow_entered_from_the_main_flow_keeps_its_own()
    {
        // main: a → b; side: s1 → s2, entered from b (the door edge between flows).
        var graph = new ArchLevel1Graph("sub",
            new[] { FlowStep("a", "main"), FlowStep("b", "main"), FlowStep("s1", "side"), FlowStep("s2", "side") },
            new[] { new ArchStepEdge("e1", "a", "b"), new ArchStepEdge("e2", "b", "s1"), new ArchStepEdge("e3", "s1", "s2") },
            Flows: new[] { new ArchLevel1Flow("main", "Main", IsMain: true), new ArchLevel1Flow("side", "Side") });

        Assert.Equal(new[] { "a", "s1" }, Starts(graph).OrderBy(s => s));
    }

    [Fact]
    public async Task The_flow_marks_its_start_steps_and_draws_a_parallel_edge_with_its_mark_and_reason()
    {
        var map = RoomsMap();
        var (repo, coreId) = await SeedAsync(map, (record, core) => WithLevel1(record, core, new ArchLevel1Graph(
            core,
            new[]
            {
                new ArchStepNode("step:sub:src/core:run", core, "Run", "Runs.", Anchors: new[] { new ArchAnchor("src/Core/Engine.cs", "Engine.Run", "method", string.Empty) }, SavedX: 0, SavedY: 0),
                new ArchStepNode("step:sub:src/core:mix", core, "Mix", "Mixes.", Anchors: new[] { new ArchAnchor("src/Core/Audio/Mixer.cs", "Mixer.Mix", "method", string.Empty) }, SavedX: 400, SavedY: 0),
                new ArchStepNode("step:sub:src/core:retry", core, "Retry", "Retries.", Anchors: new[] { new ArchAnchor("src/Core/RetryMachine.cs", "RetryMachine.Retry", "method", string.Empty) }, SavedX: 0, SavedY: 200)
            },
            new[]
            {
                new ArchStepEdge(ArchStepEdge.IdFor("step:sub:src/core:run", "step:sub:src/core:mix", false), "step:sub:src/core:run", "step:sub:src/core:mix", "fire-and-forget", IsParallel: true),
                new ArchStepEdge(ArchStepEdge.IdFor("step:sub:src/core:retry", "step:sub:src/core:mix", false), "step:sub:src/core:retry", "step:sub:src/core:mix")
            },
            MappedFiles: map.Outlines.Select(o => o.FilePath).ToList(),
            LayoutVersion: ArchLevel1Layout.Version)));
        var harness = CreateHarness(enableArchDag: true, repo: repo);
        using var vm = harness.ViewModel;
        await vm.RefreshWithSymbolMapAsync(map);
        vm.ZoomInSubsystem(coreId);

        var steps = vm.ArchitectureGraph!.Vertices.OfType<ArchStepVertex>().ToDictionary(s => s.NodeId);
        Assert.True(steps["step:sub:src/core:run"].IsStart);
        Assert.True(steps["step:sub:src/core:retry"].IsStart);
        Assert.False(steps["step:sub:src/core:mix"].IsStart);

        string parallelId = ArchEdgeIds.Flow(ArchStepEdge.IdFor("step:sub:src/core:run", "step:sub:src/core:mix", false));
        var parallel = Assert.Single(vm.ArchitectureGraph.Edges.OfType<StagingEdge>(), e => e.ArchEdgeId == parallelId);
        Assert.Equal($"{ArchStepEdge.ParallelMark} fire-and-forget", parallel.ConditionLabel);
        Assert.Equal($"{ArchGraphProjector.ParallelHoverText}: fire-and-forget", parallel.Reason);
        var plain = Assert.Single(vm.ArchitectureGraph.Edges.OfType<StagingEdge>(), e => e.ArchEdgeId == ArchEdgeIds.Flow(ArchStepEdge.IdFor("step:sub:src/core:retry", "step:sub:src/core:mix", false)));
        Assert.Equal(string.Empty, plain.ConditionLabel);
        // Drawn as a hollow double line: the renderers key on the flag, not on the label.
        Assert.True(parallel.IsParallel);
        Assert.False(plain.IsParallel);

        // Corrected by hand: the flag flips and an Update keeps the user's version.
        ((IArchNodeActions)vm).ToggleFlowEdgeParallel(parallelId);
        var edge = vm.CurrentArchitecture!.Subsystems.Single(s => s.Id == coreId).Level1Graph!.Edges
            .Single(e => e.Id == ArchStepEdge.IdFor("step:sub:src/core:run", "step:sub:src/core:mix", false));
        Assert.False(edge.IsParallel);
        Assert.True(edge.IsUserEdited);
        Assert.Equal("Marked as waited for.", vm.StatusMessage);
    }
}
