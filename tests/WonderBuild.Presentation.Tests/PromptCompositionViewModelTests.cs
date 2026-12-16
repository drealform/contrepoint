using System;
using System.Collections.Generic;
using System.Globalization;
using System.Threading.Tasks;
using WonderBuild.Core.Llm;
using WonderBuild.Core.Llm.PromptCache;
using WonderBuild.Presentation.Common;
using WonderBuild.Presentation.ViewModels.Components;
using Xunit;

namespace WonderBuild.Presentation.Tests;

public sealed class PromptCompositionViewModelTests
{
    [Fact]
    public void UpdateComposition_AddsPhaseRecordAndSelectsIt()
    {
        var clipboard = new DummyClipboardService();
        var vm = new PromptCompositionViewModel(clipboard);

        var seg1 = new PromptSegmentItem(
            Id: "L1",
            Name: "System Rules",
            Content: "System instruction content",
            Bytes: 1024,
            EstimatedTokens: 256,
            PercentOfTotal: 25.0,
            CacheStatus: "Cached",
            AccentColorHex: "#4EC9B0");

        var seg2 = new PromptSegmentItem(
            Id: "R",
            Name: "Workspace Context",
            Content: "Workspace file tree and symbols",
            Bytes: 3072,
            EstimatedTokens: 768,
            PercentOfTotal: 75.0,
            CacheStatus: "Cached",
            AccentColorHex: "#CE9178");

        var record = new PromptCompositionRecord(
            Proof: new PrefixProofRecord(SessionPrefixBytes: 4096, SessionPrefixHash: "a1b2c3d4", EstimatedSessionTokens: 1024),
            Segments: new List<PromptSegmentItem> { seg1, seg2 },
            ExpectedCacheableTokens: 1024,
            ActualCachedTokens: 0,
            PhaseId: "Phase_Discovery",
            PhaseName: "Discovery");

        vm.UpdateComposition(record);

        Assert.Single(vm.PhaseCompositions);
        Assert.Same(record, vm.SelectedPhaseComposition);
        Assert.Equal(2, vm.Segments.Count);
        // By default, RefreshDisplayedSegments prefers "R"
        Assert.Equal("R", vm.SelectedSegment?.Id);
        Assert.Equal("Workspace file tree and symbols", vm.SelectedSegmentContent);
        Assert.Contains("[R] Workspace Context", vm.SelectedSegmentHeader);
        Assert.Equal("a1b2c3d4", vm.SessionPrefixHash);
    }

    [Fact]
    public void UpdateComposition_ExistingPhaseId_ReplacesRecordInPlace()
    {
        var clipboard = new DummyClipboardService();
        var vm = new PromptCompositionViewModel(clipboard);

        var record1 = new PromptCompositionRecord(
            Proof: new PrefixProofRecord(SessionPrefixBytes: 1000, SessionPrefixHash: "hash1"),
            PhaseId: "Phase_Planning",
            PhaseName: "Planning");

        var record2 = new PromptCompositionRecord(
            Proof: new PrefixProofRecord(SessionPrefixBytes: 2000, SessionPrefixHash: "hash2"),
            PhaseId: "Phase_Planning",
            PhaseName: "Planning Updated");

        vm.UpdateComposition(record1);
        Assert.Single(vm.PhaseCompositions);
        Assert.Equal("hash1", vm.SessionPrefixHash);

        vm.UpdateComposition(record2);
        Assert.Single(vm.PhaseCompositions);
        Assert.Equal("hash2", vm.SessionPrefixHash);
        Assert.Equal("Planning Updated", vm.SelectedPhaseComposition?.PhaseName);
    }

