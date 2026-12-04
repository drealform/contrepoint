using WonderBuild.Architecture;
using WonderBuild.Architecture.Level1;
using WonderBuild.Presentation.Architecture;
using WonderBuild.Presentation.Architecture.Graph;
using WonderBuild.Presentation.Common;
using WonderBuild.Presentation.Staging.ViewModels.Graph;

namespace WonderBuild.Architecture.Tests.Presentation;

/// <summary>A room expanded from a step: the steps inside it that edges from the room around it reach show as ghosts.</summary>
public sealed partial class ArchTabViewModelTests
{
    private static ArchStepNode RoomStep(string id, string flow, params string[] symbols) =>
        new(id, "sub", id, "s", Anchors: symbols.Select(s => new ArchAnchor("a.cs", s, "method", string.Empty)).ToList(), FlowId: flow);

    [Fact]
    public void A_step_taken_into_a_room_keeps_its_edges_on_the_room_step_that_maps_its_code()
    {
        // Lobby: a → b → c. Room r hangs from a; its step "inner-b" maps B's code (a method inside it), "inner-a" A's.
        var graph = new ArchLevel1Graph("sub",
            new[]
            {
                RoomStep("a", "main", "A"), RoomStep("b", "main", "B"), RoomStep("c", "main", "C"),
                RoomStep("inner-a", "r", "A"), RoomStep("inner-b", "r", "B.Run")
            },
            new[] { new ArchStepEdge("e1", "a", "b"), new ArchStepEdge("e2", "b", "c", "next") },
            Flows: new[] { new ArchLevel1Flow("main", "Main", IsMain: true), new ArchLevel1Flow("r", "Room", ParentStepId: "a") },
            AllowedDivergenceKeys: new[] { "b->c" });

        var next = ArchPatchReconciler.TakeIntoRoomStep(graph, "a", new[] { "b" });

        Assert.DoesNotContain(next.Steps, s => s.Id == "b");
        // a → b is inside the room now; b → c leaves from the room step that maps b's code, its label and allowance kept.
        var edge = Assert.Single(next.Edges);
        Assert.Equal(("inner-b", "c", "next"), (edge.SourceStepId, edge.TargetStepId, edge.ConditionLabel));
        Assert.Equal(new[] { "inner-b->c" }, next.AllowedDivergenceKeys);
        // The room step still holds b's code (so Update can take b in again).
        Assert.Equal(new[] { "A", "B" }, next.Steps.Single(s => s.Id == "a").SafeAnchors.Select(x => x.SymbolPath));
    }

