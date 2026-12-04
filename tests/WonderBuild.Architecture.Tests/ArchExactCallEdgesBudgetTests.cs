using WonderBuild.Architecture;
using WonderBuild.Architecture.Staleness;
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
        var peripheral = new FakePeripheral
        {
            Handler = _ => new ArchCallEdgesPayload(new[] { Edge }, Array.Empty<string>())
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
        var peripheral = new FakePeripheral { Handler = _ => new ArchCallEdgesPayload(new[] { Edge }, Array.Empty<string>()) };
        var evaluator = new ArchStalenessEvaluator(git: null, peripheral: peripheral);

        var result = await evaluator.FetchLevel1ExactCallEdgesWithStatusAsync(Level1, Map);

        Assert.True(result.IsComplete);
        Assert.Empty(result.SkippedTargets);
        Assert.Single(result.Edges!);
        Assert.Equal(ArchCallEdgesRequest.DefaultBudgetMs, peripheral.LastRequest!.BudgetMs);
    }

    [Fact]
    public async Task AFailedQuery_IsNotComplete_AndAnAnswerWithoutEdgesIsComplete()
    {
        var failing = new FakePeripheral { Handler = _ => throw new InvalidOperationException("LSP cold") };
        var failed = await new ArchStalenessEvaluator(git: null, peripheral: failing).FetchLevel1ExactCallEdgesWithStatusAsync(Level1, Map);
        Assert.False(failed.IsComplete);
        Assert.Null(failed.Edges);

        var empty = new FakePeripheral { Handler = _ => new ArchCallEdgesPayload(Array.Empty<ArchCallEdge>(), Array.Empty<string>()) };
        var none = await new ArchStalenessEvaluator(git: null, peripheral: empty).FetchLevel1ExactCallEdgesWithStatusAsync(Level1, Map);
        Assert.True(none.IsComplete);
        Assert.Null(none.Edges);
    }

    [Fact]
    public async Task CancellingTheFetch_StopsWaitingForHands()
    {
        var peripheral = new FakePeripheral { NeverAnswer = true };
        var evaluator = new ArchStalenessEvaluator(git: null, peripheral: peripheral);
        using var cts = new CancellationTokenSource(TimeSpan.FromMilliseconds(100));

        var fetch = evaluator.FetchLevel1ExactCallEdgesWithStatusAsync(Level1, Map, cts.Token);

        Assert.Same(fetch, await Task.WhenAny(fetch, Task.Delay(TimeSpan.FromSeconds(10))));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => fetch);
    }

    private sealed class FakePeripheral : IEditorPeripheral
    {
        public bool IsConnected { get; set; } = true;
        public bool NeverAnswer { get; set; }
        public ArchCallEdgesRequest? LastRequest { get; private set; }
        public Func<ArchCallEdgesRequest, ArchCallEdgesPayload>? Handler { get; set; }

        public event Action<string, bool>? ConnectionStatusChanged { add { } remove { } }
        public event Action<string, int>? ActiveFileChanged { add { } remove { } }
        public event Action<MutationStatusEventPayload>? MutationStatusChanged { add { } remove { } }
        public event Action<MutationDisarmedEventPayload>? MutationDisarmed { add { } remove { } }
        public event Action? FocusRequested { add { } remove { } }
        public event Action? CloseRequested { add { } remove { } }

        public async Task<ArchCallEdgesPayload> GetSymbolCallEdgesAsync(ArchCallEdgesRequest request, CancellationToken ct = default)
        {
            LastRequest = request;
            if (NeverAnswer) await Task.Delay(Timeout.Infinite, ct);
            return Handler != null ? Handler(request) : new ArchCallEdgesPayload(Array.Empty<ArchCallEdge>(), Array.Empty<string>());
        }

        public Task<ActiveFileData?> GetActiveEditorContextAsync(CancellationToken ct = default) => Task.FromResult<ActiveFileData?>(null);
        public Task<WorkspaceInfoPayload?> GetWorkspaceInfoAsync(CancellationToken ct = default) => Task.FromResult<WorkspaceInfoPayload?>(null);
        public Task<IReadOnlyList<(string FilePath, string Content)>> ReadFilesBatchAsync(IEnumerable<string> filePaths, CancellationToken ct = default) => Task.FromResult<IReadOnlyList<(string, string)>>(Array.Empty<(string, string)>());
        public Task<WorkspaceSymbolMapPayload?> GetWorkspaceSymbolMapAsync(int maxFiles = WorkspaceOutlineLimits.MaxFiles, IReadOnlyList<string>? customExcludes = null, IReadOnlyList<string>? activeReferenceRuleIds = null, IReadOnlyList<string>? scopePatterns = null, CancellationToken ct = default) => Task.FromResult<WorkspaceSymbolMapPayload?>(null);
        public Task<IReadOnlyList<WorkspaceKnowledgeFile>> GetWorkspaceKnowledgeAsync(CancellationToken ct = default) => Task.FromResult<IReadOnlyList<WorkspaceKnowledgeFile>>(Array.Empty<WorkspaceKnowledgeFile>());
        public Task<ReferenceExcerptsPayload> GetReferenceExcerptsAsync(ReferenceExcerptsRequest request, CancellationToken ct = default) => Task.FromResult(new ReferenceExcerptsPayload(Array.Empty<ReferenceExcerpt>(), Array.Empty<string>()));
        public Task<bool> LocateMutationAsync(LocateMutationPayload payload, CancellationToken ct = default) => Task.FromResult(false);
        public Task<ApplyMutationResultPayload> ApplyMutationAsync(LocateMutationPayload payload, CancellationToken ct = default) => Task.FromResult(new ApplyMutationResultPayload(false));
        public Task<bool> DisarmMutationAsync(DisarmMutationPayload payload, CancellationToken ct = default) => Task.FromResult(false);
        public Task<bool> NavigateAndSelectAsync(string filePath, string searchAnchor, string? targetSymbol = null, bool isFullSymbol = false, string? action = "ReplaceBlock", CancellationToken ct = default) => Task.FromResult(false);
        public Task<bool> ReplaceSelectionAsync(string text, CancellationToken ct = default) => Task.FromResult(false);
        public IpcHealthSnapshot GetHealthSnapshot() => new(false, "pipe", 0, 0, 0, 0, 0, null);
    }
}
