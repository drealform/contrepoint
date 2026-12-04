using System;
using System.Collections.Generic;
using System.Linq;
using WonderBuild.Architecture;
using WonderBuild.Architecture.Anchors;
using WonderBuild.Architecture.Level0;
using WonderBuild.Architecture.Runs;
using WonderBuild.Core.History;
using Xunit;

namespace WonderBuild.Architecture.Tests;

/// <summary>Ghost cards: the projects a plan creates where no subsystem owns the code yet.</summary>
public class ArchPlannedProjectsTests
{
    private static readonly WorkspaceArchitectureRecord Record = new(
        "ws-ghost", null,
        new[] { new ArchSubsystemNode("sub:core", "Core", "Domain", new[] { "src/Core/**" }, "src/Core") },
        Array.Empty<ArchSubsystemEdge>());

    private static ReverseAnchorIndex Index => new(Record, ArchSubsystemMembership.For(Record, null));

    private static PlannedTask Task(int number, params string[] newFiles) =>
        new PlannedTask() with { Id = Guid.NewGuid(), Order = number - 1, NewFiles = newFiles };

    private static IReadOnlyList<ArchPlannedProject> From(params PlannedTask[] tasks) =>
        ArchPlannedProjects.From(new PlanRecord() with { Tasks = tasks }, Index);

    [Fact]
    public void A_project_marker_makes_its_folder_the_root()
    {
        var ghost = Assert.Single(From(Task(3, "src/Billing/Billing.csproj", "src/Billing/Invoices/Invoice.cs", "src/Billing/Ledger.cs")));

        Assert.Equal("src/Billing", ghost.RootPath);
        Assert.Equal(new[] { 3 }, ghost.TaskNumbers);
        Assert.Equal(3, ghost.NewFiles.Count);
        Assert.True(ghost.HasProjectMarker);
        Assert.Equal("Planned: #3 · 3 new files", ArchPlannedProjects.BadgeText(ghost));
    }

    [Fact]
    public void Without_a_marker_the_root_is_the_longest_common_folder()
    {
        var ghost = Assert.Single(From(Task(1, "src/Billing/Api/Invoice.cs", "src/Billing/Store/Ledger.cs")));

        Assert.Equal("src/Billing", ghost.RootPath);
        Assert.False(ghost.HasProjectMarker);
    }

    [Fact]
    public void Files_that_only_share_the_workspace_root_make_no_ghost()
    {
        Assert.Empty(From(Task(1, "README.md", "tools/x.ps1", "docs/a.md")));
        Assert.Empty(From(Task(2, "Directory.Build.props")));
    }

    [Fact]
    public void Files_an_existing_subsystem_owns_are_ignored()
    {
        Assert.Empty(From(Task(1, "src/Core/NewThing.cs")));
        var ghost = Assert.Single(From(Task(1, "src/Core/NewThing.cs", "src/Billing/A.cs")));
        Assert.Equal(new[] { "src/Billing/A.cs" }, ghost.NewFiles);
    }

    [Fact]
    public void Several_tasks_on_one_root_make_one_card_and_nested_roots_join_the_outer_one()
    {
        var ghost = Assert.Single(From(
            Task(4, "src/Billing/Billing.csproj", "src/Billing/A.cs"),
            Task(2, "src/Billing/Api/B.cs"),
            Task(3, "src/Billing/Api/Http/Api.csproj", "src/Billing/Api/Http/C.cs")));

        Assert.Equal("src/Billing", ghost.RootPath);
        Assert.Equal(new[] { 2, 3, 4 }, ghost.TaskNumbers);
        Assert.Equal(5, ghost.NewFiles.Count);
        Assert.True(ghost.HasProjectMarker);
    }

    [Fact]
    public void Separate_roots_stay_separate_and_no_plan_means_no_ghost()
    {
        var ghosts = From(Task(1, "src/Billing/Billing.csproj"), Task(2, "src/Reports/Reports.csproj"));
        Assert.Equal(new[] { "src/Billing", "src/Reports" }, ghosts.Select(g => g.RootPath).OrderBy(r => r));
        Assert.Empty(ArchPlannedProjects.From(null, Index));
    }
}
