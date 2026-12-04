using System.Text.Json.Nodes;
using WonderBuild.Core.History;

namespace WonderBuild.Core.Tests.History;

/// <summary>A task's change baselines survive a Brain restart with its snapshot; older history loads without them.</summary>
public sealed class TaskSnapshotBaselineTests
{
    private static TaskGraphSnapshot CreateSnapshot(IReadOnlyList<FileBaseline>? baselines) => new(
        ChangeSet: new ChangeSet(
            ChallengeLevel: "Moderate",
            ArchitecturalNotes: "notes",
            HasIncompleteContext: false,
            MissingFilesSummary: string.Empty,
            Challenges: Array.Empty<PlanChallenge>(),
            Alternatives: Array.Empty<PlanAlternative>(),
            DirectTargets: Array.Empty<MutationTarget>(),
            FileBaselines: baselines),
        RawAgentResponse: "plan",
        SelectedAlternativeId: null,
        ExpandedAlternativeIds: Array.Empty<string>(),
        IsAlternativesHubExpanded: false,
        Mutations: Array.Empty<MutationOverlay>(),
        ActiveQueue: Array.Empty<ScopedMutationId>());

    [Fact]
    public void Baselines_RoundTripThroughTheSnapshotJson()
    {
        var baselines = new[]
        {
            new FileBaseline("C:/Workspace/Src/Widget.cs", "class Widget {}\r\n"),
            new FileBaseline("C:/Workspace/Src/Widget.cs", "class Widget { int X; }", "alt1:m2"),
        };

        var restored = TaskSnapshotSerializer.Deserialize(TaskSnapshotSerializer.Serialize(CreateSnapshot(baselines)));

        Assert.Equal(baselines, restored!.ChangeSet.FileBaselines);
    }

    [Fact]
    public void HistoryWithoutBaselines_LoadsWithNone()
    {
        var root = JsonNode.Parse(TaskSnapshotSerializer.Serialize(CreateSnapshot(new[] { new FileBaseline("a.cs", "x") })))!.AsObject();
        root["Plan"]!.AsObject().Remove("FileBaselines");

        var restored = TaskSnapshotSerializer.Deserialize(root.ToJsonString());

        Assert.NotNull(restored);
        Assert.Null(restored!.ChangeSet.FileBaselines);
    }
}
