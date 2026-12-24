using WonderBuild.Architecture;
using WonderBuild.Architecture.Llm;
using WonderBuild.Core.Llm;
using WonderBuild.Presentation.Architecture;

namespace WonderBuild.Architecture.Tests.Presentation;

/// <summary>Remap flow: a mapped flow mapped again from its code, keeping the user's corrections.</summary>
public sealed partial class ArchTabMappingTests : ArchTabTestBase
{
    private const string RemapAnswer = """
        ```json
        {
          "steps": [
            {
              "id": "step:sub:src/core:fresh",
              "title": "Run the engine",
              "behaviorSummary": "Runs one DTO.",
              "kind": "Step",
              "anchors": [ { "relativeFilePath": "src/Core/Engine.cs", "symbolPath": "Engine.Run" } ]
            }
          ],
          "edges": [],
          "portals": []
        }
        ```
        """;

    [Fact]
    public async Task Remap_flow_is_offered_on_a_mapped_project_and_maps_it_again_from_the_code_keeping_pinned_steps()
    {
        var map = CreateSampleSymbolMap();
        var (repo, coreId) = await SeedAsync(map, (record, core) => WithLevel1(record, core, new ArchLevel1Graph(
            core,
            new[]
            {
                new ArchStepNode("step:sub:src/core:stale", core, "Old guess", "Mapped by an older version.",
                    Anchors: new[] { new ArchAnchor("src/Core/Engine.cs", "Engine", "class", string.Empty) }),
                new ArchStepNode("step:sub:src/core:mine", core, "My run step", "Named by hand.",
                    Anchors: new[] { new ArchAnchor("src/Core/Engine.cs", "Engine.Run", "method", string.Empty) },
                    IsUserPinned: true, SavedX: 40, SavedY: 50)
            },
            Array.Empty<ArchStepEdge>(),
            // Placed under today's layout rules, so opening the flow does not lay it out again.
            LayoutVersion: ArchLevel1Layout.Version)));

        string? sentPrompt = null;
        var extraction = new ArchLevel1ExtractionService((_, _, messages, _, _) =>
        {
            sentPrompt = string.Join("\n", messages.Select(m => m.Content));
            return Task.FromResult<(string, TokenUsageInfo?)>((RemapAnswer, null));
        }, new FakePromptCatalog());
        var harness = CreateHarness(enableArchDag: true, repo: repo, extraction: extraction, profile: TestProfile);
        using var vm = harness.ViewModel;
        await vm.RefreshWithSymbolMapAsync(map);

        vm.SelectNode(coreId);
        var remap = vm.Inspector.Actions.Single(a => a.Label.StartsWith(ArchLlmActions.RemapFlowLabel + " (~", StringComparison.Ordinal));
        Assert.True(remap.IsPaid);
        // Map flow stays for unmapped projects only.
        Assert.DoesNotContain(vm.Inspector.Actions, a => a.Label.StartsWith("Map flow", StringComparison.Ordinal));

        await ((WonderBuild.Presentation.Common.AsyncRelayCommand)remap.Command).ExecuteAsync();

        // The model maps from the code alone: the old flow is never sent.
        Assert.NotNull(sentPrompt);
        Assert.DoesNotContain("step:stale", sentPrompt);

        var steps = vm.CurrentArchitecture!.Subsystems.Single(s => s.Id == coreId).Level1Graph!.Steps;
        // The old guess is gone; the pinned step matched the new one by its code, so it keeps its id, name and place.
        var step = Assert.Single(steps);
        Assert.Equal("step:sub:src/core:mine", step.Id);
        Assert.Equal("My run step", step.Title);
        Assert.Equal((40.0, 50.0), (step.SavedX!.Value, step.SavedY!.Value));
        Assert.StartsWith("Remapped 1 ", vm.StatusMessage);
    }

