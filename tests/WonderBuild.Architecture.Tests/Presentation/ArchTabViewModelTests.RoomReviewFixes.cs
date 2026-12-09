using WonderBuild.Architecture;
using WonderBuild.Architecture.Llm;
using WonderBuild.Architecture.Level1;
using WonderBuild.Core.Ipc;
using WonderBuild.Presentation.Architecture;
using WonderBuild.Presentation.Architecture.Graph;
using WonderBuild.Presentation.Common;
using WonderBuild.Presentation.Staging.ViewModels.Graph;

namespace WonderBuild.Architecture.Tests.Presentation;

/// <summary>Rooms expanded from a step, Expand with … retries and jump cards: fixes from a review.</summary>
public sealed partial class ArchTabRoomsTests : ArchTabTestBase
{
    private static (ArchStepNode[] Steps, ArchStepEdge[] Edges) RunPlayMix(string core) => (
        new[]
        {
            new ArchStepNode("step:sub:src/core:run", core, "Run", "Runs.", Anchors: new[] { new ArchAnchor("src/Core/Engine.cs", "Engine.Run", "method", string.Empty) }, SavedX: 0, SavedY: 0),
            new ArchStepNode("step:sub:src/core:play", core, "Play", "Plays.", Anchors: new[] { new ArchAnchor("src/Core/Audio/Player.cs", "Player.Play", "method", string.Empty) }, SavedX: 400, SavedY: 0),
            new ArchStepNode("step:sub:src/core:mix", core, "Mix", "Mixes.", Anchors: new[] { new ArchAnchor("src/Core/Audio/Mixer.cs", "Mixer.Mix", "method", string.Empty) }, SavedX: 800, SavedY: 0)
        },
        new[] { new ArchStepEdge("e:run-play", "step:sub:src/core:run", "step:sub:src/core:play", "starts"), new ArchStepEdge("e:play-mix", "step:sub:src/core:play", "step:sub:src/core:mix", "mixes") });

    [Fact]
    public async Task Try_again_after_a_failed_expand_with_a_neighbour_takes_the_neighbour_in_again()
    {
        // The first call fails; the second answers a room.
        var (vm, coreId, prompts) = await ExpandHarnessAsync(RunPlayMix, FailAnswer, ExpandAnswer);
        using var _vm = vm;
        vm.ZoomInSubsystem(coreId);
        vm.SelectNode("step:sub:src/core:run");
        await ((AsyncRelayCommand)vm.Inspector.Actions.Single(a => a.Label.StartsWith("Expand with \"Play\" into room · ", StringComparison.Ordinal)).Command).ExecuteAsync();

        var failure = vm.Issues[0];
        Assert.StartsWith("Expand \"Run\" and \"Play\" into a room failed", failure.Text, StringComparison.Ordinal);
        var retry = Assert.Single(failure.Actions, a => a.Label.StartsWith("Try again: ", StringComparison.Ordinal));
        Assert.True(retry.IsPaid);

        await ((AsyncRelayCommand)retry.Command).ExecuteAsync();

        // Sent with Play again, and Play went into the room.
        Assert.Equal(2, prompts.Count);
        Assert.Contains("Play (id step:play)", prompts[1]);
        var graph = vm.CurrentArchitecture!.Subsystems.Single(s => s.Id == coreId).Level1Graph!;
        Assert.DoesNotContain(graph.Steps, s => s.Id == "step:sub:src/core:play");
        Assert.Contains(graph.SafeFlows, f => f.ParentStepId == "step:sub:src/core:run");
    }

