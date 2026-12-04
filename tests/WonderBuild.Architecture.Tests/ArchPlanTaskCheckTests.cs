using WonderBuild.Architecture;

using WonderBuild.Architecture.Anchors;
using WonderBuild.Architecture.Level0;
using WonderBuild.Architecture.Runs;
namespace WonderBuild.Architecture.Tests;

public sealed class ArchPlanTaskCheckTests
{
    private static readonly WorkspaceArchitectureRecord Record = WorkspaceArchitectureRecord.Empty("ws") with
    {
        Subsystems = new[]
        {
            new ArchSubsystemNode("sub:core", "Core", "s", new[] { "src/Core/**" }, "src/Core"),
            new ArchSubsystemNode("sub:ui", "Ui", "s", new[] { "src/Ui/**" }, "src/Ui"),
            new ArchSubsystemNode("sub:data", "Data", "s", new[] { "src/Data/**" }, "src/Data")
        },
        ForbiddenLevel0Edges = new[] { ArchForbiddenEdges.Key("sub:core", "sub:ui") }
    };

    private static (string File, IReadOnlyList<ArchContextChip> Chips) File(string path, string? subsystemId, string? stepId = null) =>
        (path, subsystemId == null
            ? Array.Empty<ArchContextChip>()
            : new[] { new ArchContextChip(subsystemId, subsystemId, stepId, stepId) });

    [Fact]
    public void Touching_both_sides_of_a_forbidden_rule_is_a_red_warning_and_beats_the_scope_warning()
    {
        var warning = ArchPlanTaskCheck.Check(Record, new[] { File("src/Core/A.cs", "sub:core"), File("src/Ui/B.cs", "sub:ui") }, new[] { "sub:data" });

        Assert.NotNull(warning);
        Assert.True(warning!.IsRule);
        Assert.Contains("Core should not depend on Ui", warning.Text);
    }

    [Fact]
    public void Files_outside_the_pinned_scope_are_an_amber_warning()
    {
        var some = ArchPlanTaskCheck.Check(Record, new[] { File("src/Core/A.cs", "sub:core", "step:a"), File("src/Data/B.cs", "sub:data"), File("tools/x.cs", null) }, new[] { "step:a" });
        Assert.Equal("2 of 3 files outside the pinned scope", some!.Text);
        Assert.False(some.IsRule);

        var all = ArchPlanTaskCheck.Check(Record, new[] { File("src/Data/B.cs", "sub:data") }, new[] { "sub:core" });
        Assert.Equal("All its files are outside the pinned scope", all!.Text);
    }

    [Fact]
    public void Invariants_list_step_then_subsystem_notes_once()
    {
        var flow = new ArchLevel1Graph("sub:core", new[] { new ArchStepNode("step:run", "sub:core", "Run", "b", InvariantNote: "Never block the UI thread") }, Array.Empty<ArchStepEdge>());
        var record = Record with
        {
            Subsystems = new[]
            {
                new ArchSubsystemNode("sub:core", "Core", "s", new[] { "src/Core/**" }, "src/Core", InvariantNote: "Stays UI-free", Level1Graph: flow),
                new ArchSubsystemNode("sub:ui", "Ui", "s", new[] { "src/Ui/**" }, "src/Ui")
            }
        };
        var chips = new[]
        {
            new ArchContextChip("sub:core", "Core", "step:run", "Run"),
            new ArchContextChip("sub:core", "Core", null, null),
            new ArchContextChip("sub:ui", "Ui", null, null)
        };

        Assert.Equal(new[] { "Core ▸ Run: Never block the UI thread", "Core: Stays UI-free" }, ArchPlanTaskCheck.Invariants(record, chips));
        Assert.Empty(ArchPlanTaskCheck.Invariants(Record, chips));
    }

    [Fact]
    public void Impact_summary_ranks_subsystems_by_tasks_and_counts_hints()
    {
        IReadOnlyList<ArchContextChip> Chips(params string[] subs) => subs.Select(s => new ArchContextChip(s, s.Substring(4), null, null)).ToList();
        var tasks = new List<(IReadOnlyList<ArchContextChip>, bool)>
        {
            (Chips("sub:ui"), false),
            (Chips("sub:core", "sub:core"), true),
            (Chips("sub:core", "sub:ui"), false),
            (Chips("sub:core"), false)
        };

        Assert.Equal("Touches ▣ core (3 tasks) · ▣ ui (2 tasks) · 1 hint", ArchPlanTaskCheck.ImpactSummary(tasks));
        Assert.Equal("Touches ▣ core (3 tasks) · +1 more · 1 hint", ArchPlanTaskCheck.ImpactSummary(tasks, maxSubsystems: 1));
        Assert.Null(ArchPlanTaskCheck.ImpactSummary(new List<(IReadOnlyList<ArchContextChip>, bool)> { (Array.Empty<ArchContextChip>(), true) }));

        var ranking = ArchPlanTaskCheck.ImpactRanking(tasks.Select(t => t.Item1).ToList());
        Assert.Equal(new[] { "sub:core", "sub:ui" }, ranking.Select(r => r.SubsystemId));
        Assert.Equal(new[] { 1, 2, 3 }, ranking[0].TaskIndexes);
        Assert.Equal("+1 more · 2 hints", ArchPlanTaskCheck.ImpactTail(2, 2, maxSubsystems: 1));
        Assert.Null(ArchPlanTaskCheck.ImpactTail(2, 0));
    }

    [Fact]
    public void No_warning_without_pins_rules_or_files()
    {
        Assert.Null(ArchPlanTaskCheck.Check(Record, new[] { File("src/Core/A.cs", "sub:core") }, null));
        Assert.Null(ArchPlanTaskCheck.Check(Record, new[] { File("src/Core/A.cs", "sub:core") }, new[] { "sub:core" }));
        Assert.Null(ArchPlanTaskCheck.Check(Record, Array.Empty<(string, IReadOnlyList<ArchContextChip>)>(), new[] { "sub:core" }));
    }
}
