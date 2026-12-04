using WonderBuild.Architecture;
using WonderBuild.Core.Ipc;
using WonderBuild.Presentation.Architecture;
using WonderBuild.Presentation.Architecture.Graph;

namespace WonderBuild.Architecture.Tests.Presentation;

/// <summary>A subsystem mapped as several flows: the flow crumb narrows Level 1 to one flow.</summary>
public sealed partial class ArchTabViewModelTests
{
    [Fact]
    public async Task A_project_mapped_as_several_flows_can_be_narrowed_to_one_flow_from_the_breadcrumb()
    {
        var map = new WorkspaceSymbolMapPayload(new[]
        {
            new FileSymbolOutline("src/Core/Engine.cs", new[] { new OutlineSymbol("Engine", "class", 1, 30) })
        });
        const string run = "flow:sub:core:run", plan = "flow:sub:core:plan";
        var (repo, coreId) = await SeedAsync(map, (record, core) => WithLevel1(record, core, new ArchLevel1Graph(
            core,
            new[]
            {
                new ArchStepNode("step:start", core, "Start run", "Starts.", FlowId: run),
                new ArchStepNode("step:exec", core, "Execute", "Runs.", FlowId: run),
                new ArchStepNode("step:draft", core, "Draft plan", "Drafts.", FlowId: plan),
                new ArchStepNode("step:review", core, "Review plan", "Reviews.", FlowId: plan),
                new ArchStepNode("step:loose", core, "Loose", "In no flow.", IsUserPinned: true)
            },
            new[]
            {
                new ArchStepEdge("e1", "step:start", "step:exec"),
                new ArchStepEdge("e2", "step:draft", "step:review"),
                new ArchStepEdge("e3", "step:review", "step:start")
            },
            MappedFiles: new[] { "src/Core/Engine.cs" },
            Flows: new[] { new ArchLevel1Flow(run, "Run pipeline"), new ArchLevel1Flow(plan, "Plan drafting") })));
        var harness = CreateHarness(enableArchDag: true, repo: repo);
        using var vm = harness.ViewModel;
        await vm.RefreshWithSymbolMapAsync(map);

        // Plan drafting hands over to Run pipeline: it is the lobby, with the step in no flow; Run pipeline is its room.
        vm.ZoomInSubsystem(coreId);
        Assert.Equal("Plan drafting", vm.Breadcrumb[^1].Label);
        Assert.Equal(
            new[] { "  Run pipeline · 2 steps", ArchNavigation.FlowsOverviewLabel, ArchNavigation.AllFlowsLabel },
            vm.Breadcrumb[^1].Siblings!.Select(a => a.Label));
        Assert.Equal(new[] { "step:draft", "step:loose", "step:review" }, Steps(vm).Keys.Order(StringComparer.Ordinal));
        Assert.Single(vm.ArchitectureGraph!.Vertices.OfType<ArchRoomLinkVertex>(), l => l.Kind == ArchRoomLinkKind.Door);

        // Going to a step of another room shows that room, under the lobby in the breadcrumb.
        vm.NavigateToNode("step:start", coreId);
        Assert.Equal(new[] { "Plan drafting", "Run pipeline" }, vm.Breadcrumb.Skip(vm.Breadcrumb.Count - 2).Select(c => c.Label));
        Assert.Equal(new[] { "step:exec", "step:start" }, Steps(vm).Keys.Order(StringComparer.Ordinal));
        Assert.Null(vm.ArchitectureGraph!.PendingLocate);   // a jump within the map selects; it brings nothing into view

        // A jump from the Staging Area (another tab) brings the step into view and blinks it.
        vm.NavigateToNode("step:exec", coreId, activateTab: true);
        var located = Assert.Single(vm.ArchitectureGraph!.PendingLocate!);
        Assert.Equal("step:exec", ((ArchStepVertex)located).NodeId);
        Assert.True(vm.ArchitectureGraph.PendingLocateBlinks);

        // The project crumb goes to the lobby; All flows, from the menu, shows every step.
        vm.Breadcrumb[^3].NavigateCommand!.Execute(null);
        Assert.Equal("Plan drafting", vm.Breadcrumb[^1].Label);
        vm.Breadcrumb[^1].Siblings!.First(a => a.Label == ArchNavigation.AllFlowsLabel).Command.Execute(null);
        Assert.Equal(ArchNavigation.AllFlowsLabel, vm.Breadcrumb[^1].Label);
        Assert.Equal(5, Steps(vm).Count);
        Assert.Equal("Run pipeline", Steps(vm)["step:start"].FlowTitle);
    }

    private static Dictionary<string, ArchStepVertex> Steps(ArchTabViewModel vm) =>
        vm.ArchitectureGraph!.Vertices.OfType<ArchStepVertex>().ToDictionary(v => v.NodeId);
}
