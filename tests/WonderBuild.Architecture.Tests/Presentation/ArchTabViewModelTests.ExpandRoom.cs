using WonderBuild.Architecture;
using WonderBuild.Architecture.Llm;
using WonderBuild.Architecture.Level1;
using WonderBuild.Core.Ipc;
using WonderBuild.Core.Llm;
using WonderBuild.Presentation.Architecture;
using WonderBuild.Presentation.Architecture.Graph;
using WonderBuild.Presentation.Common;

namespace WonderBuild.Architecture.Tests.Presentation;

/// <summary>Expand into a room, Remap this room and Map this area, end to end with a fake model.</summary>
public sealed partial class ArchTabViewModelTests
{
    private static WorkspaceSymbolMapPayload RoomsMap() => new(new[]
    {
        new FileSymbolOutline("src/Core/Engine.cs", new[]
        {
            new OutlineSymbol("Engine", "class", 1, 12, new[] { new OutlineSymbol("Run(RetryMachine machine)", "method", 3, 10) })
        }),
        new FileSymbolOutline("src/Core/RetryMachine.cs", new[]
        {
            new OutlineSymbol("RetryMachine", "class", 1, 402, new[] { new OutlineSymbol("Retry()", "method", 2, 201), new OutlineSymbol("Backoff()", "method", 202, 401) })
        }),
        new FileSymbolOutline("src/Core/Audio/Player.cs", new[]
        {
            new OutlineSymbol("Player", "class", 1, 82, new[] { new OutlineSymbol("Play(Mixer mixer)", "method", 2, 81) })
        }),
        new FileSymbolOutline("src/Core/Audio/Mixer.cs", new[]
        {
            new OutlineSymbol("Mixer", "class", 1, 62, new[] { new OutlineSymbol("Mix()", "method", 2, 61) })
        }),
        // Plumbing: a record with no behavior.
        new FileSymbolOutline("src/Core/Dto.cs", new[] { new OutlineSymbol("Dto", "record", 1, 4) })
    }, WorkspaceRoot: "C:/FakeRepo");

    private const string ExpandAnswer = """
        {"steps":[
          {"id":"step:retry","title":"Retry the call","behaviorSummary":"r","kind":"Step","flow":"Retry loop",
           "anchors":[{"relativeFilePath":"src/Core/RetryMachine.cs","symbolPath":"RetryMachine.Retry"}]},
          {"id":"step:backoff","title":"Back off","behaviorSummary":"b","kind":"Step","flow":"Retry loop",
           "anchors":[{"relativeFilePath":"src/Core/RetryMachine.cs","symbolPath":"RetryMachine.Backoff"}]},
          {"id":"step:giveup","title":"Give up","behaviorSummary":"g","kind":"Step","flow":"Retry loop",
           "anchors":[{"relativeFilePath":"src/Core/RetryMachine.cs","symbolPath":"RetryMachine"}]}],
         "edges":[{"sourceStepId":"step:retry","targetStepId":"step:backoff"},{"sourceStepId":"step:backoff","targetStepId":"step:giveup"}],"portals":[]}
        """;

    private const string RemapRoomAnswer = """
        {"steps":[
          {"id":"step:x","title":"Retry with jitter","behaviorSummary":"r","kind":"Step","flow":"Retry loop",
           "anchors":[{"relativeFilePath":"src/Core/RetryMachine.cs","symbolPath":"RetryMachine.Retry"}]}],
         "edges":[],"portals":[]}
        """;

    private const string AreaAnswer = """
        {"steps":[
          {"id":"step:play","title":"Play audio","behaviorSummary":"p","kind":"Boundary","flow":"Audio",
           "anchors":[{"relativeFilePath":"src/Core/Audio/Player.cs","symbolPath":"Player.Play"}]},
          {"id":"step:mix","title":"Mix tracks","behaviorSummary":"m","kind":"Step","flow":"Audio",
           "anchors":[{"relativeFilePath":"src/Core/Audio/Mixer.cs","symbolPath":"Mixer.Mix"}]},
          {"id":"step:fade","title":"Fade out","behaviorSummary":"f","kind":"Step","flow":"Audio",
           "anchors":[{"relativeFilePath":"src/Core/Audio/Mixer.cs","symbolPath":"Mixer"}]}],
         "edges":[{"sourceStepId":"step:play","targetStepId":"step:mix"},{"sourceStepId":"step:mix","targetStepId":"step:fade"}],"portals":[]}
        """;

    private Task<(ArchTabViewModel Vm, string CoreId, List<string> Prompts)> ExpandHarnessAsync(params string[] answers) =>
        ExpandHarnessAsync(core => (
            new[] { new ArchStepNode("step:run", core, "Run", "Runs.", Anchors: new[] { new ArchAnchor("src/Core/Engine.cs", "Engine.Run", "method", string.Empty) }, SavedX: 10, SavedY: 20) },
            Array.Empty<ArchStepEdge>()), answers);

    private async Task<(ArchTabViewModel Vm, string CoreId, List<string> Prompts)> ExpandHarnessAsync(
        Func<string, (ArchStepNode[] Steps, ArchStepEdge[] Edges)> flow, params string[] answers)
    {
        var map = RoomsMap();
        var (repo, coreId) = await SeedAsync(map, (record, core) => WithLevel1(record, core, new ArchLevel1Graph(
            core,
            flow(core).Steps,
            flow(core).Edges,
            MappedFiles: map.Outlines.Select(o => o.FilePath).ToList(),
            LayoutVersion: ArchLevel1Layout.Version)));

        var prompts = new List<string>();
        var extraction = new ArchLevel1ExtractionService((_, _, messages, _, _) =>
        {
            prompts.Add(string.Join("\n", messages.Select(m => m.Content)));
            string answer = answers[Math.Min(prompts.Count, answers.Length) - 1];
            // FailAnswer: the call fails (the model did not answer).
            return answer == FailAnswer
                ? Task.FromException<(string, TokenUsageInfo?)>(new InvalidOperationException("model unavailable"))
                : Task.FromResult<(string, TokenUsageInfo?)>((answer, null));
        }, new FakePromptCatalog());
        var harness = CreateHarness(enableArchDag: true, repo: repo, extraction: extraction, profile: TestProfile);
        await harness.ViewModel.RefreshWithSymbolMapAsync(map);
        return (harness.ViewModel, coreId, prompts);
    }