    [Fact]
    public async Task An_update_says_how_many_steps_the_answer_left_out()
    {
        var map = CreateSampleSymbolMap();
        ArchStepNode Step(string id, string symbol) => new($"step:sub:src/core:{id}", "sub:src/core", id, "x",
            Anchors: new[] { new ArchAnchor("src/Core/Engine.cs", symbol, "method", string.Empty) });
        var (repo, coreId) = await SeedAsync(map, (record, core) => WithLevel1(record, core, new ArchLevel1Graph(
            core, new[] { Step("run", "Engine.Run"), Step("gone", "Engine.Vanished"), Step("left-out", "Engine") }, Array.Empty<ArchStepEdge>())));
        var extraction = new ArchLevel1ExtractionService((_, _, _, _, _) =>
            Task.FromResult<(string, TokenUsageInfo?)>((RemapAnswer, null)), new FakePromptCatalog());
        var harness = CreateHarness(enableArchDag: true, repo: repo, extraction: extraction, profile: TestProfile);
        using var vm = harness.ViewModel;
        await vm.RefreshWithSymbolMapAsync(map);

        await vm.UpdateSubsystemStepsAsync(coreId);

        Assert.Equal(new[] { "step:sub:src/core:run" }, vm.CurrentArchitecture!.Subsystems.Single(s => s.Id == coreId).Level1Graph!.Steps.Select(s => s.Id));
        Assert.EndsWith("(1 steps synced, 2 removed).", vm.StatusMessage);
    }

    [Fact]
    public async Task A_failed_remap_keeps_the_old_flow_and_says_remap()
    {
        var map = CreateSampleSymbolMap();
        var (repo, coreId) = await SeedAsync(map, (record, core) => WithLevel1(record, core, new ArchLevel1Graph(
            core,
            new[] { new ArchStepNode("step:sub:src/core:run", core, "Run", "Runs.", Anchors: new[] { new ArchAnchor("src/Core/Engine.cs", "Engine.Run", "method", string.Empty) }) },
            Array.Empty<ArchStepEdge>())));
        var extraction = new ArchLevel1ExtractionService((_, _, _, _, _) =>
            Task.FromException<(string, TokenUsageInfo?)>(new InvalidOperationException("model unavailable")), new FakePromptCatalog());
        var harness = CreateHarness(enableArchDag: true, repo: repo, extraction: extraction, profile: TestProfile);
        using var vm = harness.ViewModel;
        await vm.RefreshWithSymbolMapAsync(map);

        await vm.MapLevel1Async(coreId);

        Assert.Equal(new[] { "step:sub:src/core:run" }, vm.CurrentArchitecture!.Subsystems.Single(s => s.Id == coreId).Level1Graph!.Steps.Select(s => s.Id));
        Assert.Contains("Remap flow for", vm.Issues[0].Text, StringComparison.Ordinal);
        Assert.Contains(vm.Issues[0].Actions, a => a.Label.StartsWith("Try again", StringComparison.Ordinal) && a.IsPaid);
    }

    [Fact]
    public async Task Map_flow_with_no_model_picked_sends_nothing_and_says_so_in_red_with_Try_again()
    {
        var map = CreateSampleSymbolMap();
        var (repo, coreId) = await SeedAsync(map, (record, _) => record);
        int calls = 0;
        var extraction = new ArchLevel1ExtractionService((_, _, _, _, _) =>
        {
            calls++;
            return Task.FromResult<(string, TokenUsageInfo?)>((RemapAnswer, null));
        }, new FakePromptCatalog());
        var harness = CreateHarness(enableArchDag: true, repo: repo, extraction: extraction, profile: null);
        using var vm = harness.ViewModel;
        await vm.RefreshWithSymbolMapAsync(map);

        vm.SelectNode(coreId);
        var mapFlow = vm.Inspector.Actions.Single(a => a.Label.StartsWith("Map flow (~", StringComparison.Ordinal));
        await ((WonderBuild.Presentation.Common.AsyncRelayCommand)mapFlow.Command).ExecuteAsync();

        // Nothing was sent; the click is not silent: the status line is red and the Hints list has it, with Try again.
        Assert.Equal(0, calls);
        string title = vm.CurrentArchitecture!.Subsystems.Single(s => s.Id == coreId).Title;
        Assert.Equal($"Map flow for {title} was not sent: {ArchLlmActions.NoModelReason}", vm.StatusMessage);
        Assert.True(vm.IsStatusError);
        var hint = Assert.Single(vm.Issues, i => i.Kind == ArchIssueKind.LlmFailure);
        Assert.Contains(hint.Actions, a => a.Label.StartsWith("Try again", StringComparison.Ordinal));
    }
}
