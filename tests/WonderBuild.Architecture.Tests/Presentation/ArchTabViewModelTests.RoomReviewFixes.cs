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
public sealed partial class ArchTabViewModelTests
{
    /// <summary>An answer of the fake model that makes the call fail instead.</summary>
    private const string FailAnswer = "<fail>";

    private static (ArchStepNode[] Steps, ArchStepEdge[] Edges) RunPlayMix(string core) => (
        new[]
        {
            new ArchStepNode("step:run", core, "Run", "Runs.", Anchors: new[] { new ArchAnchor("src/Core/Engine.cs", "Engine.Run", "method", string.Empty) }, SavedX: 0, SavedY: 0),
            new ArchStepNode("step:play", core, "Play", "Plays.", Anchors: new[] { new ArchAnchor("src/Core/Audio/Player.cs", "Player.Play", "method", string.Empty) }, SavedX: 400, SavedY: 0),
            new ArchStepNode("step:mix", core, "Mix", "Mixes.", Anchors: new[] { new ArchAnchor("src/Core/Audio/Mixer.cs", "Mixer.Mix", "method", string.Empty) }, SavedX: 800, SavedY: 0)
        },
        new[] { new ArchStepEdge("e:run-play", "step:run", "step:play", "starts"), new ArchStepEdge("e:play-mix", "step:play", "step:mix", "mixes") });

    [Fact]
    public async Task Try_again_after_a_failed_expand_with_a_neighbour_takes_the_neighbour_in_again()
    {
        // The first call fails; the second answers a room.
        var (vm, coreId, prompts) = await ExpandHarnessAsync(RunPlayMix, FailAnswer, ExpandAnswer);
        using var _vm = vm;
        vm.ZoomInSubsystem(coreId);
        vm.SelectNode("step:run");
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
        Assert.DoesNotContain(graph.Steps, s => s.Id == "step:play");
        Assert.Contains(graph.SafeFlows, f => f.ParentStepId == "step:run");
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
                new ArchStepNode("step:run", core, "Run", "s", FlowId: main, SavedX: 0, SavedY: 0),
                new ArchStepNode("step:mix", core, "Mix", "s", FlowId: main, SavedX: 400, SavedY: 0),
                new ArchStepNode("step:x", core, "Inner x", "s", FlowId: inner, SavedX: 0, SavedY: 0),
                new ArchStepNode("step:y", core, "Inner y", "s", FlowId: inner, SavedX: 400, SavedY: 0)
            },
            new[]
            {
                // Run calls Mix, and so does a step of Run's room (as after Expand with took a neighbour in).
                new ArchStepEdge("e:run-mix", "step:run", "step:mix", "mixes"),
                new ArchStepEdge("e:x-y", "step:x", "step:y"),
                new ArchStepEdge("e:y-mix", "step:y", "step:mix", "mixes")
            },
            LayoutVersion: ArchLevel1Layout.Version,
            Flows: new[] { new ArchLevel1Flow(main, "Main flow", IsMain: true), new ArchLevel1Flow(inner, "Inner loop", ParentStepId: "step:run") })));
        var harness = CreateHarness(enableArchDag: true, repo: repo);
        using var vm = harness.ViewModel;
        await vm.RefreshWithSymbolMapAsync(map);
        vm.ZoomInSubsystem(coreId);

        var graph = vm.ArchitectureGraph!;
        var run = graph.Vertices.OfType<ArchStepVertex>().Single(s => s.NodeId == "step:run");
        var mix = graph.Vertices.OfType<ArchStepVertex>().Single(s => s.NodeId == "step:mix");
        Assert.Equal(inner, run.RoomFlowId);
        Assert.Single(graph.Edges.OfType<StagingEdge>(), e => ReferenceEquals(e.Source, run) && ReferenceEquals(e.Target, mix));

        // The step stands for the room: Pin room and the room's steps are in its inspector.
        vm.SelectNode("step:run");
        Assert.Contains(vm.Inspector.Actions, a => a.Label == "Pin room");
        var section = Assert.Single(vm.Inspector.Sections, s => s.Title == "Steps in this room");
        Assert.Equal(new[] { "Inner x", "Inner y" }, section.Links.Select(l => l.Label));
        // The caption counts it as a connected room.
        Assert.Contains("1 connected room", vm.ViewCaptionText);
    }

    [Fact]
    public void Taking_a_step_into_a_room_step_keeps_its_note_pin_allowed_divergences_and_the_users_edge()
    {
        ArchStepNode S(string id, string? note = null) =>
            new(id, "sub", id, "s", Anchors: new[] { new ArchAnchor("a.cs", id.ToUpperInvariant(), "method", string.Empty) }, InvariantNote: note);
        var graph = new ArchLevel1Graph("sub",
            new[] { S("a", "Host note."), S("b", "Taken note."), S("c") },
            new[]
            {
                // b → c comes first, but the user edited a → c: once b is in a, a → c is the one kept.
                new ArchStepEdge("e:bc", "b", "c", "model"),
                new ArchStepEdge("e:ac", "a", "c", "user", IsUserEdited: true)
            },
            Portals: new[]
            {
                new ArchExternalPortal("p:a", "sub:x", null, "X ▸ y", FromStepId: "a"),
                new ArchExternalPortal("p:b", "sub:x", null, "X ▸ y", FromStepId: "b")
            },
            AllowedDivergenceKeys: new[] { "b->c", "c->b", "a->b" });

        var next = ArchPatchReconciler.TakeIntoRoomStep(graph, "a", new[] { "b" });

        var edge = Assert.Single(next.Edges);
        Assert.Equal(("e:ac", "a", "c", "user"), (edge.Id, edge.SourceStepId, edge.TargetStepId, edge.ConditionLabel));
        Assert.Equal("p:a", Assert.Single(next.Portals!).Id);
        Assert.Equal(new[] { "a->c", "c->a" }, next.AllowedDivergenceKeys);
        Assert.Equal("Host note.\nTaken note.", next.Steps.Single(s => s.Id == "a").InvariantNote);

        var record = new WorkspaceArchitectureRecord("ws", "C:/Fake", Array.Empty<ArchSubsystemNode>(), Array.Empty<ArchSubsystemEdge>(),
            SelectedNodeIds: new[] { "b", "x", "a" });
        Assert.Equal(new[] { "a", "x" }, ArchPatchReconciler.MovePinsToRoomStep(record, "a", new[] { "b" }).SelectedNodeIds);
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
                .Select(i => new ArchStepNode($"step:s{i}", core, $"s {i}", "s", SavedX: i * 400, SavedY: 0))
                .ToList();
            var edges = Enumerable.Range(1, 5).Select(i => new ArchStepEdge($"e:s{i}", $"step:s{i - 1}", $"step:s{i}")).ToList();
            edges.Add(new ArchStepEdge("e:back", "step:s5", "step:s0", "again"));
            edges.Add(new ArchStepEdge("e:skip", "step:s0", "step:s5", "skip"));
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
}