    [Fact]
    public async Task Expanding_a_step_maps_the_code_behind_it_as_a_room_that_opens_and_the_step_becomes_that_room()
    {
        var (vm, coreId, prompts) = await ExpandHarnessAsync(ExpandAnswer);
        using var _vm = vm;
        vm.ZoomInSubsystem(coreId);
        vm.SelectNode("step:run");
        // The step's weight: Engine.Run's 8 lines, on the card and (with anchors and files) in the inspector and tooltip.
        Assert.Equal("8 lines", vm.ArchitectureGraph!.Vertices.OfType<ArchStepVertex>().Single(s => s.NodeId == "step:run").CardMetaText);
        Assert.Contains("Size: 1 anchor · 1 file · 8 lines", vm.Inspector.Details);
        Assert.Contains(vm.Inspector.Details, d => d.StartsWith("Behind it: 1 file no step covers, 400 lines", StringComparison.Ordinal));
        var expand = vm.Inspector.Actions.Single(a => a.Label.StartsWith(ArchLlmActions.ExpandRoomLabel + " · 2 (~", StringComparison.Ordinal));
        Assert.True(expand.IsPaid);

        await ((AsyncRelayCommand)expand.Command).ExecuteAsync();

        // The step's file and the code it reaches were sent; the room opened.
        Assert.Contains(WonderBuild.Core.Prompts.PromptIds.AskArchitectureRoom + " ", prompts[0]);
        Assert.Contains("src/Core/RetryMachine.cs", prompts[0]);
        Assert.Equal(new[] { "Main flow", "Retry loop" }, vm.Breadcrumb.Skip(vm.Breadcrumb.Count - 2).Select(c => c.Label));
        Assert.Equal(new[] { "step:backoff", "step:giveup", "step:retry" }, vm.ArchitectureGraph!.Vertices.OfType<ArchStepVertex>().Select(s => s.NodeId).Order(StringComparer.Ordinal));
        // Back in the lobby, the step is the room: no separate room card, the step marked with Go in, and no second Expand.
        vm.Breadcrumb[^2].NavigateCommand!.Execute(null);
        string retryFlow = vm.CurrentArchitecture!.Subsystems.Single(s => s.Id == coreId).Level1Graph!.SafeFlows.Single(f => f.Title == "Retry loop").Id;
        Assert.DoesNotContain(vm.ArchitectureGraph!.Vertices.OfType<ArchRoomLinkVertex>(), l => l.RoomFlowId == retryFlow);
        var run = vm.ArchitectureGraph.Vertices.OfType<ArchStepVertex>().Single(s => s.NodeId == "step:run");
        Assert.Equal((retryFlow, "Retry loop"), (run.RoomFlowId, run.RoomTitle));
        // As the room, the card weighs the room: Retry and Backoff once each, though Give up anchors their whole type.
        Assert.Equal("400 lines", run.CardMetaText);
        var tip = run.CardTip;
        Assert.Equal(("Run", "Step · start", "Runs."), (tip.Title, tip.Kind, tip.Summary));
        Assert.Contains(new ArchToolTipFact("Size", "1 anchor · 1 file · 8 lines"), tip.SafeFacts);
        Assert.Contains(new ArchToolTipFact("Room", "Retry loop · 3 steps · 1 file · 400 lines"), tip.SafeFacts);
        Assert.Equal("Double-click or Go in to open the room.", tip.Hint);
        Assert.Equal("Open room", run.CardAction!.Label);
        vm.SelectNode("step:run");
        Assert.DoesNotContain(vm.Inspector.Actions, a => a.Label.StartsWith(ArchLlmActions.ExpandRoomLabel, StringComparison.Ordinal));
        Assert.Equal("Open room", vm.Inspector.Actions[0].Label);
        // Double-click goes in, as on a room card.
        vm.OpenNode("step:run");
        Assert.Equal("Retry loop", vm.Breadcrumb[^1].Label);
    }

    [Fact]
    public async Task Expanding_a_step_with_a_neighbour_maps_both_as_one_room_and_the_neighbour_goes_into_it()
    {
        // Run → Play → Mix; Run is expanded with Play.
        var (vm, coreId, prompts) = await ExpandHarnessAsync(core => (
            new[]
            {
                new ArchStepNode("step:run", core, "Run", "Runs.", Anchors: new[] { new ArchAnchor("src/Core/Engine.cs", "Engine.Run", "method", string.Empty) }, SavedX: 0, SavedY: 0),
                new ArchStepNode("step:play", core, "Play", "Plays.", Anchors: new[] { new ArchAnchor("src/Core/Audio/Player.cs", "Player.Play", "method", string.Empty) }, SavedX: 400, SavedY: 0),
                new ArchStepNode("step:mix", core, "Mix", "Mixes.", Anchors: new[] { new ArchAnchor("src/Core/Audio/Mixer.cs", "Mixer.Mix", "method", string.Empty) }, SavedX: 800, SavedY: 0)
            },
            new[] { new ArchStepEdge("e:run-play", "step:run", "step:play", "starts"), new ArchStepEdge("e:play-mix", "step:play", "step:mix", "mixes") }),
            ExpandAnswer);
        using var _vm = vm;
        vm.ZoomInSubsystem(coreId);
        vm.SelectNode("step:run");
        var with = vm.Inspector.Actions.Single(a => a.Label.StartsWith("Expand with \"Play\" into room · ", StringComparison.Ordinal));
        Assert.True(with.IsPaid);
        // Mix has no edge to Run: not offered.
        Assert.DoesNotContain(vm.Inspector.Actions, a => a.Label.StartsWith("Expand with \"Mix\"", StringComparison.Ordinal));

        await ((AsyncRelayCommand)with.Command).ExecuteAsync();

        // Both steps' code was sent and the prompt says Play goes in too.
        Assert.Contains("src/Core/Audio/Player.cs", prompts[0]);
        Assert.Contains("Play (id step:play)", prompts[0]);
        Assert.Equal("Retry loop", vm.Breadcrumb[^1].Label);
        // Back in the lobby: Play is gone, Run stands for the room, holds Play's code and calls Mix.
        vm.Breadcrumb[^2].NavigateCommand!.Execute(null);
        var graph = vm.CurrentArchitecture!.Subsystems.Single(s => s.Id == coreId).Level1Graph!;
        Assert.DoesNotContain(graph.Steps, s => s.Id == "step:play");
        var run = graph.Steps.Single(s => s.Id == "step:run");
        Assert.Contains(run.SafeAnchors, a => a.SymbolPath == "Player.Play");
        Assert.Contains(graph.Edges, e => e.SourceStepId == "step:run" && e.TargetStepId == "step:mix" && e.ConditionLabel == "mixes");
        Assert.DoesNotContain(graph.Edges, e => e.SourceStepId == "step:play" || e.TargetStepId == "step:play");
        Assert.True(vm.ArchitectureGraph!.Vertices.OfType<ArchStepVertex>().Single(s => s.NodeId == "step:run").HasRoom);
    }

