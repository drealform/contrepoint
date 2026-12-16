using WonderBuild.Architecture;
using WonderBuild.Core.Ipc;
using WonderBuild.Presentation.Architecture;

namespace WonderBuild.Architecture.Tests.Presentation;

public sealed partial class ArchTabMappingTests : ArchTabTestBase
{
    [Fact]
    public async Task Uncovered_files_the_mapped_steps_use_are_listed_first_and_get_a_cheaper_map_action()
    {
        var map = new WorkspaceSymbolMapPayload(new[]
        {
            new FileSymbolOutline("src/Core/Engine.cs", new[]
            {
                new OutlineSymbol("Engine", "class", 1, 20, new[] { new OutlineSymbol("Run(Pricing pricing)", "method", 3, 10) })
            }),
            new FileSymbolOutline("src/Core/Pricing.cs", new[]
            {
                new OutlineSymbol("Pricing", "class", 1, 20, new[] { new OutlineSymbol("Quote()", "method", 3, 10) })
            }),
            new FileSymbolOutline("src/Core/Audit.cs", new[]
            {
                new OutlineSymbol("Audit", "class", 1, 20, new[] { new OutlineSymbol("Record()", "method", 3, 10) })
            })
        }, WorkspaceRoot: "C:/FakeRepo");
        var (repo, coreId) = await SeedAsync(map, (record, core) => WithLevel1(record, core, new ArchLevel1Graph(
            core,
            new[] { new ArchStepNode("step:sub:src/core:run", core, "Run", "Runs.", Anchors: new[] { new ArchAnchor("src/Core/Engine.cs", "Engine.Run", "method", string.Empty) }) },
            Array.Empty<ArchStepEdge>(),
            MappedFiles: new[] { "src/Core/Engine.cs", "src/Core/Pricing.cs", "src/Core/Audit.cs" })));
        string? sent = null;
        var extraction = new WonderBuild.Architecture.Llm.ArchLevel1ExtractionService((_, _, messages, _, _) =>
        {
            sent = string.Join(" ", messages.Select(m => m.Content));
            return Task.FromException<(string, WonderBuild.Core.Llm.TokenUsageInfo?)>(new InvalidOperationException("stop here"));
        }, new FakePromptCatalog());
        var harness = CreateHarness(enableArchDag: true, repo: repo, extraction: extraction, profile: TestProfile);
        using var vm = harness.ViewModel;
        await vm.RefreshWithSymbolMapAsync(map);

        vm.SelectNode(coreId);

        // Run takes a Pricing: that file is behavior the flow reaches; Audit is reached by nothing mapped.
        var used = CoverageGroup(vm.Inspector, ArchInspectorBuilder.UsedByStepsGroup);
        Assert.Equal(new[] { "Pricing.cs" }, used.Select(l => l.Label));
        Assert.Equal("used by Run", used[0].Detail);
        Assert.Equal(new[] { "Audit.cs" }, CoverageGroup(vm.Inspector, ArchInspectorBuilder.OtherFilesGroup).Select(l => l.Label));

        var labels = vm.Inspector.Actions.Select(a => a.Label).ToList();
        Assert.Contains(labels, l => l.StartsWith(ArchLlmActions.MapCalledLabel + " · 1 (~", StringComparison.Ordinal));
        Assert.Contains(labels, l => l.StartsWith(ArchLlmActions.MapRestLabel + " · 2 (~", StringComparison.Ordinal));

        // The buttons show the name and the estimate apart; the Map section's heading names the model, once.
        var called = vm.Inspector.Actions.Single(a => a.Label.StartsWith(ArchLlmActions.MapCalledLabel, StringComparison.Ordinal));
        Assert.Equal(ArchLlmActions.MapCalledLabel + " · 1", called.Name);
        Assert.Matches(@"^~[\d.]+k?$", called.CostText);
        Assert.Equal(ArchActionSection.Map, called.EffectiveSection);
        var mapGroup = Assert.Single(vm.Inspector.ActionGroups, g => g.Section == ArchActionSection.Map);
        Assert.Equal("Map with TestProfile", mapGroup.Title);
        Assert.DoesNotContain(mapGroup.Actions, a => a.Name.Contains("TestProfile", StringComparison.Ordinal));
        // One order for the inspector and the right-click menu, whose Avoid… (Rules) sits in its section, not at the end.
        var sections = vm.Inspector.ActionGroups.Select(g => g.Section).ToList();
        Assert.Equal(sections.OrderBy(s => s).ToList(), sections);
        var menuOrder = vm.GetNodeActions(coreId).Where(a => a.Label != "Read").Select(a => a.EffectiveSection).ToList();
        Assert.Equal(menuOrder.OrderBy(s => s).ToList(), menuOrder);
        Assert.Contains(vm.GetNodeActions(coreId), a => a.Label == "Avoid…" && a.EffectiveSection == ArchActionSection.Rules);

        // Inside the flow (Level 1, nothing selected): the overview shows the coverage and both actions; the ⋯ menu has
        // them too, with Remap flow.
        vm.ZoomInSubsystem(coreId);
        vm.SelectNode(null);
        Assert.Contains("Steps anchor 1 of 3 files", vm.Inspector.Details);
        Assert.Contains(vm.Inspector.Actions, a => a.Label.StartsWith(ArchLlmActions.MapCalledLabel + " · 1", StringComparison.Ordinal));
        Assert.Contains(vm.Inspector.Actions, a => a.Label.StartsWith(ArchLlmActions.MapRestLabel + " · 2", StringComparison.Ordinal));
        var menu = vm.FollowUpActions.Select(a => a.Label).ToList();
        // A clean flow has no primary action: the follow-ups stand alone as "Map ▾"; ⋯ keeps only actions on the view.
        Assert.Null(vm.PrimaryAction);
        Assert.Equal("Map ▾", vm.FollowUpButtonText);
        Assert.DoesNotContain(vm.MenuActions, a => a.IsPaid);
        Assert.Contains(menu, l => l.StartsWith(ArchLlmActions.MapCalledLabel, StringComparison.Ordinal));
        Assert.Contains(menu, l => l.StartsWith(ArchLlmActions.MapRestLabel, StringComparison.Ordinal));
        Assert.Contains(menu, l => l.StartsWith(ArchLlmActions.RemapFlowLabel, StringComparison.Ordinal));

        // The cheaper call sends only the file the flow reaches.
        await vm.MapRestAsync(coreId, onlyCalled: true);
        Assert.Contains("src/Core/Pricing.cs", sent);
        Assert.DoesNotContain("src/Core/Audit.cs", sent);

        // It failed ("stop here"): the hint names the cheaper call, and Try again sends the called file only again.
        var failure = Assert.Single(vm.Issues, i => i.Kind == ArchIssueKind.LlmFailure);
        Assert.StartsWith("Map the called files of ", failure.Text, StringComparison.Ordinal);
        var retry = Assert.Single(failure.Actions, a => a.Label.StartsWith("Try again: " + ArchLlmActions.MapCalledLabel + " · 1 (~", StringComparison.Ordinal));
        Assert.True(retry.IsPaid);
        sent = null;
        await ((WonderBuild.Presentation.Common.AsyncRelayCommand)retry.Command).ExecuteAsync();
        Assert.Contains("src/Core/Pricing.cs", sent);
        Assert.DoesNotContain("src/Core/Audit.cs", sent);
    }

