using WonderBuild.Architecture;
using WonderBuild.Presentation.Architecture;
using WonderBuild.Presentation.Architecture.Graph;
using WonderBuild.Presentation.Common;
using WonderBuild.Presentation.Staging.ViewModels.Graph;

namespace WonderBuild.Architecture.Tests.Presentation;

/// <summary>Edges are selectable: the inspector (and the right-click menu) explains and acts on the selected edge.</summary>
public sealed partial class ArchTabViewModelTests
{
    [Fact]
    public async Task Selecting_a_dependency_shows_why_it_exists_and_can_mark_it_to_avoid()
    {
        var harness = CreateHarness(enableArchDag: true);
        using var vm = harness.ViewModel;
        await vm.RefreshWithSymbolMapAsync(CreateSampleSymbolMap());
        var edge = vm.ArchitectureGraph!.Edges.OfType<StagingEdge>().First(e => e.ArchEdgeId?.StartsWith("dep:", StringComparison.Ordinal) == true);
        var someNode = vm.ArchitectureGraph.Vertices.OfType<ArchSubsystemVertex>().First().NodeId;

        vm.SelectNode(someNode);
        vm.SelectEdge(edge.ArchEdgeId);

        Assert.Null(vm.SelectedNodeId);                    // a node and an edge are never selected together
        Assert.Equal(edge.ArchEdgeId, vm.SelectedEdgeId);
        Assert.True(edge.IsSelected);
        Assert.Equal("Dependency", vm.Inspector.KindLabel);
        Assert.Contains("→", vm.Inspector.Title);
        Assert.Contains(vm.Inspector.Details, d => d.Contains("reference", StringComparison.Ordinal));
        Assert.Equal(vm.Inspector.Actions.Select(a => a.Label), vm.GetEdgeActions(edge.ArchEdgeId!).Select(a => a.Label));

        vm.Inspector.Actions.Single(a => a.Label == "Avoid this dependency").Command.Execute(null);
        Assert.NotEmpty(vm.CurrentArchitecture!.ForbiddenLevel0Edges ?? Array.Empty<string>());

        vm.SelectNode(null);
        Assert.Null(vm.SelectedEdgeId);
        Assert.Equal("Overview", vm.Inspector.KindLabel);
    }

    [Fact]
    public async Task A_selected_flow_edge_can_be_relabelled_marked_as_an_error_path_and_deleted()
    {
        _confirmation = new StubConfirmation();
        var map = CreateSampleSymbolMap();
        var (repo, coreId) = await SeedAsync(map, (record, core) => WithLevel1(record, core, new ArchLevel1Graph(
            core,
            new[] { new ArchStepNode("step:sub:src/core:a", core, "Start", "a"), new ArchStepNode("step:sub:src/core:b", core, "Finish", "b") },
            new[] { new ArchStepEdge("edge:step:sub:src/core:a->step:sub:src/core:b", "step:sub:src/core:a", "step:sub:src/core:b", "when ready") })));
        var harness = CreateHarness(enableArchDag: true, repo: repo);
        using var vm = harness.ViewModel;
        await vm.RefreshWithSymbolMapAsync(map);
        vm.ZoomInSubsystem(coreId);
        const string edgeId = "flow:edge:step:sub:src/core:a->step:sub:src/core:b";
        ArchStepEdge Stored() => vm.CurrentArchitecture!.Subsystems.Single(s => s.Id == coreId).Level1Graph!.Edges.Single();

        vm.SelectEdge(edgeId);
        Assert.Equal("Transition", vm.Inspector.KindLabel);
        Assert.Equal("Start → Finish", vm.Inspector.Title);
        Assert.Contains("When: when ready", vm.Inspector.Details);
        Assert.True(vm.CanEditEdgeLabel(edgeId));
        Assert.Equal("when ready", vm.GetEdgeLabel(edgeId));

        ArchEditRequest? asked = null;
        vm.EditRequested += r => asked = r;
        vm.Inspector.Actions.Single(a => a.Label == "Edit label…").Command.Execute(null);
        // The editor: the label, editable, no note; saving goes through the request.
        Assert.NotNull(asked);
        Assert.Equal(("Transition label", "when ready", false, (ArchEditField?)null), (asked!.Heading, asked.Title.Text, asked.Title.ReadOnly, asked.Note));
        asked.Commit("Encounter won", null);
        Assert.Equal("Encounter won", Stored().ConditionLabel);
        Assert.True(Stored().IsUserEdited);
        Assert.Equal(edgeId, vm.SelectedEdgeId);           // the redraw keeps the edge selected

        vm.Inspector.Actions.Single(a => a.Label == "Mark as error path").Command.Execute(null);
        Assert.True(Stored().IsErrorBranch);

        // Remove edge cannot be undone: it asks first; Cancel keeps it, confirming removes it.
        _confirmation!.Answers.Enqueue(1);
        await ((AsyncRelayCommand)vm.Inspector.Actions.Single(a => a.Label == "Remove edge").Command).ExecuteAsync();
        Assert.Single(vm.CurrentArchitecture!.Subsystems.Single(s => s.Id == coreId).Level1Graph!.Edges);
        Assert.Contains("Remove the transition Start → Finish?", Assert.Single(_confirmation.Asked).Message);
        Assert.Equal(edgeId, vm.SelectedEdgeId);
        _confirmation.Answers.Enqueue(0);
        await ((AsyncRelayCommand)vm.Inspector.Actions.Single(a => a.Label == "Remove edge").Command).ExecuteAsync();
        var flow = vm.CurrentArchitecture!.Subsystems.Single(s => s.Id == coreId).Level1Graph!;
        Assert.Empty(flow.Edges);
        Assert.Equal(new[] { "step:sub:src/core:a->step:sub:src/core:b" }, flow.RemovedEdgeKeys);
        Assert.Null(vm.SelectedEdgeId);                    // the edge is gone, so is its selection
    }

    [Fact]
    public async Task Quick_Ask_about_an_edge_describes_both_ends()
    {
        var harness = CreateHarness(enableArchDag: true);
        using var vm = harness.ViewModel;
        await vm.RefreshWithSymbolMapAsync(CreateSampleSymbolMap());
        var edge = vm.ArchitectureGraph!.Edges.OfType<StagingEdge>().First(e => e.ArchEdgeId?.StartsWith("dep:", StringComparison.Ordinal) == true);

        var ctx = vm.GetQuickAskContext(edge.ArchEdgeId!);

        Assert.NotNull(ctx);
        Assert.Contains("→", ctx!.Title);
        Assert.StartsWith("Architecture edge:", ctx.SummaryText);
    }
}