    [Fact]
    public void Remapping_a_room_moves_an_edge_into_a_step_that_goes_to_the_step_now_mapping_its_code_else_to_the_door()
    {
        // o (lobby) → i2 (inside the room hung from a).
        var graph = new ArchLevel1Graph("sub",
            new[] { RoomStep("a", "main", "A"), RoomStep("o", "main", "O"), RoomStep("i1", "r", "I1"), RoomStep("i2", "r", "I2") },
            new[] { new ArchStepEdge("e1", "a", "o"), new ArchStepEdge("e2", "o", "i2", "calls") },
            Flows: new[] { new ArchLevel1Flow("main", "Main", IsMain: true), new ArchLevel1Flow("r", "Room", ParentStepId: "a") });

        // The remap returns i2's code inside a new step (its first anchor is another): the edge follows the code.
        var withCode = new ArchLevel1Graph("sub",
            new[] { RoomStep("n1", "r", "I1"), RoomStep("n2", "r", "Other", "I2") }, Array.Empty<ArchStepEdge>());
        var next = ArchPatchReconciler.ReplaceRoom(graph, withCode, "r");
        Assert.DoesNotContain(next.Steps, s => s.Id == "i2");
        Assert.Contains(next.Edges, e => e.SourceStepId == "o" && e.TargetStepId == "n2" && e.ConditionLabel == "calls");

        // The remap drops i2's code: the edge ends at the room's door.
        var withoutCode = new ArchLevel1Graph("sub", new[] { RoomStep("n1", "r", "I1") }, Array.Empty<ArchStepEdge>());
        next = ArchPatchReconciler.ReplaceRoom(graph, withoutCode, "r");
        Assert.Contains(next.Edges, e => e.SourceStepId == "o" && e.TargetStepId == "a" && e.ConditionLabel == "calls");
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
        // Run → Play → Mix; Run is expanded with Play, and the room maps Play's code as "Play the audio".
        var (vm, coreId, _) = await ExpandHarnessAsync(core => (
            new[]
            {
                new ArchStepNode("step:run", core, "Run", "Runs.", Anchors: new[] { new ArchAnchor("src/Core/Engine.cs", "Engine.Run", "method", string.Empty) }, SavedX: 0, SavedY: 0),
                new ArchStepNode("step:play", core, "Play", "Plays.", Anchors: new[] { new ArchAnchor("src/Core/Audio/Player.cs", "Player.Play", "method", string.Empty) }, SavedX: 400, SavedY: 0),
                new ArchStepNode("step:mix", core, "Mix", "Mixes.", Anchors: new[] { new ArchAnchor("src/Core/Audio/Mixer.cs", "Mixer.Mix", "method", string.Empty) }, SavedX: 800, SavedY: 0)
            },
            new[] { new ArchStepEdge("e:run-play", "step:run", "step:play", "starts"), new ArchStepEdge("e:play-mix", "step:play", "step:mix", "mixes") }),
            ExpandWithPlayAnswer);
        using var _vm = vm;
        vm.ZoomInSubsystem(coreId);
        vm.SelectNode("step:run");
        await ((AsyncRelayCommand)vm.Inspector.Actions.Single(a => a.Label.StartsWith("Expand with \"Play\" into room · ", StringComparison.Ordinal)).Command).ExecuteAsync();

        // Play's edge to Mix now leaves from the room step that maps Play's code.
        var graph = vm.CurrentArchitecture!.Subsystems.Single(s => s.Id == coreId).Level1Graph!;
        Assert.Contains(graph.Edges, e => e.SourceStepId == "step:play-audio" && e.TargetStepId == "step:mix" && e.ConditionLabel == "mixes");

        // In the lobby: Run stands for the room, and "Play the audio" shows as its ghost, joined to Run, with the edge to Mix.
        vm.Breadcrumb[^2].NavigateCommand!.Execute(null);
        var view = vm.ArchitectureGraph!;
        var run = view.Vertices.OfType<ArchStepVertex>().Single(s => s.NodeId == "step:run");
        Assert.True(run.HasRoom);
        var ghost = Assert.Single(view.Vertices.OfType<ArchRoomLinkVertex>(), l => l.Kind == ArchRoomLinkKind.Ghost);
        Assert.Equal(("step:play-audio", "Play the audio"), (ghost.StepId, ghost.StepTitle));
        Assert.Contains(view.Edges.OfType<StagingEdge>(), e => ReferenceEquals(e.Source, ghost) && ReferenceEquals(e.Target, run) && e.Kind == StagingEdgeKind.Structure);
        var mix = view.Vertices.OfType<ArchStepVertex>().Single(s => s.NodeId == "step:mix");
        Assert.Contains(view.Edges.OfType<StagingEdge>(), e => ReferenceEquals(e.Source, ghost) && ReferenceEquals(e.Target, mix));
        // Run still holds Play's code, and the flow explains its call to Mix through the room: no "call the flow does not show".
        Assert.DoesNotContain(view.Edges.OfType<StagingEdge>(), e => ReferenceEquals(e.Source, run) && ReferenceEquals(e.Target, mix));
    }