    [Fact]
    public async Task CopySegmentContentCommand_CopiesSelectedSegmentToClipboard()
    {
        var clipboard = new DummyClipboardService();
        var vm = new PromptCompositionViewModel(clipboard);

        var seg = new PromptSegmentItem(
            Id: "L1",
            Name: "Directives",
            Content: "Exact system directives to copy");

        var record = new PromptCompositionRecord(
            Segments: new List<PromptSegmentItem> { seg },
            PhaseId: "Phase_1");

        vm.UpdateComposition(record);
        vm.SelectedSegment = seg;

        var asyncCommand = Assert.IsAssignableFrom<AsyncRelayCommand>(vm.CopySegmentContentCommand);
        await asyncCommand.ExecuteAsync();

        Assert.Equal("Exact system directives to copy", clipboard.LastCopiedText);
    }

    [Fact]
    public void Clear_ResetsAllCollectionsAndProperties()
    {
        var clipboard = new DummyClipboardService();
        var vm = new PromptCompositionViewModel(clipboard);

        var seg = new PromptSegmentItem(Id: "L1", Name: "Test", Content: "Body");
        var record = new PromptCompositionRecord(
            Segments: new List<PromptSegmentItem> { seg },
            PhaseId: "Phase_1");

        vm.UpdateComposition(record);
        Assert.NotEmpty(vm.PhaseCompositions);
        Assert.NotEmpty(vm.Segments);

        vm.Clear();

        Assert.Empty(vm.PhaseCompositions);
        Assert.Empty(vm.Segments);
        Assert.Null(vm.SelectedPhaseComposition);
        Assert.Null(vm.SelectedSegment);
        Assert.Equal("--", vm.SessionPrefixLength);
    }

    [Fact]
    public void SetCompositions_LoadsBatchRecordsAndSelectsLast()
    {
        var clipboard = new DummyClipboardService();
        var vm = new PromptCompositionViewModel(clipboard);

        var seg1 = new PromptSegmentItem(Id: "L1", Name: "System", Content: "Instruction");
        var seg2 = new PromptSegmentItem(Id: "L2", Name: "Workspace", Content: "AST");
        var rec1 = new PromptCompositionRecord(
            PhaseId: "Phase_1",
            PhaseName: "Phase One",
            Segments: new List<PromptSegmentItem> { seg1 });
        var rec2 = new PromptCompositionRecord(
            PhaseId: "Phase_2",
            PhaseName: "Phase Two",
            Segments: new List<PromptSegmentItem> { seg2 });

        vm.SetCompositions(new[] { rec1, rec2 });

        Assert.Equal(2, vm.PhaseCompositions.Count);
        Assert.Same(rec2, vm.SelectedPhaseComposition);
        Assert.Single(vm.Segments);
        Assert.Equal("L2", vm.SelectedSegment?.Id);

        // Empty/null clears compositions
        vm.SetCompositions(null);
        Assert.Empty(vm.PhaseCompositions);
        Assert.Null(vm.SelectedPhaseComposition);
        Assert.Empty(vm.Segments);
    }

    [Fact]
    public void VialSegments_CalculateFluidHeightDynamically_MatchingVialTargetHeightAndRowCount()
    {
        var clipboard = new DummyClipboardService();
        var vm = new PromptCompositionViewModel(clipboard);

        var segs = new List<PromptSegmentItem>
        {
            new(Id: "T1", PercentOfTotal: 10.0),
            new(Id: "R",  PercentOfTotal: 50.0),
            new(Id: "H0", PercentOfTotal: 20.0),
            new(Id: "L1", PercentOfTotal: 20.0)
        };
        var rec = new PromptCompositionRecord(
            PhaseId: "Phase_1",
            Segments: segs);

        vm.SetCompositions(new[] { rec });

        Assert.Equal(4, vm.VialSegments.Count);
        double totalHeight = vm.VialSegments.Sum(s => s.FluidHeight);
        Assert.Equal(vm.VialTargetHeight, Math.Round(totalHeight, 1));

        // When VialTargetHeight changes, all strata adapt to the new single source of truth
        vm.VialTargetHeight = 150.0;
        double newTotalHeight = vm.VialSegments.Sum(s => s.FluidHeight);
        Assert.Equal(150.0, Math.Round(newTotalHeight, 1));
    }