    [Fact]
    public async Task A_workspace_switch_lets_go_of_the_old_workspaces_call_data_and_reached_files()
    {
        var map = new WorkspaceSymbolMapPayload(new[]
        {
            new FileSymbolOutline("src/Core/Engine.cs", new[]
            {
                new OutlineSymbol("Engine", "class", 1, 20, new[] { new OutlineSymbol("Run(Pricing pricing)", "method", 3, 10) })
            }),
            new FileSymbolOutline("src/Core/Pricing.cs", new[]
            {
                new OutlineSymbol("Pricing", "class", 1, 20, new[] { new OutlineSymbol("Quote()", "method", 3, 10) })
            }),
            new FileSymbolOutline("src/Core/Audit.cs", new[]
            {
                new OutlineSymbol("Audit", "class", 1, 20, new[] { new OutlineSymbol("Record()", "method", 3, 10) })
            })
        }, WorkspaceRoot: "C:/FakeRepo");
        var (repo, coreId) = await SeedAsync(map, (record, core) => WithLevel1(record, core, new ArchLevel1Graph(
            core,
            new[] { new ArchStepNode("step:sub:src/core:run", core, "Run", "Runs.", Anchors: new[] { new ArchAnchor("src/Core/Engine.cs", "Engine.Run", "method", string.Empty) }) },
            Array.Empty<ArchStepEdge>(),
            MappedFiles: new[] { "src/Core/Engine.cs", "src/Core/Pricing.cs", "src/Core/Audit.cs" })));
        var extraction = new WonderBuild.Architecture.Llm.ArchLevel1ExtractionService(
            (_, _, _, _, _) => Task.FromException<(string, WonderBuild.Core.Llm.TokenUsageInfo?)>(new InvalidOperationException("unused")),
            new FakePromptCatalog());
        var harness = CreateHarness(enableArchDag: true, repo: repo, extraction: extraction, profile: TestProfile);
        harness.Peripheral.IsConnected = true;
        harness.Peripheral.SymbolMapSource = _ => Task.FromResult<WorkspaceSymbolMapPayload?>(new WorkspaceSymbolMapPayload(new[]
        {
            new FileSymbolOutline("src/Other/Thing.cs", new[] { new OutlineSymbol("Thing", "class", 1, 20) })
        }, WorkspaceRoot: "C:/FakeRepo"));
        using var vm = harness.ViewModel;
        await vm.RefreshWithSymbolMapAsync(map);
        vm.CacheExactCallEdges(coreId, new[] { new ArchSymbolCallEdge("src/Core/Engine.cs", "Engine.Run", "src/Core/Audit.cs", "Audit.Record", 5) });
        // The project's inspector offers Map the called files: that fills the reached-files cache.
        vm.SelectNode(coreId);
        Assert.True(vm.CachesHold(map, coreId));

        harness.Bridge.WorkspaceKey = "ws-other";
        harness.Bridge.RaiseWorkspaceChanged();
        await WaitForWorkspaceAsync(vm, "ws-other");
        Assert.Equal("ws-other", vm.CurrentArchitecture?.WorkspaceKey);
        Assert.Null(ArchRecordQueries.FindSubsystem(vm.CurrentArchitecture!, coreId));

        // Asked directly: reading the cached edges would itself drop the ones whose stamp changed.
        Assert.False(vm.CachesHold(map, coreId));
    }

