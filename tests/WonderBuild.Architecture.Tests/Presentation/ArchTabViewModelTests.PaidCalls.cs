using WonderBuild.Presentation.Architecture;
using WonderBuild.Presentation.Common;

namespace WonderBuild.Architecture.Tests.Presentation;

/// <summary>Every paid call runs through one runner (the slot, the busy state, the failure with what Try again needs).</summary>
public sealed partial class ArchTabViewModelTests
{
    [Fact]
    public async Task A_failed_paid_call_reports_itself_frees_the_slot_and_ends_the_busy_state()
    {
        var (vm, coreId, prompts) = await ExpandHarnessAsync(RunPlayMix, FailAnswer, FailAnswer);
        using var _vm = vm;
        vm.ZoomInSubsystem(coreId);
        vm.SelectNode("step:run");

        await ((AsyncRelayCommand)vm.Inspector.Actions.Single(a => a.Label.StartsWith("Expand with \"Play\" into room · ", StringComparison.Ordinal)).Command).ExecuteAsync();

        Assert.False(vm.IsBusy);
        Assert.Null(vm.MappingSubsystemId);
        Assert.StartsWith("Expand \"Run\" and \"Play\" into a room failed", vm.LlmFailure!.Text, StringComparison.Ordinal);
        Assert.Equal(new[] { "step:play" }, vm.LlmFailure.WithTargetIds);

        // The slot is free: Try again runs (and fails again, the same way).
        await ((AsyncRelayCommand)vm.Issues[0].Actions.Single(a => a.Label.StartsWith("Try again", StringComparison.Ordinal)).Command).ExecuteAsync();
        Assert.Equal(2, prompts.Count);
        Assert.False(vm.IsBusy);
    }

    [Fact]
    public void An_estimate_is_kept_while_what_its_prompt_is_built_from_is_the_same()
    {
        var estimates = new ArchTokenEstimates();
        object map = new(), record = new();
        int built = 0;
        int Build() => ++built * 100;

        Assert.Equal(100, estimates.Get("update", "sub:core", map, record, "model|a.cs", Build));
        Assert.Equal(100, estimates.Get("update", "SUB:CORE", map, record, "model|a.cs", Build));
        // Another symbol map, source or stamp builds it again; another target has its own.
        Assert.Equal(200, estimates.Get("update", "sub:core", new object(), record, "model|a.cs", Build));
        Assert.Equal(300, estimates.Get("update", "sub:core", map, record, "model|a.cs|b.cs", Build));
        Assert.Equal(400, estimates.Get("update", "sub:other", map, record, "model|a.cs|b.cs", Build));
        // No stamp: never cached.
        Assert.Equal(500, estimates.Get("map", "sub:core", null, null, null, Build));
        Assert.Equal(600, estimates.Get("map", "sub:core", null, null, null, Build));
        estimates.Clear();
        Assert.Equal(700, estimates.Get("update", "sub:other", map, record, "model|a.cs|b.cs", Build));
    }
}
