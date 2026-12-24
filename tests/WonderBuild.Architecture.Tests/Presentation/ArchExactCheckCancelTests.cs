using System.ComponentModel;
using WonderBuild.Core.Ipc;
using WonderBuild.Presentation.Architecture;

namespace WonderBuild.Architecture.Tests.Presentation;

/// <summary>The "exact check running" flag goes down when the background check is cancelled, not only when it finishes.</summary>
public sealed class ArchExactCheckCancelTests : ArchTabTestBase
{
    [Fact]
    public async Task CancellingARunningExactCheck_ClearsTheRunningFlagOnceItsTaskEnds()
    {
        var (repo, coreId) = await SeedRepoWithEngineStepAsync();
        var harness = CreateHarness(enableArchDag: true, repo: repo);
        using var vm = harness.ViewModel;
        harness.Peripheral.IsConnected = true;
        await vm.RefreshWithSymbolMapAsync(CreateSampleSymbolMap());

        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        harness.Peripheral.CallEdgesAsyncHandler = async (_, ct) =>
        {
            entered.TrySetResult();
            await Task.Delay(Timeout.Infinite, ct); // ends only when the check is cancelled
            return new ArchCallEdgesPayload(Array.Empty<ArchCallEdge>(), Array.Empty<string>());
        };

        var cleared = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        vm.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(ArchTabViewModel.IsRunningExactCheck) && !vm.IsRunningExactCheck) cleared.TrySetResult();
        };

        vm.OpenFlow(coreId);
        await entered.Task.WaitAsync(TimeSpan.FromSeconds(30));
        Assert.True(vm.IsRunningExactCheck);

        vm.OpenStructuralView(coreId); // leaves the flow: cancels the check

        await cleared.Task.WaitAsync(TimeSpan.FromSeconds(30));
        Assert.False(vm.IsRunningExactCheck);
    }

    [Fact]
    public async Task Cancel_ClearsTheFlagBeforeTheEditorCallEnds_AndANewCheckKeepsItsOwnFlag()
    {
        var (repo, coreId) = await SeedRepoWithEngineStepAsync();
        var harness = CreateHarness(enableArchDag: true, repo: repo);
        using var vm = harness.ViewModel;
        harness.Peripheral.IsConnected = true;
        await vm.RefreshWithSymbolMapAsync(CreateSampleSymbolMap());

        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        int calls = 0;
        harness.Peripheral.CallEdgesAsyncHandler = async (_, _) =>
        {
            Interlocked.Increment(ref calls);
            entered.TrySetResult();
            await release.Task; // ignores the token: the call does not end on cancel
            return new ArchCallEdgesPayload(Array.Empty<ArchCallEdge>(), Array.Empty<string>());
        };

        var cleared = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        vm.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(ArchTabViewModel.IsRunningExactCheck) && !vm.IsRunningExactCheck) cleared.TrySetResult();
        };

        vm.OpenFlow(coreId);
        await entered.Task.WaitAsync(TimeSpan.FromSeconds(30));
        Assert.True(vm.IsRunningExactCheck);

        vm.OpenStructuralView(coreId); // cancels the check; the editor call is still blocked

        await cleared.Task.WaitAsync(TimeSpan.FromSeconds(30));
        Assert.False(vm.IsRunningExactCheck);
        Assert.False(release.Task.IsCompleted);

        // A check started right after a cancel owns the flag until it ends.
        vm.OpenFlow(coreId);
        await WaitUntilAsync(() => Volatile.Read(ref calls) >= 2);
        Assert.True(vm.IsRunningExactCheck);

        release.TrySetResult();
    }

    private static async Task WaitUntilAsync(Func<bool> condition)
    {
        var deadline = DateTime.UtcNow.AddSeconds(30);
        while (!condition())
        {
            Assert.True(DateTime.UtcNow < deadline, "condition not reached in time");
            await Task.Delay(20);
        }
    }
}