    [Fact]
    public async Task A_new_symbol_map_lets_go_of_the_rooms_and_reached_files_built_from_the_old_one()
    {
        static WorkspaceSymbolMapPayload MapOf() => new(new[]
        {
            new FileSymbolOutline("src/Core/Engine.cs", new[]
            {
                new OutlineSymbol("Engine", "class", 1, 20, new[] { new OutlineSymbol("Run(Audit audit)", "method", 3, 10) })
            }),
            new FileSymbolOutline("src/Core/Audit.cs", new[]
            {
                new OutlineSymbol("Audit", "class", 1, 20, new[] { new OutlineSymbol("Record()", "method", 3, 10) })
            })
        }, WorkspaceRoot: "C:/FakeRepo");
        var map = MapOf();
        var (repo, coreId) = await SeedAsync(map, (record, core) => WithLevel1(record, core, new ArchLevel1Graph(
            core,
            new[] { new ArchStepNode("step:sub:src/core:run", core, "Run", "Runs.", Anchors: new[] { new ArchAnchor("src/Core/Engine.cs", "Engine.Run", "method", string.Empty) }) },
            Array.Empty<ArchStepEdge>(),
            MappedFiles: new[] { "src/Core/Engine.cs", "src/Core/Audit.cs" })));
        var extraction = new WonderBuild.Architecture.Llm.ArchLevel1ExtractionService(
            (_, _, _, _, _) => Task.FromException<(string, WonderBuild.Core.Llm.TokenUsageInfo?)>(new InvalidOperationException("unused")),
            new FakePromptCatalog());
        var harness = CreateHarness(enableArchDag: true, repo: repo, extraction: extraction, profile: TestProfile);
        using var vm = harness.ViewModel;
        await vm.RefreshWithSymbolMapAsync(map);
        vm.CacheExactCallEdges(coreId, new[] { new ArchSymbolCallEdge("src/Core/Engine.cs", "Engine.Run", "src/Core/Audit.cs", "Audit.Record", 5) });
        vm.SelectNode(coreId);
        Assert.True(vm.MapCachesHold(map));
        // Nothing redraws the project after this, so nothing would replace its cache entries.
        vm.SelectNode(null);

        await vm.RefreshWithSymbolMapAsync(MapOf());

        Assert.False(vm.MapCachesHold(map));
    }

