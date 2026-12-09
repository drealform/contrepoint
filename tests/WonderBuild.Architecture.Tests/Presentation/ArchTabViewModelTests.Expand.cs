using WonderBuild.Architecture;
using WonderBuild.Architecture.Level0;
using WonderBuild.Core.History;
using WonderBuild.Core.Ipc;
using WonderBuild.Presentation.Architecture.Graph;

namespace WonderBuild.Architecture.Tests.Presentation;

/// <summary>Cards that expand in place: their short detail lines, and the expanded state across redraws.</summary>
public sealed partial class ArchTabViewModelTests
{
    [Fact]
    public async Task An_expanded_card_stays_expanded_after_a_redraw_and_collapses_again()
    {
        var map = CreateSampleSymbolMap();
        var harness = CreateHarness(enableArchDag: true);
        using var vm = harness.ViewModel;
        await vm.RefreshWithSymbolMapAsync(map);

        var card = vm.ArchitectureGraph!.Vertices.OfType<ArchSubsystemVertex>().First(v => v.HasDetails);
        string id = card.NodeId;
        Assert.False(card.IsExpanded);
        Assert.Equal(ArchCardDetails.ExpandText, card.ExpandToggleText);

        card.ToggleExpandCommand.Execute(null);
        Assert.True(card.IsExpanded);
        Assert.Equal(ArchCardDetails.CollapseText, card.ExpandToggleText);

        await vm.RefreshWithSymbolMapAsync(map);   // a new projection builds new vertices
        var redrawn = vm.ArchitectureGraph!.Vertices.OfType<ArchSubsystemVertex>().Single(v => v.NodeId == id);
        Assert.NotSame(card, redrawn);
        Assert.True(redrawn.IsExpanded);

        redrawn.ToggleExpandCommand.Execute(null);
        await vm.RefreshWithSymbolMapAsync(map);
        Assert.False(vm.ArchitectureGraph!.Vertices.OfType<ArchSubsystemVertex>().Single(v => v.NodeId == id).IsExpanded);
    }

    [Fact]
    public async Task Expanding_a_card_moves_the_card_below_it_down_and_collapsing_moves_it_back()
    {
        var map = CreateSampleSymbolMap();
        var harness = CreateHarness(enableArchDag: true);
        using var vm = harness.ViewModel;
        await vm.RefreshWithSymbolMapAsync(map);

        var cards = vm.ArchitectureGraph!.Vertices.OfType<ArchSubsystemVertex>().ToList();
        var top = cards.First(v => v.HasDetails);
        var below = cards.First(v => v.NodeId != top.NodeId);
        string topId = top.NodeId, belowId = below.NodeId;
        vm.SaveNodePosition(topId, 0, 0);
        vm.SaveNodePosition(belowId, 20, 120);
        await vm.RefreshWithSymbolMapAsync(map);

        double? BelowY() => vm.CurrentArchitecture!.Subsystems.Single(s => s.Id == belowId).SavedY;
        var shownTop = vm.ArchitectureGraph!.Vertices.OfType<ArchSubsystemVertex>().Single(v => v.NodeId == topId);
        double extra = ArchCardDetails.EstimateExtraHeight(shownTop.DetailLines);

        shownTop.ToggleExpandCommand.Execute(null);
        await vm.RefreshWithSymbolMapAsync(map);
        Assert.Equal(Math.Round(120 + extra, 1), BelowY());

        vm.ArchitectureGraph!.Vertices.OfType<ArchSubsystemVertex>().Single(v => v.NodeId == topId).ToggleExpandCommand.Execute(null);
        await vm.RefreshWithSymbolMapAsync(map);
        Assert.Equal(120, BelowY());
    }