    [Fact]
    public void VialSegments_NormalizesFluidHeights_WhenPercentSumExceeds100()
    {
        var clipboard = new DummyClipboardService();
        var vm = new PromptCompositionViewModel(clipboard);

        // Simulates over-reported percentages (e.g. output instructions excluded from the old denominator)
        var segs = new List<PromptSegmentItem>
        {
            new(Id: "T1", PercentOfTotal: 60.0),
            new(Id: "R",  PercentOfTotal: 40.0),
            new(Id: "H0", PercentOfTotal: 25.0),
            new(Id: "L1", PercentOfTotal: 15.0)
        };
        var rec = new PromptCompositionRecord(
            PhaseId: "Phase_1",
            Segments: segs);

        vm.SetCompositions(new[] { rec });

        double totalHeight = vm.VialSegments.Sum(s => s.FluidHeight);
        Assert.Equal(vm.VialTargetHeight, Math.Round(totalHeight, 1));

        // Every tier keeps its reserved minimum even when starved by normalization
        Assert.All(vm.VialSegments, s => Assert.True(s.FluidHeight >= 4.0));
    }

    [Fact]
    public void VialSegments_NormalizesLegacyOver100SingleSegmentAndSuppressesSmallSliverLabels()
    {
        var clipboard = new DummyClipboardService();
        var vm = new PromptCompositionViewModel(clipboard);

        // Exact reproduction of screenshot: T1=117.9% (3625 B), R=8.8% (272 B), H0=54.4% (1672 B), L1=0% (0 B), L0=5.6% (172 B), T0=1.2% (36 B)
        var segs = new List<PromptSegmentItem>
        {
            new(Id: "T1", Bytes: 3625, PercentOfTotal: 117.9),
            new(Id: "R",  Bytes: 272,  PercentOfTotal: 8.8),
            new(Id: "H0", Bytes: 1672, PercentOfTotal: 54.4),
            new(Id: "L1", Bytes: 0,    PercentOfTotal: 0.0),
            new(Id: "L0", Bytes: 172,  PercentOfTotal: 5.6),
            new(Id: "T0", Bytes: 36,   PercentOfTotal: 1.2)
        };
        var rec = new PromptCompositionRecord(PhaseId: "Phase_1", Segments: segs);

        vm.SetCompositions(new[] { rec });

        double sumPct = vm.VialSegments.Sum(s => s.PercentOfTotal);
        Assert.InRange(sumPct, 99.5, 100.5);
        Assert.All(vm.VialSegments, s => Assert.InRange(s.PercentOfTotal, 0.0, 100.0));

        var t1 = Assert.Single(vm.VialSegments, s => s.Id == "T1");
        Assert.Equal(62.7, t1.PercentOfTotal);
        Assert.True(t1.HasVisibleLabel);

        // L0 (172 B -> 3.0%, FluidHeight 8.6px) and R (272 B -> 4.7%, FluidHeight 11.1px) do not fit a 15px text pill
        var l0 = Assert.Single(vm.VialSegments, s => s.Id == "L0");
        Assert.False(l0.HasVisibleLabel);

        var r = Assert.Single(vm.VialSegments, s => s.Id == "R");
        Assert.False(r.HasVisibleLabel);
    }

    [Fact]
    public void SelectedPhaseComposition_NullCoercion_RecoversLatestPhaseWhenCompositionsExist()
    {
        var clipboard = new DummyClipboardService();
        var vm = new PromptCompositionViewModel(clipboard);

        var segs = new List<PromptSegmentItem> { new(Id: "T1", PercentOfTotal: 100.0) };
        var rec1 = new PromptCompositionRecord(PhaseId: "Phase_1", PhaseName: "Phase 1", Segments: segs);
        var rec2 = new PromptCompositionRecord(PhaseId: "Phase_2", PhaseName: "Phase 2", Segments: segs);

        vm.SetCompositions(new[] { rec1, rec2 });
        Assert.Same(rec2, vm.SelectedPhaseComposition);
        Assert.Single(vm.VialSegments);

        // Simulate WPF Selector two-way binding pushing null on collection clear or tab unload
        vm.SelectedPhaseComposition = null;

        // Auto-recovers to PhaseCompositions[^1] rather than leaving vial empty
        Assert.Same(rec2, vm.SelectedPhaseComposition);
        Assert.Single(vm.VialSegments);
        Assert.Single(vm.Segments);
    }