    [Fact]
    public async Task The_called_files_follow_new_call_data_although_they_are_kept_between_redraws()
    {
        var map = new WorkspaceSymbolMapPayload(new[]
        {
            new FileSymbolOutline("src/Core/Engine.cs", new[]
            {
                new OutlineSymbol("Engine", "class", 1, 20, new[] { new OutlineSymbol("Run(Pricing pricing)", "method", 3, 10) })
            }),
            new FileSymbolOutline("src/Core/Pricing.cs", new[]
            {
                new OutlineSymbol("Pricing", "class", 1, 20, new[] { new OutlineSymbol("Quote()", "method", 3, 10) })
            }),
            new FileSymbolOutline("src/Core/Audit.cs", new[]
            {
                new OutlineSymbol("Audit", "class", 1, 20, new[] { new OutlineSymbol("Record()", "method", 3, 10) })
            })
        }, WorkspaceRoot: "C:/FakeRepo");
        var (repo, coreId) = await SeedAsync(map, (record, core) => WithLevel1(record, core, new ArchLevel1Graph(
            core,
            new[] { new ArchStepNode("step:sub:src/core:run", core, "Run", "Runs.", Anchors: new[] { new ArchAnchor("src/Core/Engine.cs", "Engine.Run", "method", string.Empty) }) },
            Array.Empty<ArchStepEdge>(),
            MappedFiles: new[] { "src/Core/Engine.cs", "src/Core/Pricing.cs", "src/Core/Audit.cs" })));
        var extraction = new WonderBuild.Architecture.Llm.ArchLevel1ExtractionService(
            (_, _, _, _, _) => Task.FromException<(string, WonderBuild.Core.Llm.TokenUsageInfo?)>(new InvalidOperationException("unused")),
            new FakePromptCatalog());
        var harness = CreateHarness(enableArchDag: true, repo: repo, extraction: extraction, profile: TestProfile);
        using var vm = harness.ViewModel;
        await vm.RefreshWithSymbolMapAsync(map);

        vm.SelectNode(coreId);
        Assert.Contains(vm.Inspector.Actions, a => a.Label.StartsWith(ArchLlmActions.MapCalledLabel + " · 1 (~", StringComparison.Ordinal));
        vm.SelectNode(null);
        vm.SelectNode(coreId);
        Assert.Contains(vm.Inspector.Actions, a => a.Label.StartsWith(ArchLlmActions.MapCalledLabel + " · 1 (~", StringComparison.Ordinal));

        // The editor's call data now has Run calling into Audit: both uncovered files are reached, so Map the called
        // files is the same call as Map the rest and is no longer offered.
        vm.CacheExactCallEdges(coreId, new[] { new ArchSymbolCallEdge("src/Core/Engine.cs", "Engine.Run", "src/Core/Audit.cs", "Audit.Record", 5) });
        vm.SelectNode(null);
        vm.SelectNode(coreId);

        Assert.Equal(new[] { "Audit.cs", "Pricing.cs" }, CoverageGroup(vm.Inspector, ArchInspectorBuilder.UsedByStepsGroup).Select(l => l.Label));
        Assert.Empty(CoverageGroup(vm.Inspector, ArchInspectorBuilder.OtherFilesGroup));
        Assert.DoesNotContain(vm.Inspector.Actions, a => a.Label.StartsWith(ArchLlmActions.MapCalledLabel, StringComparison.Ordinal));
        Assert.Contains(vm.Inspector.Actions, a => a.Label.StartsWith(ArchLlmActions.MapRestLabel + " · 2 (~", StringComparison.Ordinal));
    }
}
