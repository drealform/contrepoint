using System.Collections.Generic;
using System.Linq;
using WonderBuild.Core.Llm.PromptCache;
using WonderBuild.Presentation.ViewModels.Components;
using Xunit;

namespace WonderBuild.Presentation.Tests;

public sealed class PromptCompositionRunContextSplitTests
{
    private static PromptCompositionViewModel Show(params PromptSegmentItem[] segments)
    {
        var vm = new PromptCompositionViewModel(new DummyClipboardService());
        vm.UpdateComposition(new PromptCompositionRecord(Segments: segments.ToList(), PhaseId: "Phase 1", PhaseName: "Phase 1"));
        return vm;
    }

    [Fact]
    public void SplitRunContext_OrdersCodeAboveAstAboveCachedTiers_AndFeedsBreakdownPercents()
    {
        var vm = Show(
            new PromptSegmentItem(Id: "T0", Bytes: 100, PercentOfTotal: 20.0),
            new PromptSegmentItem(Id: "RA", Content: "outline", Bytes: 150, PercentOfTotal: 30.0),
            new PromptSegmentItem(Id: "RC", Content: "code", Bytes: 200, PercentOfTotal: 40.0),
            new PromptSegmentItem(Id: "T1", Bytes: 50, PercentOfTotal: 10.0));

        Assert.Equal(new[] { "T1", "RC", "RA", "T0" }, vm.Segments.Select(s => s.Id));
        Assert.Equal("RC", vm.SelectedSegment?.Id);
        Assert.Equal("30.0%", vm.AstPercentDisplay);
        Assert.Equal("40.0%", vm.FilesPercentDisplay);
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
        Assert.Equal("0.0%", vm.AstPercentDisplay);
    }
}
