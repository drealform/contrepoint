using WonderBuild.Architecture;

namespace WonderBuild.Architecture.Tests.Presentation;

#pragma warning disable CS0618 // The stored map is built the way older versions wrote it.
public sealed partial class ArchTabViewModelTests
{
    [Fact]
    public async Task A_stored_map_with_Intent_nodes_loads_without_them_says_so_once_and_saves_the_stripped_map()
    {
        var map = CreateSampleSymbolMap();
        var (repo, coreId) = await SeedAsync(map, (record, core) => WithLevel1(record, core, new ArchLevel1Graph(
            core,
            new[]
            {
                new ArchStepNode("step:run", core, "Run", "Runs.", Anchors: new[] { new ArchAnchor("src/Core/Engine.cs", "Engine", "class", string.Empty) }),
                new ArchStepNode("step:planned", core, "Planned", "Not written.", Kind: ArchStepKind.Intent)
            },
            new[] { new ArchStepEdge("e:planned", "step:run", "step:planned", "planned") })));

        // The seed above only maps Core; add the legacy Intent subsystem, its planned edge and a pin on it.
        var stored = (await repo.GetArchitectureAsync(repo.LastSaved!.WorkspaceKey))!;
        var legacy = stored with
        {
            Subsystems = stored.Subsystems
                .Append(new ArchSubsystemNode("intent:billing", "Billing", "Planned", Array.Empty<string>(), string.Empty))
                .ToList(),
            SubsystemEdges = stored.SubsystemEdges
                .Append(new ArchSubsystemEdge("edge:intent", "intent:billing", coreId, 0, Array.Empty<string>()))
                .ToList(),
            SelectedNodeIds = new[] { "intent:billing", coreId }
        };
        await repo.SaveArchitectureAsync(legacy);

        var harness = CreateHarness(enableArchDag: true, repo: repo);
        using var vm = harness.ViewModel;
        await vm.RefreshWithSymbolMapAsync(map);

        var arch = vm.CurrentArchitecture!;
        Assert.DoesNotContain(arch.Subsystems, s => s.Id == "intent:billing");
        Assert.DoesNotContain(arch.SubsystemEdges, e => e.Id == "edge:intent");
        Assert.DoesNotContain(arch.Subsystems.SelectMany(s => s.Level1Graph?.Steps ?? Array.Empty<ArchStepNode>()), s => s.Kind == ArchStepKind.Intent);
        Assert.Equal(new[] { coreId }, arch.SelectedNodeIds);
        Assert.Equal(ArchLegacyIntentStrip.StatusText(2), vm.StatusMessage);

        await vm.FlushPendingSavesAsync();
        Assert.DoesNotContain(repo.LastSaved!.Subsystems, s => s.Id == "intent:billing");

        // Said once: the next refresh starts from the stripped map.
        await vm.RefreshWithSymbolMapAsync(map);
        Assert.NotEqual(ArchLegacyIntentStrip.StatusText(2), vm.StatusMessage);
    }
}
#pragma warning restore CS0618
