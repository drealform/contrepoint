using System;
using System.Linq;
using WonderBuild.Core.History;
using WonderBuild.Core.Llm.PromptCache;
using WonderBuild.Core.Models;
using WonderBuild.Presentation.Services;
using WonderBuild.Presentation.ViewModels.Components;
using Xunit;

namespace WonderBuild.Presentation.Tests;

public sealed class LlmCallDetailsTests
{
    private static TaskLlmCallRecord Call(string effort, string mode, long ms, int input, int output, int cached, bool ok = true, string model = "gpt-6-luna") =>
        new("Phase 1", "Luna", model, effort, mode, false, ms, input, output, cached, ok, ok ? null : "boom");

    [Fact]
    public void Format_SingleCall_ShowsModelThinkingModeTimeAndTokens()
    {
        string summary = LlmCallSummaryFormatter.Format(new[] { Call("medium", "json", 12400, 4812, 962, 0) });

        Assert.Equal("gpt-6-luna · Medium · JSON · 12.4s · in 4,812 / out 962 / cached 0", summary);
    }

    [Fact]
    public void Format_SeveralCalls_CountsFailuresAndSums()
    {
        string summary = LlmCallSummaryFormatter.Format(new[]
        {
            Call("low", "tools", 1000, 100, 10, 0, ok: false, model: "flash"),
            Call("low", "tools", 2000, 200, 20, 50, model: "flash")
        });

        Assert.Equal("2 calls (1 failed) · flash · Low · tools · 3.0s · in 300 / out 30 / cached 50", summary);
    }

    [Fact]
    public void Format_FreeTextCallWithoutThinking_OmitsMode()
    {
        Assert.Equal("gpt-6-luna · thinking off · 0.5s · in 10 / out 5 / cached 0",
            LlmCallSummaryFormatter.Format(new[] { Call(null!, "text", 500, 10, 5, 0) }));
    }

    [Fact]
    public void UpdateCallSummary_AttachesToItsPhase_WithoutChangingTheViewedPhase()
    {
        var vm = new PromptCompositionViewModel(new DummyClipboardService());
        vm.SetCompositions(new[]
        {
            new PromptCompositionRecord(PhaseId: "Phase 0", PhaseName: "Phase 0"),
            new PromptCompositionRecord(PhaseId: "Phase 1", PhaseName: "Phase 1")
        });
        vm.SelectedPhaseComposition = vm.PhaseCompositions[0];

        vm.UpdateCallSummary("Phase 1", "gpt-6-luna · Medium");

        Assert.Equal("Phase 0", vm.SelectedPhaseComposition?.PhaseId);
        Assert.False(vm.HasCallSummary);
        Assert.Equal("gpt-6-luna · Medium", vm.PhaseCompositions[1].CallSummary);

        vm.SelectedPhaseComposition = vm.PhaseCompositions[1];
        Assert.Equal("gpt-6-luna · Medium", vm.CallSummary);
    }

    [Fact]
    public void DescribeRun_ListsProfileModelThinkingDurationAndTokens_AndSkipsMissingValues()
    {
        var header = new TaskHeaderRecord(Guid.NewGuid(), Guid.NewGuid(), 1, "t", null, DateTime.UtcNow, null, TaskRunStatus.Completed,
            TaskMutationSummary.Empty, ProfileName: "Local Gateway-Flash", ModelName: "flash", ReasoningLevel: "Medium", DurationMs: 24300, TotalTokens: 18402,
            ScopeNames: new[] { "Presentation.Common", "Presentation.Tests" });
        var legacy = header with { ProfileName = null, ModelName = null, ReasoningLevel = null, DurationMs = null, TotalTokens = 0, ScopeNames = null };

        Assert.Equal(
            string.Join(Environment.NewLine, "Profile: Local Gateway-Flash (flash)", "Thinking: Medium", "Scope: Presentation.Common, Presentation.Tests", "24.3 s · 18,402 tokens"),
            TaskTabViewModel.DescribeRun(header));
        Assert.Contains("Scope: whole workspace", TaskTabViewModel.DescribeRun(header with { ScopeNames = Array.Empty<string>() }));
        Assert.Equal(string.Empty, TaskTabViewModel.DescribeRun(legacy));
    }
}
