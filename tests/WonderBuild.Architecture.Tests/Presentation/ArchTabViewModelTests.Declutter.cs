using WonderBuild.Architecture;
using WonderBuild.Core.Ipc;
using WonderBuild.Presentation.Architecture;
using WonderBuild.Presentation.Architecture.Graph;
using WonderBuild.Presentation.Staging.ViewModels.Graph;

namespace WonderBuild.Architecture.Tests.Presentation;

/// <summary>A multi-flow graph: the Flows overview, flow colours, and (12+ steps) an All flows that waits for a selection.</summary>
public sealed partial class ArchTabViewModelTests
{

    /// <summary><paramref name="perFlow"/> chained steps in each of two flows, the last run step handing over to the first plan step.</summary>
    private async Task<(ArchTabViewModel Vm, string CoreId, SpyArchRepo Repo)> FlowsHarnessAsync(int perFlow)
    {
        var map = new WorkspaceSymbolMapPayload(new[]
        {
            new FileSymbolOutline("src/Core/Engine.cs", new[] { new OutlineSymbol("Engine", "class", 1, 30) })
        });
        var (repo, coreId) = await SeedAsync(map, (record, core) =>
        {
            var steps = new List<ArchStepNode>();
            var edges = new List<ArchStepEdge>();
            foreach (var (flow, name, row) in new[] { (RunFlow, "run", 0), (PlanFlow, "plan", 1) })
            {
                for (int i = 0; i < perFlow; i++)
                {
                    steps.Add(new ArchStepNode($"step:sub:src/core:{name}{i}", core, $"{name} {i}", "s", FlowId: flow, SavedX: i * 400, SavedY: row * 300));
                    if (i > 0) edges.Add(new ArchStepEdge($"e:{name}{i}", $"step:sub:src/core:{name}{i - 1}", $"step:sub:src/core:{name}{i}", $"{name} ok"));
                }
            }
            edges.Add(new ArchStepEdge("e:hand", $"step:sub:src/core:run{perFlow - 1}", "step:sub:src/core:plan0", "hand over"));
            return WithLevel1(record, core, new ArchLevel1Graph(core, steps, edges,
                MappedFiles: new[] { "src/Core/Engine.cs" },
                LayoutVersion: ArchLevel1Layout.Version,
                Flows: new[] { new ArchLevel1Flow(RunFlow, "Run pipeline"), new ArchLevel1Flow(PlanFlow, "Plan drafting") }));
        });
        var harness = CreateHarness(enableArchDag: true, repo: repo);
        await harness.ViewModel.RefreshWithSymbolMapAsync(map);
        return (harness.ViewModel, coreId, repo);
    }

    [Fact]
    public async Task The_flows_overview_is_the_floor_plan_of_coloured_flows()
    {
        var (vm, coreId, _) = await FlowsHarnessAsync(perFlow: 6);   // 12 steps
        using var _vm = vm;
        vm.ZoomInSubsystem(coreId);
        vm.Breadcrumb[^1].Siblings!.First(a => a.Label == ArchNavigation.FlowsOverviewLabel).Command.Execute(null);

        Assert.Equal(ArchNavigation.FlowsOverviewLabel, vm.Breadcrumb[^1].Label);
        var cards = vm.ArchitectureGraph!.Vertices.OfType<ArchFlowCardVertex>().ToList();
        Assert.Equal(new[] { "Run pipeline", "Plan drafting" }, cards.Select(c => c.Title));
        Assert.Equal("6 steps · starts at run 0", cards[0].CardMetaText);
        Assert.All(cards, c => Assert.NotNull(c.FlowColorHex));
        Assert.NotEqual(cards[0].FlowColorHex, cards[1].FlowColorHex);
        var hand = Assert.Single(vm.ArchitectureGraph.Edges.OfType<StagingEdge>());
        Assert.Equal("1 hand-over", hand.ConditionLabel);
        Assert.Empty(vm.ArchitectureGraph.Vertices.OfType<ArchStepVertex>());
        Assert.Equal("2 flows · arrows = hand-overs · open a card for its steps", vm.ViewCaptionText);

        // Sort here clears no saved step position (the overview is laid out on every draw).
        vm.ResetLayout();
        Assert.All(vm.CurrentArchitecture!.Subsystems.Single(s => s.Id == coreId).Level1Graph!.Steps, s => Assert.NotNull(s.SavedX));

        // Opening a card shows that flow, its steps striped with its colour.
        vm.OpenNode(cards[1].NodeId);
        Assert.Equal("Plan drafting", vm.Breadcrumb[^1].Label);
        Assert.All(vm.ArchitectureGraph!.Vertices.OfType<ArchStepVertex>().Where(s => s.FlowId == PlanFlow), s => Assert.Equal(cards[1].FlowColorHex, s.FlowColorHex));
    }

