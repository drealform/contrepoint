using WonderBuild.Presentation.Architecture.Graph;
using WonderBuild.Presentation.Staging.ViewModels.Graph;
using Xunit;

namespace WonderBuild.Architecture.Tests.Presentation;

/// <summary>
/// A removal on the map announces the shown cards of what it deleted (<see cref="StagingGraph.RemovedByUser"/>), on the
/// graph still shown, so the view can let them disintegrate.
/// </summary>
public sealed class ArchTabRemovedByUserTests : ArchTabTestBase
{
    [Fact]
    public async Task Ungroup_announces_the_groups_card_and_not_its_projects()
    {
        var harness = CreateHarness(enableArchDag: true);
        using var vm = harness.ViewModel;
        await vm.RefreshWithSymbolMapAsync(CreateGroupedSymbolMap()); // auto-grouped on this first load
        var group = vm.CurrentArchitecture!.SubsystemGroups!.First();
        var shown = vm.ArchitectureGraph!;
        Assert.Contains(shown.Vertices.OfType<IArchPositionedVertex>(), v => v.NodeId == group.Id);
        var heard = new List<IStagingVertex>();
        bool stillShown = false;
        shown.RemovedByUser += cards =>
        {
            heard.AddRange(cards);
            // A view that redraws at once (WPF) still has the cards only while this graph is the one shown.
            stillShown = ReferenceEquals(vm.ArchitectureGraph, shown);
        };

        vm.Ungroup(group.Id);

        var card = Assert.IsAssignableFrom<IArchPositionedVertex>(Assert.Single(heard));
        Assert.Equal(group.Id, card.NodeId);
        Assert.True(stillShown);
        Assert.NotSame(shown, vm.ArchitectureGraph);
    }
}
