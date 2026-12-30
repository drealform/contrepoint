using System.Text.Json.Nodes;
using WonderBuild.Core.History;

namespace WonderBuild.Core.Tests.History;

public sealed class TaskSnapshotSerializerMigrationTests
{
    private const string FilePath = "src/App/Worker.cs";

    private static TaskGraphSnapshot CreateSnapshot(params MutationTarget[] targets) => new(
        ChangeSet: new ChangeSet(
            ChallengeLevel: "Moderate",
            ArchitecturalNotes: "notes",
            HasIncompleteContext: false,
            MissingFilesSummary: string.Empty,
            Challenges: Array.Empty<PlanChallenge>(),
            Alternatives: Array.Empty<PlanAlternative>(),
            DirectTargets: targets),
        RawAgentResponse: "plan",
        SelectedAlternativeId: null,
        ExpandedAlternativeIds: Array.Empty<string>(),
        IsAlternativesHubExpanded: false,
        Mutations: targets
            .Select(t => new MutationOverlay(ScopedMutationId.DirectScope, t.Id, MutationState.Pending, t.Action, t.SearchAnchor, "code", false, null))
            .ToArray(),
        ActiveQueue: Array.Empty<ScopedMutationId>());

    /// <summary>Serializes a current snapshot, then rewrites each target and overlay into the version-1 shape.</summary>
    private static string ToVersionOneJson(TaskGraphSnapshot snapshot, Action<JsonObject> rewriteTarget, string overlayAction)
    {
        var root = JsonNode.Parse(TaskSnapshotSerializer.Serialize(snapshot))!.AsObject();
        foreach (var target in root["Plan"]!["DirectTargets"]!.AsArray().OfType<JsonObject>())
        {
            rewriteTarget(target);
        }

        foreach (var overlay in root["Mutations"]!.AsArray().OfType<JsonObject>())
        {
            overlay["Action"] = overlayAction;
        }

        return root.ToJsonString();
    }

    [Theory]
    [InlineData("Replace", true, MutationAction.ReplaceSymbol)]
    [InlineData("Replace", false, MutationAction.ReplaceBlock)]
    [InlineData("Delete", true, MutationAction.DeleteSymbol)]
    [InlineData("Delete", false, MutationAction.DeleteBlock)]
    [InlineData("InsertBefore", true, MutationAction.InsertBefore)]
    public void Deserialize_VersionOneActionAndFlag_MapToSingleAction(string legacyAction, bool isFullSymbol, MutationAction expected)
    {
        var snapshot = CreateSnapshot(new MutationTarget("m1", FilePath, "d", "Run", MutationAction.ReplaceBlock, "anchor"));
        string legacyJson = ToVersionOneJson(snapshot, target =>
        {
            target["Action"] = legacyAction;
            target["IsFullSymbol"] = isFullSymbol;
        }, overlayAction: legacyAction);

        var migrated = TaskSnapshotSerializer.Deserialize(legacyJson, schemaVersion: 1);

        Assert.NotNull(migrated);
        var target = Assert.Single(migrated.ChangeSet.DirectTargets);
        Assert.Equal(expected, target.Action);
        Assert.Equal("Run", target.TargetSymbol);
        Assert.Equal(expected, Assert.Single(migrated.Mutations).Action);
    }

    [Fact]
    public void RoundTrip_PreservesMutationKind_AndLegacyJsonWithoutKindDeserializesNull()
    {
        var snapshot = CreateSnapshot(
            new MutationTarget("m1", FilePath, "d", "Run", MutationAction.ReplaceBlock, "anchor", Kind: MutationKind.Integration));

        string json = TaskSnapshotSerializer.Serialize(snapshot);
        var roundTripped = TaskSnapshotSerializer.Deserialize(json);
        Assert.NotNull(roundTripped);
        Assert.Equal(MutationKind.Integration, Assert.Single(roundTripped.ChangeSet.DirectTargets).Kind);

        var root = JsonNode.Parse(json)!.AsObject();
        root["Plan"]!["DirectTargets"]![0]!.AsObject().Remove("Kind");
        var legacy = TaskSnapshotSerializer.Deserialize(root.ToJsonString());
        Assert.NotNull(legacy);
        Assert.Null(Assert.Single(legacy.ChangeSet.DirectTargets).Kind);
    }

    [Fact]
    public void RoundTrip_KeepsAManualChangeAndItsResumeStep()
    {
        var snapshot = CreateSnapshot(new MutationTarget("m1", string.Empty, "Create the key", "nuget.org", MutationAction.Manual, string.Empty));
        snapshot = snapshot with { Mutations = snapshot.Mutations.Select(m => m with { ResumeStep = 3 }).ToArray() };

        var restored = TaskSnapshotSerializer.Deserialize(TaskSnapshotSerializer.Serialize(snapshot), TaskSnapshotSerializer.CurrentSchemaVersion);

        Assert.Equal(MutationAction.Manual, Assert.Single(restored!.ChangeSet.DirectTargets).Action);
        var overlay = Assert.Single(restored.Mutations);
        Assert.Equal(MutationAction.Manual, overlay.Action);
        Assert.Equal(3, overlay.ResumeStep);
    }