    [Fact]
    public async Task Remove_this_room_asks_in_a_dialog_then_removes_it_and_goes_back_to_its_step()
    {
        _confirmation = new StubConfirmation();
        var (vm, coreId, _) = await ExpandHarnessAsync(ExpandAnswer);
        using var _vm = vm;
        vm.ZoomInSubsystem(coreId);
        vm.SelectNode("step:run");
        await ((AsyncRelayCommand)vm.Inspector.Actions.Single(a => a.Label.StartsWith(ArchLlmActions.ExpandRoomLabel, StringComparison.Ordinal)).Command).ExecuteAsync();
        Assert.Equal("Retry loop", vm.Breadcrumb[^1].Label);
        vm.SelectNode(null);
        var remove = vm.Inspector.Actions.Single(a => a.Label == "Remove this room");
        Assert.True(remove.IsDestructive);

        // Cancel: nothing is removed.
        _confirmation.Answers.Enqueue(1);
        await ((AsyncRelayCommand)remove.Command).ExecuteAsync();
        var asked = Assert.Single(_confirmation.Asked);
        Assert.Equal(new[] { ArchRoomActions.RemoveRoomLabel, "Cancel" }, asked.Choices);
        Assert.Contains("Its 3 steps are deleted", asked.Message);
        Assert.Contains(vm.CurrentArchitecture!.Subsystems.Single(s => s.Id == coreId).Level1Graph!.Steps, s => s.Id == "step:retry");

        // Confirmed: gone; the view is back on the step it hung from, a plain step again.
        _confirmation.Answers.Enqueue(0);
        await ((AsyncRelayCommand)remove.Command).ExecuteAsync();
        var graph = vm.CurrentArchitecture!.Subsystems.Single(s => s.Id == coreId).Level1Graph!;
        Assert.DoesNotContain(graph.Steps, s => s.Id is "step:retry" or "step:backoff");
        // The report is evaluated again: the removed steps' staleness does not linger.
        await vm.PendingReevaluation.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.True(vm.LastReport.SubsystemResults.TryGetValue(coreId, out var result));
        Assert.DoesNotContain(result!.StepResults.Keys, id => id is "step:retry" or "step:backoff");
        Assert.Empty(graph.SafeFlows);
        Assert.Equal(ArchViewLevel.Level1, vm.ViewLevel);
        var run = vm.ArchitectureGraph!.Vertices.OfType<ArchStepVertex>().Single(s => s.NodeId == "step:run");
        Assert.False(run.HasRoom);
        Assert.NotEqual("Open room", run.CardAction?.Label);
    }

    /// <summary>The dialog the next harness's view model asks; null: it asks none.</summary>
    private StubConfirmation? _confirmation;

    /// <summary>Answers each ChooseAsync with the next queued index and records the questions.</summary>
    private sealed class StubConfirmation : WonderBuild.Presentation.Abstractions.IUserConfirmationService
    {
        public Queue<int> Answers { get; } = new();
        public List<(string Title, string Message, IReadOnlyList<string> Choices)> Asked { get; } = new();

        public Task<bool> ConfirmAsync(string title, string message, CancellationToken ct = default) =>
            throw new NotSupportedException();

        public Task<int> ChooseAsync(string title, string message, IReadOnlyList<string> choices, CancellationToken ct = default)
        {
            Asked.Add((title, message, choices));
            return Task.FromResult(Answers.Dequeue());
        }
    }

    [Fact]
    public async Task Remove_flow_map_asks_in_a_dialog_then_unmaps_the_project_and_offers_Map_flow_again()
    {
        _confirmation = new StubConfirmation();
        var (vm, coreId, _) = await ExpandHarnessAsync(ExpandAnswer);
        using var _vm = vm;
        vm.ZoomInSubsystem(coreId);
        vm.SelectNode("step:run");
        await ((AsyncRelayCommand)vm.Inspector.Actions.Single(a => a.Label.StartsWith(ArchLlmActions.ExpandRoomLabel, StringComparison.Ordinal)).Command).ExecuteAsync();
        Assert.Equal("Retry loop", vm.Breadcrumb[^1].Label);
        // Destructive, last in the shown flow's overview inspector; also last in the project's inspector.
        vm.SelectNode(null);
        var remove = vm.Inspector.Actions[^1];
        Assert.Equal(ArchRoomActions.RemoveFlowMapLabel, remove.Label);
        Assert.True(remove.IsDestructive);
        Assert.Equal(ArchRoomActions.RemoveFlowMapLabel, vm.GetNodeActions(coreId).Where(a => a.Label != "Read").Last().Label);

        // Cancel (the last choice, also what closing the dialog picks): nothing is removed.
        _confirmation.Answers.Enqueue(1);
        await ((AsyncRelayCommand)remove.Command).ExecuteAsync();
        var asked = Assert.Single(_confirmation.Asked);
        Assert.Equal(new[] { ArchRoomActions.RemoveFlowMapLabel, "Cancel" }, asked.Choices);
        Assert.Contains("Delete the flow map of", asked.Message);
        Assert.NotNull(vm.CurrentArchitecture!.Subsystems.Single(s => s.Id == coreId).Level1Graph);

        // Confirmed: unmapped; the view leaves the removed room for the project's flow view, which offers Map flow.
        _confirmation.Answers.Enqueue(0);
        await ((AsyncRelayCommand)remove.Command).ExecuteAsync();
        Assert.Null(vm.CurrentArchitecture!.Subsystems.Single(s => s.Id == coreId).Level1Graph);
        // The report is evaluated again: no step of the removed flow is counted stale or drifted beside "not mapped yet".
        await vm.PendingReevaluation.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.False(vm.LastReport.SubsystemResults.TryGetValue(coreId, out var left) && left.StepResults.Count > 0);
        Assert.Equal(ArchViewLevel.Level1, vm.ViewLevel);
        Assert.StartsWith(ArchLlmActions.MapFlowLabel + " (~", vm.PrimaryAction?.Label);
        Assert.DoesNotContain(vm.Inspector.Actions, a => a.Label == ArchRoomActions.RemoveFlowMapLabel);
    }

