using WonderBuild.Architecture;
using WonderBuild.Architecture.Llm;
using WonderBuild.Core.Ipc;
using WonderBuild.Core.Llm;
using WonderBuild.Presentation.Architecture;
using WonderBuild.Presentation.Architecture.Graph;

namespace WonderBuild.Architecture.Tests.Presentation;

/// <summary>The header's Stop for a running model call, and how a redraw of the same map is recognised (ArchCardKey).</summary>
public sealed class ArchTabStopAndRedrawTests : ArchTabTestBase
{
    [Fact]
    public async Task Stop_cancels_a_running_map_call_saves_nothing_and_reports_no_failure()
    {
        var map = CreateSampleSymbolMap();
        var (repo, coreId) = await SeedAsync(map, (record, core) => WithLevel1(record, core, new ArchLevel1Graph(
            core,
            new[] { new ArchStepNode("step:sub:src/core:run", core, "Run", "Runs.", Anchors: new[] { new ArchAnchor("src/Core/Engine.cs", "Engine.Run", "method", string.Empty) }) },
            Array.Empty<ArchStepEdge>())));
        var asked = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var extraction = new ArchLevel1ExtractionService(async (_, _, _, _, ct) =>
        {
            asked.TrySetResult();
            await Task.Delay(Timeout.Infinite, ct);
            return (string.Empty, null);
        }, new FakePromptCatalog());
        var harness = CreateHarness(enableArchDag: true, repo: repo, extraction: extraction, profile: TestProfile);
        using var vm = harness.ViewModel;
        await vm.RefreshWithSymbolMapAsync(map);

        var mapping = vm.MapLevel1Async(coreId);
        await asked.Task.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.True(vm.IsModelBusy);

        vm.StopModelCallCommand.Execute(null);
        await mapping.WaitAsync(TimeSpan.FromSeconds(10));

        Assert.False(vm.IsModelBusy);
        Assert.Equal(new[] { "step:sub:src/core:run" }, vm.CurrentArchitecture!.Subsystems.Single(s => s.Id == coreId).Level1Graph!.Steps.Select(s => s.Id));
        Assert.StartsWith("Stopped: Remap flow for", vm.StatusMessage, StringComparison.Ordinal);
        Assert.DoesNotContain(vm.Issues, issue => issue.Text.Contains("Remap flow for", StringComparison.Ordinal));
    }

    [Fact]
    public async Task A_failure_while_a_stop_is_pending_is_reported_as_a_failure_not_as_stopped()
    {
        var map = CreateSampleSymbolMap();
        var (repo, coreId) = await SeedRemappableAsync(map);
        var asked = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var extraction = new ArchLevel1ExtractionService(async (_, _, _, _, _) =>
        {
            asked.TrySetResult();
            await release.Task; // the provider ignores the Stop and fails on its own
            throw new InvalidOperationException("The provider broke.");
        }, new FakePromptCatalog());
        var harness = CreateHarness(enableArchDag: true, repo: repo, extraction: extraction, profile: TestProfile);
        using var vm = harness.ViewModel;
        await vm.RefreshWithSymbolMapAsync(map);

        var mapping = vm.MapLevel1Async(coreId);
        await asked.Task.WaitAsync(TimeSpan.FromSeconds(10));
        vm.StopModelCallCommand.Execute(null);
        release.SetResult();
        await mapping.WaitAsync(TimeSpan.FromSeconds(10));

        Assert.False(vm.IsModelBusy);
        Assert.DoesNotContain("Stopped", vm.StatusMessage ?? string.Empty, StringComparison.Ordinal);
        Assert.StartsWith("Remap flow for", vm.StatusMessage, StringComparison.Ordinal);
        Assert.Contains("failed: The provider broke.", vm.StatusMessage, StringComparison.Ordinal);
        Assert.Contains(vm.Issues, issue => issue.Text.Contains("Remap flow for", StringComparison.Ordinal));
    }

