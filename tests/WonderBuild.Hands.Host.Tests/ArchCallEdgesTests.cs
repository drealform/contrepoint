using System.Text.Json;
using WonderBuild.Hands.Host;
using WonderBuild.Hands.Host.Editor;
using WonderBuild.Hands.Host.Locator;
using WonderBuild.Hands.Host.Rpc;
using WonderBuild.Hands.Host.Workspace;
using WonderBuild.Core.Ipc;

namespace WonderBuild.Hands.Host.Tests;

public sealed class ArchCallEdgesTests : IDisposable
{
    private readonly FakeEditorHost _editor = new();
    // The call-edges budget runs on this clock: it moves only when a test advances it, never with the runner's speed.
    private readonly ManualClock _clock = new();
    private readonly HandsCommands _hands;
    private readonly CommandRouter _router;

    public ArchCallEdgesTests()
    {
        _hands = new HandsCommands(_editor, new CoreLocator(), new HostCapabilities(true, false, true, false, false, false, true), time: _clock);
        _router = _hands.CreateRouter();
    }

    public void Dispose()
    {
        _hands.Dispose();
        _editor.Dispose();
        foreach (string root in _editor.ExtraRoots)
        {
            try { Directory.Delete(root, recursive: true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        }
    }

    private static List<JsonElement> Edges(JsonElement json) => json.GetProperty("edges").EnumerateArray().ToList();

    private static List<string?> Unresolved(JsonElement json) =>
        json.GetProperty("unresolvedTargets").EnumerateArray().Select(e => e.GetString()).ToList();

    private async Task<JsonElement> ResultAsync(string method, object? @params = null)
    {
        string line = JsonSerializer.Serialize(new { jsonrpc = "2.0", id = "1", method, @params });
        var response = JsonDocument.Parse((await _router.AnswerAsync(line, CancellationToken.None))!).RootElement;
        Assert.False(response.TryGetProperty("error", out var error), error.ToString());
        return response.GetProperty("result");
    }

    private static List<string?> Skipped(JsonElement json) =>
        json.GetProperty("skippedTargets").EnumerateArray().Select(e => e.GetString()).ToList();

    /// <summary>Svc.Fast, Svc.Slow and Svc.Last, each called once from Svc.Caller (0-based lines 12, 13, 14).</summary>
    private string WriteSlowWorkspace()
    {
        string svc = _editor.Write("src/Svc.cs",
            "class Svc\n" +
            "{\n" +
            "    public void Fast() { }\n" +
            "\n" +
            "    public void Slow() { }\n" +
            "\n" +
            "    public void Last() { }\n" +
            "\n" +
            "\n" +
            "\n" +
            "    public void Caller()\n" +
            "    {\n" +
            "        Fast();\n" +
            "        Slow();\n" +
            "        Last();\n" +
            "    }\n" +
            "}\n");
        _editor.SetFileReferences(svc, "Svc.Fast", new ReferenceSite(svc, 12));
        _editor.SetFileReferences(svc, "Svc.Slow", new ReferenceSite(svc, 13));
        _editor.SetFileReferences(svc, "Svc.Last", new ReferenceSite(svc, 14));
        return svc;
    }

    private static readonly object[] SlowTargets =
    {
        new { filePath = "src/Svc.cs", symbolPath = "Svc.Fast" },
        new { filePath = "src/Svc.cs", symbolPath = "Svc.Slow" },
        new { filePath = "src/Svc.cs", symbolPath = "Svc.Last" }
    };

    [Theory]
    [InlineData(true, 0)]
    [InlineData(false, 0)]
    // The fast lookup alone outlasting the 300 ms budget in real time (a busy CI runner) still counts as within it.
    [InlineData(true, 500)]
    public async Task GetSymbolCallEdges_ASlowTarget_ReturnsEarlierEdgesTruncatedWithinTheBudget(bool serviceHonoursCancellation, int fastLookupMs)
    {
        WriteSlowWorkspace();
        var neverAnswers = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        CancellationToken slowToken = default;
        _editor.BeforeFileReferences = async (_, symbolPath, token) =>
        {
            if (symbolPath == "Svc.Fast") await Task.Delay(fastLookupMs, token);
            if (symbolPath != "Svc.Slow") return;
            slowToken = token;
            // The budget runs out while this lookup is in flight, and only then, however long the fast one took.
            _clock.Advance(TimeSpan.FromSeconds(1));
            if (!serviceHonoursCancellation)
            {
                await neverAnswers.Task;
                return;
            }
            await Task.Delay(Timeout.Infinite, token);
        };

        try
        {
            var clock = System.Diagnostics.Stopwatch.StartNew();
            var json = await ResultAsync("workspace/getSymbolCallEdges", new { targets = SlowTargets, maxReferencesPerTarget = 20, budgetMs = 300 });
            clock.Stop();

            Assert.True(clock.Elapsed < TimeSpan.FromSeconds(5), $"answered after {clock.Elapsed}");
            Assert.True(json.GetProperty("truncated").GetBoolean());
            Assert.Equal(new[] { "src/Svc.cs:Svc.Slow", "src/Svc.cs:Svc.Last" }, Skipped(json));
            Assert.Empty(Unresolved(json));
            var edge = Assert.Single(Edges(json));
            Assert.Equal("Svc.Fast", edge.GetProperty("targetSymbol").GetString());
            Assert.Equal("Svc.Caller", edge.GetProperty("callerSymbol").GetString());
            Assert.Equal(13, edge.GetProperty("line").GetInt32());
            // No target starts once the budget is spent.
            Assert.DoesNotContain(_editor.FileReferenceQueries, q => q.SymbolPath == "Svc.Last");
            // The answer goes out without waiting for the lookup to stop (a service may ignore the token), so the test
            // checks what is settled by then: the lookup's token was cancelled at the deadline.
            Assert.True(slowToken.IsCancellationRequested, "the in-flight lookup is cancelled at the deadline");
        }
        finally
        {
            neverAnswers.TrySetResult();
        }
    }

    [Fact]
    public async Task GetSymbolCallEdges_WithoutABudgetAndFastLookups_IsComplete()
    {
        WriteSlowWorkspace();

        var json = await ResultAsync("workspace/getSymbolCallEdges", new { targets = SlowTargets, maxReferencesPerTarget = 20 });

        Assert.False(json.GetProperty("truncated").GetBoolean());
        Assert.Empty(Skipped(json));
        Assert.Equal(3, Edges(json).Count);
    }

    [Fact]
    public async Task GetSymbolCallEdges_ResolvesIntraClassAndCrossFileCallersViaRoslynSymbols()
    {
        string orderPath = _editor.Write("src/Core/OrderService.cs",
            "class OrderService\n" +
            "{\n" +
            "    public void ValidateAsync(string token)\n" +
            "    {\n" +
            "        ApplyDiscount(10);\n" +
            "        LocalCache.Clear();\n" +
            "    }\n" +
            "    private void ApplyDiscount(int amount)\n" +
            "    {\n" +
            "        ApplyDiscount(0);\n" +
            "    }\n" +
            "}\n");

        _editor.Write("src/Core/LocalCache.cs",
            "class LocalCache\n" +
            "{\n" +
            "    public static void Clear() { }\n" +
            "}\n");

        // 0-based lines: line 4 is ApplyDiscount(10), line 9 is self-call inside ApplyDiscount, line 5 is LocalCache.Clear()
        _editor.SetFileReferences(orderPath, "OrderService.ApplyDiscount", new ReferenceSite(orderPath, 4), new ReferenceSite(orderPath, 9));
        _editor.SetFileReferences(_editor.PathOf("src/Core/LocalCache.cs"), "LocalCache.Clear", new ReferenceSite(orderPath, 5));

        var json = await ResultAsync("workspace/getSymbolCallEdges", new
        {
            targets = new[]
            {
                new { filePath = "src/Core/OrderService.cs", symbolPath = "OrderService.ApplyDiscount" },
                new { filePath = "src/Core/LocalCache.cs", symbolPath = "LocalCache.Clear" },
                new { filePath = "src/Core/Missing.cs", symbolPath = "Missing.Run" }
            },
            maxReferencesPerTarget = 20
        });

        var edges = json.GetProperty("edges").EnumerateArray().ToList();
        var unresolved = json.GetProperty("unresolvedTargets").EnumerateArray().Select(e => e.GetString()).ToList();

        Assert.Equal(new[] { "src/Core/Missing.cs:Missing.Run" }, unresolved);
        Assert.Equal(2, edges.Count);

        // Intra-class call (self-call on line 9 skipped)
        Assert.Equal("OrderService.ValidateAsync", edges[0].GetProperty("callerSymbol").GetString());
        Assert.Equal("OrderService.ApplyDiscount", edges[0].GetProperty("targetSymbol").GetString());
        Assert.Equal(5, edges[0].GetProperty("line").GetInt32());

        // Cross-file call
        Assert.Equal("OrderService.ValidateAsync", edges[1].GetProperty("callerSymbol").GetString());
        Assert.Equal("LocalCache.Clear", edges[1].GetProperty("targetSymbol").GetString());
        Assert.Equal(6, edges[1].GetProperty("line").GetInt32());
    }

    /// <summary>
    /// An editor answer 100,000 symbols deep (each walk of it recursed, ending the process in a StackOverflowException) is
    /// cut where the host reads it (SymbolMap.Capped); the call edges are still found.
    /// </summary>
    [Fact]
    public async Task GetSymbolCallEdges_ADeepEditorSymbolTreeIsCutWhereItIsRead()
    {
        string svc = _editor.Write("src/Svc.cs",
            "class Svc\n" +
            "{\n" +
            "    public void Run() { }\n" +
            "    public void Caller()\n" +
            "    {\n" +
            "        Run();\n" +
            "    }\n" +
            "}\n");
        static TextRange Lines(int first, int last) => new(new TextPosition(first, 0), new TextPosition(last, 1));
        IReadOnlyList<DocumentSymbol> deep = [];
        for (int level = 100_000; level > 0; level--) deep = [new DocumentSymbol($"Inner{level}", "", 5, Lines(3, 6), Lines(3, 3), deep)];
        _editor.Symbols[svc] =
        [
            new DocumentSymbol("Svc", "", 4, Lines(0, 7), Lines(0, 0),
            [
                new DocumentSymbol("Run", "", 5, Lines(2, 2), Lines(2, 2), []),
                new DocumentSymbol("Caller", "", 5, Lines(3, 6), Lines(3, 3), deep),
            ]),
        ];
        _editor.SetFileReferences(svc, "Svc.Run", new ReferenceSite(svc, 5));

        var json = await ResultAsync("workspace/getSymbolCallEdges", new
        {
            targets = new[] { new { filePath = "src/Svc.cs", symbolPath = "Svc.Run" } },
            maxReferencesPerTarget = 20
        });

        Assert.Empty(Unresolved(json));
        Assert.Single(Edges(json));
    }

    [Fact]
    public async Task GetSymbolCallEdges_SameNamedMemberInAnotherFileIsNotReportedForTheTarget()
    {
        const string svc =
            "class Svc\n" +
            "{\n" +
            "    public void Run() { }\n" +
            "    public void Caller()\n" +
            "    {\n" +
            "        Run();\n" +
            "    }\n" +
            "}\n";
        string a = _editor.Write("src/A/Svc.cs", svc);
        string b = _editor.Write("src/B/Svc.cs", svc);

        // The by-name lookup would mix both files' callers; the target names only src/A's Svc.Run.
        _editor.References["Svc.Run"] = new() { new ReferenceSite(a, 5), new ReferenceSite(b, 5) };
        _editor.SetFileReferences(a, "Svc.Run", new ReferenceSite(a, 5));
        _editor.SetFileReferences(b, "Svc.Run", new ReferenceSite(b, 5));

        var json = await ResultAsync("workspace/getSymbolCallEdges", new
        {
            targets = new[] { new { filePath = "src/A/Svc.cs", symbolPath = "Svc.Run" } },
            maxReferencesPerTarget = 20
        });

        var edge = Assert.Single(Edges(json));
        Assert.Equal("src/A/Svc.cs", edge.GetProperty("callerFile").GetString());
        Assert.Equal("src/A/Svc.cs", edge.GetProperty("targetFile").GetString());
        Assert.Equal("Svc.Caller", edge.GetProperty("callerSymbol").GetString());
        Assert.Empty(Unresolved(json));
        var query = Assert.Single(_editor.FileReferenceQueries);
        Assert.Equal(Path.GetFullPath(a), Path.GetFullPath(query.FilePath));
    }

    [Fact]
    public async Task GetSymbolCallEdges_AFailingOrMissingTargetDoesNotCostTheOthersTheirEdges()
    {
        string stale = _editor.Write("src/Stale.cs", "class Stale\n{\n    public void Go() { }\n}\n");
        string good = _editor.Write("src/Good.cs",
            "class Good\n" +
            "{\n" +
            "    public void Work() { }\n" +
            "    public void Caller()\n" +
            "    {\n" +
            "        Work();\n" +
            "    }\n" +
            "}\n");
        _editor.FailingReferenceFiles.Add(Path.GetFullPath(stale));
        _editor.SetFileReferences(good, "Good.Work", new ReferenceSite(good, 5));

        var json = await ResultAsync("workspace/getSymbolCallEdges", new
        {
            targets = new[]
            {
                new { filePath = "src/Gone.cs", symbolPath = "Gone.Run" },
                new { filePath = "src/Stale.cs", symbolPath = "Stale.Go" },
                new { filePath = "src/Good.cs", symbolPath = "Good.Work" }
            },
            maxReferencesPerTarget = 20
        });

        var edge = Assert.Single(Edges(json));
        Assert.Equal("Good.Caller", edge.GetProperty("callerSymbol").GetString());
        Assert.Equal("Good.Work", edge.GetProperty("targetSymbol").GetString());
        Assert.Equal(new[] { "src/Gone.cs:Gone.Run", "src/Stale.cs:Stale.Go" }, Unresolved(json));
    }

    [Fact]
    public async Task GetSymbolCallEdges_ACallerFileWhoseSymbolsFailCostsOnlyItsOwnEdges()
    {
        string work = _editor.Write("src/Work.cs",
            "class Work\n" +
            "{\n" +
            "    public void Run() { }\n" +
            "    public void Caller()\n" +
            "    {\n" +
            "        Run();\n" +
            "    }\n" +
            "}\n");
        string broken = _editor.Write("src/Broken.cs",
            "class Broken\n" +
            "{\n" +
            "    public void Use()\n" +
            "    {\n" +
            "        new Work().Run();\n" +
            "    }\n" +
            "}\n");
        _editor.FailingSymbolFiles.Add(Path.GetFullPath(broken));
        _editor.SetFileReferences(work, "Work.Run", new ReferenceSite(broken, 4), new ReferenceSite(work, 5));

        var json = await ResultAsync("workspace/getSymbolCallEdges", new
        {
            targets = new[] { new { filePath = "src/Work.cs", symbolPath = "Work.Run" } },
            maxReferencesPerTarget = 20
        });

        Assert.Empty(Unresolved(json));
        var edge = Assert.Single(Edges(json));
        Assert.Equal("Work.Caller", edge.GetProperty("callerSymbol").GetString());
    }

    [Fact]
    public async Task GetSymbolCallEdges_AnAbsoluteTargetWithForwardSlashesAndDotDotIsNormalized()
    {
        string svc = _editor.Write("src/Svc.cs",
            "class Svc\n" +
            "{\n" +
            "    public void Run() { }\n" +
            "    public void Caller()\n" +
            "    {\n" +
            "        Run();\n" +
            "    }\n" +
            "}\n");
        _editor.SetFileReferences(svc, "Svc.Run", new ReferenceSite(svc, 5));
        string unnormalized = _editor.Root.Replace('\\', '/') + "/src/../src/Svc.cs";

        var json = await ResultAsync("workspace/getSymbolCallEdges", new
        {
            targets = new[] { new { filePath = unnormalized, symbolPath = "Svc.Run" } },
            maxReferencesPerTarget = 20
        });

        // Roslyn's file-path lookup is exact: the host is asked with the canonical path.
        var query = Assert.Single(_editor.FileReferenceQueries);
        Assert.Equal(Path.GetFullPath(svc), query.FilePath);
        var edge = Assert.Single(Edges(json));
        Assert.Equal("src/Svc.cs", edge.GetProperty("targetFile").GetString());
    }

    [Fact]
    public async Task GetSymbolCallEdges_OverloadsAreOneTargetAndCallsBetweenThemAreNotEdges()
    {
        string calc = _editor.Write("src/Calc.cs",
            "class Calc\n" +                              // 0
            "{\n" +                                       // 1
            "    public int Add(int a) => a;\n" +         // 2
            "    public int Add(int a, int b)\n" +        // 3
            "    {\n" +                                   // 4
            "        return Add(a) + b;\n" +              // 5: one overload calls the other (same target)
            "    }\n" +                                   // 6
            "    public int Use()\n" +                    // 7
            "    {\n" +                                   // 8
            "        return Add(1) + Add(1, 2);\n" +      // 9
            "    }\n" +                                   // 10
            "    public int Other() => Add(3, 4);\n" +    // 11
            "}\n");
        // The editor host unions every overload's references (Roslyn in Visual Studio's VsEditorHost).
        _editor.SetFileReferences(calc, "Calc.Add(int, int)",
            new ReferenceSite(calc, 5), new ReferenceSite(calc, 9), new ReferenceSite(calc, 11));

        var json = await ResultAsync("workspace/getSymbolCallEdges", new
        {
            targets = new[] { new { filePath = "src/Calc.cs", symbolPath = "Calc.Add(int, int)" } },
            maxReferencesPerTarget = 20
        });

        var edges = Edges(json);
        Assert.Equal(new[] { "Calc.Use", "Calc.Other" }, edges.Select(e => e.GetProperty("callerSymbol").GetString()));
        Assert.All(edges, e => Assert.Equal("Calc.Add", e.GetProperty("targetSymbol").GetString()));
    }

    [Fact]
    public async Task GetSymbolCallEdges_RecursionInANamespacedTargetIsNoSelfEdge()
    {
        string order = _editor.Write("src/OrderService.cs",
            "namespace App.Core\n" +                                     // 0
            "{\n" +                                                      // 1
            "    class OrderService\n" +                                 // 2
            "    {\n" +                                                  // 3
            "        public void ApplyDiscount(int amount)\n" +          // 4
            "        {\n" +                                              // 5
            "            if (amount > 0) ApplyDiscount(amount - 1);\n" + // 6: recursion
            "        }\n" +                                              // 7
            "        public void Validate()\n" +                         // 8
            "        {\n" +                                              // 9
            "            ApplyDiscount(5);\n" +                          // 10
            "        }\n" +                                              // 11
            "    }\n" +                                                  // 12
            "}\n");
        _editor.SetFileReferences(order, "OrderService.ApplyDiscount", new ReferenceSite(order, 6), new ReferenceSite(order, 10));

        var json = await ResultAsync("workspace/getSymbolCallEdges", new
        {
            targets = new[] { new { filePath = "src/OrderService.cs", symbolPath = "OrderService.ApplyDiscount" } },
            maxReferencesPerTarget = 20
        });

        var edge = Assert.Single(Edges(json));
        Assert.Equal("App.Core.OrderService.Validate", edge.GetProperty("callerSymbol").GetString());
        Assert.Equal(11, edge.GetProperty("line").GetInt32());
    }

    [Fact]
    public async Task GetSymbolCallEdges_ResolvesARelativeTargetInAnyWorkspaceRoot()
    {
        string second = Path.Combine(Path.GetTempPath(), "wb-hands-host-root2-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Path.Combine(second, "lib"));
        _editor.ExtraRoots.Add(second);
        string util = Path.Combine(second, "lib", "Util.cs");
        File.WriteAllText(util,
            "class Util\n" +
            "{\n" +
            "    public static void Help() { }\n" +
            "    public static void Caller()\n" +
            "    {\n" +
            "        Help();\n" +
            "    }\n" +
            "}\n");
        _editor.SetFileReferences(util, "Util.Help", new ReferenceSite(util, 5));

        var json = await ResultAsync("workspace/getSymbolCallEdges", new
        {
            targets = new[] { new { filePath = "lib/Util.cs", symbolPath = "Util.Help" } },
            maxReferencesPerTarget = 20
        });

        Assert.Empty(Unresolved(json));
        var edge = Assert.Single(Edges(json));
        Assert.Equal("lib/Util.cs", edge.GetProperty("targetFile").GetString());
        Assert.Equal("lib/Util.cs", edge.GetProperty("callerFile").GetString());
        Assert.Equal("Util.Caller", edge.GetProperty("callerSymbol").GetString());
    }
}
