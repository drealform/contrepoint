using WonderBuild.Architecture;
using WonderBuild.Architecture.Llm;
using WonderBuild.Core.Ipc;
using WonderBuild.Core.Llm;
using WonderBuild.Presentation.Architecture;
using WonderBuild.Presentation.Common;

namespace WonderBuild.Architecture.Tests.Presentation;

/// <summary>Map the rest: the files no step covers become new flows beside the mapped ones.</summary>
public sealed partial class ArchTabMappingTests : ArchTabTestBase
{
    private static WorkspaceSymbolMapPayload RestMap() => new(new[]
    {
        new FileSymbolOutline("src/Core/Engine.cs", new[]
        {
            new OutlineSymbol("Engine", "class", 1, 20, new[] { new OutlineSymbol("Run()", "method", 3, 10) })
        }),
        new FileSymbolOutline("src/Core/Exporter.cs", new[]
        {
            new OutlineSymbol("Exporter", "class", 1, 20, new[] { new OutlineSymbol("Export()", "method", 3, 10), new OutlineSymbol("Write()", "method", 11, 18) })
        })
    }, WorkspaceRoot: "C:/FakeRepo");

    private const string RestAnswer = """
        ```json
        {
          "steps": [
            {
              "id": "step:sub:src/core:export", "title": "Export the report", "behaviorSummary": "Writes the report.", "kind": "Boundary",
              "flow": "Export report",
              "anchors": [ { "relativeFilePath": "src/Core/Exporter.cs", "symbolPath": "Exporter.Export" } ]
            },
            {
              "id": "step:sub:src/core:write", "title": "Write the file", "behaviorSummary": "Writes it to disk.", "kind": "Boundary",
              "flow": "Export report",
              "anchors": [ { "relativeFilePath": "src/Core/Exporter.cs", "symbolPath": "Exporter.Write" } ]
            },
            {
              "id": "step:sub:src/core:close", "title": "Close the report", "behaviorSummary": "Closes it.", "kind": "Step",
              "flow": "Export report",
              "anchors": [ { "relativeFilePath": "src/Core/Exporter.cs", "symbolPath": "Exporter" } ]
            },
            {
              "id": "step:sub:src/core:again", "title": "Run again", "behaviorSummary": "Anchored in covered code: dropped.", "kind": "Step",
              "flow": "Export report",
              "anchors": [ { "relativeFilePath": "src/Core/Engine.cs", "symbolPath": "Engine.Run" } ]
            }
          ],
          "edges": [ { "sourceStepId": "step:sub:src/core:export", "targetStepId": "step:sub:src/core:run" }, { "sourceStepId": "step:sub:src/core:export", "targetStepId": "step:sub:src/core:write" }, { "sourceStepId": "step:sub:src/core:write", "targetStepId": "step:sub:src/core:close" } ],
          "portals": []
        }
        ```
        """;

