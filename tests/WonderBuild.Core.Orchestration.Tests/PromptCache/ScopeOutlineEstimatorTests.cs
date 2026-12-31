using WonderBuild.Core.Ipc;
using WonderBuild.Core.Orchestration.PromptCache.Sources;
using WonderBuild.Tests.Shared;

namespace WonderBuild.Core.Tests.PromptCache;

/// <summary>The scope picker's outline size (1.0.3 item 7): per-file tables summed for a scope.</summary>
public sealed class ScopeOutlineEstimatorTests
{
    private static readonly string Ws = OperatingSystem.IsWindows() ? "C:/Workspace" : "/Workspace";
    private static readonly TimeSpan Wait = TimeSpan.FromSeconds(30);

    private static OutlineSymbol Sym(string name, string kind, params OutlineSymbol[] children) =>
        new(name, kind, 1, 10, children.Length == 0 ? null : children);

    /// <summary>Files of every shape the discovery outline renders: classes, loose functions, enums, fields, controls, generated.</summary>
    private static List<FileSymbolOutline> MixedOutlines() =>
    [
        new($"{Ws}/src/Core/Order.cs", [Sym("Order", "class", Sym("Total(int) : decimal", "method"), Sym("Id", "property"), Sym("Max", "field"))]),
        new($"{Ws}/src/Core/Status.cs", [Sym("Status", "enum", Sym("Open", "enummember"), Sym("Closed", "enummember"))]),
        new($"{Ws}/src/Web/app.ts", [Sym("start", "function"), Sym("stop", "function"), Sym("Router", "class", Sym("route(path)", "method"))]),
        new($"{Ws}/src/Web/View.xaml", [Sym("MainView", "view", Sym("OkButton", "control"), Sym("Primary", "style"))]),
        new($"{Ws}/src/Core/Gen.g.cs", [Sym("Generated", "class", Sym("A()", "method"))], IsGenerated: true),
        new($"{Ws}/build/Tool.cs", [Sym("Tool", "class", Sym("Run()", "method"))]),
        new($"{Ws}/README.cs", []),
    ];

    private static (FakeEditorPeripheral Peripheral, WorkspaceSymbolContextSource Source) SourceWith(
        Func<IReadOnlyList<string>?, WorkspaceSymbolMapPayload?> map, string[]? excludes = null, Func<string?>? workspaceKey = null)
    {
        FakeEditorPeripheral peripheral = null!;
        peripheral = new FakeEditorPeripheral
        {
            GetWorkspaceSymbolMapHandler = (_, _) => Task.FromResult(map(peripheral.LastScopePatterns))
        };
        var source = new WorkspaceSymbolContextSource(peripheral, new FakeExclusionRepo(excludes ?? []), workspaceKey ?? (() => "ws-1"));
        return (peripheral, source);
    }

    private static async Task<(int Tokens, int Files, SymbolMapSnapshot Snapshot)> RunPhase0(WorkspaceSymbolContextSource source, IReadOnlyList<string>? scope)
    {
        SymbolMapSnapshot? seen = null;
        void Capture(SymbolMapSnapshot s) => seen = s;
        source.SymbolMapFetched += Capture;
        try
        {
            var (_, tokens, files, _) = await source.GetPhase0LeanAstWithMapAsync(scope);
            return (tokens, files, seen ?? throw new InvalidOperationException("No snapshot"));
        }
        finally
        {
            source.SymbolMapFetched -= Capture;
        }
    }

