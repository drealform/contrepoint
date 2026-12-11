using System;
using System.Collections.Generic;
using System.Linq;
using WonderBuild.Core.Llm;
using WonderBuild.Core.Orchestration.Pipelines.Phases;
using WonderBuild.Core.Orchestration.PromptCache;

namespace WonderBuild.Core.Orchestration.Tests.Llm;

public sealed class OutlineWarmUpTests
{
    private static readonly DateTimeOffset T0 = new(2026, 12, 10, 12, 0, 0, TimeSpan.Zero);

    private static List<LlmChatMessage> Composed(IEnumerable<string> chunks) =>
        new[] { new LlmChatMessage(LlmRole.System, "system"), new LlmChatMessage(LlmRole.User, "knowledge"), new LlmChatMessage(LlmRole.Assistant, "ack") }
            .Concat(chunks.Select(c => new LlmChatMessage(LlmRole.User, c)))
            .Append(new LlmChatMessage(LlmRole.User, "the task"))
            .ToList();

    [Fact]
    public void OutlinePrefix_EndsAtTheBaseChunks_BeforeTheUpdatesAndTheTask()
    {
        var entries = new[] { "e1", "e2", "e3", "e4", DiscoveryOutlineChunker.UpdatesHeader, "u1" };
        var chunks = new[] { "e1\ne2", "e3\ne4", DiscoveryOutlineChunker.UpdatesHeader + "\nu1" };
        var arranged = new ArrangedOutline(new ContextChunks(chunks, LongLived: true), new OutlineOrder(entries, new[] { 2, 4, 6 }, 10, T0), 4, 1, Sorted: false);

        var prefix = RunContextWarmUp.OutlinePrefix(Composed(chunks), arranged)!;

        Assert.Equal(new[] { "system", "knowledge", "ack", "e1\ne2", "e3\ne4" }, prefix.Select(m => m.Content));
    }

    [Fact]
    public void OutlinePrefix_LeavesOutTheClosing_WhenNothingWasUpdated()
    {
        var entries = new[] { "e1", "e2", "e3" };
        var chunks = new[] { "e1\ne2", "e3", "closing" };
        var arranged = new ArrangedOutline(new ContextChunks(chunks, LongLived: true), new OutlineOrder(entries, new[] { 2, 3 }, 0, T0), 0, 0, Sorted: true);

        var prefix = RunContextWarmUp.OutlinePrefix(Composed(chunks), arranged)!;

        Assert.Equal("e3", prefix[^1].Content);
        Assert.Equal(5, prefix.Count);
    }

    [Fact]
    public void OutlinePrefix_IsNull_WithoutABaseChunk()
    {
        var arranged = new ArrangedOutline(new ContextChunks(Array.Empty<string>()), new OutlineOrder(Array.Empty<string>(), Array.Empty<int>(), 0, T0), 0, 0, Sorted: true);
        Assert.Null(RunContextWarmUp.OutlinePrefix(Composed(Array.Empty<string>()), arranged));
    }

    [Fact]
    public void AWarmedOutline_IsWarmedAgain_OnlyWhenItChangesOrAgesOut()
    {
        var tracker = new DiscoveryOutlineCacheTracker();
        Assert.True(tracker.NeedsWarmUp("k", "A", T0));

        tracker.RecordWarmUp("k", "A", 30_000, T0);

        Assert.False(tracker.NeedsWarmUp("k", "A", T0.AddMinutes(30)));
        Assert.True(tracker.NeedsWarmUp("k", "B", T0.AddMinutes(30)));
        Assert.True(tracker.NeedsWarmUp("k", "A", T0 + DiscoveryOutlineCacheTracker.CacheLifetime + TimeSpan.FromMinutes(1)));
        Assert.True(tracker.NeedsWarmUp("other workspace", "A", T0));
    }

    [Fact]
    public void AMissedWarmUp_WarmsAgain_AndTwoMissesInARowPauseWarming()
    {
        var tracker = new DiscoveryOutlineCacheTracker();
        tracker.RecordWarmUp("k", "A", 30_000, T0);

        Assert.False(tracker.RecordWarmedPhase0("k", "A", 29_000, T0)); // a hit: stays warm
        Assert.False(tracker.NeedsWarmUp("k", "A", T0));

        Assert.False(tracker.RecordWarmedPhase0("k", "A", 0, T0)); // the cache was gone: warm again
        Assert.True(tracker.NeedsWarmUp("k", "A", T0));

        tracker.RecordWarmUp("k", "A", 30_000, T0);
        Assert.True(tracker.RecordWarmedPhase0("k", "A", 1_000, T0)); // a second miss in a row: pause
        Assert.False(tracker.NeedsWarmUp("k", "A", T0.AddMinutes(10)));
        Assert.True(tracker.NeedsWarmUp("k", "A", T0 + DiscoveryOutlineCacheTracker.CacheLifetime + TimeSpan.FromMinutes(1)));
    }

    [Fact]
    public void APhase0WithoutReportedCacheTokens_ChangesNothing()
    {
        var tracker = new DiscoveryOutlineCacheTracker();
        tracker.RecordWarmUp("k", "A", 30_000, T0);

        Assert.False(tracker.RecordWarmedPhase0("k", "A", null, T0));
        Assert.False(tracker.NeedsWarmUp("k", "A", T0));
    }
}
