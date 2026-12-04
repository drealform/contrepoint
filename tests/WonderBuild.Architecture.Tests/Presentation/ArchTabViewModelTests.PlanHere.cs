using WonderBuild.Architecture;
using WonderBuild.Core.Ipc;
using WonderBuild.Presentation.Architecture;

namespace WonderBuild.Architecture.Tests.Presentation;

public sealed partial class ArchTabViewModelTests
{
    [Fact]
    public async Task Plan_here_and_Task_here_show_on_a_project_and_a_step_and_focus_the_next_run_without_pinning()
    {
        var map = CreateSampleSymbolMap();
        var (repo, coreId) = await SeedAsync(map, (record, core) => WithLevel1(record, core, new ArchLevel1Graph(
            core,
            new[] { new ArchStepNode("step:run", core, "Run engine", "Runs.", Anchors: new[] { new ArchAnchor("src/Core/Engine.cs", "Engine", "class", string.Empty) }) },
            Array.Empty<ArchStepEdge>())));
        var harness = CreateHarness(enableArchDag: true, repo: repo);
        using var vm = harness.ViewModel;
        await vm.RefreshWithSymbolMapAsync(map);
        bool jumped = false;
        vm.JumpToStagingRequested += () => jumped = true;

        vm.SelectNode(coreId);
        var labels = vm.Inspector.Actions.Select(a => a.Label).ToList();
        Assert.Contains(ArchInspectorBuilder.PlanHereLabel, labels);
        Assert.Contains(ArchInspectorBuilder.TaskHereLabel, labels);

        vm.Inspector.Actions.Single(a => a.Label == ArchInspectorBuilder.PlanHereLabel).Command.Execute(null);
        Assert.True(harness.Bridge.PlanHandoffCalled);
        Assert.False(harness.Bridge.TaskHandoffCalled);
        Assert.Equal(new[] { coreId }, harness.Bridge.LastFocusIds);
        Assert.Null(harness.Bridge.LastSuggestedPrompt);
        Assert.True(jumped);
        Assert.EndsWith("· type the request", vm.StatusMessage);
        Assert.StartsWith("Plan focused on ", vm.StatusMessage);
        // Focus is one-shot and never written to the record.
        Assert.Empty(vm.CurrentArchitecture!.SelectedNodeIds ?? Array.Empty<string>());

        vm.ZoomInSubsystem(coreId);
        vm.SelectNode("step:run");
        vm.Inspector.Actions.Single(a => a.Label == ArchInspectorBuilder.TaskHereLabel).Command.Execute(null);
        Assert.True(harness.Bridge.TaskHandoffCalled);
        Assert.Equal(new[] { "step:run" }, harness.Bridge.LastFocusIds);
        Assert.Contains("▸ Run engine", vm.StatusMessage);
    }

    [Fact]
    public async Task Plan_here_is_not_offered_on_foundations_or_test_suites()
    {
        var map = CreateSampleSymbolMap();
        var (repo, coreId) = await SeedAsync(map, (record, _) => record);
        var harness = CreateHarness(enableArchDag: true, repo: repo);
        using var vm = harness.ViewModel;
        await vm.RefreshWithSymbolMapAsync(map);

        string testsId = vm.CurrentArchitecture!.Subsystems.First(s => s.Tier == ArchSubsystemTier.TestSuite).Id;
        vm.SelectNode(testsId);
        Assert.DoesNotContain(vm.Inspector.Actions, a => a.Label == ArchInspectorBuilder.PlanHereLabel);

        vm.ToggleFoundationTier(coreId);
        vm.SelectNode(coreId);
        Assert.DoesNotContain(vm.Inspector.Actions, a => a.Label == ArchInspectorBuilder.PlanHereLabel || a.Label == ArchInspectorBuilder.TaskHereLabel);
    }
}
