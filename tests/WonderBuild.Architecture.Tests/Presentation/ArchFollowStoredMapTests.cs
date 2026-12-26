using WonderBuild.Architecture.Level0;
using WonderBuild.Core.Ipc;

namespace WonderBuild.Architecture.Tests.Presentation;

/// <summary>What is pinned on the workspace's map holds for runs before the Architecture tab was opened, as in the terminal, which has none.</summary>
public sealed class ArchFollowStoredMapTests : ArchTabTestBase
{
    private static WorkspaceArchitectureRecord Map(string workspace, params string[] pins) => new(
        workspace, "C:/FakeRepo", [new ArchSubsystemNode("sub:core", "Core", "s", ["src/Core/**"], "src/Core")], [], SelectedNodeIds: pins);

    [Fact]
    public async Task The_stored_maps_pins_hold_without_the_tab_and_follow_the_workspace()
    {
        var repo = new SpyArchRepo();
        await repo.SaveArchitectureAsync(Map("ws-test", "sub:core"));
        var harness = CreateHarness(enableArchDag: true, repo: repo);
        using var vm = harness.ViewModel;
        Assert.Empty(harness.Bridge.PinnedArchNodeIds);

        await vm.FollowStoredMapAsync();
        Assert.Equal(["sub:core"], harness.Bridge.PinnedArchNodeIds);
        Assert.Null(harness.Bridge.LastSymbolMap); // the map is read, not built

        harness.Bridge.WorkspaceKey = "ws-without-a-map";
        await vm.FollowStoredMapAsync();
        Assert.Empty(harness.Bridge.PinnedArchNodeIds);

        // A switch the editor reports is followed too; a pin taken away in the terminal is saved for the other apps.
        harness.Bridge.WorkspaceKey = "ws-test";
        harness.Bridge.RaiseWorkspaceChanged();
        for (int i = 0; i < 3000 && harness.Bridge.PinnedArchNodeIds.Count == 0; i++) await Task.Delay(10);
        Assert.Equal(["sub:core"], harness.Bridge.PinnedArchNodeIds);
        harness.Bridge.RaiseHostChange([], ArchNodeScopeMode.Seeded);
        await vm.FlushPendingSavesAsync();
        Assert.Empty((await repo.GetArchitectureAsync("ws-test"))!.SelectedNodeIds!);
        Assert.Null(await repo.GetArchitectureAsync("ws-without-a-map"));
    }

    [Fact]
    public async Task Opening_the_tab_after_that_builds_the_map_once_and_keeps_the_pins()
    {
        var repo = new SpyArchRepo();
        await repo.SaveArchitectureAsync(Map("ws-test", "sub:core"));
        var harness = CreateHarness(enableArchDag: true, repo: repo);
        using var vm = harness.ViewModel;
        harness.Peripheral.IsConnected = true;
        harness.Peripheral.SymbolMapSource = _ => Task.FromResult<WorkspaceSymbolMapPayload?>(CreateSampleSymbolMap());
        await vm.FollowStoredMapAsync();
        Assert.Equal(0, harness.Peripheral.SymbolMapCalls);

        await vm.EnsureLoadedAsync();
        Assert.Equal(1, harness.Peripheral.SymbolMapCalls);
        string pinned = Assert.Single(harness.Bridge.PinnedArchNodeIds);
        Assert.Contains(vm.CurrentArchitecture!.Subsystems, s => s.Id == pinned);

        await vm.FollowStoredMapAsync(); // the tab's own map is newer than the stored one
        Assert.Equal(1, harness.Peripheral.SymbolMapCalls);

        // A switch now builds the other workspace's map, not only reads the stored one.
        harness.Bridge.WorkspaceKey = "ws-other";
        harness.Bridge.RaiseWorkspaceChanged();
        for (int i = 0; i < 3000 && harness.Peripheral.SymbolMapCalls < 2; i++) await Task.Delay(10);
        Assert.Equal(2, harness.Peripheral.SymbolMapCalls);
    }

    [Fact]
    public async Task While_the_tab_loads_its_map_nothing_is_read_twice()
    {
        var harness = CreateHarness(enableArchDag: true);
        using var vm = harness.ViewModel;
        var answer = new TaskCompletionSource<WorkspaceSymbolMapPayload?>(TaskCreationOptions.RunContinuationsAsynchronously);
        harness.Peripheral.IsConnected = true;
        harness.Peripheral.SymbolMapSource = _ => answer.Task;
        var loading = vm.EnsureLoadedAsync();

        await vm.FollowStoredMapAsync();
        answer.SetResult(CreateSampleSymbolMap());
        await loading;
        await vm.EnsureLoadedAsync();
        Assert.Equal(1, harness.Peripheral.SymbolMapCalls);
    }
}
