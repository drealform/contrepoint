using WonderBuild.Architecture;
using WonderBuild.Architecture.Level0;
using WonderBuild.Core.History;
using WonderBuild.Core.Ipc;
using WonderBuild.Presentation.Architecture;
using WonderBuild.Presentation.Architecture.Graph;

namespace WonderBuild.Architecture.Tests.Presentation;

public sealed partial class ArchTabViewModelTests
{
    private static PlanRecord PlanCreatingBilling() => new PlanRecord() with
    {
        Tasks = new[]
        {
            new PlannedTask() with { Id = Guid.NewGuid(), Order = 0, Title = "Engine tweak", ExpectedFiles = new[] { "src/Core/Engine.cs" } },
            new PlannedTask() with { Id = Guid.NewGuid(), Order = 2, Title = "Add billing", NewFiles = new[] { "src/Billing/Billing.csproj", "src/Billing/Invoice.cs", "src/Billing/Ledger.cs" } }
        }
    };

    [Fact]
    public async Task A_plan_creating_a_new_project_shows_one_ghost_on_Level0_until_its_code_exists()
    {
        var harness = CreateHarness(enableArchDag: true);
        harness.Bridge.ActivePlan = PlanCreatingBilling();
        using var vm = harness.ViewModel;
        await vm.RefreshWithSymbolMapAsync(CreateSampleSymbolMap());

        var ghost = Assert.Single(vm.ArchitectureGraph!.Vertices.OfType<ArchGhostVertex>());
        Assert.Equal("New: src/Billing", ghost.Title);
        Assert.Equal("Planned: #3 · 3 new files", ghost.StatusBadgeText);
        Assert.True(ghost.HasProjectMarker);
        // Never stored in the record.
        Assert.DoesNotContain(vm.CurrentArchitecture!.Subsystems, s => s.Id.StartsWith(ArchGhostVertex.IdPrefix, StringComparison.Ordinal));

        // Its inspector: the files and Show task; Show task opens the task's lens with the ghost lit.
        vm.SelectNode(ghost.NodeId);
        Assert.Equal("Planned project", vm.Inspector.KindLabel);
        Assert.Equal(3, Assert.Single(vm.Inspector.Sections, s => s.Title == "New files").Links.Count);
        vm.Inspector.Actions.Single(a => a.Label == "Show task #3").Command.Execute(null);
        Assert.Equal(3, vm.TaskLens!.Number);
        Assert.Contains(ghost.NodeId, vm.TaskLens.NodeIds);

        // The code lands: the real project owns the files, the ghost goes and the real card has the planned badge.
        var landed = CreateSampleSymbolMap() with
        {
            Outlines = CreateSampleSymbolMap().Outlines
                .Append(new FileSymbolOutline("src/Billing/Invoice.cs", new[] { new OutlineSymbol("Invoice", "class", 1, 5) }))
                .Append(new FileSymbolOutline("src/Billing/Ledger.cs", new[] { new OutlineSymbol("Ledger", "class", 1, 5) }))
                .ToList()
        };
        await vm.RefreshWithSymbolMapAsync(landed);

        Assert.Empty(vm.ArchitectureGraph!.Vertices.OfType<ArchGhostVertex>());
        var billing = Assert.Single(vm.ArchitectureGraph.Vertices.OfType<ArchSubsystemVertex>(), v => v.Title.Contains("Billing"));
        Assert.True(billing.HasPlannedBadge);
    }

    [Fact]
    public async Task No_ghost_without_an_active_plan_or_outside_Level0()
    {
        var harness = CreateHarness(enableArchDag: true);
        using var vm = harness.ViewModel;
        var map = CreateSampleSymbolMap();
        await vm.RefreshWithSymbolMapAsync(map);
        Assert.Empty(vm.ArchitectureGraph!.Vertices.OfType<ArchGhostVertex>());

        harness.Bridge.ActivePlan = PlanCreatingBilling();
        string coreId = ArchSubsystemMembership.For(vm.CurrentArchitecture!, map).OwnerOf("src/Core/Engine.cs")!;
        vm.OpenStructuralView(coreId);
        Assert.Empty(vm.ArchitectureGraph!.Vertices.OfType<ArchGhostVertex>());
        vm.NavigateToLevel0();
        Assert.Single(vm.ArchitectureGraph!.Vertices.OfType<ArchGhostVertex>());
    }
}