    [Fact]
    public void WithoutAResumeStep_TheKeyIsLeftOut_AsInOlderHistory()
    {
        string json = TaskSnapshotSerializer.Serialize(CreateSnapshot(new MutationTarget("m1", FilePath, "d", "Run", MutationAction.ReplaceBlock, "anchor")));

        Assert.DoesNotContain(nameof(MutationOverlay.ResumeStep), json);
        Assert.Null(Assert.Single(TaskSnapshotSerializer.Deserialize(json, TaskSnapshotSerializer.CurrentSchemaVersion)!.Mutations).ResumeStep);
    }

    [Fact]
    public void Deserialize_VersionOneFileLevelTarget_GetsFileNameAsTargetSymbol()
    {
        var snapshot = CreateSnapshot(new MutationTarget("m1", FilePath, "Add usings", "usings", MutationAction.InsertBefore, "namespace App;"));
        string legacyJson = ToVersionOneJson(snapshot, target =>
        {
            target["Action"] = "New";
            target["IsFullSymbol"] = false;
            target["IsFileLevel"] = true;
        }, overlayAction: "New");

        var migrated = TaskSnapshotSerializer.Deserialize(legacyJson, schemaVersion: 1);

        Assert.NotNull(migrated);
        var target = Assert.Single(migrated.ChangeSet.DirectTargets);
        Assert.Equal(MutationAction.InsertBefore, target.Action);
        Assert.Equal("Worker.cs", target.TargetSymbol);
        Assert.True(MutationActions.IsFileScope(target.TargetSymbol, target.FilePath));
    }

    [Fact]
    public void Deserialize_VersionOneSameIdInTwoAlternatives_EachOverlayTakesItsOwnTargetsAction()
    {
        var blockEdit = new MutationTarget("c1", FilePath, "d", "Run", MutationAction.ReplaceBlock, "x = 1;");
        var symbolEdit = new MutationTarget("c1", FilePath, "d", "Run", MutationAction.ReplaceBlock, "void Run()");
        var snapshot = new TaskGraphSnapshot(
            ChangeSet: new ChangeSet("Moderate", "notes", false, string.Empty, Array.Empty<PlanChallenge>(),
                new[]
                {
                    new PlanAlternative("A", "a", "d", true, new[] { blockEdit }),
                    new PlanAlternative("B", "b", "d", false, new[] { symbolEdit })
                },
                Array.Empty<MutationTarget>()),
            RawAgentResponse: "plan",
            SelectedAlternativeId: "A",
            ExpandedAlternativeIds: Array.Empty<string>(),
            IsAlternativesHubExpanded: false,
            Mutations: new[]
            {
                new MutationOverlay("A", "c1", MutationState.Pending, MutationAction.ReplaceBlock, "x = 1;", "x = 2;", false, null),
                new MutationOverlay("B", "c1", MutationState.Pending, MutationAction.ReplaceBlock, "void Run()", "void Run() { }", false, null)
            },
            ActiveQueue: Array.Empty<ScopedMutationId>());

        var root = JsonNode.Parse(TaskSnapshotSerializer.Serialize(snapshot))!.AsObject();
        var alternatives = root["Plan"]!["Alternatives"]!.AsArray();
        foreach (var alternative in alternatives.OfType<JsonObject>())
        {
            var target = alternative["Targets"]!.AsArray().OfType<JsonObject>().Single();
            target["Action"] = "Replace";
            target["IsFullSymbol"] = (string?)alternative["Id"] == "B";
        }
        foreach (var overlay in root["Mutations"]!.AsArray().OfType<JsonObject>()) overlay["Action"] = "Replace";

        var migrated = TaskSnapshotSerializer.Deserialize(root.ToJsonString(), schemaVersion: 1);

        Assert.NotNull(migrated);
        Assert.Equal(MutationAction.ReplaceBlock, migrated.Mutations.Single(m => m.ScopeId == "A").Action);
        Assert.Equal(MutationAction.ReplaceSymbol, migrated.Mutations.Single(m => m.ScopeId == "B").Action);
    }

    private static MutationAction MigrateCodelessReplace(bool isFullSymbol, MutationState state, string? errorMessage = null)
    {
        var snapshot = CreateSnapshot(new MutationTarget("m1", FilePath, "d", "Run", MutationAction.ReplaceBlock, "void Run()"));
        var root = JsonNode.Parse(ToVersionOneJson(snapshot, target =>
        {
            target["Action"] = "Replace";
            target["IsFullSymbol"] = isFullSymbol;
        }, overlayAction: "Replace"))!.AsObject();
        var overlay = root["Mutations"]!.AsArray().OfType<JsonObject>().Single();
        overlay["ReplacementCode"] = "";
        overlay["State"] = state.ToString();
        overlay["ErrorMessage"] = errorMessage;

        var migrated = TaskSnapshotSerializer.Deserialize(root.ToJsonString(), schemaVersion: 1);

        Assert.NotNull(migrated);
        return Assert.Single(migrated.Mutations).Action;
    }

