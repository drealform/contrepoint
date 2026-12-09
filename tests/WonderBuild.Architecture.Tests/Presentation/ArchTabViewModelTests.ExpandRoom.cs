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
public sealed partial class ArchTabRoomsTests : ArchTabTestBase
{
    private const string ExpandAnswer = """
        {"steps":[
          {"id":"step:sub:src/core:retry","title":"Retry the call","behaviorSummary":"r","kind":"Step","flow":"Retry loop",
           "anchors":[{"relativeFilePath":"src/Core/RetryMachine.cs","symbolPath":"RetryMachine.Retry"}]},
          {"id":"step:sub:src/core:backoff","title":"Back off","behaviorSummary":"b","kind":"Step","flow":"Retry loop",
           "anchors":[{"relativeFilePath":"src/Core/RetryMachine.cs","symbolPath":"RetryMachine.Backoff"}]},
          {"id":"step:sub:src/core:giveup","title":"Give up","behaviorSummary":"g","kind":"Step","flow":"Retry loop",
           "anchors":[{"relativeFilePath":"src/Core/RetryMachine.cs","symbolPath":"RetryMachine"}]}],
         "edges":[{"sourceStepId":"step:sub:src/core:retry","targetStepId":"step:sub:src/core:backoff"},{"sourceStepId":"step:sub:src/core:backoff","targetStepId":"step:sub:src/core:giveup"}],"portals":[]}
        """;

    private const string RemapRoomAnswer = """
        {"steps":[
          {"id":"step:sub:src/core:x","title":"Retry with jitter","behaviorSummary":"r","kind":"Step","flow":"Retry loop",
           "anchors":[{"relativeFilePath":"src/Core/RetryMachine.cs","symbolPath":"RetryMachine.Retry"}]}],
         "edges":[],"portals":[]}
        """;

    private const string AreaAnswer = """
        {"steps":[
          {"id":"step:sub:src/core:play","title":"Play audio","behaviorSummary":"p","kind":"Boundary","flow":"Audio",
           "anchors":[{"relativeFilePath":"src/Core/Audio/Player.cs","symbolPath":"Player.Play"}]},
          {"id":"step:sub:src/core:mix","title":"Mix tracks","behaviorSummary":"m","kind":"Step","flow":"Audio",
           "anchors":[{"relativeFilePath":"src/Core/Audio/Mixer.cs","symbolPath":"Mixer.Mix"}]},
          {"id":"step:sub:src/core:fade","title":"Fade out","behaviorSummary":"f","kind":"Step","flow":"Audio",
           "anchors":[{"relativeFilePath":"src/Core/Audio/Mixer.cs","symbolPath":"Mixer"}]}],
         "edges":[{"sourceStepId":"step:sub:src/core:play","targetStepId":"step:sub:src/core:mix"},{"sourceStepId":"step:sub:src/core:mix","targetStepId":"step:sub:src/core:fade"}],"portals":[]}
        """;

