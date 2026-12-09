using WonderBuild.Architecture;
using WonderBuild.Core.Ipc;
using WonderBuild.Presentation.Architecture;
using WonderBuild.Presentation.Architecture.Graph;
using WonderBuild.Presentation.Staging.ViewModels.Graph;

namespace WonderBuild.Architecture.Tests.Presentation;

/// <summary>The tab announces each change of view (in, out, sideways, the same) and builds the shells' editors.</summary>
public sealed partial class ArchTabViewModelTests
{
    private async Task<(ArchTabViewModel Vm, string CoreId)> RoomStepHarnessAsync()
    {
        const string inner = "flow:inner", main = "flow:main";
        var map = new WorkspaceSymbolMapPayload(new[]
        {
            new FileSymbolOutline("src/Core/Engine.cs", new[] { new OutlineSymbol("Engine", "class", 1, 30) })
        });
        var (repo, coreId) = await SeedAsync(map, (record, core) => WithLevel1(record, core, new ArchLevel1Graph(core,
            new[]
            {
                new ArchStepNode("step:sub:src/core:run", core, "Run", "Runs.", FlowId: main, SavedX: 0, SavedY: 0),
                new ArchStepNode("step:sub:src/core:mix", core, "Mix", "s", FlowId: main, SavedX: 400, SavedY: 0),
                new ArchStepNode("step:sub:src/core:x", core, "Inner x", "s", FlowId: inner, SavedX: 0, SavedY: 0),
                new ArchStepNode("step:sub:src/core:y", core, "Inner y", "s", FlowId: inner, SavedX: 400, SavedY: 0)
            },
            new[] { new ArchStepEdge("e:run-mix", "step:sub:src/core:run", "step:sub:src/core:mix"), new ArchStepEdge("e:x-y", "step:sub:src/core:x", "step:sub:src/core:y") },
            LayoutVersion: ArchLevel1Layout.Version,
            Flows: new[] { new ArchLevel1Flow(main, "Main flow", IsMain: true), new ArchLevel1Flow(inner, "Inner loop", ParentStepId: "step:sub:src/core:run") })));
        var harness = CreateHarness(enableArchDag: true, repo: repo);
        await harness.ViewModel.RefreshWithSymbolMapAsync(map);
        return (harness.ViewModel, coreId);
    }

    [Fact]
    public async Task Each_redraw_announces_how_the_view_changed_with_the_card_entered_or_left()
    {
        var (vm, coreId) = await RoomStepHarnessAsync();
        using var _vm = vm;

        // Into the project from the workspace map: in, at the project's card.
        vm.ZoomInSubsystem(coreId);
        var into = vm.ViewTransition!;
        Assert.Equal((ArchViewMove.In, coreId), (into.Move, into.EnteredNodeId));
        Assert.Equal(vm.ViewIdentity, into.To);

        // A redraw of the same view stays (the camera is kept).
        vm.ResetLayout();
        Assert.Equal(ArchViewMove.Stay, vm.ViewTransition!.Move);

        // Into the room through the step it was expanded from: in, at that step.
        vm.OpenNode("step:sub:src/core:run");
        Assert.Equal((ArchViewMove.In, "step:sub:src/core:run"), (vm.ViewTransition!.Move, vm.ViewTransition.EnteredNodeId));
        Assert.Equal("flow:inner", vm.ViewIdentity.FlowId);

        // Back out to the lobby: out, from that step.
        vm.Breadcrumb[^2].NavigateCommand!.Execute(null);
        Assert.Equal((ArchViewMove.Out, "step:sub:src/core:run"), (vm.ViewTransition!.Move, vm.ViewTransition.LeftNodeId));
    }

    [Fact]
    public async Task A_steps_files_open_from_a_room_zoom_in_and_back_to_the_room_zoom_out()
    {
        var (vm, coreId) = await RoomStepHarnessAsync();
        using var _vm = vm;
        vm.ZoomInSubsystem(coreId);

        // From the lobby: the Files view's breadcrumb (project › step) is as long as the lobby's, yet it is a level in.
        ((IArchNodeActions)vm).OpenStepFiles("step:sub:src/core:mix");
        Assert.Equal(ArchViewMove.In, vm.ViewTransition!.Move);
        vm.ShowFlowCommand.Execute(null);
        Assert.Equal(ArchViewMove.Out, vm.ViewTransition!.Move);

        // From a room: its breadcrumb is longer than the Files view's, which is still a level in, and back is out.
        vm.OpenNode("step:sub:src/core:run");
        Assert.Equal("flow:inner", vm.ViewIdentity.FlowId);
        ((IArchNodeActions)vm).OpenStepFiles("step:sub:src/core:x");
        Assert.Equal(ArchViewMove.In, vm.ViewTransition!.Move);
        vm.ShowFlowCommand.Execute(null);
        Assert.Equal((ArchViewMove.Out, "flow:inner"), (vm.ViewTransition!.Move, vm.ViewIdentity.FlowId));
    }

    [Fact]
    public void A_transition_is_sideways_at_the_same_depth_and_another_workspace_is_never_a_zoom()
    {
        var a = new ArchViewIdentity("ws", ArchViewLevel.Level1, "sub:a", null, null, null);
        var b = a with { SubsystemId = "sub:b" };
        Assert.Equal(ArchViewMove.First, ArchViewTransitions.Between(null, 0, null, a, 1, null).Move);
        Assert.Equal(ArchViewMove.Sideways, ArchViewTransitions.Between(a, 1, null, b, 1, null).Move);
        Assert.Equal(ArchViewMove.OtherWorkspace, ArchViewTransitions.Between(a, 1, null, b with { WorkspaceKey = "other" }, 2, null).Move);
        // No workspace on either side is the same (no) workspace: a zoom like any other.
        Assert.Equal(ArchViewMove.In, ArchViewTransitions.Between(a with { WorkspaceKey = null }, 1, null, b with { WorkspaceKey = null }, 2, null).Move);
        // The Files view of a step: a view of its own (the camera fits it again).
        Assert.NotEqual(a, a with { FocusStepId = "step:sub:src/core:x" });
    }

    [Fact]
    public async Task A_steps_editor_shows_its_title_read_only_and_saves_its_note()
    {
        var (vm, coreId) = await RoomStepHarnessAsync();
        using var _vm = vm;
        vm.ZoomInSubsystem(coreId);

        var edit = vm.EditRequestFor("step:sub:src/core:run")!;
        Assert.Equal(("Edit step note", "Run", true, "step:sub:src/core:run"), (edit.Heading, edit.Title.Text, edit.Title.ReadOnly, edit.InlineNodeId));
        Assert.False(edit.LongNote);

        edit.Commit(null, "  Stays idempotent.  ");

        Assert.Equal("Stays idempotent.", vm.CurrentArchitecture!.Subsystems.Single(s => s.Id == coreId).Level1Graph!.Steps.Single(s => s.Id == "step:sub:src/core:run").InvariantNote);
        // A focus text is a few lines, its project named read only.
        var focus = vm.EditRequestFor(ArchMapFocus.IdFor(coreId, null))!;
        Assert.True(focus.LongNote);
        Assert.True(focus.Title.ReadOnly);
        Assert.Null(vm.EditRequestFor("step:sub:src/core:nothing"));
    }
}