    [Fact]
    public async Task The_app_closing_during_a_map_call_is_neither_stopped_nor_a_failure()
    {
        var map = CreateSampleSymbolMap();
        var (repo, coreId) = await SeedRemappableAsync(map);
        var asked = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var extraction = new ArchLevel1ExtractionService(async (_, _, _, _, ct) =>
        {
            asked.TrySetResult();
            await Task.Delay(Timeout.Infinite, ct);
            return (string.Empty, null);
        }, new FakePromptCatalog());
        var harness = CreateHarness(enableArchDag: true, repo: repo, extraction: extraction, profile: TestProfile);
        using var vm = harness.ViewModel;
        await vm.RefreshWithSymbolMapAsync(map);
        using var appClosing = new CancellationTokenSource();

        var mapping = vm.MapLevel1Async(coreId, appClosing.Token);
        await asked.Task.WaitAsync(TimeSpan.FromSeconds(10));
        appClosing.Cancel();
        await mapping.WaitAsync(TimeSpan.FromSeconds(10));

        Assert.False(vm.IsModelBusy);
        Assert.Equal(new[] { "step:sub:src/core:run" }, vm.CurrentArchitecture!.Subsystems.Single(s => s.Id == coreId).Level1Graph!.Steps.Select(s => s.Id));
        Assert.DoesNotContain("Stopped", vm.StatusMessage ?? string.Empty, StringComparison.Ordinal);
        Assert.DoesNotContain("failed", vm.StatusMessage ?? string.Empty, StringComparison.Ordinal);
        Assert.DoesNotContain(vm.Issues, issue => issue.Text.Contains("Remap flow for", StringComparison.Ordinal));
    }

    // A project whose flow is mapped already, so a Map flow on it is a Remap.
    private Task<(SpyArchRepo Repo, string CoreId)> SeedRemappableAsync(WorkspaceSymbolMapPayload map) =>
        SeedAsync(map, (record, core) => WithLevel1(record, core, new ArchLevel1Graph(
            core,
            new[] { new ArchStepNode("step:sub:src/core:run", core, "Run", "Runs.", Anchors: new[] { new ArchAnchor("src/Core/Engine.cs", "Engine.Run", "method", string.Empty) }) },
            Array.Empty<ArchStepEdge>())));

    [Fact]
    public void Stop_with_no_model_call_running_does_nothing()
    {
        var harness = CreateHarness(enableArchDag: true);
        using var vm = harness.ViewModel;

        vm.StopModelCallCommand.Execute(null);

        Assert.False(vm.IsModelBusy);
    }

    [Fact]
    public async Task A_redraw_of_the_same_view_has_the_same_cards_as_new_vertices_and_one_card_less_does_not()
    {
        var map = CreateSampleSymbolMap();
        var (repo, _) = await SeedAsync(map, (record, _) => record);
        var harness = CreateHarness(enableArchDag: true, repo: repo);
        using var vm = harness.ViewModel;
        await vm.RefreshWithSymbolMapAsync(map);
        var shown = vm.ArchitectureGraph!.Vertices.ToList();
        Assert.Contains(shown, v => ArchCardKey.For(v) != null);

        vm.ShowAllLinksCommand.Execute(null); // redraws the same view
        var redrawn = vm.ArchitectureGraph!.Vertices.ToList();

        Assert.DoesNotContain(redrawn, shown.Contains); // new vertices...
        Assert.True(ArchCardKey.SameCards(shown, redrawn)); // ...for the same cards
        Assert.False(ArchCardKey.SameCards(shown, redrawn.Skip(1)));
        Assert.False(ArchCardKey.SameCards(Array.Empty<WonderBuild.Presentation.Staging.ViewModels.Graph.IStagingVertex>(),
            Array.Empty<WonderBuild.Presentation.Staging.ViewModels.Graph.IStagingVertex>()));
    }
}