    [Fact]
    public async Task Map_the_rest_maps_only_the_files_no_step_covers_into_a_new_flow_and_keeps_the_mapped_steps()
    {
        var map = RestMap();
        var (repo, coreId) = await SeedAsync(map, (record, core) => WithLevel1(record, core, new ArchLevel1Graph(
            core,
            new[] { new ArchStepNode("step:sub:src/core:run", core, "Run", "Runs.", Anchors: new[] { new ArchAnchor("src/Core/Engine.cs", "Engine.Run", "method", string.Empty) }, SavedX: 10, SavedY: 20) },
            Array.Empty<ArchStepEdge>(),
            MappedFiles: new[] { "src/Core/Engine.cs", "src/Core/Exporter.cs" },
            LayoutVersion: ArchLevel1Layout.Version)));

        string? sentPrompt = null;
        var extraction = new ArchLevel1ExtractionService((_, _, messages, _, _) =>
        {
            sentPrompt = string.Join("\n", messages.Select(m => m.Content));
            return Task.FromResult<(string, TokenUsageInfo?)>((RestAnswer, null));
        }, new FakePromptCatalog());
        var harness = CreateHarness(enableArchDag: true, repo: repo, extraction: extraction, profile: TestProfile);
        using var vm = harness.ViewModel;
        await vm.RefreshWithSymbolMapAsync(map);

        vm.SelectNode(coreId);
        var action = vm.Inspector.Actions.Single(a => a.Label.StartsWith(ArchLlmActions.MapRestLabel + " · 1 (~", StringComparison.Ordinal));
        Assert.True(action.IsPaid);

        await ((AsyncRelayCommand)action.Command).ExecuteAsync();

        // Only the uncovered file's outline is sent; the mapped steps go by id and title, so the model can link to them.
        Assert.NotNull(sentPrompt);
        Assert.Contains("src/Core/Exporter.cs", sentPrompt);
        Assert.DoesNotContain("src/Core/Engine.cs", sentPrompt);
        Assert.Contains("- step:run · Run", sentPrompt);

        var flow = vm.CurrentArchitecture!.Subsystems.Single(s => s.Id == coreId).Level1Graph!;
        // The mapped step is untouched; the step anchored in covered code is dropped.
        Assert.Equal(new[] { "step:sub:src/core:run", "step:sub:src/core:export", "step:sub:src/core:write", "step:sub:src/core:close" }, flow.Steps.Select(s => s.Id));
        var run = flow.Steps[0];
        Assert.Equal((10.0, 20.0), (run.SavedX!.Value, run.SavedY!.Value));
        // The first map becomes "Main flow", the new steps their own flow, linked to the mapped step.
        Assert.Equal(new[] { "Main flow", "Export report" }, flow.SafeFlows.Select(f => f.Title));
        Assert.Equal(flow.SafeFlows[0].Id, run.FlowId);
        Assert.Equal(flow.SafeFlows[1].Id, flow.Steps[1].FlowId);
        Assert.Contains(flow.Edges, e => e.SourceStepId == "step:sub:src/core:export" && e.TargetStepId == "step:sub:src/core:run");
        Assert.StartsWith("Added 3 steps to ", vm.StatusMessage);
        Assert.EndsWith("Showing 'Export report'.", vm.StatusMessage);

        // The view opens on the new flow, and its steps get a lane of their own under the mapped ones (left-aligned
        // with them), not a column beside them.
        Assert.Equal("Export report", vm.Breadcrumb.Last().Label);
        var placedExport = vm.CurrentArchitecture!.Subsystems.Single(s => s.Id == coreId).Level1Graph!.Steps.Single(s => s.Id == "step:sub:src/core:export");
        Assert.Equal(10.0, placedExport.SavedX);
        Assert.True(placedExport.SavedY >= 20 + ArchLevel1Layout.StepCardHeight + ArchLevel1Layout.LaneGap);

        // Covered now: no Map the rest left.
        vm.SelectNode(coreId);
        Assert.DoesNotContain(vm.Inspector.Actions, a => a.Label.StartsWith(ArchLlmActions.MapRestLabel, StringComparison.Ordinal));
    }

