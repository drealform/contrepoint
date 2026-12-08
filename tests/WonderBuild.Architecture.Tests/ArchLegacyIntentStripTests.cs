using WonderBuild.Architecture;

namespace WonderBuild.Architecture.Tests;

/// <summary>
/// Stored maps from before Intent nodes were removed: the strip removes every trace of the Intent nodes (and nothing
/// else) and is idempotent.
/// </summary>
#pragma warning disable CS0618 // The legacy Intent flags are what these tests build.
public sealed class ArchLegacyIntentStripTests
{
    private static WorkspaceArchitectureRecord LegacyRecord()
    {
        var coreFlow = new ArchLevel1Graph(
            "sub:core",
            new[]
            {
                new ArchStepNode("step:run", "sub:core", "Run", "Runs.", Anchors: new[] { new ArchAnchor("src/Core/Engine.cs", "Engine", "class", "h") }),
                new ArchStepNode("step:planned", "sub:core", "Planned", "Not written yet.", Kind: ArchStepKind.Intent)
            },
            new[]
            {
                new ArchStepEdge("e1", "step:run", "step:planned", "planned"),
                new ArchStepEdge("e2", "step:planned", "step:run")
            },
            MappedFiles: new[] { "src/Core/Engine.cs" });
        var uiFlow = new ArchLevel1Graph(
            "sub:ui",
            new[] { new ArchStepNode("step:show", "sub:ui", "Show", "Shows.") },
            new[] { new ArchStepEdge("e3", "step:show", "step:show", "planned") },
            Portals: new[] { new ArchExternalPortal("p1", "sub:core", "step:planned", "To planned"), new ArchExternalPortal("p2", "sub:core", "step:run", "To run") });

        return new WorkspaceArchitectureRecord(
            "ws-legacy", "C:/Repo",
            new[]
            {
                new ArchSubsystemNode("sub:core", "Core", "Domain", new[] { "src/Core/**" }, "src/Core", Level1Graph: coreFlow, SavedX: 10, SavedY: 20),
                new ArchSubsystemNode("sub:ui", "Ui", "Shell", new[] { "src/Ui/**" }, "src/Ui", Level1Graph: uiFlow),
                new ArchSubsystemNode("sub:data", "Data", "Storage", new[] { "src/Data/**" }, "src/Data"),
                new ArchSubsystemNode("intent:billing", "Billing", "Planned", Array.Empty<string>(), string.Empty, SavedX: 500, SavedY: 90)
            },
            new[]
            {
                new ArchSubsystemEdge("edge:ui->core", "sub:ui", "sub:core", 3, new[] { "Engine" }),
                new ArchSubsystemEdge("edge:intent", "intent:billing", "sub:core", 0, Array.Empty<string>()),
                new ArchSubsystemEdge("edge:core->billing", "sub:core", "intent:billing", 1, Array.Empty<string>())
            },
            SelectedNodeIds: new[] { "sub:core", "intent:billing", "step:planned", "step:run" },
            ForbiddenLevel0Edges: new[] { "sub:ui->intent:billing", "intent:billing->sub:data", "sub:ui->sub:data" },
            SubsystemGroups: new[]
            {
                new ArchSubsystemGroup("group:a", "A", null, new[] { "sub:core", "intent:billing" }),
                new ArchSubsystemGroup("group:b", "B", null, new[] { "sub:ui", "sub:data", "intent:billing" })
            });
    }

    [Fact]
    public void Strips_legacy_intents_idempotently_and_preserves_real_subsystems()
    {
        var (record, removed) = ArchLegacyIntentStrip.Apply(LegacyRecord());

        Assert.Equal(2, removed);
        Assert.Equal(new[] { "sub:core", "sub:ui", "sub:data" }, record.Subsystems.Select(s => s.Id));
        Assert.Equal(new[] { "edge:ui->core" }, record.SubsystemEdges.Select(e => e.Id));
        Assert.Equal(new[] { "sub:core", "step:run" }, record.SelectedNodeIds);
        Assert.Equal(new[] { "sub:ui->sub:data" }, record.ForbiddenLevel0Edges);
        var group = Assert.Single(record.SubsystemGroups!);
        Assert.Equal(new[] { "sub:ui", "sub:data" }, group.MemberIds);

        var core = record.Subsystems.Single(s => s.Id == "sub:core");
        Assert.Equal(new[] { "step:run" }, core.Level1Graph!.Steps.Select(s => s.Id));
        Assert.Empty(core.Level1Graph.Edges);
        Assert.Equal(new[] { "src/Core/Engine.cs" }, core.Level1Graph.MappedFiles);
        Assert.Equal((10.0, 20.0), (core.SavedX!.Value, core.SavedY!.Value));

        var ui = record.Subsystems.Single(s => s.Id == "sub:ui");
        Assert.Equal(new[] { "e3" }, ui.Level1Graph!.Edges.Select(e => e.Id));
        Assert.Equal(new string?[] { null, "step:run" }, ui.Level1Graph.Portals!.Select(p => p.TargetStepId));

        // Idempotent on stripped and already-clean records.
        var (twice, removedAgain) = ArchLegacyIntentStrip.Apply(record);
        Assert.Same(record, twice);
        Assert.Equal(0, removedAgain);
    }

    [Fact]
    public void Real_projects_are_never_classified_as_intents_and_status_names_count()
    {
        Assert.False(ArchLegacyIntentStrip.IsLegacyIntentSubsystem(new ArchSubsystemNode("sub:root", "Root", "s", new[] { "**" }, ".")));
        Assert.False(ArchLegacyIntentStrip.IsLegacyIntentSubsystem(new ArchSubsystemNode("sub:x", "X", "s", new[] { "src/X/**" }, string.Empty)));
        Assert.False(ArchLegacyIntentStrip.IsLegacyIntentSubsystem(new ArchSubsystemNode("sub:y", "Y", "s", Array.Empty<string>(), "src/Y")));
        Assert.True(ArchLegacyIntentStrip.IsLegacyIntentSubsystem(new ArchSubsystemNode("sub:intent-1", "Z", "s", new[] { " " }, " ")));

        Assert.Equal("Removed 2 planned nodes (Intent nodes are gone; use Plan here on a real node)", ArchLegacyIntentStrip.StatusText(2));
        Assert.StartsWith("Removed 1 planned node (", ArchLegacyIntentStrip.StatusText(1));
    }
}
#pragma warning restore CS0618
