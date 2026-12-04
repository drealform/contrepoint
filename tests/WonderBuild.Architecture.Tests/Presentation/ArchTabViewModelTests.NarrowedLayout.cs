using WonderBuild.Architecture;
using WonderBuild.Core.Ipc;
using WonderBuild.Presentation.Architecture;
using WonderBuild.Presentation.Architecture.Graph;

namespace WonderBuild.Architecture.Tests.Presentation;

/// <summary>A Level 1 view narrowed to one flow lays out and saves positions that hold for the whole graph.</summary>
public sealed partial class ArchTabViewModelTests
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
                steps.Add(new ArchStepNode($"step:main{i}", core, $"main {i}", "s", FlowId: MainFlow, SavedX: 0, SavedY: i * 100));
                if (i > 0) edges.Add(new ArchStepEdge($"e:main{i}", $"step:main{i - 1}", $"step:main{i}"));
            }
            for (int i = 0; i < newSteps; i++)
            {
                steps.Add(newSaved
                    ? new ArchStepNode($"step:new{i}", core, $"new {i}", "s", FlowId: NewFlow, SavedX: i * 1000, SavedY: 300)
                    : new ArchStepNode($"step:new{i}", core, $"new {i}", "s", FlowId: NewFlow));
                if (i > 0) edges.Add(new ArchStepEdge($"e:new{i}", $"step:new{i - 1}", $"step:new{i}"));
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
}