    private static Task<bool> NextChange(ScopeOutlineEstimator estimator)
    {
        var tcs = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        void Handler()
        {
            estimator.Changed -= Handler;
            tcs.TrySetResult(true);
        }
        estimator.Changed += Handler;
        return tcs.Task.WaitAsync(Wait);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("src/Core")]
    [InlineData("src/Web/**")]
    [InlineData("src/Core|src/Web")]
    public async Task Table_sum_equals_the_Phase0_outline_for_the_same_scope(string? scope)
    {
        var outlines = MixedOutlines();
        var (_, source) = SourceWith(_ => new WorkspaceSymbolMapPayload(outlines, Ws), excludes: ["**/build/**"]);
        IReadOnlyList<string>? patterns = scope?.Split('|');

        var (tokens, files, snapshot) = await RunPhase0(source, patterns);
        var table = ScopeOutlineTokenTable.Build(snapshot);
        var estimate = table.Estimate(patterns);

        Assert.Equal(files, estimate.FileCount);
        Assert.False(estimate.IsLowerBound);
        // Characters and words add up over files joined at line breaks, so the sum is the outline's own estimate; a
        // small tolerance covers rounding should the formatter ever join entries differently.
        Assert.InRange(estimate.Tokens, tokens - 2, tokens + 2);
        Assert.True(tokens > 0);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("src/Core")]
    [InlineData("docs")]
    public async Task Table_sum_counts_the_path_only_files_and_collapsed_folders_as_the_outline_does(string? scope)
    {
        // 1.0.3 item 11: the outline ends with files known by path alone and folders shown as one line; the estimate
        // must count them for the same scope, or it reads low by that whole part.
        var outlines = MixedOutlines();
        string[] listed = [$"{Ws}/src/Core/orders.json", $"{Ws}/src/Core/notes.md", $"{Ws}/docs/guide.md", $"{Ws}/build/out.json"];
        var collapsed = new[] { new CollapsedFolderSummary($"{Ws}/assets/images", 1240, [new FileExtensionCount(".png", 1180), new FileExtensionCount(".svg", 60)]) };
        var (_, source) = SourceWith(_ => new WorkspaceSymbolMapPayload(outlines, Ws, ListedFiles: listed, CollapsedFolders: collapsed), excludes: ["**/build/**"]);
        IReadOnlyList<string>? patterns = scope?.Split('|');

        var (tokens, _, snapshot) = await RunPhase0(source, patterns);
        var estimate = ScopeOutlineTokenTable.Build(snapshot).Estimate(patterns);

        Assert.True(tokens > 0);
        Assert.InRange(estimate.Tokens, tokens - 2, tokens + 2);
    }

    [Fact]
    public async Task One_table_serves_every_scope_the_exclusions_stay_out_and_an_empty_scope_is_zero()
    {
        var (_, source) = SourceWith(_ => new WorkspaceSymbolMapPayload(MixedOutlines(), Ws), excludes: ["**/build/**"]);
        var (_, _, snapshot) = await RunPhase0(source, null);
        var table = ScopeOutlineTokenTable.Build(snapshot);

        Assert.Equal(6, table.FileCount); // build/Tool.cs excluded
        var all = table.Estimate(null);
        var core = table.Estimate(["src/Core"]);
        var web = table.Estimate(["src/Web/**"]);
        Assert.Equal(6, all.FileCount);
        Assert.Equal(3, core.FileCount);
        Assert.Equal(2, web.FileCount);
        Assert.True(core.Tokens < all.Tokens && web.Tokens < all.Tokens);
        Assert.Equal(0, table.Estimate(["build"]).Tokens);
        Assert.Equal(0, table.Estimate(["nowhere/**"]).FileCount);

        // The table answers another scope as a fresh outline of that scope would.
        var (coreTokens, _, _) = await RunPhase0(source, ["src/Core"]);
        Assert.InRange(core.Tokens, coreTokens - 2, coreTokens + 2);
    }

