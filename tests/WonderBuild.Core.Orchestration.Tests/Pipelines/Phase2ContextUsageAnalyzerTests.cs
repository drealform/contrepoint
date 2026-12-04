using WonderBuild.Core.Ipc;

namespace WonderBuild.Core.Orchestration.Tests.Pipelines;

public sealed class Phase2ContextUsageAnalyzerTests
{
    private static readonly WorkspaceSymbolMapPayload SymbolMap = new(new[]
    {
        new FileSymbolOutline("C:/ws/src/Store.cs", new[] { new OutlineSymbol("SessionStore : IStore", "class", 1, 9, new[] { new OutlineSymbol("Load(string)", "method", 2, 4) }) }),
        new FileSymbolOutline("C:/ws/src/Unused.cs", new[] { new OutlineSymbol("Telemetry", "class", 1, 9) })
    });

    private const string Context =
        "=== TARGET PROJECT SYMBOL OUTLINE (PHASE 1 EXTENDED) ===\n" +
        "Legend: [path] then the file's symbols.\n" +
        "[src/Worker.cs]\n  class Worker\n    Run() : void\n" +
        "[src/Store.cs]\n  class SessionStore\n" +
        "[src/Clock.cs]\n  class SystemClock\n    UtcNow : DateTime\n" +
        "[src/Idle.cs]\n  class IdleTimer\n    Restart() : void\n" +
        "========================================================\n\n" +
        "=== PROJECT FILE INVENTORY ===\nsrc: Worker.cs, Store.cs, Clock.cs, Idle.cs\n==============================\n\n" +
        "=== REQUISITIONED WORKSPACE FILES ===\n" +
        "[File: src/Worker.cs]\n```\nclass Worker {}\n```\n[File: src/Store.cs]\n```\nclass SessionStore {}\n```\n" +
        "[File: src/Unused.cs]\n```\nclass Telemetry {}\n```\n[File: docs/notes.md]\n```\ntext\n```\n=====================================";

    private static Phase2ContextUsageReport Analyze() => Phase2ContextUsageAnalyzer.Analyze(
        Context,
        new[] { new TargetChangeItem("t1", "src/Worker.cs", "d", "Worker", MutationAction.ReplaceBlock, "a") },
        new[] { "var s = new SessionStore(); s.Load(path); var now = SystemClock.UtcNow;" },
        SymbolMap);

    [Fact]
    public void EachSentFile_IsEditedReferencedUnreferencedOrUnknown()
    {
        var report = Analyze();

        ContextFileUse Use(string path) => report.Files.Single(f => f.Path == path).Use;
        Assert.Equal(ContextFileUse.Edited, Use("src/Worker.cs"));
        Assert.Equal(ContextFileUse.Referenced, Use("src/Store.cs"));
        Assert.Equal(ContextFileUse.Unreferenced, Use("src/Unused.cs"));
        Assert.Equal(ContextFileUse.Unknown, Use("docs/notes.md"));
        Assert.Contains("Unreferenced files: src/Unused.cs", report.Summary());
    }

    [Fact]
    public void TheNarrowedOutline_KeepsTargetAndPlanRelatedEntries_AndLeavesTheRestOfTheContext()
    {
        var targets = new[]
        {
            new TargetChangeItem("t1", "src/Worker.cs", "Use the clock", "Worker", MutationAction.ReplaceBlock, "a", Consumes: new[] { "SystemClock" })
        };

        string narrowed = Phase2OutlineFilter.Filter(Context, targets, "notes", SymbolMap, out int removed);

        Assert.Equal(2, removed);
        Assert.DoesNotContain("[src/Idle.cs]", narrowed);
        Assert.DoesNotContain("[src/Store.cs]\n", narrowed);
        Assert.Contains("[src/Worker.cs]", narrowed);
        Assert.Contains("[src/Clock.cs]", narrowed);
        Assert.Contains("=== PROJECT FILE INVENTORY ===", narrowed);
        Assert.Contains("[File: src/Unused.cs]", narrowed);
        Assert.Contains("========================================================\n\n=== PROJECT FILE INVENTORY", narrowed);
    }

    [Fact]
    public void EachOutlineEntry_IsTargetSentWholeReferencedOrUnreferenced_FromItsOwnLinesWhenUnmapped()
    {
        var report = Analyze();

        ContextFileUse Use(string path) => report.OutlineEntries.Single(e => e.Path == path).Use;
        Assert.Equal(4, report.OutlineEntries.Count);
        Assert.Equal(ContextFileUse.Edited, Use("src/Worker.cs"));
        Assert.Equal(ContextFileUse.SentWhole, Use("src/Store.cs"));
        Assert.Equal(ContextFileUse.Referenced, Use("src/Clock.cs"));
        Assert.Equal(ContextFileUse.Unreferenced, Use("src/Idle.cs"));
        Assert.True(report.OutlineHeaderTokens > 0);
        Assert.True(report.InventoryTokens > 0);
        Assert.Contains("Largest unreferenced outline entries: src/Idle.cs", report.Summary());
    }
}
