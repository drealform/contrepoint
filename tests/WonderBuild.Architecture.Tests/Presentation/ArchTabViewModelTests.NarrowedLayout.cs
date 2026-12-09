using WonderBuild.Architecture;
using WonderBuild.Core.Ipc;
using WonderBuild.Presentation.Architecture;
using WonderBuild.Presentation.Architecture.Graph;

namespace WonderBuild.Architecture.Tests.Presentation;

/// <summary>A Level 1 view narrowed to one flow lays out and saves positions that hold for the whole graph.</summary>
public sealed partial class ArchTabFlowLayoutTests : ArchTabTestBase
{
    private const string MainFlow = "flow:sub:core:main", NewFlow = "flow:sub:core:new";

    /// <summary>
    /// A big graph (it opens on the Flows overview): <paramref name="mainSteps"/> chained Main flow steps saved in one
    /// column, and <paramref name="newSteps"/> chained New flow steps with positions only when <paramref name="newSaved"/>.
    /// </summary>
    private async Task<(ArchTabViewModel Vm, string CoreId)> NarrowedHarnessAsync(int mainSteps, int newSteps, bool newSaved, int layoutVersion)
    {
        var map = new WorkspaceSymbolMapPayload(new[]
        {
            new FileSymbolOutline("src/Core/Engine.cs", new[] { new OutlineSymbol("Engine", "class", 1, 30) })
        });
        var (repo, coreId) = await SeedAsync(map, (record, core) =>
        {
            var steps = new List<ArchStepNode>();
            var edges = new List<ArchStepEdge>();
            for (int i = 0; i < mainSteps; i++)
            {
                steps.Add(new ArchStepNode($"step:sub:src/core:main{i}", core, $"main {i}", "s", FlowId: MainFlow, SavedX: 0, SavedY: i * 100));
                if (i > 0) edges.Add(new ArchStepEdge($"e:main{i}", $"step:sub:src/core:main{i - 1}", $"step:sub:src/core:main{i}"));
            }
            for (int i = 0; i < newSteps; i++)
            {
                steps.Add(newSaved
                    ? new ArchStepNode($"step:sub:src/core:new{i}", core, $"new {i}", "s", FlowId: NewFlow, SavedX: i * 1000, SavedY: 300)
                    : new ArchStepNode($"step:sub:src/core:new{i}", core, $"new {i}", "s", FlowId: NewFlow));
                if (i > 0) edges.Add(new ArchStepEdge($"e:new{i}", $"step:sub:src/core:new{i - 1}", $"step:sub:src/core:new{i}"));
            }
            return WithLevel1(record, core, new ArchLevel1Graph(core, steps, edges,
                MappedFiles: new[] { "src/Core/Engine.cs" },
                LayoutVersion: layoutVersion,
                Flows: new[] { new ArchLevel1Flow(MainFlow, "Main flow"), new ArchLevel1Flow(NewFlow, "New flow") }));
        });
        var harness = CreateHarness(enableArchDag: true, repo: repo);
        await harness.ViewModel.RefreshWithSymbolMapAsync(map);
        return (harness.ViewModel, coreId);
    }

    /// <summary>Opens <paramref name="flowId"/> from the Flows overview: the first projection of its steps is narrowed.</summary>
    private static void OpenFlowFromOverview(ArchTabViewModel vm, string coreId, string flowId)
    {
        vm.ZoomInSubsystem(coreId);
        vm.Breadcrumb[^1].Siblings!.First(a => a.Label == ArchNavigation.FlowsOverviewLabel).Command.Execute(null);
        Assert.Equal(ArchNavigation.FlowsOverviewLabel, vm.Breadcrumb[^1].Label);
        var card = vm.ArchitectureGraph!.Vertices.OfType<ArchFlowCardVertex>().Single(c => c.FlowId == flowId);
        vm.OpenNode(card.NodeId);
    }

    /// <summary>Asserts no card of <paramref name="steps"/> overlaps a card of <paramref name="others"/>.</summary>
    private static void AssertNoOverlap(IReadOnlyList<ArchStepNode> steps, IReadOnlyList<ArchStepNode> others)
    {
        foreach (var a in steps)
        {
            foreach (var b in others)
            {
                bool overlaps = a.SavedX < b.SavedX + ArchLevel1Layout.StepCardWidth && b.SavedX < a.SavedX + ArchLevel1Layout.StepCardWidth &&
                                a.SavedY < b.SavedY + ArchLevel1Layout.StepCardHeight && b.SavedY < a.SavedY + ArchLevel1Layout.StepCardHeight;
                Assert.False(overlaps, $"{a.Id} at ({a.SavedX}, {a.SavedY}) overlaps {b.Id} at ({b.SavedX}, {b.SavedY})");
            }
        }
    }