    [Fact]
    public async Task Expanding_a_step_opens_room_supports_navigation_lens_pins_and_remaps_only_room_steps()
    {
        var (vm, coreId, prompts) = await ExpandHarnessAsync(ExpandAnswer, RemapRoomAnswer);
        using var _vm = vm;
        vm.ZoomInSubsystem(coreId);
        vm.SelectNode("step:sub:src/core:run");

        // Pre-expand weight and inspector details.
        Assert.Equal("8 lines", vm.ArchitectureGraph!.Vertices.OfType<ArchStepVertex>().Single(s => s.NodeId == "step:sub:src/core:run").CardMetaText);
        Assert.Contains("Size: 1 anchor · 1 file · 8 lines", vm.Inspector.Details);
        Assert.Contains(vm.Inspector.Details, d => d.StartsWith("Behind it: 1 file no step covers, 400 lines", StringComparison.Ordinal));
        var expand = vm.Inspector.Actions.Single(a => a.Label.StartsWith(ArchLlmActions.ExpandRoomLabel + " · 2 (~", StringComparison.Ordinal));
        Assert.True(expand.IsPaid);

        await ((AsyncRelayCommand)expand.Command).ExecuteAsync();

        Assert.Contains(WonderBuild.Core.Prompts.PromptIds.AskArchitectureRoom + " ", prompts[0]);
        Assert.Contains("src/Core/RetryMachine.cs", prompts[0]);
        Assert.Equal(new[] { "Main flow", "Retry loop" }, vm.Breadcrumb.Skip(vm.Breadcrumb.Count - 2).Select(c => c.Label));
        Assert.Equal(new[] { "step:sub:src/core:backoff", "step:sub:src/core:giveup", "step:sub:src/core:retry" }, vm.ArchitectureGraph!.Vertices.OfType<ArchStepVertex>().Select(s => s.NodeId).Order(StringComparer.Ordinal));
        Assert.Contains(vm.FollowUpActions, a => a.Label.StartsWith(ArchLlmActions.RemapRoomLabel, StringComparison.Ordinal));
        Assert.Contains(vm.FollowUpActions, a => a.Label.StartsWith(ArchLlmActions.RemapFlowLabel, StringComparison.Ordinal));

        // Up from room selects its host step in the lobby; up again returns to Level 0; root crumb reopens lobby.
        string coreTitle = vm.CurrentArchitecture!.Subsystems.Single(s => s.Id == coreId).Title;
        vm.GoUpCommand.Execute(null);
        Assert.Equal(ArchViewLevel.Level1, vm.ViewLevel);
        Assert.Equal("Main flow", vm.Breadcrumb[^1].Label);
        Assert.Equal("step:sub:src/core:run", vm.SelectedNodeId);
        vm.GoUpCommand.Execute(null);
        Assert.Equal(ArchViewLevel.Level0, vm.ViewLevel);
        vm.Breadcrumb[0].Siblings!.Single(a => a.Label.TrimStart().StartsWith(coreTitle + " · 4 steps", StringComparison.Ordinal)).Command.Execute(null);
        Assert.Equal(ArchViewLevel.Level1, vm.ViewLevel);
        Assert.Equal("Main flow", vm.Breadcrumb[^1].Label);

        // Host step stands for the room (meta, tooltip, Open room, no second Expand, no duplicate room card).
        string retryFlow = vm.CurrentArchitecture!.Subsystems.Single(s => s.Id == coreId).Level1Graph!.SafeFlows.Single(f => f.Title == "Retry loop").Id;
        Assert.DoesNotContain(vm.ArchitectureGraph!.Vertices.OfType<ArchRoomLinkVertex>(), l => l.RoomFlowId == retryFlow);
        var run = vm.ArchitectureGraph.Vertices.OfType<ArchStepVertex>().Single(s => s.NodeId == "step:sub:src/core:run");
        Assert.Equal((retryFlow, "Retry loop"), (run.RoomFlowId, run.RoomTitle));
        Assert.Equal("400 lines", run.CardMetaText);
        var tip = run.CardTip;
        Assert.Equal(("Run", "Step · start", "Runs."), (tip.Title, tip.Kind, tip.Summary));
        Assert.Contains(new ArchToolTipFact("Size", "1 anchor · 1 file · 8 lines"), tip.SafeFacts);
        Assert.Contains(new ArchToolTipFact("Room", "Retry loop · 3 steps · 1 file · 400 lines"), tip.SafeFacts);
        Assert.Equal("Double-click or Go in to open the room.", tip.Hint);
        Assert.Equal("Open room", run.CardAction!.Label);
        vm.SelectNode("step:sub:src/core:run");
        Assert.DoesNotContain(vm.Inspector.Actions, a => a.Label.StartsWith(ArchLlmActions.ExpandRoomLabel, StringComparison.Ordinal));
        Assert.Equal("Open room", vm.Inspector.Actions[0].Label);

        // Task lens on an inner step lights the host step and counts it as a room.
        var arch = vm.CurrentArchitecture!;
        var lens = new ArchTaskLens(1, "Retry", new HashSet<string> { "step:sub:src/core:retry" });
        Assert.True(lens.Lights(run, arch));
        Assert.True(new ArchTaskLens(1, "t", new HashSet<string> { run.NodeId }).Lights(run, arch));
        Assert.False(new ArchTaskLens(1, "t", new HashSet<string> { "step:sub:src/core:elsewhere" }).Lights(run, arch));
        Assert.Equal("Task 1 · Retry: 1 room lit here", lens.BannerText(vm.ArchitectureGraph, arch, ArchViewLevel.Level1, coreId));

        // Pinning the room causes inner steps to offer Unpin room (not Pin as scope); breadcrumbs list rooms properly.
        vm.TogglePinRoom(coreId, retryFlow);
        vm.OpenNode("step:sub:src/core:run");
        Assert.Equal(new[] { "Main flow", "Retry loop" }, vm.Breadcrumb.Skip(vm.Breadcrumb.Count - 2).Select(c => c.Label));
        Assert.Contains(vm.Breadcrumb[^2].Siblings!, a => a.Label.Contains("Retry loop", StringComparison.Ordinal));
        Assert.Equal("Go to any room of this project", vm.Breadcrumb[^2].MenuButtonToolTip);
        Assert.Null(vm.Breadcrumb[^1].Siblings);
        Assert.DoesNotContain(vm.Breadcrumb[0].Siblings ?? Array.Empty<ArchActionItem>(), a => a.Label.TrimStart().StartsWith(coreTitle + " ·", StringComparison.Ordinal));
        vm.SelectNode("step:sub:src/core:retry");
        Assert.Contains(vm.Inspector.Actions, a => a.Label == "Unpin room");
        Assert.DoesNotContain(vm.Inspector.Actions, a => a.Label == "Pin as scope");

        // Remap this room replaces only the room's steps and preserves the lobby host step.
        vm.SelectNode(null);
        var remap = vm.Inspector.Actions.Single(a => a.Label.StartsWith(ArchLlmActions.RemapRoomLabel + " (~", StringComparison.Ordinal));
        await ((AsyncRelayCommand)remap.Command).ExecuteAsync();

        Assert.Contains(WonderBuild.Core.Prompts.PromptIds.AskArchitectureRoomRemap + " ", prompts[1]);
        var remapped = vm.CurrentArchitecture!.Subsystems.Single(s => s.Id == coreId).Level1Graph!;
        Assert.Equal(new[] { "step:sub:src/core:run", "step:sub:src/core:retry" }, remapped.Steps.Select(s => s.Id));
        Assert.Equal("Retry with jitter", remapped.Steps[1].Title);
        Assert.Equal(10, remapped.Steps[0].SavedX);
    }