    [Fact]
    public void Taking_steps_into_a_room_step_moves_their_edges_anchors_and_portals_to_it()
    {
        ArchStepNode S(string id, string symbol) => new(id, "sub", id, "s", Anchors: new[] { new ArchAnchor("a.cs", symbol, "method", string.Empty) });
        var graph = new ArchLevel1Graph("sub",
            new[] { S("a", "A"), S("b", "B"), S("c", "C"), S("d", "D") },
            new[]
            {
                new ArchStepEdge("e1", "a", "b"), new ArchStepEdge("e2", "b", "c", "go"), new ArchStepEdge("e3", "a", "c"),
                new ArchStepEdge("e4", "d", "b", "in"), new ArchStepEdge("e5", "b", "a")
            },
            Portals: new[] { new ArchExternalPortal("p", "sub:x", null, "X ▸ y", FromStepId: "b") });

        var next = ArchPatchReconciler.TakeIntoRoomStep(graph, "a", new[] { "b" });

        Assert.Equal(new[] { "a", "c", "d" }, next.Steps.Select(s => s.Id));
        Assert.Equal(new[] { "A", "B" }, next.Steps.Single(s => s.Id == "a").SafeAnchors.Select(x => x.SymbolPath));
        // a → b and b → a are inside the room now; b → c joins a → c (the first kept); d → b goes to a.
        Assert.Equal(new[] { ("a", "c"), ("d", "a") }, next.Edges.Select(e => (e.SourceStepId, e.TargetStepId)));
        Assert.Equal("go", next.Edges[0].ConditionLabel);
        Assert.Equal("a", next.Portals!.Single().FromStepId);
    }

    [Fact]
    public async Task Going_up_from_a_room_opens_the_lobby_with_its_step_selected_and_the_lens_and_menu_know_the_room()
    {
        var (vm, coreId, _) = await ExpandHarnessAsync(ExpandAnswer);
        using var _vm = vm;
        vm.ZoomInSubsystem(coreId);
        vm.SelectNode("step:run");
        await ((AsyncRelayCommand)vm.Inspector.Actions.Single(a => a.Label.StartsWith(ArchLlmActions.ExpandRoomLabel, StringComparison.Ordinal)).Command).ExecuteAsync();
        Assert.Equal("Retry loop", vm.Breadcrumb[^1].Label);
        // In a room the follow-ups of the primary button have its own remap next to the project-wide one.
        Assert.Contains(vm.FollowUpActions, a => a.Label.StartsWith(ArchLlmActions.RemapRoomLabel, StringComparison.Ordinal));
        Assert.Contains(vm.FollowUpActions, a => a.Label.StartsWith(ArchLlmActions.RemapFlowLabel, StringComparison.Ordinal));

        // Up from the room: the lobby, with the step the room hangs from selected; up again: Level 0.
        vm.GoUpCommand.Execute(null);
        Assert.Equal(ArchViewLevel.Level1, vm.ViewLevel);
        Assert.Equal("Main flow", vm.Breadcrumb[^1].Label);
        Assert.Equal("step:run", vm.SelectedNodeId);
        vm.GoUpCommand.Execute(null);
        Assert.Equal(ArchViewLevel.Level0, vm.ViewLevel);

        // A task lens lights the step that is a room for a step inside it (and for itself), not for an unrelated step.
        vm.ZoomInSubsystem(coreId);
        var host = vm.ArchitectureGraph!.Vertices.OfType<ArchStepVertex>().Single(s => s.HasRoom);
        var arch = vm.CurrentArchitecture!;
        Assert.True(new ArchTaskLens(1, "t", new HashSet<string> { "step:retry" }).Lights(host, arch));
        Assert.True(new ArchTaskLens(1, "t", new HashSet<string> { host.NodeId }).Lights(host, arch));
        Assert.False(new ArchTaskLens(1, "t", new HashSet<string> { "step:elsewhere" }).Lights(host, arch));
    }

    [Fact]
    public async Task With_the_scope_filter_a_hand_over_is_only_a_door_and_a_lobby_shows_the_rooms_in_scope()
    {
        var map = RoomsMap();
        var (repo, coreId) = await SeedAsync(map, (record, core) => WithLevel1(record, core, new ArchLevel1Graph(
            core,
            new[]
            {
                new ArchStepNode("step:run", core, "Run", "Runs.", Anchors: new[] { new ArchAnchor("src/Core/Engine.cs", "Engine.Run", "method", string.Empty) }, SavedX: 10, SavedY: 20, FlowId: "flow:main"),
                new ArchStepNode("step:retry", core, "Retry", "Retries.", Anchors: new[] { new ArchAnchor("src/Core/RetryMachine.cs", "RetryMachine.Retry", "method", string.Empty) }, SavedX: 10, SavedY: 20, FlowId: "flow:retry")
            },
            new[] { new ArchStepEdge(ArchStepEdge.IdFor("step:run", "step:retry", false), "step:run", "step:retry") },
            Portals: new[] { new ArchExternalPortal("portal:out", core, null, "Out") },
            MappedFiles: map.Outlines.Select(o => o.FilePath).ToList(),
            LayoutVersion: ArchLevel1Layout.Version,
            Flows: new[] { new ArchLevel1Flow("flow:main", "Main", IsMain: true), new ArchLevel1Flow("flow:retry", "Retry") })));
        var harness = CreateHarness(enableArchDag: true, repo: repo, profile: TestProfile);
        using var vm = harness.ViewModel;
        await vm.RefreshWithSymbolMapAsync(map);
        vm.TogglePinScope("step:run");
        vm.SetFilterScope();
        vm.ZoomInSubsystem(coreId);

        // Retry is out of scope and in another room: its door shows the hand-over, no "Outside Scope" portal beside it.
        var graph = vm.ArchitectureGraph!;
        Assert.Single(graph.Vertices.OfType<ArchRoomLinkVertex>(), l => l.Kind == ArchRoomLinkKind.Door);
        Assert.DoesNotContain(graph.Vertices.OfType<ArchPortalVertex>(), p => p.TargetStepId == "step:retry");
        var ids = graph.Edges.OfType<WonderBuild.Presentation.Staging.ViewModels.Graph.StagingEdge>().Select(e => e.ArchEdgeId).Where(id => !string.IsNullOrEmpty(id)).ToList();
        Assert.Equal(ids.Count, ids.Distinct().Count());

        // Nothing of the lobby in scope, only a step of another room: no lingering portal, and instead of a blank
        // canvas a card for that room, which opens it.
        vm.TogglePinScope("step:run");
        vm.TogglePinScope("step:retry");
        Assert.Empty(vm.ArchitectureGraph!.Vertices.OfType<ArchPortalVertex>());
        var roomCard = Assert.Single(vm.ArchitectureGraph!.Vertices.OfType<ArchRoomLinkVertex>());
        Assert.Equal("Retry", roomCard.RoomTitle);
        Assert.Null(vm.EmptyStateTitle);
        roomCard.OpenCommand!.Execute(null);
        Assert.Equal("Retry", vm.Breadcrumb[^1].Label);

    }

