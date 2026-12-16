using System.Collections.Generic;
using System.Linq;
using WonderBuild.Core.Llm;
using WonderBuild.Core.Llm.PromptCache;
using Xunit;

namespace WonderBuild.Core.Tests.PromptCache;

public sealed class PromptCacheReportTests
{
    // Estimated sizes in prompt order: tools 1,000, system 1,000, knowledge 2,000, run context 5,000, journal 500, tail 500.
    private static PromptCompositionRecord Phase(string note = "") => PromptCacheReport.Report(new PromptCompositionRecord(
        Segments: new List<PromptSegmentItem>
        {
            new(Id: "T1", EstimatedTokens: 500),
            new(Id: "RC", EstimatedTokens: 5_000),
            new(Id: "H0", EstimatedTokens: 500),
            new(Id: "L1", EstimatedTokens: 2_000),
            new(Id: "L0", EstimatedTokens: 1_000),
            new(Id: "T0", EstimatedTokens: 1_000),
            new(Id: "RA", EstimatedTokens: 0),
        },
        PhaseId: "Phase 2",
        PhaseName: "Phase 2") with { CacheNote = note });

    private static string Status(PromptCompositionRecord record, string id) => record.Segments.Single(s => s.Id == id).CacheStatus;

    [Fact]
    public void BeforeAnyCall_NothingIsClaimed()
    {
        var record = Phase();

        Assert.Equal("Awaiting the call", record.CacheVerdict);
        Assert.False(record.IsCacheHit);
        Assert.Equal(PromptCacheReport.AwaitingStatus, Status(record, "L0"));
        Assert.Equal(PromptCacheReport.NotSentStatus, Status(record, "RA"));
    }

    [Fact]
    public void AProviderHit_IsShownAsTheShareOfInput_AndReachesThroughThePromptInOrder()
    {
        var record = PromptCacheReport.WithCall(Phase(), new TokenUsageInfo(10_000, 200, CachedTokens: 4_000, IsFinal: true), 200_000);

        Assert.Equal("✓ Cached", record.CacheVerdict);
        Assert.Contains("4,000 of 10,000 input tokens (40%) read from the provider's cache", record.CacheVerdictDetail);
        Assert.True(record.IsCacheHit);
        Assert.Equal(PromptCacheReport.CachedStatus, Status(record, "T0"));
        Assert.Equal(PromptCacheReport.CachedStatus, Status(record, "L1"));
        Assert.Equal(PromptCacheReport.SentStatus, Status(record, "RC"));
        Assert.Equal(PromptCacheReport.SentStatus, Status(record, "T1"));
    }

    [Fact]
    public void AMiss_SaysSo_WithThePipelinesOwnNote()
    {
        var record = PromptCacheReport.WithCall(Phase("Phase 2 cannot reuse Phase 1's prompt cache: thinking differs."),
            new TokenUsageInfo(10_000, 200, CachedTokens: 0, IsFinal: true), 0);

        Assert.Equal("✗ Not cached", record.CacheVerdict);
        Assert.Contains("The provider reported no cached input.", record.CacheVerdictDetail);
        Assert.Contains("thinking differs", record.CacheVerdictDetail);
        Assert.False(record.IsCacheHit);
        Assert.All(record.Segments.Where(s => s.EstimatedTokens > 0), s => Assert.Equal(PromptCacheReport.SentStatus, s.CacheStatus));
    }

    [Fact]
    public void AKeptProxyChat_IsShownAsHeldByTheChat_NotAsTheProvidersCache()
    {
        var record = PromptCacheReport.WithCall(Phase(),
            new TokenUsageInfo(10_000, 200, CachedTokens: 9_250, IsFinal: true, HeldByChatTokens: 9_250), 0);

        Assert.Equal("✓ Held by chat", record.CacheVerdict);
        Assert.Contains("~9,250 of 10,000 input tokens (92.5%) were already in the kept proxy chat", record.CacheVerdictDetail);
        Assert.Contains("Brain's estimate", record.CacheVerdictDetail);
        Assert.Equal(PromptCacheReport.HeldStatus, Status(record, "RC"));
        Assert.Equal(PromptCacheReport.PartlyHeldStatus, Status(record, "H0"));
        Assert.Equal(PromptCacheReport.SentStatus, Status(record, "T1"));
    }

    [Fact]
    public void APhaseOfSeveralCalls_ShowsThemAll()
    {
        var first = PromptCacheReport.WithCall(Phase(), new TokenUsageInfo(10_000, 100, CachedTokens: 0, IsFinal: true), 0);
        // The phase's next call composes again; its record keeps the calls counted so far.
        var second = PromptCacheReport.CarryCalls(first, Phase());
        var both = PromptCacheReport.WithCall(second, new TokenUsageInfo(10_000, 100, CachedTokens: 9_000, IsFinal: true), 0);

        Assert.Equal(2, both.Calls);
        Assert.Equal((20_000, 200, 9_000), (both.InputTokens, both.OutputTokens, both.ActualCachedTokens));
        Assert.Contains("9,000 of 20,000 input tokens (45%) read from the provider's cache over 2 calls", both.CacheVerdictDetail);
    }

    [Fact]
    public void ARecordSavedBeforeCallsWereCounted_StillShowsItsFigures()
    {
        var saved = Phase() with { InputTokens = 10_000, ActualCachedTokens = 4_000 };

        var record = PromptCacheReport.Report(saved);

        Assert.Equal(1, PromptCacheReport.CallsOf(record));
        Assert.Equal("✓ Cached", record.CacheVerdict);
    }
}
