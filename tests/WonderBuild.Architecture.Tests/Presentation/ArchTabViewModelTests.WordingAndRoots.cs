using WonderBuild.Core.Ipc;
using WonderBuild.Presentation.Staging.ViewModels.Graph;

namespace WonderBuild.Architecture.Tests.Presentation;

/// <summary>A gone anchor reads "Stale" in the inspector too, and a staged file under any workspace root finds its project.</summary>
public sealed class ArchTabWordingAndRootsTests : ArchTabTestBase
{
    [Fact]
    public async Task A_steps_anchor_whose_symbol_is_gone_reads_Stale_in_the_inspector()
    {
        var (repo, coreId) = await SeedRepoWithEngineStepAsync();
        var harness = CreateHarness(enableArchDag: true, repo: repo);
        using var vm = harness.ViewModel;
        // The anchored method was renamed: Engine.Run is no longer in the outline.
        await vm.RefreshWithSymbolMapAsync(CreateSampleSymbolMap(engineMethod: "Go(IDto dto)"));
        string stepId = vm.CurrentArchitecture!.Subsystems.Single(s => s.Id == coreId).Level1Graph!.Steps.Single().Id;

        vm.ZoomInSubsystem(coreId);
        vm.SelectNode(stepId);

        Assert.Equal("src/Core/Engine.cs · Stale", Assert.Single(vm.Inspector.Members).Detail);
    }

    [Fact]
    public async Task A_staged_file_under_a_second_workspace_root_gets_its_projects_chip()
    {
        var sample = CreateSampleSymbolMap();
        var map = sample with
        {
            Outlines = sample.Outlines
                .Append(new FileSymbolOutline("C:/Other/src/Tools/Tool.cs", new[] { new OutlineSymbol("Tool", "class", 1, 9) }))
                .ToList(),
            WorkspaceRoots = new[] { "C:/FakeRepo", "C:/Other" }
        };
        var harness = CreateHarness(enableArchDag: true);
        using var vm = harness.ViewModel;
        await vm.RefreshWithSymbolMapAsync(map);

        var staging = new StagingGraph();
        var file = new FileGroupVertex { FilePath = "C:/Other/src/Tools/Tool.cs" };
        staging.AddVertex(file);
        vm.PopulateStagingArchChips(staging);

        Assert.Contains("Tools", Assert.Single(file.ArchContextChips).Label);
    }
}
