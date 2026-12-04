using WonderBuild.Architecture;
using WonderBuild.Core.Ipc;
using WonderBuild.Presentation.Architecture;
using WonderBuild.Presentation.Architecture.Graph;

namespace WonderBuild.Architecture.Tests.Presentation;

public sealed partial class ArchTabViewModelTests
{
    [Fact]
    public async Task All_flows_shows_a_title_over_each_flow_that_follows_its_steps_and_opens_the_flow()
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
                new ArchStepNode("step:start", core, "Start run", "Starts.", FlowId: run, SavedX: 300, SavedY: 100),
                new ArchStepNode("step:exec", core, "Execute", "Runs.", FlowId: run, SavedX: 650, SavedY: 140),
                new ArchStepNode("step:draft", core, "Draft plan", "Drafts.", FlowId: plan, SavedX: 50, SavedY: 400),
                new ArchStepNode("step:loose", core, "Loose", "In no flow.", SavedX: 50, SavedY: 700)
            },
            new[] { new ArchStepEdge("e1", "step:start", "step:exec") },
            MappedFiles: new[] { "src/Core/Engine.cs" },
            LayoutVersion: ArchLevel1Layout.Version,
            Flows: new[] { new ArchLevel1Flow(run, "Run pipeline"), new ArchLevel1Flow(plan, "Plan drafting") })));
        var harness = CreateHarness(enableArchDag: true, repo: repo);
        using var vm = harness.ViewModel;
        await vm.RefreshWithSymbolMapAsync(map);
        vm.ZoomInSubsystem(coreId);
        vm.Breadcrumb[^1].Siblings!.First(a => a.Label == ArchNavigation.AllFlowsLabel).Command.Execute(null);

        var titles = vm.ArchitectureGraph!.Vertices.OfType<ArchLaneTitleVertex>().ToList();
        Assert.Equal(new[] { "Run pipeline · 2 steps", "Plan drafting · 1 step" }, titles.Select(t => t.Label));
        // Above the flow's top step, from its leftmost step: placed by the steps as they are, not by a saved lane.
        Assert.Equal((300.0, 100 - ArchLaneTitleVertex.OffsetAbove), (titles[0].SavedX!.Value, titles[0].SavedY!.Value));
        Assert.Equal((50.0, 400 - ArchLaneTitleVertex.OffsetAbove), (titles[1].SavedX!.Value, titles[1].SavedY!.Value));

        // A click narrows to the flow; a narrowed view has no titles (the breadcrumb names the flow).
        titles[1].OpenCommand!.Execute(null);
        Assert.Equal("Plan drafting", vm.Breadcrumb[^1].Label);
        Assert.Empty(vm.ArchitectureGraph!.Vertices.OfType<ArchLaneTitleVertex>());

        // Routed as a node click (a shell that does not let the button take it), it does the same.
        // All flows is on the lobby crumb's ▾ (the map of rooms), not on a room's.
        LobbyCrumb(vm).Siblings!.First(a => a.Label.StartsWith(ArchNavigation.AllFlowsLabel, StringComparison.Ordinal)).Command.Execute(null);
        Assert.Equal(2, vm.ArchitectureGraph!.Vertices.OfType<ArchLaneTitleVertex>().Count());
        vm.SelectNode(ArchLaneTitleVertex.IdPrefix + run);
        Assert.Equal("Run pipeline", vm.Breadcrumb[^1].Label);
    }
}