    [Fact]
    public async Task Expanding_a_step_with_a_neighbour_maps_both_as_one_room_and_the_neighbour_goes_into_it()
    {
        // Run → Play → Mix; Run is expanded with Play.
        var (vm, coreId, prompts) = await ExpandHarnessAsync(core => (
            new[]
            {
                new ArchStepNode("step:sub:src/core:run", core, "Run", "Runs.", Anchors: new[] { new ArchAnchor("src/Core/Engine.cs", "Engine.Run", "method", string.Empty) }, SavedX: 0, SavedY: 0),
                new ArchStepNode("step:sub:src/core:play", core, "Play", "Plays.", Anchors: new[] { new ArchAnchor("src/Core/Audio/Player.cs", "Player.Play", "method", string.Empty) }, SavedX: 400, SavedY: 0),
                new ArchStepNode("step:sub:src/core:mix", core, "Mix", "Mixes.", Anchors: new[] { new ArchAnchor("src/Core/Audio/Mixer.cs", "Mixer.Mix", "method", string.Empty) }, SavedX: 800, SavedY: 0)
            },
            new[] { new ArchStepEdge("e:run-play", "step:sub:src/core:run", "step:sub:src/core:play", "starts"), new ArchStepEdge("e:play-mix", "step:sub:src/core:play", "step:sub:src/core:mix", "mixes") }),
            ExpandAnswer);
        using var _vm = vm;
        vm.ZoomInSubsystem(coreId);
        vm.SelectNode("step:sub:src/core:run");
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
        Assert.DoesNotContain(graph.Steps, s => s.Id == "step:sub:src/core:play");
        var run = graph.Steps.Single(s => s.Id == "step:sub:src/core:run");
        Assert.Contains(run.SafeAnchors, a => a.SymbolPath == "Player.Play");
        Assert.Contains(graph.Edges, e => e.SourceStepId == "step:sub:src/core:run" && e.TargetStepId == "step:sub:src/core:mix" && e.ConditionLabel == "mixes");
        Assert.DoesNotContain(graph.Edges, e => e.SourceStepId == "step:sub:src/core:play" || e.TargetStepId == "step:sub:src/core:play");
        Assert.True(vm.ArchitectureGraph!.Vertices.OfType<ArchStepVertex>().Single(s => s.NodeId == "step:sub:src/core:run").HasRoom);
    }