    [Fact]
    public void UpdateCallUsage_SetsCacheVerdict_AndPreservesVialAndSegmentState()
    {
        var clipboard = new DummyClipboardService();
        var vm = new PromptCompositionViewModel(clipboard);

        var segs = new List<PromptSegmentItem> { new(Id: "L0", PercentOfTotal: 40.0), new(Id: "R", PercentOfTotal: 60.0) };
        var rec = new PromptCompositionRecord(
            Proof: new PrefixProofRecord(SessionPrefixBytes: 2048, SessionPrefixHash: "test_hash"),
            Segments: segs,
            PhaseId: "Phase_1",
            PhaseName: "Phase 1",
            ExpectedCacheableTokens: 1000,
            ActualCachedTokens: 0);

        vm.UpdateComposition(rec);
        Assert.Equal(2, vm.VialSegments.Count);
        Assert.Equal(2, vm.Segments.Count);

        // When task finishes and actual tokens are reported (full cache hit)
        vm.UpdateCallUsage("Phase_1", new TokenUsageInfo(4000, 300, 4300, CachedTokens: 1000, IsFinal: true), 200_000);

        Assert.True(vm.IsCacheHit);
        Assert.NotEqual("Awaiting Execution", vm.CacheVerdict);
        Assert.Equal($"{1000.ToString("N0", CultureInfo.CurrentCulture)} (25%)", vm.ActualCachedTokens);
        Assert.Equal(2, vm.VialSegments.Count);
        Assert.Equal(2, vm.Segments.Count);
        Assert.Equal("test_hash", vm.SessionPrefixHash);
        Assert.Equal((4000, 300, 200_000), (vm.PhaseCompositions[0].InputTokens, vm.PhaseCompositions[0].OutputTokens, vm.PhaseCompositions[0].ContextWindow));
    }

    [Fact]
    public void UpdateCallUsage_AttributesToReportingPhase_AndIgnoresUnknownPhases()
    {
        var vm = new PromptCompositionViewModel(new DummyClipboardService());
        var phase0 = new PromptCompositionRecord(PhaseId: "Phase 0", PhaseName: "Phase 0", ExpectedCacheableTokens: 800);
        var phase1 = new PromptCompositionRecord(PhaseId: "Phase 1", PhaseName: "Phase 1", ExpectedCacheableTokens: 800);
        vm.SetCompositions(new[] { phase0, phase1 });
        vm.SelectedPhaseComposition = vm.PhaseCompositions[0];

        vm.UpdateCallUsage("Phase 1", new TokenUsageInfo(2000, 100, 2100, CachedTokens: 700, IsFinal: true), 0);
        vm.UpdateCallUsage("Phase 2", new TokenUsageInfo(2000, 100, 2100, CachedTokens: 900, IsFinal: true), 0);

        Assert.Equal("Phase 0", vm.SelectedPhaseComposition?.PhaseId);
        Assert.Equal(0, vm.PhaseCompositions[0].ActualCachedTokens);
        Assert.Equal(700, vm.PhaseCompositions[1].ActualCachedTokens);
    }

    [Fact]
    public void EnsureSelectionAndSegments_HealsDesynchronizedEmptyVial()
    {
        var clipboard = new DummyClipboardService();
        var vm = new PromptCompositionViewModel(clipboard);

        var segs = new List<PromptSegmentItem> { new(Id: "T1", PercentOfTotal: 100.0) };
        var rec = new PromptCompositionRecord(PhaseId: "Phase_1", Segments: segs);

        vm.UpdateComposition(rec);
        Assert.Single(vm.VialSegments);

        // Manually clear segments to simulate desynchronization
        vm.VialSegments.Clear();
        Assert.Empty(vm.VialSegments);

        // Tab switch or task finish invokes EnsureSelectionAndSegments
        vm.EnsureSelectionAndSegments();

        Assert.Single(vm.VialSegments);
        Assert.Single(vm.Segments);
        Assert.NotNull(vm.SelectedPhaseComposition);
    }
}