    [Fact]
    public async Task A_step_that_is_a_room_draws_one_edge_to_a_step_it_and_its_room_both_reach_and_keeps_the_rooms_controls()
    {
        const string inner = "flow:inner", main = "flow:main";
        var map = new WorkspaceSymbolMapPayload(new[]
        {
            new FileSymbolOutline("src/Core/Engine.cs", new[] { new OutlineSymbol("Engine", "class", 1, 30) })
        });
        var (repo, coreId) = await SeedAsync(map, (record, core) => WithLevel1(record, core, new ArchLevel1Graph(core,
            new[]
            {
                new ArchStepNode("step:sub:src/core:run", core, "Run", "s", FlowId: main, SavedX: 0, SavedY: 0),
                new ArchStepNode("step:sub:src/core:mix", core, "Mix", "s", FlowId: main, SavedX: 400, SavedY: 0),
                new ArchStepNode("step:sub:src/core:x", core, "Inner x", "s", FlowId: inner, SavedX: 0, SavedY: 0),
                new ArchStepNode("step:sub:src/core:y", core, "Inner y", "s", FlowId: inner, SavedX: 400, SavedY: 0)
            },
            new[]
            {
                // Run calls Mix, and so does a step of Run's room (as after Expand with took a neighbour in).
                new ArchStepEdge("e:run-mix", "step:sub:src/core:run", "step:sub:src/core:mix", "mixes"),
                new ArchStepEdge("e:x-y", "step:sub:src/core:x", "step:sub:src/core:y"),
                new ArchStepEdge("e:y-mix", "step:sub:src/core:y", "step:sub:src/core:mix", "mixes")
            },
            LayoutVersion: ArchLevel1Layout.Version,
            Flows: new[] { new ArchLevel1Flow(main, "Main flow", IsMain: true), new ArchLevel1Flow(inner, "Inner loop", ParentStepId: "step:sub:src/core:run") })));
        var harness = CreateHarness(enableArchDag: true, repo: repo);
        using var vm = harness.ViewModel;
        await vm.RefreshWithSymbolMapAsync(map);
        vm.ZoomInSubsystem(coreId);

        var graph = vm.ArchitectureGraph!;
        var run = graph.Vertices.OfType<ArchStepVertex>().Single(s => s.NodeId == "step:sub:src/core:run");
        var mix = graph.Vertices.OfType<ArchStepVertex>().Single(s => s.NodeId == "step:sub:src/core:mix");
        Assert.Equal(inner, run.RoomFlowId);
        Assert.Single(graph.Edges.OfType<StagingEdge>(), e => ReferenceEquals(e.Source, run) && ReferenceEquals(e.Target, mix));

        // The step stands for the room: Pin room and the room's steps are in its inspector.
        vm.SelectNode("step:sub:src/core:run");
        Assert.Contains(vm.Inspector.Actions, a => a.Label == "Pin room");
        var section = Assert.Single(vm.Inspector.Sections, s => s.Title == "Steps in this room");
        Assert.Equal(new[] { "Inner x", "Inner y" }, section.Links.Select(l => l.Label));
        // The caption counts it as a connected room.
        Assert.Contains("1 connected room", vm.ViewCaptionText);
    }

    [Fact]
    public async Task Jump_cards_each_way_between_the_same_steps_are_separate_cards_with_their_own_ids()
    {
        var map = new WorkspaceSymbolMapPayload(new[]
        {
            new FileSymbolOutline("src/Core/Engine.cs", new[] { new OutlineSymbol("Engine", "class", 1, 30) })
        });
        var (repo, coreId) = await SeedAsync(map, (record, core) =>
        {
            // One row s0..s5; s5 loops back to s0 and s0 skips ahead to s5: two long edges between the same two steps.
            var steps = Enumerable.Range(0, 6)
                .Select(i => new ArchStepNode($"step:sub:src/core:s{i}", core, $"s {i}", "s", SavedX: i * 400, SavedY: 0))
                .ToList();
            var edges = Enumerable.Range(1, 5).Select(i => new ArchStepEdge($"e:s{i}", $"step:sub:src/core:s{i - 1}", $"step:sub:src/core:s{i}")).ToList();
            edges.Add(new ArchStepEdge("e:back", "step:sub:src/core:s5", "step:sub:src/core:s0", "again"));
            edges.Add(new ArchStepEdge("e:skip", "step:sub:src/core:s0", "step:sub:src/core:s5", "skip"));
            return WithLevel1(record, core, new ArchLevel1Graph(core, steps, edges, LayoutVersion: ArchLevel1Layout.Version));
        });
        var harness = CreateHarness(enableArchDag: true, repo: repo);
        using var vm = harness.ViewModel;
        await vm.RefreshWithSymbolMapAsync(map);
        vm.ZoomInSubsystem(coreId);

        var graph = vm.ArchitectureGraph!;
        var ids = graph.Vertices.OfType<IArchPositionedVertex>().Select(v => v.NodeId).ToList();
        Assert.Equal(ids.Count, ids.Distinct(StringComparer.Ordinal).Count());
        var jumps = graph.Vertices.OfType<ArchRoomLinkVertex>().Where(l => l.Kind == ArchRoomLinkKind.Jump).ToList();
        Assert.Equal(2, jumps.Count);
        Assert.True(jumps.Count <= ArchJumpPlanner.MaxJumpCards);
        // A card's short edges all go one way: into it, or out of it.
        foreach (var jump in jumps)
        {
            var edges = graph.Edges.OfType<StagingEdge>().Where(e => ReferenceEquals(e.Source, jump) || ReferenceEquals(e.Target, jump)).ToList();
            Assert.True(edges.All(e => ReferenceEquals(e.Target, jump)) || edges.All(e => ReferenceEquals(e.Source, jump)), jump.NodeId);
        }
    }