    [Fact]
    public async Task Remove_room_and_remove_flow_map_confirm_in_dialog_and_clear_state()
    {
        _confirmation = new StubConfirmation();
        var (vm, coreId, _) = await ExpandHarnessAsync(ExpandAnswer);
        using var _vm = vm;
        vm.ZoomInSubsystem(coreId);
        vm.SelectNode("step:sub:src/core:run");
        await ((AsyncRelayCommand)vm.Inspector.Actions.Single(a => a.Label.StartsWith(ArchLlmActions.ExpandRoomLabel, StringComparison.Ordinal)).Command).ExecuteAsync();
        Assert.Equal("Retry loop", vm.Breadcrumb[^1].Label);
        vm.SelectNode(null);

        // Both destructive actions are offered; Remove flow map is last in room overview and in project inspector.
        var removeRoom = vm.Inspector.Actions.Single(a => a.Label == "Remove this room");
        var removeFlow = vm.Inspector.Actions[^1];
        Assert.True(removeRoom.IsDestructive);
        Assert.Equal(ArchRoomActions.RemoveFlowMapLabel, removeFlow.Label);
        Assert.True(removeFlow.IsDestructive);
        Assert.Equal(ArchRoomActions.RemoveFlowMapLabel, vm.GetNodeActions(coreId).Where(a => a.Label != "Read").Last().Label);

        // Cancel Remove flow map: map stays intact.
        _confirmation.Answers.Enqueue(1);
        await ((AsyncRelayCommand)removeFlow.Command).ExecuteAsync();
        var askedFlow = Assert.Single(_confirmation.Asked);
        Assert.Equal(new[] { ArchRoomActions.RemoveFlowMapLabel, "Cancel" }, askedFlow.Choices);
        Assert.Contains("Delete the flow map of", askedFlow.Message);
        Assert.NotNull(vm.CurrentArchitecture!.Subsystems.Single(s => s.Id == coreId).Level1Graph);

        // Cancel Remove this room: room stays intact.
        _confirmation.Answers.Enqueue(1);
        await ((AsyncRelayCommand)removeRoom.Command).ExecuteAsync();
        var askedRoom = _confirmation.Asked[^1];
        Assert.Equal(new[] { ArchRoomActions.RemoveRoomLabel, "Cancel" }, askedRoom.Choices);
        Assert.Contains("Its 3 steps are deleted", askedRoom.Message);
        Assert.Contains(vm.CurrentArchitecture!.Subsystems.Single(s => s.Id == coreId).Level1Graph!.Steps, s => s.Id == "step:sub:src/core:retry");

        // Confirm Remove this room: room removed, staleness re-evaluated, back on plain host step.
        _confirmation.Answers.Enqueue(0);
        await ((AsyncRelayCommand)removeRoom.Command).ExecuteAsync();
        var graph = vm.CurrentArchitecture!.Subsystems.Single(s => s.Id == coreId).Level1Graph!;
        Assert.DoesNotContain(graph.Steps, s => s.Id is "step:sub:src/core:retry" or "step:sub:src/core:backoff");
        await vm.PendingReevaluation.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.True(vm.LastReport.SubsystemResults.TryGetValue(coreId, out var result));
        Assert.DoesNotContain(result!.StepResults.Keys, id => id is "step:sub:src/core:retry" or "step:sub:src/core:backoff");
        Assert.Empty(graph.SafeFlows);
        Assert.Equal(ArchViewLevel.Level1, vm.ViewLevel);
        var run = vm.ArchitectureGraph!.Vertices.OfType<ArchStepVertex>().Single(s => s.NodeId == "step:sub:src/core:run");
        Assert.False(run.HasRoom);
        Assert.NotEqual("Open room", run.CardAction?.Label);

        // Confirm Remove flow map: project unmapped, staleness cleared, Map flow offered again.
        vm.SelectNode(null);
        var removeFlowAgain = vm.Inspector.Actions[^1];
        Assert.Equal(ArchRoomActions.RemoveFlowMapLabel, removeFlowAgain.Label);
        _confirmation.Answers.Enqueue(0);
        await ((AsyncRelayCommand)removeFlowAgain.Command).ExecuteAsync();
        Assert.Null(vm.CurrentArchitecture!.Subsystems.Single(s => s.Id == coreId).Level1Graph);
        await vm.PendingReevaluation.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.False(vm.LastReport.SubsystemResults.TryGetValue(coreId, out var left) && left.StepResults.Count > 0);
        Assert.Equal(ArchViewLevel.Level1, vm.ViewLevel);
        Assert.StartsWith(ArchLlmActions.MapFlowLabel + " (~", vm.PrimaryAction?.Label);
        Assert.DoesNotContain(vm.Inspector.Actions, a => a.Label == ArchRoomActions.RemoveFlowMapLabel);
    }