    [Fact]
    public void Remapping_a_room_keeps_an_edge_already_on_the_door_and_moves_the_pair_keys_with_the_edges()
    {
        // o -> i2 (dropped by the remap, nothing maps its code) and o -> a (the door, labelled by the user) after it.
        var graph = new ArchLevel1Graph("sub",
            new[] { RoomStep("a", "main", "A"), RoomStep("o", "main", "O"), RoomStep("i1", "r", "I1"), RoomStep("i2", "r", "I2"), RoomStep("i3", "r", "I3") },
            new[] { new ArchStepEdge("e1", "o", "i2"), new ArchStepEdge("e2", "o", "a", "mine", IsUserEdited: true) },
            Flows: new[] { new ArchLevel1Flow("main", "Main", IsMain: true), new ArchLevel1Flow("r", "Room", ParentStepId: "a") },
            AllowedDivergenceKeys: new[] { "o->i3" },
            RemovedEdgeKeys: new[] { "i3->o" });
        // i3's code is in the new step n3; i2's is gone.
        var answer = new ArchLevel1Graph("sub", new[] { RoomStep("n1", "r", "I1"), RoomStep("n3", "r", "Other", "I3") }, Array.Empty<ArchStepEdge>());

        var next = ArchPatchReconciler.ReplaceRoom(graph, answer, "r");

        var door = Assert.Single(next.Edges, e => e.SourceStepId == "o" && e.TargetStepId == "a");
        Assert.Equal(("mine", true), (door.ConditionLabel, door.IsUserEdited));
        Assert.Equal(new[] { "o->n3" }, next.AllowedDivergenceKeys);
        Assert.Equal(new[] { "n3->o" }, next.RemovedEdgeKeys);
    }

    [Fact]
    public void Keeping_an_expanded_room_moves_its_edges_to_the_step_now_standing_for_it_never_to_a_step_inside()
    {
        // The room hung from h (A, B); its step r1 maps both, r2 calls back to h.
        var existing = new ArchLevel1Graph("sub",
            new[] { RoomStep("h", "main", "A", "B"), RoomStep("r1", "r", "A", "B"), RoomStep("r2", "r", "R2") },
            new[] { new ArchStepEdge("e1", "r1", "r2"), new ArchStepEdge("e2", "r2", "h", "back") },
            Flows: new[] { new ArchLevel1Flow("main", "Main", IsMain: true), new ArchLevel1Flow("r", "Room", ParentStepId: "h") },
            AllowedDivergenceKeys: new[] { "h->r2" });
        // Update renamed h: h2 now holds A (its first anchor is another one, so the merge gave it a new id).
        var merged = new ArchLevel1Graph("sub", new[] { RoomStep("h2", "main", "C", "A") }, Array.Empty<ArchStepEdge>(),
            Flows: new[] { new ArchLevel1Flow("main", "Main", IsMain: true) }, AllowedDivergenceKeys: new[] { "h->r2" });

        var kept = ArchPatchReconciler.KeepExpandedRooms(existing, new HashSet<string>(StringComparer.OrdinalIgnoreCase), merged);

        Assert.Equal("h2", kept.SafeFlows.Single(f => f.Id == "r").ParentStepId);
        Assert.Contains(kept.Edges, e => e.SourceStepId == "r2" && e.TargetStepId == "h2" && e.ConditionLabel == "back");
        Assert.DoesNotContain(kept.Edges, e => e.SourceStepId == "r2" && e.TargetStepId == "r1");
        Assert.Equal(new[] { "h2->r2" }, kept.AllowedDivergenceKeys);
    }