    [Fact]
    public async Task A_new_unconnected_flow_first_shown_narrowed_gets_a_lane_below_the_saved_flows()
    {
        var (vm, coreId) = await NarrowedHarnessAsync(mainSteps: 12, newSteps: 2, newSaved: false, layoutVersion: ArchLevel1Layout.Version);
        using var _vm = vm;

        OpenFlowFromOverview(vm, coreId, NewFlow);
        Assert.Equal("New flow", vm.Breadcrumb[^1].Label);
        await vm.FlushPendingSavesAsync();

        var flow = vm.CurrentArchitecture!.Subsystems.Single(s => s.Id == coreId).Level1Graph!;
        var main = flow.Steps.Where(s => s.FlowId == MainFlow).ToList();
        var added = flow.Steps.Where(s => s.FlowId == NewFlow).ToList();
        // Main flow keeps its saved positions; the new flow gets a lane below it, not the layout's origin over it.
        Assert.Equal(Enumerable.Range(0, 12).Select(i => (double)i * 100), main.Select(s => s.SavedY!.Value));
        Assert.All(main, s => Assert.Equal(0, s.SavedX));
        double mainBottom = main.Max(s => s.SavedY!.Value) + ArchLevel1Layout.StepCardHeight;
        Assert.All(added, s => Assert.True(s.SavedY >= mainBottom, $"{s.Id} at {s.SavedY} is not below Main flow"));
        AssertNoOverlap(added, main);
    }

    [Fact]
    public async Task Positions_under_older_layout_rules_first_seen_narrowed_are_laid_out_for_the_whole_graph()
    {
        var (vm, coreId) = await NarrowedHarnessAsync(mainSteps: 6, newSteps: 6, newSaved: true, layoutVersion: 0);
        using var _vm = vm;

        OpenFlowFromOverview(vm, coreId, NewFlow);
        await vm.FlushPendingSavesAsync();

        var flow = vm.CurrentArchitecture!.Subsystems.Single(s => s.Id == coreId).Level1Graph!;
        Assert.Equal(ArchLevel1Layout.Version, flow.LayoutVersion);
        var main = flow.Steps.Where(s => s.FlowId == MainFlow).ToList();
        var other = flow.Steps.Where(s => s.FlowId == NewFlow).ToList();
        // Every flow got the new rules (Main flow's old column becomes a row), each in its own lane.
        double gap = main[1].SavedX!.Value - main[0].SavedX!.Value;
        Assert.Equal(ArchLevel1Layout.StepCardWidth + WonderBuild.Presentation.Staging.Common.StagingDagLayoutCalculator.LeftToRightLayerGap, gap, 1);
        AssertNoOverlap(other, main);

        // The drawn steps are where they were saved.
        var drawn = vm.ArchitectureGraph!.Vertices.OfType<ArchStepVertex>().ToDictionary(s => s.NodeId);
        Assert.All(other, s => Assert.Equal((s.SavedX, s.SavedY), (drawn[s.Id].SavedX, drawn[s.Id].SavedY)));
    }