    [Fact]
    public async Task All_flows_of_a_big_graph_hides_hand_overs_and_labels_until_a_step_they_touch_is_selected()
    {
        var (vm, coreId, _) = await FlowsHarnessAsync(perFlow: 6);
        using var _vm = vm;
        vm.ZoomInSubsystem(coreId);
        vm.Breadcrumb[^1].Siblings!.First(a => a.Label == ArchNavigation.AllFlowsLabel).Command.Execute(null);
        Assert.Equal(ArchNavigation.AllFlowsLabel, vm.Breadcrumb[^1].Label);

        StagingEdge Edge(string from, string to) => vm.ArchitectureGraph!.Edges.OfType<StagingEdge>()
            .Single(e => ((ArchStepVertex)e.Source).NodeId == from && ((ArchStepVertex)e.Target).NodeId == to);
        var hand = Edge("step:sub:src/core:run5", "step:sub:src/core:plan0");
        var inFlow = Edge("step:sub:src/core:run0", "step:sub:src/core:run1");
        Assert.True(hand.IsHidden);
        Assert.False(inFlow.IsHidden);
        Assert.True(inFlow.IsLabelHidden);
        // Lane titles carry the flow colours.
        Assert.All(vm.ArchitectureGraph!.Vertices.OfType<ArchLaneTitleVertex>(), t => Assert.NotNull(t.FlowColorHex));

        vm.SelectNode("step:sub:src/core:run5");
        Assert.False(hand.IsHidden);
        Assert.False(hand.IsLabelHidden);
        Assert.True(inFlow.IsLabelHidden);      // does not touch the selection

        vm.SelectNode("step:sub:src/core:run0");
        Assert.True(hand.IsHidden);
        Assert.False(inFlow.IsLabelHidden);
    }

    [Fact]
    public async Task Entering_a_multi_flow_graph_by_its_files_and_toggling_to_flow_opens_the_lobby()
    {
        var (vm, coreId, _) = await FlowsHarnessAsync(perFlow: 6);
        using var _vm = vm;
        vm.OpenStructuralView(coreId);
        vm.OpenFlow(coreId);

        Assert.Equal("Run pipeline", vm.Breadcrumb[^1].Label);
        Assert.NotEmpty(vm.ArchitectureGraph!.Vertices.OfType<ArchRoomLinkVertex>());
    }

    [Fact]
    public async Task All_flows_of_a_graph_under_the_threshold_hides_nothing()
    {
        var (vm, coreId, _) = await FlowsHarnessAsync(perFlow: 5);   // 10 steps
        using var _vm = vm;
        vm.ZoomInSubsystem(coreId);
        vm.Breadcrumb[^1].Siblings!.First(a => a.Label == ArchNavigation.AllFlowsLabel).Command.Execute(null);

        Assert.Equal(ArchNavigation.AllFlowsLabel, vm.Breadcrumb[^1].Label);
        Assert.Empty(vm.ArchitectureGraph!.Vertices.OfType<ArchFlowCardVertex>());
        // Every multi-flow map is coloured (its flows are rooms); only the declutter waits for the threshold.
        Assert.All(vm.ArchitectureGraph.Vertices.OfType<ArchStepVertex>(), s => Assert.NotNull(s.FlowColorHex));
        Assert.All(vm.ArchitectureGraph.Edges.OfType<StagingEdge>(), e => Assert.False(e.IsHidden || e.IsLabelHidden));
    }

    [Fact]
    public void The_threshold_follows_the_setting_and_zero_turns_it_off()
    {
        var steps = Enumerable.Range(0, 8)
            .Select(i => new ArchStepNode($"step:sub:core:{i}", "sub:core", $"s {i}", "s", FlowId: i < 4 ? RunFlow : PlanFlow))
            .ToList();
        var graph = new ArchLevel1Graph("sub:core", steps, Array.Empty<ArchStepEdge>(),
            Flows: new[] { new ArchLevel1Flow(RunFlow, "Run pipeline"), new ArchLevel1Flow(PlanFlow, "Plan drafting") });
        var oneFlow = graph with { Flows = new[] { new ArchLevel1Flow(RunFlow, "Run pipeline") } };

        Assert.Equal(12, new WonderBuild.Core.Configuration.UserSettings().ArchitectureDeclutterMinSteps);
        Assert.False(ArchFlowDeclutter.IsActive(graph, ArchFlowDeclutter.DefaultMinSteps));
        Assert.True(ArchFlowDeclutter.IsActive(graph, 8));
        Assert.False(ArchFlowDeclutter.IsActive(graph, 9));
        Assert.False(ArchFlowDeclutter.IsActive(graph, 0));
        Assert.False(ArchFlowDeclutter.IsActive(oneFlow, 1));
    }
}