    [Fact]
    public async Task A_paid_answer_that_arrives_after_another_workspace_opened_is_not_saved_there()
    {
        var map = RoomsMap();
        var (repo, coreId) = await SeedAsync(map, (record, core) => WithLevel1(record, core, new ArchLevel1Graph(
            core,
            new[] { new ArchStepNode("step:run", core, "Run", "Runs.", Anchors: new[] { new ArchAnchor("src/Core/Engine.cs", "Engine.Run", "method", string.Empty) }, SavedX: 10, SavedY: 20) },
            Array.Empty<ArchStepEdge>(),
            MappedFiles: map.Outlines.Select(o => o.FilePath).ToList(),
            LayoutVersion: ArchLevel1Layout.Version)));

        // While the model answers, the editor opens another folder with the same project layout (same project ids).
        Func<Task>? switchWorkspace = null;
        var extraction = new ArchLevel1ExtractionService(async (_, _, _, _, _) =>
        {
            await switchWorkspace!();
            return ((string, TokenUsageInfo?))(ExpandAnswer, null);
        }, new FakePromptCatalog());
        var harness = CreateHarness(enableArchDag: true, repo: repo, extraction: extraction, profile: TestProfile);
        using var vm = harness.ViewModel;
        await vm.RefreshWithSymbolMapAsync(map);
        string before = vm.CurrentArchitecture!.WorkspaceKey;
        switchWorkspace = async () =>
        {
            harness.Bridge.WorkspaceKey = "ws-other";
            await vm.RefreshWithSymbolMapAsync(map);
        };
        vm.ZoomInSubsystem(coreId);
        vm.SelectNode("step:run");

        await ((AsyncRelayCommand)vm.Inspector.Actions.Single(a => a.Label.StartsWith(ArchLlmActions.ExpandRoomLabel, StringComparison.Ordinal)).Command).ExecuteAsync();

        // The other workspace's project of the same id got no room, and the status says why.
        Assert.NotEqual(before, vm.CurrentArchitecture!.WorkspaceKey);
        Assert.Empty(vm.CurrentArchitecture.Subsystems.Single(s => s.Id == coreId).Level1Graph?.SafeFlows ?? Array.Empty<ArchLevel1Flow>());
        Assert.Equal(ArchLlmActions.WorkspaceChangedText, vm.StatusMessage);
        Assert.Null(vm.LlmFailure);
    }

    [Fact]
    public async Task A_room_that_arrives_after_you_moved_elsewhere_is_added_without_pulling_you_back()
    {
        var map = RoomsMap();
        var (repo, coreId) = await SeedAsync(map, (record, core) => WithLevel1(record, core, new ArchLevel1Graph(
            core,
            new[] { new ArchStepNode("step:run", core, "Run", "Runs.", Anchors: new[] { new ArchAnchor("src/Core/Engine.cs", "Engine.Run", "method", string.Empty) }, SavedX: 10, SavedY: 20) },
            Array.Empty<ArchStepEdge>(),
            MappedFiles: map.Outlines.Select(o => o.FilePath).ToList(),
            LayoutVersion: ArchLevel1Layout.Version)));

        // While the model answers, the user goes back to Level 0.
        Action? moveAway = null;
        var extraction = new ArchLevel1ExtractionService((_, _, _, _, _) =>
        {
            moveAway!();
            return Task.FromResult<(string, TokenUsageInfo?)>((ExpandAnswer, null));
        }, new FakePromptCatalog());
        var harness = CreateHarness(enableArchDag: true, repo: repo, extraction: extraction, profile: TestProfile);
        using var vm = harness.ViewModel;
        await vm.RefreshWithSymbolMapAsync(map);
        moveAway = () => vm.GoUpCommand.Execute(null);
        vm.ZoomInSubsystem(coreId);
        vm.SelectNode("step:run");

        await ((AsyncRelayCommand)vm.Inspector.Actions.Single(a => a.Label.StartsWith(ArchLlmActions.ExpandRoomLabel, StringComparison.Ordinal)).Command).ExecuteAsync();

        // The room was added, the view stayed at Level 0, and the status says where the room is.
        var core = vm.CurrentArchitecture!.Subsystems.Single(s => s.Id == coreId);
        Assert.Contains(core.Level1Graph!.SafeFlows, f => f.Title == "Retry loop");
        Assert.Equal(ArchViewLevel.Level0, vm.ViewLevel);
        Assert.Equal($"\"Run\" now has a room: the 'Retry loop' room is in {core.Title}. Open {core.Title} to see it.", vm.StatusMessage);
    }