    // A project card is 360 wide, a step card 270: a card below that starts at 300 is under the project card's right part.
    [Fact]
    public async Task Expanding_a_project_card_moves_a_card_below_that_only_its_right_part_covers()
    {
        var map = CreateSampleSymbolMap();
        var harness = CreateHarness(enableArchDag: true);
        using var vm = harness.ViewModel;
        await vm.RefreshWithSymbolMapAsync(map);

        var cards = vm.ArchitectureGraph!.Vertices.OfType<ArchSubsystemVertex>().ToList();
        var top = cards.First(v => v.HasDetails);
        string topId = top.NodeId, belowId = cards.First(v => v.NodeId != top.NodeId).NodeId;
        vm.SaveNodePosition(topId, 0, 0);
        vm.SaveNodePosition(belowId, 300, 220);
        await vm.RefreshWithSymbolMapAsync(map);

        var shownTop = vm.ArchitectureGraph!.Vertices.OfType<ArchSubsystemVertex>().Single(v => v.NodeId == topId);
        double extra = ArchCardDetails.EstimateExtraHeight(shownTop.DetailLines);
        shownTop.ToggleExpandCommand.Execute(null);
        await vm.RefreshWithSymbolMapAsync(map);

        Assert.Equal(Math.Round(220 + extra, 1), vm.CurrentArchitecture!.Subsystems.Single(s => s.Id == belowId).SavedY);
    }

    [Fact]
    public void Detail_lines_keep_a_long_note_short_with_the_full_text_in_the_tooltip()
    {
        string note = string.Join(" ", Enumerable.Repeat("Ledger writes must stay idempotent across retries.", 6));
        var card = new ArchSubsystemVertex
        {
            NodeId = "sub:billing",
            Title = "Billing",
            Summary = "Charges cards and keeps the ledger.",
            InvariantNote = note,
            FolderPatternSummary = "src/Billing/**",
            HasLevel1Graph = true,
            Level1StepCount = 1
        };

        var lines = card.DetailLines;

        Assert.Equal("Charges cards and keeps the ledger.", lines[0].Text);
        Assert.False(lines[0].HasLabel);
        var noteLine = lines.Single(l => l.Label == "Note");
        Assert.True(noteLine.Text.Length <= ArchCardDetails.MaxNote);
        Assert.EndsWith("…", noteLine.Text);
        Assert.Equal(note, noteLine.ToolTip);
        Assert.Contains(lines, l => l.Label == "Folders" && l.Text == "src/Billing/**");
        Assert.Contains(lines, l => l.Label == "Flow" && l.Text == "1 step");
    }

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
        using var vm = harness.ViewModel;
        var map = CreateSampleSymbolMap();
        await vm.RefreshWithSymbolMapAsync(map);
        Assert.Empty(vm.ArchitectureGraph!.Vertices.OfType<ArchGhostVertex>());

        // Outside Level 0 (structural view) no ghost shows; returning to Level 0 shows it.
        harness.Bridge.ActivePlan = PlanCreatingBilling();
        string coreId = ArchSubsystemMembership.For(vm.CurrentArchitecture!, map).OwnerOf("src/Core/Engine.cs")!;
        vm.OpenStructuralView(coreId);
        Assert.Empty(vm.ArchitectureGraph!.Vertices.OfType<ArchGhostVertex>());
        vm.NavigateToLevel0();

        var ghost = Assert.Single(vm.ArchitectureGraph!.Vertices.OfType<ArchGhostVertex>());
        Assert.Equal("New: src/Billing", ghost.Title);
        Assert.Equal("Planned: #3 · 3 new files", ghost.StatusBadgeText);
        Assert.True(ghost.HasProjectMarker);
        Assert.DoesNotContain(vm.CurrentArchitecture!.Subsystems, s => s.Id.StartsWith(ArchGhostVertex.IdPrefix, StringComparison.Ordinal));

        vm.SelectNode(ghost.NodeId);
        Assert.Equal("Planned project", vm.Inspector.KindLabel);
        Assert.Equal(3, Assert.Single(vm.Inspector.Sections, s => s.Title == "New files").Links.Count);
        vm.Inspector.Actions.Single(a => a.Label == "Show task #3").Command.Execute(null);
        Assert.Equal(3, vm.TaskLens!.Number);
        Assert.Contains(ghost.NodeId, vm.TaskLens.NodeIds);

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
}