    [Theory]
    [InlineData(false, MutationAction.DeleteBlock)]
    [InlineData(true, MutationAction.DeleteSymbol)]
    public void Deserialize_VersionOneDispatchedReplaceWithoutCode_BecomesTheMatchingDelete(bool isFullSymbol, MutationAction expected)
    {
        var overlayAction = MigrateCodelessReplace(isFullSymbol, MutationState.Applied);

        Assert.Equal(expected, overlayAction);
        overlayAction.EnsureDispatchable(string.Empty);
    }

    [Theory]
    [InlineData(MutationState.Pending, null)]
    [InlineData(MutationState.Error, "Synthesis failed")]
    [InlineData(MutationState.Applied, "Synthesis failed")]
    public void Deserialize_VersionOneUndispatchedOrFailedReplaceWithoutCode_StaysAReplace(MutationState state, string? errorMessage)
    {
        var overlayAction = MigrateCodelessReplace(isFullSymbol: true, state, errorMessage);

        Assert.Equal(MutationAction.ReplaceSymbol, overlayAction);
        Assert.Throws<InvalidOperationException>(() => overlayAction.EnsureDispatchable(string.Empty));
    }

    [Theory]
    [InlineData("TopDown")]
    [InlineData(null)] // the key is omitted, so old JSON without it reads back as null
    public void Serialize_LayoutOrientation_RoundTripsAndNullOmitsTheKey(string? orientation)
    {
        var snapshot = CreateSnapshot(new MutationTarget("m1", FilePath, "d", "Run", MutationAction.ReplaceBlock, "anchor"))
            with { LayoutOrientation = orientation };

        string json = TaskSnapshotSerializer.Serialize(snapshot);

        Assert.Equal(orientation != null, JsonNode.Parse(json)!.AsObject().ContainsKey("LayoutOrientation"));
        var restored = TaskSnapshotSerializer.Deserialize(json);
        Assert.NotNull(restored);
        Assert.Equal(orientation, restored.LayoutOrientation);
    }

    [Fact]
    public void Serialize_BookmarkedChange_RoundTripsAndNullOmitsTheKey()
    {
        var snapshot = CreateSnapshot(new MutationTarget("m1", FilePath, "d", "Run", MutationAction.ReplaceBlock, "anchor"));

        var marked = TaskSnapshotSerializer.Deserialize(TaskSnapshotSerializer.Serialize(snapshot with { BookmarkedChange = ScopedMutationId.ForAlternative("alt-1", "m1") }));
        string unmarked = TaskSnapshotSerializer.Serialize(snapshot);

        Assert.Equal(ScopedMutationId.ForAlternative("alt-1", "m1"), marked!.BookmarkedChange);
        Assert.False(JsonNode.Parse(unmarked)!.AsObject().ContainsKey("BookmarkedChange")); // old JSON without it reads back as null
        Assert.Null(TaskSnapshotSerializer.Deserialize(unmarked)!.BookmarkedChange);
    }

    [Fact]
    public void Deserialize_CurrentVersion_RoundTripsWithoutMigration()
    {
        var snapshot = CreateSnapshot(new MutationTarget("m1", FilePath, "d", "Run", MutationAction.DeleteSymbol, "void Run()"));

        var restored = TaskSnapshotSerializer.Deserialize(TaskSnapshotSerializer.Serialize(snapshot));

        Assert.NotNull(restored);
        Assert.Equal(MutationAction.DeleteSymbol, Assert.Single(restored.ChangeSet.DirectTargets).Action);
        Assert.Equal(MutationAction.DeleteSymbol, Assert.Single(restored.Mutations).Action);
    }

    [Fact]
    public void FileBaselines_RoundTripThroughSnapshotJson_AndLegacyHistoryWithoutThemLoadsNull()
    {
        var baselines = new[]
        {
            new FileBaseline("C:/Workspace/Src/Widget.cs", "class Widget {}\r\n"),
            new FileBaseline("C:/Workspace/Src/Widget.cs", "class Widget { int X; }", "alt1:m2"),
        };
        var baseSnapshot = CreateSnapshot(new MutationTarget("m1", FilePath, "d", "Run", MutationAction.ReplaceBlock, "a"));
        var withBaselines = baseSnapshot with { ChangeSet = baseSnapshot.ChangeSet with { FileBaselines = baselines } };

        string json = TaskSnapshotSerializer.Serialize(withBaselines);
        var restored = TaskSnapshotSerializer.Deserialize(json);
        Assert.Equal(baselines, restored!.ChangeSet.FileBaselines);

        var root = JsonNode.Parse(json)!.AsObject();
        root["Plan"]!.AsObject().Remove("FileBaselines");
        var legacy = TaskSnapshotSerializer.Deserialize(root.ToJsonString());
        Assert.NotNull(legacy);
        Assert.Null(legacy!.ChangeSet.FileBaselines);
    }
}