    [Fact]
    public async Task An_expand_answer_too_small_for_a_room_leaves_the_map_as_it_was_and_says_why()
    {
        const string small = """
            {"steps":[
              {"id":"step:retry","title":"Retry the call","behaviorSummary":"r","kind":"Step","flow":"Retry loop",
               "anchors":[{"relativeFilePath":"src/Core/RetryMachine.cs","symbolPath":"RetryMachine.Retry"}]},
              {"id":"step:backoff","title":"Back off","behaviorSummary":"b","kind":"Step","flow":"Retry loop",
               "anchors":[{"relativeFilePath":"src/Core/RetryMachine.cs","symbolPath":"RetryMachine.Backoff"}]}],
             "edges":[{"sourceStepId":"step:retry","targetStepId":"step:backoff"}],"portals":[]}
            """;
        var (vm, coreId, _) = await ExpandHarnessAsync(small);
        using var _vm = vm;
        vm.ZoomInSubsystem(coreId);
        var before = vm.CurrentArchitecture!.Subsystems.Single(s => s.Id == coreId).Level1Graph!;
        vm.SelectNode("step:run");

        await ((AsyncRelayCommand)vm.Inspector.Actions.Single(a => a.Label.StartsWith(ArchLlmActions.ExpandRoomLabel, StringComparison.Ordinal)).Command).ExecuteAsync();

        Assert.Same(before, vm.CurrentArchitecture!.Subsystems.Single(s => s.Id == coreId).Level1Graph);
        Assert.Equal("The model found only 2 inner steps in \"Run\", too few for a room (at least 3); the map is unchanged.", vm.StatusMessage);
    }

    [Fact]
    public async Task The_root_crumb_opens_any_project_and_the_lobby_crumb_lists_all_rooms()
    {
        var (vm, coreId, _) = await ExpandHarnessAsync(ExpandAnswer);
        using var _vm = vm;
        vm.ZoomInSubsystem(coreId);
        vm.SelectNode("step:run");
        await ((AsyncRelayCommand)vm.Inspector.Actions.Single(a => a.Label.StartsWith(ArchLlmActions.ExpandRoomLabel, StringComparison.Ordinal)).Command).ExecuteAsync();
        string coreTitle = vm.CurrentArchitecture!.Subsystems.Single(s => s.Id == coreId).Title;

        // From Level 0, the root's ▾ opens the project's flow on its lobby.
        vm.NavigateToLevel0Command.Execute(null);
        vm.Breadcrumb[0].Siblings!.Single(a => a.Label.TrimStart().StartsWith(coreTitle + " · 4 steps", StringComparison.Ordinal)).Command.Execute(null);
        Assert.Equal(ArchViewLevel.Level1, vm.ViewLevel);
        Assert.Equal("Main flow", vm.Breadcrumb[^1].Label);

        // In the room, the lobby crumb above it lists every room; the room, with no room inside it, has no menu; the
        // root's ▾ leaves the open project out.
        vm.Breadcrumb[^1].Siblings!.Single(a => a.Label.Contains("Retry loop", StringComparison.Ordinal)).Command.Execute(null);
        Assert.Equal(new[] { "Main flow", "Retry loop" }, vm.Breadcrumb.Skip(vm.Breadcrumb.Count - 2).Select(c => c.Label));
        Assert.Contains(vm.Breadcrumb[^2].Siblings!, a => a.Label.Contains("Retry loop", StringComparison.Ordinal));
        Assert.Equal("Go to any room of this project", vm.Breadcrumb[^2].MenuButtonToolTip);
        Assert.Null(vm.Breadcrumb[^1].Siblings);
        Assert.DoesNotContain(vm.Breadcrumb[0].Siblings ?? Array.Empty<ArchActionItem>(), a => a.Label.TrimStart().StartsWith(coreTitle + " ·", StringComparison.Ordinal));
    }

    [Fact]
    public async Task A_lens_on_a_step_inside_a_room_counts_its_step_as_the_room_and_a_step_pinned_through_its_room_offers_Unpin_room()
    {
        var (vm, coreId, _) = await ExpandHarnessAsync(ExpandAnswer);
        using var _vm = vm;
        vm.ZoomInSubsystem(coreId);
        vm.SelectNode("step:run");
        await ((AsyncRelayCommand)vm.Inspector.Actions.Single(a => a.Label.StartsWith(ArchLlmActions.ExpandRoomLabel, StringComparison.Ordinal)).Command).ExecuteAsync();
        var arch = vm.CurrentArchitecture!;
        var core = arch.Subsystems.Single(s => s.Id == coreId);
        string roomId = core.Level1Graph!.SafeFlows.Single(f => f.Title == "Retry loop").Id;
        vm.Breadcrumb[^2].NavigateCommand!.Execute(null);

        // A lens on a step inside the room counts the step that is the room as a room, not "none in this flow's steps".
        var lens = new ArchTaskLens(1, "Retry", new HashSet<string> { "step:retry" });
        Assert.Equal("Task 1 · Retry: 1 room lit here", lens.BannerText(vm.ArchitectureGraph, arch, ArchViewLevel.Level1, coreId));

        // A step pinned through its room offers Unpin room, not a Pin as scope that would be refused.
        vm.TogglePinRoom(coreId, roomId);
        vm.Breadcrumb[^1].Siblings!.Single(a => a.Label.Contains("Retry loop", StringComparison.Ordinal)).Command.Execute(null);
        vm.SelectNode("step:retry");
        Assert.Contains(vm.Inspector.Actions, a => a.Label == "Unpin room");
        Assert.DoesNotContain(vm.Inspector.Actions, a => a.Label == "Pin as scope");

    }

    [Fact]
    public async Task A_transition_with_both_paths_cannot_be_toggled_onto_the_other()
    {
        var map = RoomsMap();
        var (repo, coreId) = await SeedAsync(map, (record, core) => WithLevel1(record, core, new ArchLevel1Graph(
            core,
            new[]
            {
                new ArchStepNode("step:a", core, "A", "a", Anchors: new[] { new ArchAnchor("src/Core/Engine.cs", "Engine.Run", "method", string.Empty) }, SavedX: 10, SavedY: 20),
                new ArchStepNode("step:b", core, "B", "b", Anchors: new[] { new ArchAnchor("src/Core/RetryMachine.cs", "RetryMachine.Retry", "method", string.Empty) }, SavedX: 10, SavedY: 200)
            },
            new[]
            {
                new ArchStepEdge(ArchStepEdge.IdFor("step:a", "step:b", false), "step:a", "step:b"),
                new ArchStepEdge(ArchStepEdge.IdFor("step:a", "step:b", true), "step:a", "step:b", IsErrorBranch: true)
            },
            LayoutVersion: ArchLevel1Layout.Version)));
        var harness = CreateHarness(enableArchDag: true, repo: repo);
        using var vm = harness.ViewModel;
        await vm.RefreshWithSymbolMapAsync(map);
        vm.ZoomInSubsystem(coreId);

        ((IArchNodeActions)vm).ToggleFlowEdgeErrorBranch(ArchEdgeIds.Flow(ArchStepEdge.IdFor("step:a", "step:b", false)));

        // Still one normal and one error path, and the status says why nothing changed.
        var edges = vm.CurrentArchitecture!.Subsystems.Single(s => s.Id == coreId).Level1Graph!.Edges;
        Assert.Single(edges, e => !e.IsErrorBranch);
        Assert.Single(edges, e => e.IsErrorBranch);
        Assert.Equal("This transition already has an error path; edit or delete that one instead.", vm.StatusMessage);
    }