    [Fact]
    public async Task Map_the_rest_with_no_step_in_the_answer_is_not_retried_and_adds_nothing()
    {
        var map = RestMap();
        var (repo, coreId) = await SeedAsync(map, (record, core) => WithLevel1(record, core, new ArchLevel1Graph(
            core,
            new[] { new ArchStepNode("step:sub:src/core:run", core, "Run", "Runs.", Anchors: new[] { new ArchAnchor("src/Core/Engine.cs", "Engine.Run", "method", string.Empty) }) },
            Array.Empty<ArchStepEdge>(),
            MappedFiles: new[] { "src/Core/Engine.cs", "src/Core/Exporter.cs" })));
        int calls = 0;
        var extraction = new ArchLevel1ExtractionService((_, _, _, _, _) =>
        {
            calls++;
            return Task.FromResult<(string, TokenUsageInfo?)>(("""{"steps":[],"edges":[],"portals":[]}""", null));
        }, new FakePromptCatalog());
        var harness = CreateHarness(enableArchDag: true, repo: repo, extraction: extraction, profile: TestProfile);
        using var vm = harness.ViewModel;
        await vm.RefreshWithSymbolMapAsync(map);

        await vm.MapRestAsync(coreId);

        Assert.Equal(1, calls);
        var flow = vm.CurrentArchitecture!.Subsystems.Single(s => s.Id == coreId).Level1Graph!;
        Assert.Equal(new[] { "step:sub:src/core:run" }, flow.Steps.Select(s => s.Id));
        Assert.Null(flow.Flows);
        Assert.Contains("src/Core/Exporter.cs", flow.MappedFiles!);
        Assert.DoesNotContain(vm.Issues, i => i.Kind == ArchIssueKind.LlmFailure);
        Assert.StartsWith("The model found no behavior worth a step in the 1 file", vm.StatusMessage);

        // The file is remembered as checked: Map the rest is not offered for it again while its outline stays.
        Assert.Equal("src/Core/Exporter.cs", Assert.Single(flow.NoStepFiles!).RelativeFilePath);
        vm.SelectNode(coreId);
        Assert.DoesNotContain(vm.Inspector.Actions, a => a.Label.StartsWith(ArchLlmActions.MapRestLabel, StringComparison.Ordinal));

        // A new method in it changes its outline: offered again.
        var changed = new WorkspaceSymbolMapPayload(new[]
        {
            map.Outlines[0],
            new FileSymbolOutline("src/Core/Exporter.cs", new[]
            {
                new OutlineSymbol("Exporter", "class", 1, 30, new[]
                {
                    new OutlineSymbol("Export()", "method", 3, 10), new OutlineSymbol("Write()", "method", 11, 18), new OutlineSymbol("Flush()", "method", 19, 25)
                })
            })
        }, WorkspaceRoot: "C:/FakeRepo");
        await vm.RefreshWithSymbolMapAsync(changed);
        vm.SelectNode(coreId);
        Assert.Contains(vm.Inspector.Actions, a => a.Label.StartsWith(ArchLlmActions.MapRestLabel + " · 1 (~", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Map_the_rest_puts_new_steps_too_few_for_a_room_together_in_the_mapped_flow_they_link_to_and_says_so()
    {
        var map = RestMap();
        var (repo, coreId) = await SeedAsync(map, (record, core) => WithLevel1(record, core, new ArchLevel1Graph(
            core,
            new[]
            {
                new ArchStepNode("step:sub:src/core:run", core, "Run", "Runs.", Anchors: new[] { new ArchAnchor("src/Core/Engine.cs", "Engine.Run", "method", string.Empty) }, FlowId: "flow:main"),
                new ArchStepNode("step:sub:src/core:stop", core, "Stop", "Stops.", Anchors: new[] { new ArchAnchor("src/Core/Engine.cs", "Engine.Stop", "method", string.Empty) }, FlowId: "flow:side")
            },
            new[] { new ArchStepEdge("edge:run->stop", "step:sub:src/core:run", "step:sub:src/core:stop") },
            MappedFiles: new[] { "src/Core/Engine.cs", "src/Core/Exporter.cs" },
            Flows: new[] { new ArchLevel1Flow("flow:main", "Main", IsMain: true), new ArchLevel1Flow("flow:side", "Side") })));
        const string lone = """
            {
              "steps": [ { "id": "step:sub:src/core:export", "title": "Export", "behaviorSummary": "Exports.", "kind": "Step", "flow": "Export report",
                           "anchors": [ { "relativeFilePath": "src/Core/Exporter.cs", "symbolPath": "Exporter.Export" } ] },
                         { "id": "step:sub:src/core:write", "title": "Write", "behaviorSummary": "Writes.", "kind": "Step", "flow": "Export report",
                           "anchors": [ { "relativeFilePath": "src/Core/Exporter.cs", "symbolPath": "Exporter.Write" } ] } ],
              "edges": [ { "sourceStepId": "step:sub:src/core:stop", "targetStepId": "step:sub:src/core:export" }, { "sourceStepId": "step:sub:src/core:export", "targetStepId": "step:sub:src/core:write" } ],
              "portals": []
            }
            """;
        var extraction = new ArchLevel1ExtractionService((_, _, _, _, _) =>
            Task.FromResult<(string, TokenUsageInfo?)>((lone, null)), new FakePromptCatalog());
        var harness = CreateHarness(enableArchDag: true, repo: repo, extraction: extraction, profile: TestProfile);
        using var vm = harness.ViewModel;
        await vm.RefreshWithSymbolMapAsync(map);

        await vm.MapRestAsync(coreId);

        var flow = vm.CurrentArchitecture!.Subsystems.Single(s => s.Id == coreId).Level1Graph!;
        // No two-step room: both steps join, together, the flow of the mapped step one of them links to.
        Assert.Equal(new[] { "Main", "Side" }, flow.SafeFlows.Select(f => f.Title));
        Assert.Equal("flow:side", flow.Steps.Single(s => s.Id == "step:sub:src/core:export").FlowId);
        Assert.Equal("flow:side", flow.Steps.Single(s => s.Id == "step:sub:src/core:write").FlowId);
        Assert.Contains("2 steps joined the flow they link to: too few for a room (at least 3).", vm.StatusMessage);
        Assert.Equal("Side", vm.Breadcrumb.Last().Label);
        Assert.Equal("step:sub:src/core:export", vm.SelectedNodeId);
    }

    [Fact]
    public async Task An_edit_made_while_map_the_rest_runs_is_kept()
    {
        var map = new WorkspaceSymbolMapPayload(RestMap().Outlines.Append(new FileSymbolOutline("src/Core/Helper.cs", new[]
        {
            new OutlineSymbol("Helper", "class", 1, 20, new[] { new OutlineSymbol("Help()", "method", 3, 10) })
        })).ToList(), WorkspaceRoot: "C:/FakeRepo");
        var (repo, coreId) = await SeedAsync(map, (record, core) => WithLevel1(record, core, new ArchLevel1Graph(
            core,
            new[] { new ArchStepNode("step:sub:src/core:run", core, "Run", "Runs.", Anchors: new[] { new ArchAnchor("src/Core/Engine.cs", "Engine.Run", "method", string.Empty) }) },
            Array.Empty<ArchStepEdge>(),
            MappedFiles: new[] { "src/Core/Engine.cs", "src/Core/Exporter.cs" })));
        IArchNodeActions? actions = null;
        var extraction = new ArchLevel1ExtractionService((_, _, _, _, _) =>
        {
            // While the model runs, the user marks the new Helper.cs as not part of the flow.
            actions!.MarkFilesNotInFlow(coreId, new[] { "src/Core/Helper.cs" });
            return Task.FromResult<(string, TokenUsageInfo?)>((RestAnswer, null));
        }, new FakePromptCatalog());
        var harness = CreateHarness(enableArchDag: true, repo: repo, extraction: extraction, profile: TestProfile);
        using var vm = harness.ViewModel;
        actions = vm;
        await vm.RefreshWithSymbolMapAsync(map);

        await vm.MapRestAsync(coreId);

        var flow = vm.CurrentArchitecture!.Subsystems.Single(s => s.Id == coreId).Level1Graph!;
        Assert.Equal(new[] { "step:sub:src/core:run", "step:sub:src/core:export", "step:sub:src/core:write", "step:sub:src/core:close" }, flow.Steps.Select(s => s.Id));
        Assert.Contains("src/Core/Helper.cs", flow.MappedFiles!);
    }

    [Fact]
    public async Task A_failed_map_the_rest_keeps_the_flow_and_offers_try_again()
    {
        var map = RestMap();
        var (repo, coreId) = await SeedAsync(map, (record, core) => WithLevel1(record, core, new ArchLevel1Graph(
            core,
            new[] { new ArchStepNode("step:sub:src/core:run", core, "Run", "Runs.", Anchors: new[] { new ArchAnchor("src/Core/Engine.cs", "Engine.Run", "method", string.Empty) }) },
            Array.Empty<ArchStepEdge>(),
            MappedFiles: new[] { "src/Core/Engine.cs", "src/Core/Exporter.cs" })));
        var extraction = new ArchLevel1ExtractionService((_, _, _, _, _) =>
            Task.FromException<(string, TokenUsageInfo?)>(new InvalidOperationException("model unavailable")), new FakePromptCatalog());
        var harness = CreateHarness(enableArchDag: true, repo: repo, extraction: extraction, profile: TestProfile);
        using var vm = harness.ViewModel;
        await vm.RefreshWithSymbolMapAsync(map);

        await vm.MapRestAsync(coreId);

        Assert.Equal(new[] { "step:sub:src/core:run" }, vm.CurrentArchitecture!.Subsystems.Single(s => s.Id == coreId).Level1Graph!.Steps.Select(s => s.Id));
        Assert.Contains("Map the rest of", vm.Issues[0].Text, StringComparison.Ordinal);
        Assert.Contains(vm.Issues[0].Actions, a => a.Label.StartsWith("Try again: " + ArchLlmActions.MapRestLabel + " · 1 (~", StringComparison.Ordinal) && a.IsPaid);
    }
}
