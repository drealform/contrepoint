using WonderBuild.Architecture;
using WonderBuild.Architecture.Level0;
using WonderBuild.Architecture.Level1;
using WonderBuild.Architecture.Llm;
using WonderBuild.Core.Ipc;

namespace WonderBuild.Architecture.Tests;

/// <summary>
/// Step ids carry their project (<see cref="ArchStepIds"/>): two projects never hold one id, the model sees the short
/// form, and maps saved with bare ids are rewritten on load. Also: two project folders never share a subsystem id.
/// </summary>
public sealed class ArchStepIdsTests
{
    [Fact]
    public void A_stored_id_carries_its_project_and_is_the_same_when_made_again()
    {
        string stored = ArchStepIds.For("sub:src/core", "step:Validate Input");

        Assert.Equal("step:sub:src/core:validate_input", stored);
        Assert.Equal(stored, ArchStepIds.For("sub:src/core", stored));
        Assert.Equal(stored, ArchStepIds.For("sub:src/core", "validate input"));
        Assert.True(ArchStepIds.IsStored("sub:src/core", stored));
        Assert.False(ArchStepIds.IsStored("sub:src/ui", stored));
        Assert.Equal("step:validate_input", ArchStepIds.ForModel("sub:src/core", stored));
        Assert.NotEqual(stored, ArchStepIds.For("sub:src/ui", "step:Validate Input"));
    }

    [Fact]
    public void The_validator_stores_the_models_short_ids_with_the_project_and_keeps_its_edges_and_portals_on_them()
    {
        var map = new WorkspaceSymbolMapPayload(new[]
        {
            new FileSymbolOutline("src/Core/Engine.cs", new[]
            {
                new OutlineSymbol("Engine", "class", 1, 20, new[] { new OutlineSymbol("Run()", "method", 3, 10) })
            })
        }, WorkspaceRoot: "C:/NoSuchRepo");
        var draft = new ArchLevel1Draft(
            new[]
            {
                new ArchStepDraft("step:run", "Run", "Runs.", "Step", new[] { new ArchAnchorDraft("src/Core/Engine.cs", "Engine.Run") }),
                new ArchStepDraft("step:sub:core:done", "Done", "Ends.", "Step", null),
                new ArchStepDraft("", "No id", "Named by its title.", "Step", null)
            },
            new[] { new ArchStepEdgeDraft("step:run", "step:done"), new ArchStepEdgeDraft("step:done", "step:sub:core:kept") },
            new[] { new ArchExternalPortalDraft("sub:ui", "step:render", "Ui ▸ Render", FromStepId: "step:run") });

        var graph = ArchAnchorValidator.ValidateAndBuild(
            "sub:core", draft, map, new[] { "src/Core/Engine.cs" }, knownStepIds: new[] { "step:sub:core:kept" }).Graph;

        Assert.Equal(new[] { "step:sub:core:run", "step:sub:core:done", "step:sub:core:no_id" }, graph.Steps.Select(s => s.Id));
        Assert.Equal(new[] { "step:sub:core:run->step:sub:core:done", "step:sub:core:done->step:sub:core:kept" }, graph.Edges.Select(e => e.PairKey));
        var portal = Assert.Single(graph.Portals!);
        Assert.Equal("step:sub:core:run", portal.FromStepId);
        Assert.Equal("step:sub:ui:render", portal.TargetStepId);
    }