    [Fact]
    public async Task A_run_fills_the_estimator_and_a_cut_map_gives_other_scopes_a_lower_bound_then_their_own_map()
    {
        // 5,000 files found, 3,000 outlined: a cut map holds the scope it was asked for first.
        var (peripheral, source) = SourceWith(scope =>
        {
            bool web = scope?.Contains("src/Web") == true;
            var outlines = MixedOutlines().Where(o => !web || o.FilePath.Contains("/Web/")).ToList();
            return new WorkspaceSymbolMapPayload(outlines, Ws, MatchedFileCount: 5000);
        });
        using var estimator = new ScopeOutlineEstimator(source, refetchDelay: TimeSpan.FromMilliseconds(20));
        Assert.Null(estimator.Estimate(null));

        var changed = NextChange(estimator);
        var (coreTokens, _, _) = await RunPhase0(source, ["src/Core"]);
        await changed;

        var core = estimator.Estimate(["src/Core"])!.Value;
        Assert.False(core.IsLowerBound);
        Assert.InRange(core.Tokens, coreTokens - 2, coreTokens + 2);

        var webGuess = estimator.Estimate(["src/Web"])!.Value;
        Assert.True(webGuess.IsLowerBound);

        // Ticking Web fetches Web's own map after the pause; then the size is exact.
        changed = NextChange(estimator);
        estimator.Track(["src/Web"]);
        await changed;
        Assert.Equal(["src/Web"], peripheral.LastScopePatterns);
        var web = estimator.Estimate(["src/Web"])!.Value;
        Assert.False(web.IsLowerBound);
        Assert.Equal(2, web.FileCount);

        // Core's table is still kept.
        Assert.False(estimator.Estimate(["src/Core"])!.Value.IsLowerBound);
    }

    [Fact]
    public async Task Opening_the_picker_fetches_only_when_no_table_or_a_stale_one()
    {
        int fetches = 0;
        var (_, source) = SourceWith(_ =>
        {
            Interlocked.Increment(ref fetches);
            return new WorkspaceSymbolMapPayload(MixedOutlines(), Ws);
        });
        using var estimator = new ScopeOutlineEstimator(source, staleAfter: TimeSpan.FromMinutes(5));

        var changed = NextChange(estimator);
        estimator.EnsureFresh(null);
        await changed;
        Assert.Equal(1, fetches);
        Assert.Equal(7, estimator.Estimate(null)!.Value.FileCount); // no exclusions here

        estimator.EnsureFresh(["src/Core"]); // fresh, and a whole map serves every scope
        await Task.Delay(100);
        Assert.Equal(1, fetches);

        using var stale = new ScopeOutlineEstimator(source, staleAfter: TimeSpan.Zero);
        changed = NextChange(stale);
        stale.EnsureFresh(null); // no table of its own yet
        await changed;
        // Stale at once: every opening fetches again (once the previous fetch is done).
        for (int i = 0; i < 1500 && Volatile.Read(ref fetches) < 3; i++)
        {
            stale.EnsureFresh(null);
            await Task.Delay(20);
        }
        Assert.True(fetches >= 3);
    }

    [Fact]
    public async Task The_workspaces_fold_limit_rides_the_request_and_a_new_one_refetches_the_estimate()
    {
        // 1.0.3 item 17: the editor folds at the workspace's number, so a map folded at another one is out of date.
        int fetches = 0;
        var repo = new FakeExclusionRepo([]) { Fold = 1_000 };
        var peripheral = new FakeEditorPeripheral
        {
            GetWorkspaceSymbolMapHandler = (_, _) =>
            {
                Interlocked.Increment(ref fetches);
                return Task.FromResult<WorkspaceSymbolMapPayload?>(new WorkspaceSymbolMapPayload(MixedOutlines(), Ws));
            }
        };
        var source = new WorkspaceSymbolContextSource(peripheral, repo, () => "ws-1");
        using var estimator = new ScopeOutlineEstimator(source, staleAfter: TimeSpan.FromMinutes(5));

        var changed = NextChange(estimator);
        estimator.EnsureFresh(null);
        await changed;
        Assert.Equal(1, fetches);
        Assert.Equal(1_000, peripheral.LastMaxListedFilesPerFolder);
        Assert.Equal(1_000, source.MaxListedFilesPerFolder);

        estimator.EnsureFresh(null); // fresh, folded at the workspace's number
        await Task.Delay(100);
        Assert.Equal(1, fetches);

        // Saved in Settings (WorkspaceSettingsSectionViewModel sets the source's number).
        repo.Fold = 200;
        source.MaxListedFilesPerFolder = 200;
        for (int i = 0; i < 1500 && Volatile.Read(ref fetches) < 2; i++)
        {
            estimator.EnsureFresh(null);
            await Task.Delay(20);
        }
        Assert.Equal(2, fetches);
        Assert.Equal(200, peripheral.LastMaxListedFilesPerFolder);
    }