    [Fact]
    public async Task With_the_scope_filter_a_hand_over_is_only_a_door_and_a_lobby_shows_the_rooms_in_scope()
    {
        var map = RoomsMap();
        var (repo, coreId) = await SeedAsync(map, (record, core) => WithLevel1(record, core, new ArchLevel1Graph(
            core,
            new[]
            {
                new ArchStepNode("step:sub:src/core:run", core, "Run", "Runs.", Anchors: new[] { new ArchAnchor("src/Core/Engine.cs", "Engine.Run", "method", string.Empty) }, SavedX: 10, SavedY: 20, FlowId: "flow:main"),
                new ArchStepNode("step:sub:src/core:retry", core, "Retry", "Retries.", Anchors: new[] { new ArchAnchor("src/Core/RetryMachine.cs", "RetryMachine.Retry", "method", string.Empty) }, SavedX: 10, SavedY: 20, FlowId: "flow:retry")
            },
            new[] { new ArchStepEdge(ArchStepEdge.IdFor("step:sub:src/core:run", "step:sub:src/core:retry", false), "step:sub:src/core:run", "step:sub:src/core:retry") },
            Portals: new[] { new ArchExternalPortal("portal:out", core, null, "Out") },
            MappedFiles: map.Outlines.Select(o => o.FilePath).ToList(),
            LayoutVersion: ArchLevel1Layout.Version,
            Flows: new[] { new ArchLevel1Flow("flow:main", "Main", IsMain: true), new ArchLevel1Flow("flow:retry", "Retry") })));
        var harness = CreateHarness(enableArchDag: true, repo: repo, profile: TestProfile);
        using var vm = harness.ViewModel;
        await vm.RefreshWithSymbolMapAsync(map);
        vm.TogglePinScope("step:sub:src/core:run");
        vm.SetFilterScope();
        vm.ZoomInSubsystem(coreId);

        // Retry is out of scope and in another room: its door shows the hand-over, no "Outside Scope" portal beside it.
        var graph = vm.ArchitectureGraph!;
        Assert.Single(graph.Vertices.OfType<ArchRoomLinkVertex>(), l => l.Kind == ArchRoomLinkKind.Door);
        Assert.DoesNotContain(graph.Vertices.OfType<ArchPortalVertex>(), p => p.TargetStepId == "step:sub:src/core:retry");
        var ids = graph.Edges.OfType<WonderBuild.Presentation.Staging.ViewModels.Graph.StagingEdge>().Select(e => e.ArchEdgeId).Where(id => !string.IsNullOrEmpty(id)).ToList();
        Assert.Equal(ids.Count, ids.Distinct().Count());

        // Nothing of the lobby in scope, only a step of another room: no lingering portal, and instead of a blank
        // canvas a card for that room, which opens it.
        vm.TogglePinScope("step:sub:src/core:run");
        vm.TogglePinScope("step:sub:src/core:retry");
        Assert.Empty(vm.ArchitectureGraph!.Vertices.OfType<ArchPortalVertex>());
        var roomCard = Assert.Single(vm.ArchitectureGraph!.Vertices.OfType<ArchRoomLinkVertex>());
        Assert.Equal("Retry", roomCard.RoomTitle);
        Assert.Null(vm.EmptyStateTitle);
        roomCard.OpenCommand!.Execute(null);
        Assert.Equal("Retry", vm.Breadcrumb[^1].Label);

    }