    [Fact]
    public void A_map_saved_with_bare_ids_is_rewritten_once_and_two_projects_no_longer_share_an_id()
    {
        var core = Sub("sub:core", new ArchLevel1Graph(
            "sub:core",
            new[] { Step("step:run", "sub:core"), Step("step:done", "sub:core"), Step("step:sub:core:kept", "sub:core") },
            new[] { new ArchStepEdge("edge:step:run->step:done", "step:run", "step:done"), new ArchStepEdge("e7", "step:done", "step:sub:core:kept") },
            Portals: new[] { new ArchExternalPortal("p1", "sub:ui", "step:run", "Ui ▸ Run", FromStepId: "step:done") },
            AllowedDivergenceKeys: new[] { "step:done->step:run" },
            RemovedEdgeKeys: new[] { "step:run->step:done|error" },
            Flows: new[] { new ArchLevel1Flow("flow:sub:core:main", "Main", IsMain: true), new ArchLevel1Flow("flow:sub:core:inner", "Inner", ParentStepId: "step:run") }));
        var ui = Sub("sub:ui", new ArchLevel1Graph("sub:ui", new[] { Step("step:run", "sub:ui") }, Array.Empty<ArchStepEdge>()));
        var record = new WorkspaceArchitectureRecord("ws", null, new[] { core, ui }, Array.Empty<ArchSubsystemEdge>(),
            SelectedNodeIds: new[] { "step:run", "sub:ui", "room:sub:core|flow:sub:core:inner" });

        var migrated = ArchStepIds.Migrate(record);

        var coreGraph = migrated.Subsystems[0].Level1Graph!;
        var uiGraph = migrated.Subsystems[1].Level1Graph!;
        Assert.Equal(new[] { "step:sub:core:run", "step:sub:core:done", "step:sub:core:kept" }, coreGraph.Steps.Select(s => s.Id));
        Assert.Equal(new[] { "step:sub:ui:run" }, uiGraph.Steps.Select(s => s.Id));
        Assert.Equal(new[] { "edge:step:sub:core:run->step:sub:core:done", "e7" }, coreGraph.Edges.Select(e => e.Id));
        Assert.Equal("step:sub:core:done->step:sub:core:kept", coreGraph.Edges[1].PairKey);
        Assert.Equal("step:sub:core:done", coreGraph.Portals![0].FromStepId);
        Assert.Equal("step:sub:ui:run", coreGraph.Portals[0].TargetStepId);
        Assert.Equal(new[] { "step:sub:core:done->step:sub:core:run" }, coreGraph.AllowedDivergenceKeys);
        Assert.Equal(new[] { "step:sub:core:run->step:sub:core:done|error" }, coreGraph.RemovedEdgeKeys);
        Assert.Equal("step:sub:core:run", coreGraph.Flows![1].ParentStepId);
        Assert.Equal(new[] { "step:sub:core:run", "sub:ui", "room:sub:core|flow:sub:core:inner" }, migrated.SelectedNodeIds);

        Assert.Same(migrated, ArchStepIds.Migrate(migrated));
    }

    [Fact]
    public void Two_project_folders_with_one_slug_get_two_ids_and_a_rebuild_keeps_them()
    {
        var map = new WorkspaceSymbolMapPayload(new[]
        {
            new FileSymbolOutline("src/My App/A.cs", new[] { new OutlineSymbol("A", "class", 1, 5) }),
            new FileSymbolOutline("src/My_App/B.cs", new[] { new OutlineSymbol("B", "class", 1, 5) })
        }, WorkspaceRoot: "C:/NoSuchRepo");
        var builder = new DeterministicLevel0Builder();

        var first = builder.Build("ws", map);
        var second = builder.Build("ws", map, first);

        Assert.Equal(2, first.Subsystems.Select(s => s.Id).Distinct(StringComparer.OrdinalIgnoreCase).Count());
        Assert.Equal(first.Subsystems.Select(s => (s.Id, s.RootPath)), second.Subsystems.Select(s => (s.Id, s.RootPath)));
        Assert.Equal(new[] { 1, 1 }, second.Subsystems.Select(s => s.FileCount));
    }

    [Fact]
    public void A_stored_map_whose_two_projects_share_an_id_is_rebuilt_with_two_ids()
    {
        var map = new WorkspaceSymbolMapPayload(new[]
        {
            new FileSymbolOutline("src/My App/A.cs", new[] { new OutlineSymbol("A", "class", 1, 5) }),
            new FileSymbolOutline("src/My_App/B.cs", new[] { new OutlineSymbol("B", "class", 1, 5) })
        }, WorkspaceRoot: "C:/NoSuchRepo");
        var stored = new WorkspaceArchitectureRecord("ws", null, new[]
        {
            new ArchSubsystemNode("sub:src/my_app", "My App", "", new[] { "src/My App/**" }, "src/My App"),
            new ArchSubsystemNode("sub:src/my_app", "My_App", "", new[] { "src/My_App/**" }, "src/My_App")
        }, Array.Empty<ArchSubsystemEdge>());

        var rebuilt = new DeterministicLevel0Builder().Build("ws", map, stored);

        Assert.Equal(2, rebuilt.Subsystems.Select(s => s.Id).Distinct(StringComparer.OrdinalIgnoreCase).Count());
        Assert.Equal(new[] { 1, 1 }, rebuilt.Subsystems.Select(s => s.FileCount));
    }

    private static ArchStepNode Step(string id, string subsystemId) => new(id, subsystemId, id, "Does it.");

    private static ArchSubsystemNode Sub(string id, ArchLevel1Graph graph) =>
        new(id, id, "", new[] { $"{id}/**" }, id, Level1Graph: graph);
}