    [Fact]
    public async Task A_workspace_without_a_record_leaves_the_editors_fold_limit()
    {
        var peripheral = new FakeEditorPeripheral
        {
            GetWorkspaceSymbolMapHandler = (_, _) => Task.FromResult<WorkspaceSymbolMapPayload?>(new WorkspaceSymbolMapPayload(MixedOutlines(), Ws))
        };
        var source = new WorkspaceSymbolContextSource(peripheral);

        await source.GetPhase0LeanAstWithMapAsync(null);

        Assert.Null(peripheral.LastMaxListedFilesPerFolder);
    }

    [Fact]
    public async Task No_background_fetch_while_a_run_fetches_its_own_map()
    {
        int fetches = 0;
        var (_, source) = SourceWith(_ =>
        {
            Interlocked.Increment(ref fetches);
            return new WorkspaceSymbolMapPayload(MixedOutlines(), Ws);
        });
        using var estimator = new ScopeOutlineEstimator(source);

        using (source.TrackRunSymbolMapFetch())
        {
            Assert.True(source.IsRunSymbolMapFetchInFlight);
            estimator.EnsureFresh(null);
            await Task.Delay(100);
            Assert.Equal(0, fetches);
        }

        Assert.False(source.IsRunSymbolMapFetchInFlight);
        var changed = NextChange(estimator);
        estimator.EnsureFresh(null);
        await changed;
        Assert.Equal(1, fetches);
    }

    [Fact]
    public async Task An_older_map_finishing_last_does_not_replace_a_newer_one()
    {
        var (_, source) = SourceWith(_ => new WorkspaceSymbolMapPayload(MixedOutlines(), Ws));
        var (_, _, snapshot) = await RunPhase0(source, null);
        using var estimator = new ScopeOutlineEstimator(source);
        var now = DateTimeOffset.UtcNow;
        var fewer = snapshot with { Map = new WorkspaceSymbolMapPayload(MixedOutlines().Take(2).ToList(), Ws) };

        estimator.Accept(ScopeOutlineTokenTable.Build(snapshot with { FetchedAt = now }));
        estimator.Accept(ScopeOutlineTokenTable.Build(fewer with { FetchedAt = now.AddSeconds(-5) }));
        Assert.Equal(7, estimator.Estimate(null)!.Value.FileCount);

        // Cut tables: the same, per scope.
        var cut = snapshot with { Map = snapshot.Map with { MatchedFileCount = 5000 }, ScopePatterns = ["src/Core"] };
        estimator.Accept(ScopeOutlineTokenTable.Build(cut with { FetchedAt = now.AddSeconds(1) }));
        estimator.Accept(ScopeOutlineTokenTable.Build(cut with { Map = fewer.Map with { MatchedFileCount = 5000 }, FetchedAt = now.AddSeconds(-1) }));
        Assert.Equal(3, estimator.Estimate(["src/Core"])!.Value.FileCount);

        // A newer map does replace it.
        estimator.Accept(ScopeOutlineTokenTable.Build(fewer with { FetchedAt = now.AddSeconds(2) }));
        Assert.Equal(2, estimator.Estimate(null)!.Value.FileCount);
    }

