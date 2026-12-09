using WonderBuild.Architecture;
using WonderBuild.Architecture.Staleness;
using WonderBuild.Architecture.Tests.TestSupport;
using WonderBuild.Core.Ipc;

namespace WonderBuild.Architecture.Tests;

/// <summary>L1-Exact fetches report whether Hands answered for every target within its time budget.</summary>
public sealed class ArchExactCallEdgesBudgetTests
{
    private static readonly ArchLevel1Graph Level1 = new(
        SubsystemId: "sub:core",
        Steps: new[]
        {
            new ArchStepNode("step:validate", "sub:core", "Validate", "Validates", ArchStepKind.Step,
                new[] { new ArchAnchor("src/Core/OrderService.cs", "OrderService.ValidateAsync", "method", "") }),
            new ArchStepNode("step:discount", "sub:core", "Discount", "Discounts", ArchStepKind.Step,
                new[] { new ArchAnchor("src/Core/OrderService.cs", "OrderService.ApplyDiscount", "method", "") })
        },
        Edges: Array.Empty<ArchStepEdge>());

    private static readonly WorkspaceSymbolMapPayload Map = new(Array.Empty<FileSymbolOutline>());

    private static readonly ArchCallEdge Edge =
        new("src/Core/OrderService.cs", "OrderService.ValidateAsync", "src/Core/OrderService.cs", "OrderService.ApplyDiscount", 12);

    [Fact]
    public async Task ATruncatedPayload_KeepsItsEdges_ButIsNotComplete()
    {
        var peripheral = new FakeArchPeripheral(isConnected: true)
        {
            CallEdgesHandler = _ => new ArchCallEdgesPayload(new[] { Edge }, Array.Empty<string>())
            {
                Truncated = true,
                SkippedTargets = new[] { "src/Core/OrderService.cs:OrderService.ApplyDiscount" }
            }
        };
        var evaluator = new ArchStalenessEvaluator(git: null, peripheral: peripheral);

        var result = await evaluator.FetchLevel1ExactCallEdgesWithStatusAsync(Level1, Map);

        Assert.False(result.IsComplete);
        Assert.Equal(new[] { "src/Core/OrderService.cs:OrderService.ApplyDiscount" }, result.SkippedTargets);
        var edge = Assert.Single(result.Edges!);
        Assert.Equal("OrderService.ApplyDiscount", edge.TargetSymbol);

        // The old entry point still hands back the partial edges.
        Assert.Single((await evaluator.FetchLevel1ExactCallEdgesAsync(Level1, Map))!);
    }

    [Fact]
    public async Task AFullPayload_IsComplete_AndTheRequestCarriesTheDefaultBudget()
    {
        var peripheral = new FakeArchPeripheral(isConnected: true)
        {
            CallEdgesHandler = _ => new ArchCallEdgesPayload(new[] { Edge }, Array.Empty<string>())
        };
        var evaluator = new ArchStalenessEvaluator(git: null, peripheral: peripheral);

        var result = await evaluator.FetchLevel1ExactCallEdgesWithStatusAsync(Level1, Map);

        Assert.True(result.IsComplete);
        Assert.Empty(result.SkippedTargets);
        Assert.Single(result.Edges!);
        Assert.Equal(ArchCallEdgesRequest.DefaultBudgetMs, peripheral.LastCallEdgesRequest!.BudgetMs);
    }

    [Fact]
    public async Task AFailedQuery_IsNotComplete_AndAnAnswerWithoutEdgesIsComplete()
    {
        var failing = new FakeArchPeripheral(isConnected: true)
        {
            CallEdgesHandler = _ => throw new InvalidOperationException("LSP cold")
        };
        var failed = await new ArchStalenessEvaluator(git: null, peripheral: failing).FetchLevel1ExactCallEdgesWithStatusAsync(Level1, Map);
        Assert.False(failed.IsComplete);
        Assert.Null(failed.Edges);

        var empty = new FakeArchPeripheral(isConnected: true)
        {
            CallEdgesHandler = _ => new ArchCallEdgesPayload(Array.Empty<ArchCallEdge>(), Array.Empty<string>())
        };
        var none = await new ArchStalenessEvaluator(git: null, peripheral: empty).FetchLevel1ExactCallEdgesWithStatusAsync(Level1, Map);
        Assert.True(none.IsComplete);
        // A complete answer without edges is an answer (empty), not "no answer" (null): it is cached as final.
        Assert.NotNull(none.Edges);
        Assert.Empty(none.Edges!);
    }

    [Fact]
    public async Task AFlowWithNoAnchors_IsACompleteEmptyAnswer_WithoutAskingHands()
    {
        var peripheral = new FakeArchPeripheral(isConnected: true);
        var unanchored = Level1 with { Steps = Level1.Steps.Select(s => s with { Anchors = null }).ToList() };

        var result = await new ArchStalenessEvaluator(git: null, peripheral: peripheral).FetchLevel1ExactCallEdgesWithStatusAsync(unanchored, Map);

        Assert.True(result.IsComplete);
        Assert.NotNull(result.Edges);
        Assert.Empty(result.Edges!);
        Assert.Null(peripheral.LastCallEdgesRequest);
    }

    [Fact]
    public async Task CancellingTheFetch_StopsWaitingForHands()
    {
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var peripheral = new FakeArchPeripheral(isConnected: true)
        {
            CallEdgesAsyncHandler = async (_, ct) =>
            {
                entered.TrySetResult();
                await Task.Delay(Timeout.Infinite, ct);
                return new ArchCallEdgesPayload(Array.Empty<ArchCallEdge>(), Array.Empty<string>());
            }
        };
        var evaluator = new ArchStalenessEvaluator(git: null, peripheral: peripheral);
        using var cts = new CancellationTokenSource();

        var fetch = evaluator.FetchLevel1ExactCallEdgesWithStatusAsync(Level1, Map, cts.Token);
        await entered.Task.WaitAsync(TimeSpan.FromSeconds(10));
        cts.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => fetch.WaitAsync(TimeSpan.FromSeconds(10)));
    }
}