    [Fact]
    public async Task A_failed_paid_call_reports_itself_frees_the_slot_and_ends_the_busy_state()
    {
        var (vm, coreId, prompts) = await ExpandHarnessAsync(RunPlayMix, FailAnswer, FailAnswer);
        using var _vm = vm;
        vm.ZoomInSubsystem(coreId);
        vm.SelectNode("step:sub:src/core:run");

        await ((AsyncRelayCommand)vm.Inspector.Actions.Single(a => a.Label.StartsWith("Expand with \"Play\" into room · ", StringComparison.Ordinal)).Command).ExecuteAsync();

        Assert.False(vm.IsBusy);
        Assert.Null(vm.MappingSubsystemId);
        Assert.StartsWith("Expand \"Run\" and \"Play\" into a room failed", vm.LlmFailure!.Text, StringComparison.Ordinal);
        Assert.Equal(new[] { "step:sub:src/core:play" }, vm.LlmFailure.WithTargetIds);

        await ((AsyncRelayCommand)vm.Issues[0].Actions.Single(a => a.Label.StartsWith("Try again", StringComparison.Ordinal)).Command).ExecuteAsync();
        Assert.Equal(2, prompts.Count);
        Assert.False(vm.IsBusy);
    }

    [Fact]
    public void An_estimate_is_kept_while_what_its_prompt_is_built_from_is_the_same()
    {
        var estimates = new ArchTokenEstimates();
        object map = new(), record = new();
        int built = 0;
        int Build() => ++built * 100;

        Assert.Equal(100, estimates.Get("update", "sub:core", map, record, "model|a.cs", Build));
        Assert.Equal(100, estimates.Get("update", "SUB:CORE", map, record, "model|a.cs", Build));
        Assert.Equal(200, estimates.Get("update", "sub:core", new object(), record, "model|a.cs", Build));
        Assert.Equal(300, estimates.Get("update", "sub:core", map, record, "model|a.cs|b.cs", Build));
        Assert.Equal(400, estimates.Get("update", "sub:other", map, record, "model|a.cs|b.cs", Build));
        Assert.Equal(500, estimates.Get("map", "sub:core", null, null, null, Build));
        Assert.Equal(600, estimates.Get("map", "sub:core", null, null, null, Build));
        estimates.Clear();
        Assert.Equal(700, estimates.Get("update", "sub:other", map, record, "model|a.cs|b.cs", Build));
    }

    private const string ExpandWithPlayAnswer = """
        {"steps":[
          {"id":"step:retry","title":"Retry the call","behaviorSummary":"r","kind":"Step","flow":"Retry loop",
           "anchors":[{"relativeFilePath":"src/Core/RetryMachine.cs","symbolPath":"RetryMachine.Retry"}]},
          {"id":"step:play-audio","title":"Play the audio","behaviorSummary":"p","kind":"Boundary","flow":"Retry loop",
           "anchors":[{"relativeFilePath":"src/Core/Audio/Player.cs","symbolPath":"Player.Play"}]},
          {"id":"step:giveup","title":"Give up","behaviorSummary":"g","kind":"Step","flow":"Retry loop",
           "anchors":[{"relativeFilePath":"src/Core/RetryMachine.cs","symbolPath":"RetryMachine"}]}],
         "edges":[{"sourceStepId":"step:retry","targetStepId":"step:play-audio"},{"sourceStepId":"step:retry","targetStepId":"step:giveup"}],"portals":[]}
        """;

