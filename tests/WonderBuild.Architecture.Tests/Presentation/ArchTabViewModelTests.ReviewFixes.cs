using WonderBuild.Architecture;
using WonderBuild.Architecture.Llm;
using WonderBuild.Architecture.Level0;
using WonderBuild.Core.Llm;
using WonderBuild.Presentation.Architecture;
using WonderBuild.Presentation.Staging.ViewModels.Graph;

namespace WonderBuild.Architecture.Tests.Presentation;

/// <summary>The rule edits' light re-evaluation, and the single paid-call slot with its counted busy flag.</summary>
public sealed partial class ArchTabViewModelTests
{
    [Fact]
    public async Task Avoiding_a_dependency_re_evaluates_without_a_full_refresh_and_keeps_its_status_line()
    {
        var harness = CreateHarness(enableArchDag: true);
        using var vm = harness.ViewModel;
        await vm.RefreshWithSymbolMapAsync(CreateSampleSymbolMap());
        var edge = vm.ArchitectureGraph!.Edges.OfType<StagingEdge>().First(e => e.ArchEdgeId?.StartsWith("dep:", StringComparison.Ordinal) == true);
        Assert.True(ArchEdgeIds.TryParseDependency(edge.ArchEdgeId!, out string source, out string target));

        vm.ForbidEdge(source, target);
        await vm.PendingReevaluation;

        // A full refresh would have replaced the line with the map's summary.
        Assert.StartsWith("Avoid:", vm.StatusMessage);
        Assert.True(ArchForbiddenEdges.IsForbidden(vm.CurrentArchitecture, source, target));
        // The re-evaluation ran: the code still references the pair, so it shows as a dependency to avoid.
        Assert.Contains(vm.Issues, i => i.Kind == ArchIssueKind.ForbiddenViolation);
    }

    [Fact]
    public async Task Only_one_paid_call_runs_at_a_time_and_a_refresh_does_not_clear_its_busy_flag()
    {
        var map = CreateSampleSymbolMap();
        var gate = new TaskCompletionSource<(string, TokenUsageInfo?)>(TaskCreationOptions.RunContinuationsAsynchronously);
        int calls = 0;
        var extraction = new ArchLevel1ExtractionService((_, _, _, _, _) =>
        {
            Interlocked.Increment(ref calls);
            return gate.Task;
        }, new FakePromptCatalog());
        var harness = CreateHarness(enableArchDag: true, extraction: extraction, profile: TestProfile);
        using var vm = harness.ViewModel;
        await vm.RefreshWithSymbolMapAsync(map);
        string orchId = ArchSubsystemMembership.For(vm.CurrentArchitecture!, map).OwnerOf("src/Orchestration/Runner.cs")!;

        var first = vm.MapLevel1Async(orchId);
        var second = vm.MapLevel1Async(orchId);            // another button offering the same call

        // Refused at once (never waits on the model); without the guard it would be a second call, still waiting.
        Assert.True(second.IsCompleted);
        Assert.Equal(1, calls);
        Assert.Contains("already running", vm.StatusMessage, StringComparison.Ordinal);
        Assert.True(vm.IsBusy);

        await vm.RefreshWithSymbolMapAsync(map);           // a refresh that ends mid-call
        Assert.True(vm.IsBusy);

        gate.SetException(new InvalidOperationException("model unavailable"));
        await first;
        Assert.False(vm.IsBusy);

        // The slot is free again.
        var next = vm.MapLevel1Async(orchId);
        Assert.Equal(2, calls);
        await next;
    }

    [Fact]
    public async Task A_failed_or_timed_out_map_flow_leaves_a_red_hint_with_try_again_until_dismissed()
    {
        var map = CreateSampleSymbolMap();
        Exception next = new InvalidOperationException("Response status code does not indicate success: 429 (Too Many Requests).");
        var extraction = new ArchLevel1ExtractionService((_, _, _, _, _) =>
            Task.FromException<(string, TokenUsageInfo?)>(next), new FakePromptCatalog());
        var harness = CreateHarness(enableArchDag: true, extraction: extraction, profile: TestProfile);
        using var vm = harness.ViewModel;
        await vm.RefreshWithSymbolMapAsync(map);
        string orchId = ArchSubsystemMembership.For(vm.CurrentArchitecture!, map).OwnerOf("src/Orchestration/Runner.cs")!;

        await vm.MapLevel1Async(orchId);

        Assert.True(vm.HasLlmFailure);
        Assert.True(vm.IsStatusError);
        var hint = vm.Issues[0];
        Assert.Equal(ArchIssueKind.LlmFailure, hint.Kind);
        Assert.Contains("Map flow for", hint.Text, StringComparison.Ordinal);
        Assert.Contains("429", hint.Text, StringComparison.Ordinal);
        Assert.Contains(hint.Actions, a => a.Label.StartsWith("Try again", StringComparison.Ordinal) && a.IsPaid);

        // A timeout surfaces as a cancellation nobody asked for: a failure too, never silent.
        next = new TaskCanceledException("The request was canceled due to the configured HttpClient.Timeout.");
        await vm.MapLevel1Async(orchId);
        Assert.Contains("did not answer in time", vm.Issues[0].Text, StringComparison.Ordinal);

        vm.Issues[0].Actions.Single(a => a.Label == "Dismiss").Command.Execute(null);
        Assert.False(vm.HasLlmFailure);
        Assert.DoesNotContain(vm.Issues, i => i.Kind == ArchIssueKind.LlmFailure);
        Assert.False(vm.IsStatusError);
    }
}