    [Fact]
    public async Task A_normal_and_an_error_edge_to_the_same_step_inside_a_room_stay_two_edges()
    {
        var map = RoomsMap();
        var (repo, coreId) = await SeedAsync(map, (record, core) => WithLevel1(record, core, new ArchLevel1Graph(
            core,
            new[]
            {
                new ArchStepNode("step:run", core, "Run", "Runs.", Anchors: new[] { new ArchAnchor("src/Core/Engine.cs", "Engine.Run", "method", string.Empty) }, SavedX: 0, SavedY: 0, FlowId: "flow:main"),
                new ArchStepNode("step:mix", core, "Mix", "Mixes.", Anchors: new[] { new ArchAnchor("src/Core/Audio/Mixer.cs", "Mixer.Mix", "method", string.Empty) }, SavedX: 400, SavedY: 0, FlowId: "flow:main"),
                new ArchStepNode("step:retry", core, "Retry", "Retries.", Anchors: new[] { new ArchAnchor("src/Core/RetryMachine.cs", "RetryMachine.Retry", "method", string.Empty) }, SavedX: 0, SavedY: 0, FlowId: "flow:room")
            },
            new[]
            {
                new ArchStepEdge("e:ok", "step:mix", "step:retry", "ok"),
                new ArchStepEdge("e:err", "step:mix", "step:retry", "fails", IsErrorBranch: true)
            },
            MappedFiles: map.Outlines.Select(o => o.FilePath).ToList(),
            LayoutVersion: ArchLevel1Layout.Version,
            Flows: new[] { new ArchLevel1Flow("flow:main", "Main flow", IsMain: true), new ArchLevel1Flow("flow:room", "Retry loop", ParentStepId: "step:run") })));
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
    }

    [Fact]
    public async Task A_ghost_and_the_inspector_header_read_the_step_with_its_description()
    {
        var map = RoomsMap();
        var (repo, coreId) = await SeedAsync(map, (record, core) => WithLevel1(record, core, new ArchLevel1Graph(
            core,
            new[]
            {
                new ArchStepNode("step:run", core, "Run", "Runs.", Anchors: new[] { new ArchAnchor("src/Core/Engine.cs", "Engine.Run", "method", string.Empty) }, SavedX: 0, SavedY: 0, FlowId: "flow:main"),
                new ArchStepNode("step:mix", core, "Mix", "Mixes.", Anchors: new[] { new ArchAnchor("src/Core/Audio/Mixer.cs", "Mixer.Mix", "method", string.Empty) }, SavedX: 400, SavedY: 0, FlowId: "flow:main"),
                new ArchStepNode("step:retry", core, "Retry", "Retries the call with a backoff", Anchors: new[] { new ArchAnchor("src/Core/RetryMachine.cs", "RetryMachine.Retry", "method", string.Empty) }, InvariantNote: "never more than 3 times", SavedX: 0, SavedY: 0, FlowId: "flow:room")
            },
            new[] { new ArchStepEdge("e:ok", "step:mix", "step:retry", "ok") },
            MappedFiles: map.Outlines.Select(o => o.FilePath).ToList(),
            LayoutVersion: ArchLevel1Layout.Version,
            Flows: new[] { new ArchLevel1Flow("flow:main", "Main flow", IsMain: true), new ArchLevel1Flow("flow:room", "Retry loop", ParentStepId: "step:run") })));
        var harness = CreateHarness(enableArchDag: true, repo: repo);
        using var vm = harness.ViewModel;
        await vm.RefreshWithSymbolMapAsync(map);
        vm.ZoomInSubsystem(coreId);

        var ghost = Assert.Single(vm.ArchitectureGraph!.Vertices.OfType<ArchRoomLinkVertex>(), l => l.Kind == ArchRoomLinkKind.Ghost);
        const string expected = "Retry. A step of the Retry loop room. Retries the call with a backoff. Note: never more than 3 times.";
        Assert.Equal(expected, ArchReadAloudText.ForNode(vm.CurrentArchitecture!, ghost.NodeId, ghost));

        // The inspector's header reads what the card reads; an ordinary step reads its own description.
        vm.SelectNode(ghost.NodeId);
        Assert.Equal(expected, vm.Inspector.ReadAloudText);
        vm.SelectNode("step:mix");
        Assert.Equal("Mix. Mixes.", vm.Inspector.ReadAloudText);
        vm.SelectNode(null);
        Assert.Null(vm.Inspector.ReadAloudText);
    }
}