    [Fact]
    public async Task A_neighbour_taken_into_a_room_shows_as_a_ghost_beside_the_step_that_stands_for_the_room()
    {
        var (vm, coreId, _) = await ExpandHarnessAsync(RunPlayMix, ExpandWithPlayAnswer);
        using var _vm = vm;
        vm.ZoomInSubsystem(coreId);
        vm.SelectNode("step:sub:src/core:run");
        await ((AsyncRelayCommand)vm.Inspector.Actions.Single(a => a.Label.StartsWith("Expand with \"Play\" into room · ", StringComparison.Ordinal)).Command).ExecuteAsync();

        var graph = vm.CurrentArchitecture!.Subsystems.Single(s => s.Id == coreId).Level1Graph!;
        Assert.Contains(graph.Edges, e => e.SourceStepId == "step:sub:src/core:play-audio" && e.TargetStepId == "step:sub:src/core:mix" && e.ConditionLabel == "mixes");

        vm.Breadcrumb[^2].NavigateCommand!.Execute(null);
        var view = vm.ArchitectureGraph!;
        var run = view.Vertices.OfType<ArchStepVertex>().Single(s => s.NodeId == "step:sub:src/core:run");
        Assert.True(run.HasRoom);
        var ghost = Assert.Single(view.Vertices.OfType<ArchRoomLinkVertex>(), l => l.Kind == ArchRoomLinkKind.Ghost);
        Assert.Equal(("step:sub:src/core:play-audio", "Play the audio"), (ghost.StepId, ghost.StepTitle));
        Assert.Contains(view.Edges.OfType<StagingEdge>(), e => ReferenceEquals(e.Source, ghost) && ReferenceEquals(e.Target, run) && e.Kind == StagingEdgeKind.Structure);
        var mix = view.Vertices.OfType<ArchStepVertex>().Single(s => s.NodeId == "step:sub:src/core:mix");
        Assert.Contains(view.Edges.OfType<StagingEdge>(), e => ReferenceEquals(e.Source, ghost) && ReferenceEquals(e.Target, mix));
        Assert.DoesNotContain(view.Edges.OfType<StagingEdge>(), e => ReferenceEquals(e.Source, run) && ReferenceEquals(e.Target, mix));
    }

    [Fact]
    public async Task Ghost_inside_room_keeps_normal_and_error_edges_separate_and_reads_step_with_description()
    {
        var map = RoomsMap();
        var (repo, coreId) = await SeedAsync(map, (record, core) => WithLevel1(record, core, new ArchLevel1Graph(
            core,
            new[]
            {
                new ArchStepNode("step:sub:src/core:run", core, "Run", "Runs.", Anchors: new[] { new ArchAnchor("src/Core/Engine.cs", "Engine.Run", "method", string.Empty) }, SavedX: 0, SavedY: 0, FlowId: "flow:main"),
                new ArchStepNode("step:sub:src/core:mix", core, "Mix", "Mixes.", Anchors: new[] { new ArchAnchor("src/Core/Audio/Mixer.cs", "Mixer.Mix", "method", string.Empty) }, SavedX: 400, SavedY: 0, FlowId: "flow:main"),
                new ArchStepNode("step:sub:src/core:retry", core, "Retry", "Retries the call with a backoff", Anchors: new[] { new ArchAnchor("src/Core/RetryMachine.cs", "RetryMachine.Retry", "method", string.Empty) }, InvariantNote: "never more than 3 times", SavedX: 0, SavedY: 0, FlowId: "flow:room")
            },
            new[]
            {
                new ArchStepEdge("e:ok", "step:sub:src/core:mix", "step:sub:src/core:retry", "ok"),
                new ArchStepEdge("e:err", "step:sub:src/core:mix", "step:sub:src/core:retry", "fails", IsErrorBranch: true)
            },
            MappedFiles: map.Outlines.Select(o => o.FilePath).ToList(),
            LayoutVersion: ArchLevel1Layout.Version,
            Flows: new[] { new ArchLevel1Flow("flow:main", "Main flow", IsMain: true), new ArchLevel1Flow("flow:room", "Retry loop", ParentStepId: "step:sub:src/core:run") })));
        var harness = CreateHarness(enableArchDag: true, repo: repo);
        using var vm = harness.ViewModel;
        await vm.RefreshWithSymbolMapAsync(map);
        vm.ZoomInSubsystem(coreId);

        var view = vm.ArchitectureGraph!;
        var ghost = Assert.Single(view.Vertices.OfType<ArchRoomLinkVertex>(), l => l.Kind == ArchRoomLinkKind.Ghost);
        var fromGhost = view.Edges.OfType<StagingEdge>()
            .Where(e => (ReferenceEquals(e.Target, ghost) || ReferenceEquals(e.Source, ghost)) && e.Kind != StagingEdgeKind.Structure)
            .ToList();
        Assert.Equal(new[] { false, true }, fromGhost.Select(e => e.IsErrorBranch).Order());

        const string expected = "Retry. A step of the Retry loop room. Retries the call with a backoff. Note: never more than 3 times.";
        Assert.Equal(expected, ArchReadAloudText.ForNode(vm.CurrentArchitecture!, ghost.NodeId, ghost));
        vm.SelectNode(ghost.NodeId);
        Assert.Equal(expected, vm.Inspector.ReadAloudText);
        vm.SelectNode("step:sub:src/core:mix");
        Assert.Equal("Mix. Mixes.", vm.Inspector.ReadAloudText);
        vm.SelectNode(null);
        Assert.Null(vm.Inspector.ReadAloudText);
    }
}