    [Fact]
    public async Task An_unmapped_area_shows_in_the_lobby_and_mapping_it_makes_a_room_beside_the_lobby()
    {
        var (vm, coreId, prompts) = await ExpandHarnessAsync(AreaAnswer);
        using var _vm = vm;

        // The project's inspector: the area is listed, the record is plumbing (counted, not listed).
        vm.SelectNode(coreId);
        var coverage = vm.Inspector.Sections.Single(s => s.Title == ArchInspectorBuilder.CoverageSectionTitle);
        Assert.DoesNotContain(coverage.Links, l => l.Label == "Dto.cs");
        Assert.Contains("1 shared file left out", coverage.Note);
        var area = Assert.Single(CoverageGroup(vm.Inspector, ArchInspectorBuilder.AreasGroup));
        Assert.Equal("Audio · Player", area.Label);
        // Its paid Map sits on its row, not among the action groups; the right-click menu still has it.
        Assert.Equal("Map", area.Action!.Name);
        Assert.DoesNotContain(vm.Inspector.ActionGroups.SelectMany(g => g.Actions), a => a.Label.StartsWith(ArchLlmActions.MapAreaLabel, StringComparison.Ordinal));
        Assert.DoesNotContain(vm.Inspector.MoreActions, a => a.Label.StartsWith(ArchLlmActions.MapAreaLabel, StringComparison.Ordinal));
        Assert.Contains(vm.GetNodeActions(coreId), a => a.Label.StartsWith(ArchLlmActions.MapAreaLabel, StringComparison.Ordinal));
        // Its files are the area's, not listed again under Other.
        Assert.Empty(CoverageGroup(vm.Inspector, ArchInspectorBuilder.OtherFilesGroup));

        // The lobby (a map of one flow) shows the area as a card with Map on it.
        vm.ZoomInSubsystem(coreId);
        var card = vm.ArchitectureGraph!.Vertices.OfType<ArchRoomLinkVertex>().Single(l => l.Kind == ArchRoomLinkKind.Area);
        Assert.Equal("not mapped · 2 files · 140 lines", card.CardMetaText);
        Assert.Contains("1 unmapped area", vm.ViewCaptionText);
        // Short on the narrow card; the files and the cost are in its tooltip.
        Assert.Equal("Map", card.CardAction!.Label);
        Assert.StartsWith("Map area Audio · Player · 2 (~", card.CardAction.ToolTip, StringComparison.Ordinal);

        // While Map this area runs, the area's own card shows it (the project card is not in this view); a project's
        // Map flow (no target) does not light the area, and the end of the call clears it.
        Assert.False(card.IsMapping);
        vm.MappingScope = new ArchMappingScope(AreaId: card.AreaId);
        vm.MappingSubsystemId = coreId;
        Assert.True(card.IsMapping);
        vm.MappingScope = null;
        Assert.False(card.IsMapping);
        // Map the rest: the areas holding any of the files sent; one holding none stays quiet.
        vm.MappingScope = new ArchMappingScope(Files: new[] { "src/Core/Audio/Player.cs" });
        Assert.True(card.IsMapping);
        vm.MappingScope = new ArchMappingScope(Files: new[] { "src/Core/Elsewhere.cs" });
        Assert.False(card.IsMapping);
        // Expand into a room: the step and the neighbours taken in, nothing else.
        var steps = vm.ArchitectureGraph.Vertices.OfType<ArchStepVertex>().ToList();
        vm.MappingScope = new ArchMappingScope(StepIds: new[] { steps[0].NodeId });
        Assert.True(steps[0].IsMapping);
        Assert.All(steps.Skip(1), s => Assert.False(s.IsMapping));
        Assert.False(card.IsMapping);
        vm.MappingSubsystemId = null;
        Assert.False(steps[0].IsMapping);
        vm.MappingScope = null;

        await ((AsyncRelayCommand)card.CardAction.Command).ExecuteAsync();
        Assert.Null(vm.MappingScope);
        Assert.Null(vm.MappingSubsystemId);

        // Only the area's files were sent; it became a room beside the lobby, which opened.
        Assert.Contains("src/Core/Audio/Player.cs", prompts[0]);
        Assert.DoesNotContain("src/Core/RetryMachine.cs", prompts[0]);
        Assert.Equal(new[] { "Main flow", "Audio" }, vm.Breadcrumb.Skip(vm.Breadcrumb.Count - 2).Select(c => c.Label));
        vm.Breadcrumb[^2].NavigateCommand!.Execute(null);
        var audio = Assert.Single(vm.ArchitectureGraph!.Vertices.OfType<ArchRoomLinkVertex>(), l => l.Kind == ArchRoomLinkKind.Other && l.RoomTitle == "Audio");
        Assert.DoesNotContain(vm.ArchitectureGraph.Vertices.OfType<ArchRoomLinkVertex>(), l => l.Kind == ArchRoomLinkKind.Area);

        // Remap this room: in the lobby, the room's card shows it and the lobby's own steps do not.
        vm.MappingScope = new ArchMappingScope(RoomFlowId: audio.RoomFlowId);
        vm.MappingSubsystemId = coreId;
        Assert.True(audio.IsMapping);
        Assert.All(vm.ArchitectureGraph.Vertices.OfType<ArchStepVertex>(), s => Assert.False(s.IsMapping));
        vm.MappingSubsystemId = null;
        vm.MappingScope = null;
        Assert.False(audio.IsMapping);
    }

