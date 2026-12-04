using WonderBuild.Architecture;
using WonderBuild.Architecture.Level0;
using WonderBuild.Presentation.Architecture;

namespace WonderBuild.Architecture.Tests.Presentation;

public sealed partial class ArchTabViewModelTests
{
    [Fact]
    public async Task A_step_whose_code_uses_another_projects_step_shows_the_process_across_projects()
    {
        var map = CreateSampleSymbolMap();
        string orchId = string.Empty;
        var (repo, coreId) = await SeedAsync(map, (record, core) =>
        {
            orchId = ArchSubsystemMembership.For(record, map).OwnerOf("src/Orchestration/Runner.cs")!;
            var withCore = WithLevel1(record, core, new ArchLevel1Graph(core,
                new[] { new ArchStepNode("step:run", core, "Run engine", "Runs.", Anchors: new[] { new ArchAnchor("src/Core/Engine.cs", "Engine.Run", "method", string.Empty) }) },
                Array.Empty<ArchStepEdge>()));
            return WithLevel1(withCore, orchId, new ArchLevel1Graph(orchId,
                new[] { new ArchStepNode("step:exec", orchId, "Execute", "Runs the engine.", Anchors: new[] { new ArchAnchor("src/Orchestration/Runner.cs", "Runner.Execute", "method", string.Empty) }) },
                Array.Empty<ArchStepEdge>()));
        });
        var harness = CreateHarness(enableArchDag: true, repo: repo);
        using var vm = harness.ViewModel;
        await vm.RefreshWithSymbolMapAsync(map);

        vm.ZoomInSubsystem(orchId);
        vm.SelectNode("step:exec");

        // Runner.Execute takes an Engine (a type reference without the editor's call data): the process goes on in Core.
        var section = Assert.Single(vm.Inspector.Sections, s => s.Title == ArchInspectorBuilder.TraceSectionTitle);
        Assert.Equal(2, section.Links.Count);
        Assert.EndsWith("› Execute", section.Links[0].Label);
        Assert.EndsWith("› Run engine", section.Links[1].Label);
        Assert.StartsWith("uses ", section.Links[1].Detail);

        section.Links[1].Command!.Execute(null);
        Assert.Equal(coreId, vm.ActiveSubsystemId);

        // Inside one project the flow shows the process; no section.
        vm.SelectNode("step:run");
        Assert.DoesNotContain(vm.Inspector.Sections, s => s.Title == ArchInspectorBuilder.TraceSectionTitle);
    }
}