public sealed class PromptCompositionRunContextSplitTests
{
    private static PromptCompositionViewModel Show(params PromptSegmentItem[] segments)
    {
        var vm = new PromptCompositionViewModel(new DummyClipboardService());
        vm.UpdateComposition(new PromptCompositionRecord(Segments: segments.ToList(), PhaseId: "Phase 1", PhaseName: "Phase 1"));
        return vm;
    }

    [Fact]
    public void SplitRunContext_OrdersCodeAboveAstAboveCachedTiers()
    {
        var vm = Show(
            new PromptSegmentItem(Id: "T0", Bytes: 100, PercentOfTotal: 20.0),
            new PromptSegmentItem(Id: "RA", Content: "outline", Bytes: 150, PercentOfTotal: 30.0),
            new PromptSegmentItem(Id: "RC", Content: "code", Bytes: 200, PercentOfTotal: 40.0),
            new PromptSegmentItem(Id: "T1", Bytes: 50, PercentOfTotal: 10.0));

        Assert.Equal(new[] { "T1", "RC", "RA", "T0" }, vm.Segments.Select(s => s.Id));
        Assert.Equal("RC", vm.SelectedSegment?.Id);
        Assert.False(vm.Segments.Single(s => s.Id == "RA").IsCachedTier);
        Assert.True(vm.Segments.Single(s => s.Id == "T0").IsCachedTier);
        Assert.Equal("outline\n\ncode", vm.HydrationSegmentSummary);
    }

    [Fact]
    public void LegacyCombinedRunContext_IsStillSelectedAndSummarized()
    {
        var vm = Show(
            new PromptSegmentItem(Id: "L0", Bytes: 100, PercentOfTotal: 40.0),
            new PromptSegmentItem(Id: "R", Content: "legacy context", Bytes: 150, PercentOfTotal: 60.0));

        Assert.Equal("R", vm.SelectedSegment?.Id);
        Assert.Equal("legacy context", vm.HydrationSegmentSummary);
    }
}

public sealed class VialFluidLayoutCalculatorTests
{
    [Fact]
    public void CalculateTierHeight_ReservesBaseMinHeightAtZeroPercent()
    {
        double height = VialFluidLayoutCalculator.CalculateTierHeight(0.0, 200.0);
        Assert.Equal(VialFluidLayoutCalculator.BaseMinTierHeight, height);
    }

    [Fact]
    public void CalculateTierHeight_CalculatesExpectedProportionalHeight()
    {
        // Reserved base = 6 * 4 = 24px; dynamic pool = 176px; 50% => 4 + 88 = 92px
        double height = VialFluidLayoutCalculator.CalculateTierHeight(50.0, 200.0);
        Assert.Equal(92.0, height);
    }
}

public sealed class PromptCompositionSizeDisplayTests
{
    [Theory]
    [InlineData(1536, "1.5 KB")]
    [InlineData(1024 * 1024, "1.00 MB")]
    [InlineData(1024 * 1024 + 512 * 1024, "1.50 MB")]
    [InlineData(500, "500 B")]
    public void TotalContextSizeDisplay_ShowsKilobytesWithOneDecimalAndMegabytesWithTwo(int bytes, string expectedSize)
    {
        var original = CultureInfo.CurrentCulture;
        CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;
        try
        {
            var vm = new PromptCompositionViewModel(new DummyClipboardService());
            var segment = new PromptSegmentItem("R", "Workspace", "x", bytes, 10, 100.0, "Cached", "#CE9178");
            vm.UpdateComposition(new PromptCompositionRecord(Segments: new List<PromptSegmentItem> { segment }, PhaseId: "P", PhaseName: "P"));

            Assert.Equal($"10 tokens ({expectedSize})", vm.TotalContextSizeDisplay);
        }
        finally
        {
            CultureInfo.CurrentCulture = original;
        }
    }
}
