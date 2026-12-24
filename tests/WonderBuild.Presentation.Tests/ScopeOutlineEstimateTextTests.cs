using WonderBuild.Architecture;
using WonderBuild.Architecture.Level1;
using WonderBuild.Core.Configuration;
using WonderBuild.Core.Ipc;
using WonderBuild.Core.Llm;
using WonderBuild.Core.Orchestration.PromptCache.Sources;
using WonderBuild.Presentation.Services;
using WonderBuild.Presentation.ViewModels.Components;
using WonderBuild.Tests.Shared;

namespace WonderBuild.Presentation.Tests;

/// <summary>The scope picker's last line with the outline size (1.0.3 item 7).</summary>
public sealed class ScopeOutlineEstimateTextTests : IDisposable
{
    private static readonly string Ws = OperatingSystem.IsWindows() ? "C:/Workspace" : "/Workspace";
    private readonly string _settingsDir = Path.Combine(Path.GetTempPath(), $"WB_OutlineSize_{Guid.NewGuid():N}");

    public ScopeOutlineEstimateTextTests() => Directory.CreateDirectory(_settingsDir);

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(_settingsDir)) Directory.Delete(_settingsDir, recursive: true);
        }
        catch { }
    }

    [Theory]
    [InlineData(0, false, " · outline ≈ 0 tokens")]
    [InlineData(850, false, " · outline ≈ 850 tokens")]
    [InlineData(999, false, " · outline ≈ 999 tokens")]
    [InlineData(1000, false, " · outline ≈ 1k tokens")]
    [InlineData(1540, false, " · outline ≈ 1.5k tokens")]
    [InlineData(9960, false, " · outline ≈ 10k tokens")]
    [InlineData(18400, false, " · outline ≈ 18k tokens")]
    [InlineData(18500, false, " · outline ≈ 19k tokens")]
    [InlineData(18900, true, " · outline ≥ 18k tokens")]
    [InlineData(1590, true, " · outline ≥ 1.5k tokens")]
    public void Size_reads_in_k_and_exact_under_a_thousand(int tokens, bool lowerBound, string expected)
    {
        Assert.Equal(expected, AgentConfigViewModel.FormatOutlineEstimate(new ScopeOutlineEstimate(tokens, 1, lowerBound)));
    }

    [Fact]
    public void No_size_known_adds_nothing()
    {
        Assert.Equal(string.Empty, AgentConfigViewModel.FormatOutlineEstimate(null));
        using var vm = CreateViewModel();
        Assert.Equal(string.Empty, vm.OutlineEstimateText);
        Assert.Equal(vm.RunScopePreviewText, vm.RunScopeToolTip);
    }

    [Fact]
    public async Task The_size_follows_the_ticked_scopes_turns_amber_over_the_threshold_and_is_left_out_under_Only_these()
    {
        var outlines = new List<FileSymbolOutline>
        {
            new($"{Ws}/src/Auth/LoginService.cs", [new OutlineSymbol("LoginService", "class", 1, 9, [new OutlineSymbol("Authenticate()", "method", 2, 4)])]),
            new($"{Ws}/src/Web/Page.cs", [new OutlineSymbol("Page", "class", 1, 9, [new OutlineSymbol("Render()", "method", 2, 4)])]),
            new($"{Ws}/src/Web/Layout.cs", [new OutlineSymbol("Layout", "class", 1, 9, [new OutlineSymbol("Arrange()", "method", 2, 4)])]),
        };
        var peripheral = new FakeEditorPeripheral
        {
            GetWorkspaceSymbolMapHandler = (_, _) => Task.FromResult<WorkspaceSymbolMapPayload?>(new(outlines, Ws))
        };
        var source = new WorkspaceSymbolContextSource(peripheral);
        using var estimator = new ScopeOutlineEstimator(source);
        using var vm = CreateViewModel();
        vm.AttachOutlineEstimator(estimator);
        vm.AvailableScopes.Add(new ScopeSelectionItemViewModel("Web", ["src/Web/**"], isSelected: false));

        var changed = NextChange(estimator);
        await source.GetPhase0LeanAstWithMapAsync();
        await changed;

        // The whole workspace: the run's own estimate.
        var (_, allTokens, _) = await source.GetPhase0LeanAstAsync();
        Assert.Equal(AgentConfigViewModel.FormatOutlineEstimate(new ScopeOutlineEstimate(allTokens, 3, false)), vm.OutlineEstimateText);
        Assert.Equal(vm.RunScopePreviewText + vm.OutlineEstimateText, vm.RunScopeToolTip);
        Assert.False(vm.IsOutlineEstimateLarge);

        // Ticking Web: recomputed at once, smaller.
        var raised = new List<string?>();
        void Record(object? _, System.ComponentModel.PropertyChangedEventArgs e) => raised.Add(e.PropertyName);
        vm.PropertyChanged += Record;
        vm.SelectAllScopes();
        vm.PropertyChanged -= Record;
        Assert.Contains(nameof(AgentConfigViewModel.OutlineEstimateText), raised);
        var (_, webTokens, _) = await source.GetPhase0LeanAstAsync(["src/Web/**"]);
        Assert.Equal(AgentConfigViewModel.FormatOutlineEstimate(new ScopeOutlineEstimate(webTokens, 2, false)), vm.OutlineEstimateText);
        Assert.True(webTokens < allTokens);

        // Over the workspace's large-outline threshold: amber.
        source.LargeAstTokenThreshold = webTokens - 1;
        vm.ClearAllScopes();
        Assert.True(vm.IsOutlineEstimateLarge);

        // Only these reads no search outline: the line stays as it is.
        var steps = new[]
        {
            new ArchStepNode("step:a", "sub:auth", "Authenticate", "b", ArchStepKind.Step,
                new[] { new ArchAnchor("src/Auth/LoginService.cs", "LoginService.Authenticate", "method", "sig") })
        };
        var arch = new WorkspaceArchitectureRecord(
            "ws-1", Ws,
            new[] { new ArchSubsystemNode("sub:auth", "Auth", "s", new[] { "src/Auth/**" }, "src/Auth",
                Level1Graph: new ArchLevel1Graph("sub:auth", steps, Array.Empty<ArchStepEdge>())) },
            Array.Empty<ArchSubsystemEdge>());
        vm.ArchScope.SetPinnedArchNodes(arch, new[] { "sub:auth" });
        Assert.NotEqual(string.Empty, vm.OutlineEstimateText); // Look around searches Auth's folders
        vm.ArchScope.UseOnlyTheseCommand.Execute(null);
        Assert.True(vm.ArchScope.IsOnlyThese);
        Assert.Equal(string.Empty, vm.OutlineEstimateText);
        Assert.False(vm.IsOutlineEstimateLarge);
        Assert.Equal(vm.RunScopePreviewText, vm.RunScopeToolTip);
    }

    private AgentConfigViewModel CreateViewModel()
    {
        var settingsMgr = new UserSettingsManager(_settingsDir);
        settingsMgr.Current.EnableArchitectureDag = true;
        var profiles = new AgentProfileService(new LlmServiceFactory(settingsMgr), settingsMgr);
        return new AgentConfigViewModel(profiles, settingsManager: settingsMgr);
    }

    private static Task NextChange(ScopeOutlineEstimator estimator)
    {
        var tcs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        void Handler()
        {
            estimator.Changed -= Handler;
            tcs.TrySetResult();
        }
        estimator.Changed += Handler;
        return tcs.Task.WaitAsync(TimeSpan.FromSeconds(30));
    }
}