    [Fact]
    public async Task Hops_to_another_project_or_room_have_a_kind_of_their_own_never_a_plan_need()
    {
        // The plan graph restyles its needs freely (they turned solid once and took the map's hops with them).
        var map = RoomsMap();
        var (repo, coreId) = await SeedAsync(map, (record, core) => WithLevel1(record, core, new ArchLevel1Graph(
            core,
            new[]
            {
                new ArchStepNode("step:sub:src/core:run", core, "Run", "Runs.", Anchors: new[] { new ArchAnchor("src/Core/Engine.cs", "Engine.Run", "method", string.Empty) }, SavedX: 10, SavedY: 20, FlowId: "flow:main"),
                new ArchStepNode("step:sub:src/core:retry", core, "Retry", "Retries.", Anchors: new[] { new ArchAnchor("src/Core/RetryMachine.cs", "RetryMachine.Retry", "method", string.Empty) }, SavedX: 10, SavedY: 20, FlowId: "flow:retry")
            },
            new[] { new ArchStepEdge(ArchStepEdge.IdFor("step:sub:src/core:run", "step:sub:src/core:retry", false), "step:sub:src/core:run", "step:sub:src/core:retry") },
            Portals: new[] { new ArchExternalPortal("portal:out", core, "step:sub:src/core:run", "Out") },
            MappedFiles: map.Outlines.Select(o => o.FilePath).ToList(),
            LayoutVersion: ArchLevel1Layout.Version,
            Flows: new[] { new ArchLevel1Flow("flow:main", "Main", IsMain: true), new ArchLevel1Flow("flow:retry", "Retry") })));
        var harness = CreateHarness(enableArchDag: true, repo: repo, profile: TestProfile);
        using var vm = harness.ViewModel;
        await vm.RefreshWithSymbolMapAsync(map);
        vm.ZoomInSubsystem(coreId);

        var edges = vm.ArchitectureGraph!.Edges.OfType<WonderBuild.Presentation.Staging.ViewModels.Graph.StagingEdge>().ToList();
        Assert.DoesNotContain(edges, e => e.Kind == WonderBuild.Presentation.Staging.ViewModels.Graph.StagingEdgeKind.PlanNeed);
        var hop = Assert.Single(edges, e => e.Target is ArchPortalVertex { NodeId: "portal:out" });
        Assert.Equal(WonderBuild.Presentation.Staging.ViewModels.Graph.StagingEdgeKind.ArchHop, hop.Kind);
    }

