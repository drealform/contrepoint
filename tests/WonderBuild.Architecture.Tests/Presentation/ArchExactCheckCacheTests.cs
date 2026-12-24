using WonderBuild.Architecture;
using WonderBuild.Core.Ipc;

namespace WonderBuild.Architecture.Tests.Presentation;

/// <summary>A complete exact check that found no call is an answer: it is cached and replaces older call data (H33).</summary>
public sealed class ArchExactCheckCacheTests : ArchTabTestBase
{
    [Fact]
    public async Task A_complete_answer_with_no_calls_replaces_the_cached_edges_and_is_not_fetched_again()
    {
        var (repo, coreId) = await SeedRepoWithEngineStepAsync();
        var harness = CreateHarness(enableArchDag: true, repo: repo);
        using var vm = harness.ViewModel;
        harness.Peripheral.IsConnected = true;
        int calls = 0;
        harness.Peripheral.CallEdgesHandler = _ =>
        {
            Interlocked.Increment(ref calls);
            return new ArchCallEdgesPayload(Array.Empty<ArchCallEdge>(), Array.Empty<string>());
        };
        await vm.RefreshWithSymbolMapAsync(CreateSampleSymbolMap());

        // Call data from an earlier, partial check: one call the code no longer makes.
        vm.CacheExactCallEdges(coreId,
            new[] { new ArchSymbolCallEdge("src/Core/Engine.cs", "Engine.Run", "src/Orchestration/Runner.cs", "Runner.Execute", 5) },
            isComplete: false);

        vm.OpenFlow(coreId);
        await WaitUntilAsync(() => Volatile.Read(ref calls) >= 1 && !vm.IsRunningExactCheck);

        Assert.Empty(vm.CollectCachedExactEdges()[coreId]);

        // Opening the flow again reuses the complete answer.
        vm.OpenStructuralView(coreId);
        vm.OpenFlow(coreId);
        await Task.Delay(300);
        Assert.Equal(1, Volatile.Read(ref calls));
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