    [Fact]
    public async Task Another_workspace_drops_the_tables()
    {
        string key = "ws-1";
        var (_, source) = SourceWith(_ => new WorkspaceSymbolMapPayload(MixedOutlines(), Ws), workspaceKey: () => key);
        using var estimator = new ScopeOutlineEstimator(source);
        var changed = NextChange(estimator);
        await RunPhase0(source, null);
        await changed;
        Assert.NotNull(estimator.Estimate(null));

        key = "ws-2";
        Assert.Null(estimator.Estimate(null));
    }

    [Fact]
    public async Task A_map_of_the_workspace_left_while_it_was_fetched_is_filed_under_that_workspace_and_dropped()
    {
        string key = "ws-1";
        // The user switches workspace while the editor builds the map.
        var (_, source) = SourceWith(_ => { key = "ws-2"; return new WorkspaceSymbolMapPayload(MixedOutlines(), Ws); }, workspaceKey: () => key);
        using var estimator = new ScopeOutlineEstimator(source);

        var (_, _, snapshot) = await RunPhase0(source, null);

        Assert.Equal("ws-1", snapshot.WorkspaceKey);
        await Task.Delay(100);
        Assert.Null(estimator.Estimate(null));
    }

    [Fact]
    public async Task A_table_of_another_workspace_does_not_evict_the_current_ones()
    {
        string key = "ws-2";
        var (_, source) = SourceWith(_ => new WorkspaceSymbolMapPayload(MixedOutlines(), Ws), workspaceKey: () => key);
        using var estimator = new ScopeOutlineEstimator(source);
        var changed = NextChange(estimator);
        var (_, _, snapshot) = await RunPhase0(source, null);
        await changed;

        estimator.Accept(ScopeOutlineTokenTable.Build(snapshot with
        {
            WorkspaceKey = "ws-1",
            Map = new WorkspaceSymbolMapPayload(MixedOutlines().Take(2).ToList(), Ws),
            FetchedAt = DateTimeOffset.UtcNow.AddSeconds(5),
        }));

        Assert.Equal(7, estimator.Estimate(null)!.Value.FileCount);
    }

    [Fact]
    public void Scope_key_ignores_order_case_separators_and_repeats()
    {
        Assert.Equal(ScopeOutlineEstimator.ScopeKey(["src/Web/**", "src\\Core"]), ScopeOutlineEstimator.ScopeKey(["SRC/core", "src/web/**", "src/Core"]));
        Assert.Equal(string.Empty, ScopeOutlineEstimator.ScopeKey(null));
        Assert.Equal(string.Empty, ScopeOutlineEstimator.ScopeKey([]));
        Assert.NotEqual(ScopeOutlineEstimator.ScopeKey(["src/Web"]), ScopeOutlineEstimator.ScopeKey(["src/Core"]));
    }

    private sealed class FakeExclusionRepo(string[] excludes) : WonderBuild.Core.History.IWorkspaceExclusionRepository
    {
        public int Fold { get; set; } = WonderBuild.Core.Models.WorkspaceExclusionRecord.DefaultMaxListedFilesPerFolder;

        public Task<WonderBuild.Core.Models.WorkspaceExclusionRecord> GetExclusionsAsync(string workspaceKey, string? workspaceRoot = null, CancellationToken ct = default) =>
            Task.FromResult(new WonderBuild.Core.Models.WorkspaceExclusionRecord { Id = workspaceKey, Exclusions = excludes.ToList(), MaxListedFilesPerFolder = Fold });
        public Task SaveExclusionsAsync(WonderBuild.Core.Models.WorkspaceExclusionRecord record, CancellationToken ct = default) => Task.CompletedTask;
        public Task<IReadOnlyList<WonderBuild.Core.Models.WorkspaceExclusionRecord>> ListWorkspaceExclusionsAsync(CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<WonderBuild.Core.Models.WorkspaceExclusionRecord>>(Array.Empty<WonderBuild.Core.Models.WorkspaceExclusionRecord>());
    }
}