    [Fact]
    public async Task A_paid_answer_that_arrives_after_another_workspace_opened_is_not_saved_there()
    {
        var map = RoomsMap();
        var (repo, coreId) = await SeedAsync(map, (record, core) => WithLevel1(record, core, new ArchLevel1Graph(
            core,
            new[] { new ArchStepNode("step:sub:src/core:run", core, "Run", "Runs.", Anchors: new[] { new ArchAnchor("src/Core/Engine.cs", "Engine.Run", "method", string.Empty) }, SavedX: 10, SavedY: 20) },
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
        vm.SelectNode("step:sub:src/core:run");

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
            new[] { new ArchStepNode("step:sub:src/core:run", core, "Run", "Runs.", Anchors: new[] { new ArchAnchor("src/Core/Engine.cs", "Engine.Run", "method", string.Empty) }, SavedX: 10, SavedY: 20) },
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
        vm.SelectNode("step:sub:src/core:run");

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
              {"id":"step:sub:src/core:retry","title":"Retry the call","behaviorSummary":"r","kind":"Step","flow":"Retry loop",
               "anchors":[{"relativeFilePath":"src/Core/RetryMachine.cs","symbolPath":"RetryMachine.Retry"}]},
              {"id":"step:sub:src/core:backoff","title":"Back off","behaviorSummary":"b","kind":"Step","flow":"Retry loop",
               "anchors":[{"relativeFilePath":"src/Core/RetryMachine.cs","symbolPath":"RetryMachine.Backoff"}]}],
             "edges":[{"sourceStepId":"step:sub:src/core:retry","targetStepId":"step:sub:src/core:backoff"}],"portals":[]}
            """;
        var (vm, coreId, _) = await ExpandHarnessAsync(small);
        using var _vm = vm;
        vm.ZoomInSubsystem(coreId);
        var before = vm.CurrentArchitecture!.Subsystems.Single(s => s.Id == coreId).Level1Graph!;
        vm.SelectNode("step:sub:src/core:run");

        await ((AsyncRelayCommand)vm.Inspector.Actions.Single(a => a.Label.StartsWith(ArchLlmActions.ExpandRoomLabel, StringComparison.Ordinal)).Command).ExecuteAsync();

        Assert.Same(before, vm.CurrentArchitecture!.Subsystems.Single(s => s.Id == coreId).Level1Graph);
        Assert.Equal("The model found only 2 inner steps in \"Run\", too few for a room (at least 3); the map is unchanged.", vm.StatusMessage);
    }

    [Fact]
    public async Task A_transition_with_both_paths_cannot_be_toggled_onto_the_other()
    {
        var map = RoomsMap();
        var (repo, coreId) = await SeedAsync(map, (record, core) => WithLevel1(record, core, new ArchLevel1Graph(
            core,
            new[]
            {
                new ArchStepNode("step:sub:src/core:a", core, "A", "a", Anchors: new[] { new ArchAnchor("src/Core/Engine.cs", "Engine.Run", "method", string.Empty) }, SavedX: 10, SavedY: 20),
                new ArchStepNode("step:sub:src/core:b", core, "B", "b", Anchors: new[] { new ArchAnchor("src/Core/RetryMachine.cs", "RetryMachine.Retry", "method", string.Empty) }, SavedX: 10, SavedY: 200)
            },
            new[]
            {
                new ArchStepEdge(ArchStepEdge.IdFor("step:sub:src/core:a", "step:sub:src/core:b", false), "step:sub:src/core:a", "step:sub:src/core:b"),
                new ArchStepEdge(ArchStepEdge.IdFor("step:sub:src/core:a", "step:sub:src/core:b", true), "step:sub:src/core:a", "step:sub:src/core:b", IsErrorBranch: true)
            },
            LayoutVersion: ArchLevel1Layout.Version)));
        var harness = CreateHarness(enableArchDag: true, repo: repo);
        using var vm = harness.ViewModel;
        await vm.RefreshWithSymbolMapAsync(map);
        vm.ZoomInSubsystem(coreId);

        ((IArchNodeActions)vm).ToggleFlowEdgeErrorBranch(ArchEdgeIds.Flow(ArchStepEdge.IdFor("step:sub:src/core:a", "step:sub:src/core:b", false)));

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

        // The project's inspector: the area is listed, the record is plumbing (counted, not listed), and Map the rest leaves plumbing out.
        vm.SelectNode(coreId);
        Assert.Contains(vm.Inspector.Actions, a => a.Label.StartsWith(ArchLlmActions.MapRestLabel + " · 3 (~", StringComparison.Ordinal));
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
              {"id":"step:sub:src/core:play","title":"Play audio","behaviorSummary":"p","kind":"Boundary","flow":"Main flow",
               "anchors":[{"relativeFilePath":"src/Core/Audio/Player.cs","symbolPath":"Player.Play"}]}],
             "edges":[{"sourceStepId":"step:sub:src/core:run","targetStepId":"step:sub:src/core:play"}],"portals":[]}
            """;
        const double column = ArchLevel1Layout.StepCardWidth + 110;
        var (vm, coreId, _) = await ExpandHarnessAsync(core => (
            new[] { "run", "a", "b", "c" }.Select((id, i) => new ArchStepNode($"step:sub:src/core:{id}", core, id, id,
                Anchors: id == "run" ? new[] { new ArchAnchor("src/Core/Engine.cs", "Engine.Run", "method", string.Empty) } : null,
                SavedX: i * column, SavedY: 0)).ToArray(),
            new[] { new ArchStepEdge("e:1", "step:sub:src/core:run", "step:sub:src/core:a"), new ArchStepEdge("e:2", "step:sub:src/core:a", "step:sub:src/core:b"), new ArchStepEdge("e:3", "step:sub:src/core:b", "step:sub:src/core:c") }),
            answer);
        using var _vm = vm;
        vm.ZoomInSubsystem(coreId);
        var card = vm.ArchitectureGraph!.Vertices.OfType<ArchRoomLinkVertex>().Single(l => l.Kind == ArchRoomLinkKind.Area);

        await ((AsyncRelayCommand)card.CardAction!.Command).ExecuteAsync();

        var flow = vm.CurrentArchitecture!.Subsystems.Single(s => s.Id == coreId).Level1Graph!;
        var play = flow.Steps.Single(s => s.Id == "step:sub:src/core:play");
        var run = flow.Steps.Single(s => s.Id == "step:sub:src/core:run");
        Assert.Equal(run.FlowId, play.FlowId);
        // Beside its caller, not a column right of the row's last step; on no other card.
        Assert.InRange(play.SavedX!.Value, run.SavedX!.Value - column, run.SavedX.Value + column);
        Assert.All(flow.Steps.Where(s => s.Id != "step:sub:src/core:play"), s => Assert.False(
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
              {"id":"step:sub:src/core:side","title":"Side","behaviorSummary":"s","kind":"Step","anchors":[],"flow":"Side"},
              {"id":"step:sub:src/core:run","title":"Run","behaviorSummary":"r","kind":"Step","anchors":[],"flow":"Run"}],
             "edges":[{"sourceStepId":"step:sub:src/core:run","targetStepId":"step:sub:src/core:side"}],"portals":[]}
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
        Assert.Equal(new[] { "step:sub:src/core:run" }, vm.ArchitectureGraph!.Vertices.OfType<ArchStepVertex>().Select(s => s.NodeId));
    }
}
