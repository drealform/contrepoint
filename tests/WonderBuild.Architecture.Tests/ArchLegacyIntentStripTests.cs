using LiteDB;
using WonderBuild.Architecture;
using WonderBuild.Persistence.LiteDb;

namespace WonderBuild.Architecture.Tests;

/// <summary>
/// Stored maps from before Intent nodes were removed: they still load, and the strip removes every trace of the Intent
/// nodes (and nothing else).
/// </summary>
#pragma warning disable CS0618 // The legacy Intent flags are what these tests build.
public sealed class ArchLegacyIntentStripTests : IDisposable
{
    private readonly string _dbPath = Path.Combine(Path.GetTempPath(), $"WB_ArchStrip_{Guid.NewGuid():N}.db");

    public void Dispose()
    {
        try
        {
            if (File.Exists(_dbPath)) File.Delete(_dbPath);
        }
        catch
        {
        }
    }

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
    public void Strips_folderless_subsystems_intent_steps_their_edges_pins_group_members_rule_keys_and_portal_targets()
    {
        var (record, removed) = ArchLegacyIntentStrip.Apply(LegacyRecord());

        Assert.Equal(2, removed);   // the Intent subsystem and the Intent step
        Assert.Equal(new[] { "sub:core", "sub:ui", "sub:data" }, record.Subsystems.Select(s => s.Id));
        Assert.Equal(new[] { "edge:ui->core" }, record.SubsystemEdges.Select(e => e.Id));
        Assert.Equal(new[] { "sub:core", "step:run" }, record.SelectedNodeIds);
        Assert.Equal(new[] { "sub:ui->sub:data" }, record.ForbiddenLevel0Edges);
        // A group left with one member is no group; the other keeps its real members.
        var group = Assert.Single(record.SubsystemGroups!);
        Assert.Equal(new[] { "sub:ui", "sub:data" }, group.MemberIds);

        var core = record.Subsystems.Single(s => s.Id == "sub:core");
        Assert.Equal(new[] { "step:run" }, core.Level1Graph!.Steps.Select(s => s.Id));
        Assert.Empty(core.Level1Graph.Edges);
        Assert.Equal(new[] { "src/Core/Engine.cs" }, core.Level1Graph.MappedFiles);
        Assert.Equal((10.0, 20.0), (core.SavedX!.Value, core.SavedY!.Value));

        // Known gap: a planned transition between two real steps cannot be told from a real one any more; it stays.
        var ui = record.Subsystems.Single(s => s.Id == "sub:ui");
        Assert.Equal(new[] { "e3" }, ui.Level1Graph!.Edges.Select(e => e.Id));
        Assert.Equal(new string?[] { null, "step:run" }, ui.Level1Graph.Portals!.Select(p => p.TargetStepId));
    }

    [Fact]
    public void A_real_project_is_never_taken_for_an_Intent_node()
    {
        Assert.False(ArchLegacyIntentStrip.IsLegacyIntentSubsystem(new ArchSubsystemNode("sub:root", "Root", "s", new[] { "**" }, ".")));
        Assert.False(ArchLegacyIntentStrip.IsLegacyIntentSubsystem(new ArchSubsystemNode("sub:x", "X", "s", new[] { "src/X/**" }, string.Empty)));
        Assert.False(ArchLegacyIntentStrip.IsLegacyIntentSubsystem(new ArchSubsystemNode("sub:y", "Y", "s", Array.Empty<string>(), "src/Y")));
        Assert.True(ArchLegacyIntentStrip.IsLegacyIntentSubsystem(new ArchSubsystemNode("sub:intent-1", "Z", "s", new[] { " " }, " ")));
    }

