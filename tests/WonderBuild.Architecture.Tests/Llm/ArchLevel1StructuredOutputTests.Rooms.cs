using WonderBuild.Architecture;
using WonderBuild.Architecture.Llm;
using WonderBuild.Architecture.Level0;
using WonderBuild.Architecture.Level1;
using WonderBuild.Core.Ipc;
using WonderBuild.Core.Prompts;
using WonderBuild.Presentation.Architecture;
using WonderBuild.Tests.Shared;

namespace WonderBuild.Architecture.Tests.Llm;

/// <summary>Rooms from the first Map: the main flow, room hints, portals' steps, the focus text, and an Update that keeps them.</summary>
public sealed partial class ArchLevel1StructuredOutputTests
{
    private const string RoomsAnswer = """
        {"mainFlow":"Run pipeline",
         "steps":[
          {"id":"step:a","title":"Start","behaviorSummary":"s","kind":"Step","anchors":[],"flow":"Plan drafting"},
          {"id":"step:b","title":"Run","behaviorSummary":"r","kind":"Step","anchors":[],"flow":"Run pipeline","roomHint":"retry state machine"},
          {"id":"step:c","title":"Check","behaviorSummary":"c","kind":"Step","anchors":[],"flow":"Run pipeline","roomHint":"drift checks"},
          {"id":"step:d","title":"Draft","behaviorSummary":"d","kind":"Step","anchors":[],"flow":"Plan drafting","roomHint":"outline"},
          {"id":"step:e","title":"Write","behaviorSummary":"w","kind":"Step","anchors":[],"flow":"Plan drafting","roomHint":"one too many"}],
         "edges":[{"sourceStepId":"step:b","targetStepId":"step:d"}],
         "portals":[
          {"targetSubsystemId":"sub:ui","label":"UI ▸ Show","isIncoming":false,"fromStepId":"step:c"},
          {"targetSubsystemId":"sub:ui","label":"UI ▸ Made up","isIncoming":false,"fromStepId":"step:zz"}]}
        """;

    [Fact]
    public async Task The_first_map_names_the_lobby_keeps_three_room_hints_and_the_step_a_portal_leaves_from()
    {
        var (big, map, membership, _) = LargeSubsystem();
        var calls = new List<Call>();

        var graph = (await ServiceReplying(calls, RoomsAnswer).ExtractAsync(big, map, membership, JsonProfile, null)).Graph;

        // Listed second, but the answer names it main: it is the lobby.
        var run = graph.SafeFlows.Single(f => f.Title == "Run pipeline");
        Assert.True(run.IsMain);
        Assert.False(graph.SafeFlows.Single(f => f.Title == "Plan drafting").IsMain);
        Assert.Equal(run.Id, ArchRoomTree.From(graph)!.Main.FlowId);
        // The first three hints in step order; a fourth is dropped.
        Assert.Equal(new string?[] { null, "retry state machine", "drift checks", "outline", null }, graph.Steps.Select(s => s.RoomHint));
        Assert.Equal(new string?[] { "step:sub:big:c", null }, graph.Portals!.Select(p => p.FromStepId));
        // The flows note asks for a main flow and rooms.
        Assert.Contains("one main flow", calls[0].Messages[1].Content);
    }

    [Fact]
    public async Task The_projects_focus_text_goes_into_the_map_and_an_empty_one_adds_nothing()
    {
        var (small, map, membership) = SmallSubsystem();
        string focusIntro = TestPrompts.Catalog.Format(PromptIds.AskArchitectureFocus, ("focus", "\u0001")).Split('\u0001')[0];

        var calls = new List<Call>();
        await ServiceReplying(calls, ValidFlow).ExtractAsync(small with { MapFocus = "Make the IPC bridge its own room" }, map, membership, JsonProfile, null, fileTextProvider: _ => "x");
        Assert.Contains(focusIntro + "Make the IPC bridge its own room", calls[0].Messages[1].Content);

        var plain = new List<Call>();
        await ServiceReplying(plain, ValidFlow).ExtractAsync(small, map, membership, JsonProfile, null, fileTextProvider: _ => "x");
        Assert.DoesNotContain(focusIntro, plain[0].Messages[1].Content);
    }

    [Fact]
    public void An_update_keeps_the_lobby_the_door_steps_the_focus_texts_and_the_room_hints()
    {
        var existing = new ArchLevel1Graph("sub:core",
            new[]
            {
                new ArchStepNode("step:a", "sub:core", "A", "a", FlowId: "flow:run", RoomHint: "dense"),
                new ArchStepNode("step:b", "sub:core", "B", "b", FlowId: "flow:plan")
            },
            Array.Empty<ArchStepEdge>(),
            Flows: new[]
            {
                new ArchLevel1Flow("flow:run", "Run", IsMain: true, MapFocus: "run focus"),
                new ArchLevel1Flow("flow:plan", "Plan", ParentStepId: "step:a", MapFocus: "plan focus")
            });
        // The model returns both flows plainly (no main named, no focus), and no hint on A.
        var incoming = new ArchLevel1Graph("sub:core",
            new[]
            {
                new ArchStepNode("step:a", "sub:core", "A2", "a", FlowId: "flow:run"),
                new ArchStepNode("step:b", "sub:core", "B2", "b", FlowId: "flow:plan")
            },
            Array.Empty<ArchStepEdge>(),
            Flows: new[] { new ArchLevel1Flow("flow:run", "Run"), new ArchLevel1Flow("flow:plan", "Plan") });

        var merged = ArchPatchReconciler.MergeLevel1(existing, incoming);

        Assert.Equal(new[] { true, false }, merged.SafeFlows.Select(f => f.IsMain));
        Assert.Equal(new[] { "run focus", "plan focus" }, merged.SafeFlows.Select(f => f.MapFocus));
        Assert.Equal("step:a", merged.SafeFlows[1].ParentStepId);
        Assert.Equal("dense", merged.Steps[0].RoomHint);
    }

    [Fact]
    public void A_focus_text_is_set_per_project_or_room_and_a_blank_one_clears_it()
    {
        var record = new WorkspaceArchitectureRecord("ws", null, new[]
            {
                new ArchSubsystemNode("sub:core", "Core", "", Array.Empty<string>(), "src/Core",
                    Level1Graph: new ArchLevel1Graph("sub:core", Array.Empty<ArchStepNode>(), Array.Empty<ArchStepEdge>(),
                        Flows: new[] { new ArchLevel1Flow("flow:run", "Run") }))
            },
            Array.Empty<ArchSubsystemEdge>());
        string project = ArchMapFocus.IdFor("sub:core"), room = ArchMapFocus.IdFor("sub:core", "flow:run");

        record = ArchMapFocus.Set(record, project, "  leave out styling ");
        record = ArchMapFocus.Set(record, room, "show retries");

        Assert.Equal("leave out styling", ArchMapFocus.Get(record, project));
        Assert.Equal("show retries", ArchMapFocus.Get(record, room));
        Assert.Equal("Core ▸ Run", ArchMapFocus.TitleOf(record, room));
        Assert.Same(record, ArchMapFocus.Set(record, project, "leave out styling"));
        Assert.Null(ArchMapFocus.Get(ArchMapFocus.Set(record, project, "   "), project));
        Assert.False(ArchMapFocus.TryParse("sub:core", out _, out _));
    }
}