    [Fact]
    public async Task A_step_mapped_from_an_area_into_a_placed_flow_goes_beside_the_step_that_calls_it()
    {
        // A placed row of four; the area's step joins that flow, called by its first step.
        const string answer = """
            {"steps":[
              {"id":"step:play","title":"Play audio","behaviorSummary":"p","kind":"Boundary","flow":"Main flow",
               "anchors":[{"relativeFilePath":"src/Core/Audio/Player.cs","symbolPath":"Player.Play"}]}],
             "edges":[{"sourceStepId":"step:run","targetStepId":"step:play"}],"portals":[]}
            """;
        const double column = ArchLevel1Layout.StepCardWidth + 110;
        var (vm, coreId, _) = await ExpandHarnessAsync(core => (
            new[] { "run", "a", "b", "c" }.Select((id, i) => new ArchStepNode($"step:{id}", core, id, id,
                Anchors: id == "run" ? new[] { new ArchAnchor("src/Core/Engine.cs", "Engine.Run", "method", string.Empty) } : null,
                SavedX: i * column, SavedY: 0)).ToArray(),
            new[] { new ArchStepEdge("e:1", "step:run", "step:a"), new ArchStepEdge("e:2", "step:a", "step:b"), new ArchStepEdge("e:3", "step:b", "step:c") }),
            answer);
        using var _vm = vm;
        vm.ZoomInSubsystem(coreId);
        var card = vm.ArchitectureGraph!.Vertices.OfType<ArchRoomLinkVertex>().Single(l => l.Kind == ArchRoomLinkKind.Area);

        await ((AsyncRelayCommand)card.CardAction!.Command).ExecuteAsync();

        var flow = vm.CurrentArchitecture!.Subsystems.Single(s => s.Id == coreId).Level1Graph!;
        var play = flow.Steps.Single(s => s.Id == "step:play");
        var run = flow.Steps.Single(s => s.Id == "step:run");
        Assert.Equal(run.FlowId, play.FlowId);
        // Beside its caller, not a column right of the row's last step; on no other card.
        Assert.InRange(play.SavedX!.Value, run.SavedX!.Value - column, run.SavedX.Value + column);
        Assert.All(flow.Steps.Where(s => s.Id != "step:play"), s => Assert.False(
            Math.Abs(s.SavedX!.Value - play.SavedX.Value) < ArchLevel1Layout.StepCardWidth &&
            Math.Abs(s.SavedY!.Value - play.SavedY!.Value) < ArchLevel1Layout.StepCardHeight, $"{s.Id} under the new step"));
        // So the edge to it is short: no jump.
        vm.ZoomInSubsystem(coreId);
        Assert.DoesNotContain(vm.ArchitectureGraph!.Vertices.OfType<ArchRoomLinkVertex>(), l => l.Kind == ArchRoomLinkKind.Jump);
    }

    [Fact]
    public async Task Mapping_a_project_as_rooms_from_level_0_opens_on_its_lobby()
    {
        const string answer = """
            {"mainFlow":"Run",
             "steps":[
              {"id":"step:side","title":"Side","behaviorSummary":"s","kind":"Step","anchors":[],"flow":"Side"},
              {"id":"step:run","title":"Run","behaviorSummary":"r","kind":"Step","anchors":[],"flow":"Run"}],
             "edges":[{"sourceStepId":"step:run","targetStepId":"step:side"}],"portals":[]}
            """;
        var map = RoomsMap();
        var (repo, coreId) = await SeedAsync(map, (record, core) => record);
        var extraction = new ArchLevel1ExtractionService((_, _, _, _, _) => Task.FromResult<(string, TokenUsageInfo?)>((answer, null)), new FakePromptCatalog());
        var harness = CreateHarness(enableArchDag: true, repo: repo, extraction: extraction, profile: TestProfile);
        using var vm = harness.ViewModel;
        await vm.RefreshWithSymbolMapAsync(map);

        vm.SelectNode(coreId);
        await ((AsyncRelayCommand)vm.Inspector.Actions.Single(a => a.Label.StartsWith("Map flow (", StringComparison.Ordinal)).Command).ExecuteAsync();

        Assert.Equal("Run", vm.Breadcrumb[^1].Label);
        Assert.Equal(new[] { "step:run" }, vm.ArchitectureGraph!.Vertices.OfType<ArchStepVertex>().Select(s => s.NodeId));
    }

    [Fact]
    public async Task Map_the_rest_leaves_plumbing_out()
    {
        var (vm, coreId, _) = await ExpandHarnessAsync(AreaAnswer);
        using var _vm = vm;
        vm.SelectNode(coreId);

        // RetryMachine and the two audio files; not Dto.cs, a record nothing in it does.
        Assert.Contains(vm.Inspector.Actions, a => a.Label.StartsWith(ArchLlmActions.MapRestLabel + " · 3 (~", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Remapping_a_room_replaces_only_its_steps()
    {
        var (vm, coreId, prompts) = await ExpandHarnessAsync(ExpandAnswer, RemapRoomAnswer);
        using var _vm = vm;
        vm.ZoomInSubsystem(coreId);
        vm.SelectNode("step:run");
        await ((AsyncRelayCommand)vm.Inspector.Actions.Single(a => a.Label.StartsWith(ArchLlmActions.ExpandRoomLabel, StringComparison.Ordinal)).Command).ExecuteAsync();

        vm.SelectNode(null);
        var remap = vm.Inspector.Actions.Single(a => a.Label.StartsWith(ArchLlmActions.RemapRoomLabel + " (~", StringComparison.Ordinal));
        await ((AsyncRelayCommand)remap.Command).ExecuteAsync();

        Assert.Contains(WonderBuild.Core.Prompts.PromptIds.AskArchitectureRoomRemap + " ", prompts[1]);
        var graph = vm.CurrentArchitecture!.Subsystems.Single(s => s.Id == coreId).Level1Graph!;
        // Retry kept its id (same anchor) with the new title; Back off is gone; the lobby step is untouched.
        Assert.Equal(new[] { "step:run", "step:retry" }, graph.Steps.Select(s => s.Id));
        Assert.Equal("Retry with jitter", graph.Steps[1].Title);
        Assert.Equal(10, graph.Steps[0].SavedX);
    }
}