    [Fact]
    public void Is_idempotent_and_returns_a_record_without_intents_as_the_same_instance()
    {
        var (once, _) = ArchLegacyIntentStrip.Apply(LegacyRecord());
        var (twice, removedAgain) = ArchLegacyIntentStrip.Apply(once);

        Assert.Same(once, twice);
        Assert.Equal(0, removedAgain);

        var clean = new WorkspaceArchitectureRecord("ws", null,
            new[] { new ArchSubsystemNode("sub:core", "Core", "Domain", new[] { "src/Core/**" }, "src/Core") },
            Array.Empty<ArchSubsystemEdge>());
        Assert.Same(clean, ArchLegacyIntentStrip.Apply(clean).Record);
    }

    [Fact]
    public void A_status_line_names_the_count_and_the_replacement()
    {
        Assert.Equal("Removed 2 planned nodes (Intent nodes are gone; use Plan here on a real node)", ArchLegacyIntentStrip.StatusText(2));
        Assert.StartsWith("Removed 1 planned node (", ArchLegacyIntentStrip.StatusText(1));
    }

    [Fact]
    public async Task A_stored_map_with_Intent_steps_and_target_folder_hints_still_loads_and_strips()
    {
        // As an older version wrote it: an Intent step (string enum), the IsIntent flags and TargetFolderHint (both
        // removed from the model and ignored on load), and a folderless Intent subsystem.
        const string json = """
        {
          "WorkspaceKey": "ws-old", "WorkspaceRoot": "C:/Repo",
          "Subsystems": [
            { "Id": "sub:core", "Title": "Core", "Summary": "Domain", "FolderPatterns": ["src/Core/**"], "RootPath": "src/Core",
              "Tier": "Primary", "TargetFolderHint": null, "IsIntent": false,
              "Level1Graph": { "SubsystemId": "sub:core",
                "Steps": [
                  { "Id": "step:run", "SubsystemId": "sub:core", "Title": "Run", "BehaviorSummary": "Runs.", "Kind": "Step" },
                  { "Id": "step:new", "SubsystemId": "sub:core", "Title": "New", "BehaviorSummary": "Planned.", "Kind": "Intent", "TargetFolderHint": "src/Core/New" }
                ],
                "Edges": [ { "Id": "e1", "SourceStepId": "step:run", "TargetStepId": "step:new", "ConditionLabel": "planned", "IsIntent": true } ] } },
            { "Id": "intent:x", "Title": "X", "Summary": "Planned", "FolderPatterns": [], "RootPath": "", "TargetFolderHint": "src/X", "IsIntent": true }
          ],
          "SubsystemEdges": [ { "Id": "e2", "SourceId": "intent:x", "TargetId": "sub:core", "IsIntent": true } ],
          "SelectedNodeIds": ["intent:x"], "NodeScopeMode": "Seeded", "SchemaVersion": 1
        }
        """;
        using (var db = new LiteDatabase(new ConnectionString { Filename = _dbPath, Connection = ConnectionType.Direct }))
        {
            db.GetCollection<BsonDocument>(LiteDbWorkspaceArchitectureRepository.CollectionName).Upsert(new BsonDocument
            {
                ["_id"] = "ws-old",
                ["PayloadJson"] = json
            });
        }

        using var repo = LiteDbWorkspaceArchitectureRepository.OpenOrCreate(_dbPath);
        var loaded = await repo.GetArchitectureAsync("ws-old");

        Assert.NotNull(loaded);
        Assert.Contains(loaded!.Subsystems.Single(s => s.Id == "sub:core").Level1Graph!.Steps, s => s.Kind == ArchStepKind.Intent);

        var (stripped, removed) = ArchLegacyIntentStrip.Apply(loaded);
        Assert.Equal(2, removed);
        var core = Assert.Single(stripped.Subsystems);
        Assert.Equal(new[] { "step:run" }, core.Level1Graph!.Steps.Select(s => s.Id));
        Assert.Empty(core.Level1Graph.Edges);
        Assert.Empty(stripped.SubsystemEdges);
        Assert.Empty(stripped.SelectedNodeIds!);
    }
}
#pragma warning restore CS0618
