using WonderBuild.Architecture;
using WonderBuild.Architecture.Level1;
using WonderBuild.Core.Ipc;
using WonderBuild.Presentation.Architecture;
using WonderBuild.Presentation.Architecture.Graph;
using WonderBuild.Presentation.Staging.ViewModels.Graph;

namespace WonderBuild.Architecture.Tests.Presentation;

/// <summary>
/// A merged line in an opened group stands for all its dependencies, a room's step list names a step's kind as the
/// step's own inspector does, and the task lens finds a flow in its own project.
/// </summary>
public sealed class ArchTabLinesAndLensTests : ArchTabTestBase
{
    [Fact]
    public async Task A_merged_line_from_an_outside_group_selects_every_dependency_it_stands_for()
    {
        // Web and Admin, both in the UI group, use Engine of Acme.Core.A: in the opened Core group that is one line.
        var grouped = CreateGroupedSymbolMap();
        var map = grouped with
        {
            Outlines = grouped.Outlines
                .Select(o => o.FilePath == "src/Acme.Ui.Admin/Panel.cs"
                    ? new FileSymbolOutline(o.FilePath, new[] { new OutlineSymbol("Panel", "class", 1, 20, new[] { new OutlineSymbol("Edit(Ledger ledger, Engine engine)", "method", 3, 9) }) })
                    : o)
                .ToList()
        };
        var harness = CreateHarness(enableArchDag: true);
        using var vm = harness.ViewModel;
        await vm.RefreshWithSymbolMapAsync(map);
        vm.OpenGroup("grp:core");

        string a = vm.CurrentArchitecture!.Subsystems.Single(s => s.Title == "Acme.Core.A").Id;
        var line = vm.ArchitectureGraph!.Edges.OfType<StagingEdge>().Single(e =>
            e.Source is ArchPortalVertex { TargetSubsystemId: "grp:ui" } && e.Target is ArchSubsystemVertex target && target.NodeId == a);
        Assert.Equal("2 refs", line.ConditionLabel);

        vm.SelectEdge(line.ArchEdgeId);

        Assert.Equal($"dep:grp:ui->{a}", vm.SelectedEdgeId);
        Assert.True(line.IsSelected);
        Assert.Contains(vm.Inspector.Details, d => d.StartsWith("2 references from ", StringComparison.Ordinal));
        Assert.Contains("Across 2 project dependencies.", vm.Inspector.Details);
        Assert.Equal(2, Assert.Single(vm.Inspector.Sections, s => s.Title == "Project dependencies").Links.Count);
        // One pair of the two is not what the line shows: acting on one of them is done in the other group.
        Assert.DoesNotContain(vm.Inspector.Actions, x => x.Label == "Avoid this dependency");
        // Quick Ask still gets the code both projects use.
        Assert.Contains("src/Acme.Core.A/Engine.cs", vm.GetQuickAskContext(line.ArchEdgeId!)!.AnchoredFiles);
    }

    [Fact]
    public async Task A_rooms_step_list_names_an_error_handler_as_the_steps_inspector_does()
    {
        const string inner = "flow:inner", main = "flow:main";
        var map = new WorkspaceSymbolMapPayload(new[]
        {
            new FileSymbolOutline("src/Core/Engine.cs", new[] { new OutlineSymbol("Engine", "class", 1, 30) })
        });
        var (repo, coreId) = await SeedAsync(map, (record, core) => WithLevel1(record, core, new ArchLevel1Graph(core,
            new[]
            {
                new ArchStepNode("step:sub:src/core:run", core, "Run", "s", FlowId: main, SavedX: 0, SavedY: 0),
                new ArchStepNode("step:sub:src/core:x", core, "Inner x", "s", FlowId: inner, SavedX: 0, SavedY: 0),
                new ArchStepNode("step:sub:src/core:fail", core, "On failure", "s", ArchStepKind.ErrorHandler, FlowId: inner, SavedX: 400, SavedY: 0)
            },
            new[] { new ArchStepEdge("e:x-fail", "step:sub:src/core:x", "step:sub:src/core:fail", IsErrorBranch: true) },
            LayoutVersion: ArchLevel1Layout.Version,
            Flows: new[] { new ArchLevel1Flow(main, "Main flow", IsMain: true), new ArchLevel1Flow(inner, "Inner loop", ParentStepId: "step:sub:src/core:run") })));
        var harness = CreateHarness(enableArchDag: true, repo: repo);
        using var vm = harness.ViewModel;
        await vm.RefreshWithSymbolMapAsync(map);
        vm.ZoomInSubsystem(coreId);

        vm.SelectNode("step:sub:src/core:run");

        var section = Assert.Single(vm.Inspector.Sections, s => s.Title == "Steps in this room");
        Assert.Equal(new[] { ("Inner x", string.Empty), ("On failure", "Error handler") }, section.Links.Select(l => (l.Label, l.Detail ?? string.Empty)));
    }

    [Fact]
    public void The_task_lens_lights_a_flow_card_and_a_lane_title_by_their_own_projects_steps()
    {
        // Both projects have a flow with the id "main"; the task touches a step of the second one.
        static ArchSubsystemNode Project(string id) => new(id, id, string.Empty, Array.Empty<string>(), "src/" + id,
            Level1Graph: new ArchLevel1Graph(id,
                new[] { new ArchStepNode($"step:{id}:run", id, "Run", "s", FlowId: "main") },
                Array.Empty<ArchStepEdge>(),
                Flows: new[] { new ArchLevel1Flow("main", "Main flow", IsMain: true) }));
        var arch = new WorkspaceArchitectureRecord("ws", null, new[] { Project("sub:a"), Project("sub:b") }, Array.Empty<ArchSubsystemEdge>());
        var lens = new ArchTaskLens(1, "t", new HashSet<string> { "step:sub:b:run" });

        Assert.True(lens.Lights(new ArchFlowCardVertex { NodeId = "flowcard:main", FlowId = "main", SubsystemId = "sub:b" }, arch));
        Assert.False(lens.Lights(new ArchFlowCardVertex { NodeId = "flowcard:main", FlowId = "main", SubsystemId = "sub:a" }, arch));
        Assert.True(lens.Lights(new ArchLaneTitleVertex { NodeId = "lane:main", FlowId = "main", SubsystemId = "sub:b" }, arch));
        Assert.False(lens.Lights(new ArchLaneTitleVertex { NodeId = "lane:main", FlowId = "main", SubsystemId = "sub:a" }, arch));
    }
}