    private static Dictionary<string, ArchStepVertex> Steps(ArchTabViewModel vm) =>
        vm.ArchitectureGraph!.Vertices.OfType<ArchStepVertex>().ToDictionary(v => v.NodeId);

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
                new ArchStepNode("step:sub:src/core:start", core, "Start run", "Starts.", FlowId: run),
                new ArchStepNode("step:sub:src/core:exec", core, "Execute", "Runs.", FlowId: run),
                new ArchStepNode("step:sub:src/core:draft", core, "Draft plan", "Drafts.", FlowId: plan),
                new ArchStepNode("step:sub:src/core:review", core, "Review plan", "Reviews.", FlowId: plan),
                new ArchStepNode("step:sub:src/core:loose", core, "Loose", "In no flow.", IsUserPinned: true)
            },
            new[]
            {
                new ArchStepEdge("e1", "step:sub:src/core:start", "step:sub:src/core:exec"),
                new ArchStepEdge("e2", "step:sub:src/core:draft", "step:sub:src/core:review"),
                new ArchStepEdge("e3", "step:sub:src/core:review", "step:sub:src/core:start")
            },
            MappedFiles: new[] { "src/Core/Engine.cs" },
            Flows: new[] { new ArchLevel1Flow(run, "Run pipeline"), new ArchLevel1Flow(plan, "Plan drafting") })));
        var harness = CreateHarness(enableArchDag: true, repo: repo);
        using var vm = harness.ViewModel;
        await vm.RefreshWithSymbolMapAsync(map);

        vm.ZoomInSubsystem(coreId);
        Assert.Equal("Plan drafting", vm.Breadcrumb[^1].Label);
        Assert.Equal(
            new[] { "  Run pipeline · 2 steps", ArchNavigation.FlowsOverviewLabel, ArchNavigation.AllFlowsLabel },
            vm.Breadcrumb[^1].Siblings!.Select(a => a.Label));
        Assert.Equal(new[] { "step:sub:src/core:draft", "step:sub:src/core:loose", "step:sub:src/core:review" }, Steps(vm).Keys.Order(StringComparer.Ordinal));
        Assert.Single(vm.ArchitectureGraph!.Vertices.OfType<ArchRoomLinkVertex>(), l => l.Kind == ArchRoomLinkKind.Door);

        vm.NavigateToNode("step:sub:src/core:start", coreId);
        Assert.Equal(new[] { "Plan drafting", "Run pipeline" }, vm.Breadcrumb.Skip(vm.Breadcrumb.Count - 2).Select(c => c.Label));
        Assert.Equal(new[] { "step:sub:src/core:exec", "step:sub:src/core:start" }, Steps(vm).Keys.Order(StringComparer.Ordinal));
        Assert.Null(vm.ArchitectureGraph!.PendingLocate);

        vm.NavigateToNode("step:sub:src/core:exec", coreId, activateTab: true);
        var located = Assert.Single(vm.ArchitectureGraph!.PendingLocate!);
        Assert.Equal("step:sub:src/core:exec", ((ArchStepVertex)located).NodeId);
        Assert.True(vm.ArchitectureGraph.PendingLocateBlinks);

        vm.Breadcrumb[^3].NavigateCommand!.Execute(null);
        Assert.Equal("Plan drafting", vm.Breadcrumb[^1].Label);
        vm.Breadcrumb[^1].Siblings!.First(a => a.Label == ArchNavigation.AllFlowsLabel).Command.Execute(null);
        Assert.Equal(ArchNavigation.AllFlowsLabel, vm.Breadcrumb[^1].Label);
        Assert.Equal(5, Steps(vm).Count);
        Assert.Equal("Run pipeline", Steps(vm)["step:sub:src/core:start"].FlowTitle);
    }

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
                new ArchStepNode("step:sub:src/core:start", core, "Start run", "Starts.", FlowId: run, SavedX: 300, SavedY: 100),
                new ArchStepNode("step:sub:src/core:exec", core, "Execute", "Runs.", FlowId: run, SavedX: 650, SavedY: 140),
                new ArchStepNode("step:sub:src/core:draft", core, "Draft plan", "Drafts.", FlowId: plan, SavedX: 50, SavedY: 400),
                new ArchStepNode("step:sub:src/core:loose", core, "Loose", "In no flow.", SavedX: 50, SavedY: 700)
            },
            new[] { new ArchStepEdge("e1", "step:sub:src/core:start", "step:sub:src/core:exec") },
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
        Assert.Equal((300.0, 100 - ArchLaneTitleVertex.OffsetAbove), (titles[0].SavedX!.Value, titles[0].SavedY!.Value));
        Assert.Equal((50.0, 400 - ArchLaneTitleVertex.OffsetAbove), (titles[1].SavedX!.Value, titles[1].SavedY!.Value));

        titles[1].OpenCommand!.Execute(null);
        Assert.Equal("Plan drafting", vm.Breadcrumb[^1].Label);
        Assert.Empty(vm.ArchitectureGraph!.Vertices.OfType<ArchLaneTitleVertex>());

        LobbyCrumb(vm).Siblings!.First(a => a.Label.StartsWith(ArchNavigation.AllFlowsLabel, StringComparison.Ordinal)).Command.Execute(null);
        Assert.Equal(2, vm.ArchitectureGraph!.Vertices.OfType<ArchLaneTitleVertex>().Count());
        vm.SelectNode(ArchLaneTitleVertex.IdPrefix + run);
        Assert.Equal("Run pipeline", vm.Breadcrumb[^1].Label);
    }
}
