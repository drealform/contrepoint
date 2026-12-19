using LiteDB;
using WonderBuild.Core.History;
using WonderBuild.Core.Llm.PromptCache;
using WonderBuild.Persistence.LiteDb;

namespace WonderBuild.Core.Tests.History;

public sealed class LiteDbBsonMappersTests
{
    [Fact]
    public async Task TaskLog_RoundtripThroughTheDatabase_KeepsEachPromptsCallUsage()
    {
        string dbPath = Path.Combine(Path.GetTempPath(), $"WB_LogRoundtrip_{Guid.NewGuid():N}.db");
        try
        {
            var prompt = new PromptCompositionRecord(
                Segments: new[] { new PromptSegmentItem(Id: "T1", Name: "User Prompt & Tail Directives", Bytes: 400, EstimatedTokens: 100) },
                ExpectedCacheableTokens: 60,
                ActualCachedTokens: 50,
                PhaseId: "Design",
                PhaseName: "Design")
            {
                InputTokens = 1_200,
                OutputTokens = 340,
                ContextWindow = 200_000
            };
            var log = new TaskLogDocument(Guid.NewGuid(), Guid.NewGuid(), new[] { "line" }, false, new[] { prompt });

            using (var repository = (LiteDbSessionRepository)LiteDbSessionRepository.OpenOrCreate(dbPath))
            {
                await repository.SaveTaskLogAsync(log);
            }

            using var reopened = (LiteDbSessionRepository)LiteDbSessionRepository.OpenOrCreate(dbPath);
            var loaded = Assert.Single((await reopened.GetTaskLogAsync(log.Id))!.CompositionRecords);

            Assert.Equal((1_200, 340, 200_000), (loaded.InputTokens, loaded.OutputTokens, loaded.ContextWindow));
            Assert.Equal(("Design", 50, 100), (loaded.PhaseId, loaded.ActualCachedTokens, loaded.Segments.Single().EstimatedTokens));
        }
        finally
        {
            foreach (var file in Directory.GetFiles(Path.GetDirectoryName(dbPath)!, Path.GetFileNameWithoutExtension(dbPath) + "*"))
            {
                try { File.Delete(file); } catch (IOException) { }
            }
        }
    }

    [Fact]
    public void TaskRecord_RoundtripBsonDocument_PreservesAllFields()
    {
        var record = new TaskRecord(
            Id: Guid.NewGuid(),
            SessionId: Guid.NewGuid(),
            Sequence: 5,
            Title: "Implement feature",
            UserPrompt: "Add caching layer",
            Status: TaskRunStatus.Completed,
            ProfileName: "Senior Architect",
            ProviderId: "anthropic",
            ModelName: "claude-3-7-sonnet",
            ReasoningLevel: "extended",
            PromptType: "GenerateCode",
            ActiveFilePath: "src/Services/CacheService.cs",
            StartedAtUtc: new DateTime(2026, 10, 20, 10, 15, 30, DateTimeKind.Utc),
            CompletedAtUtc: new DateTime(2026, 10, 20, 10, 16, 0, DateTimeKind.Utc),
            DurationMs: 30000,
            ErrorMessage: null,
            Usage: new TaskTokenUsage(1500, 800, 2300, 400),
            MutationSummary: new TaskMutationSummary(10, 8, 1, 1),
            GraphJson: "{\"nodes\":[]}",
            GraphSchemaVersion: 2,
            ContextId: Guid.NewGuid(),
            LogId: Guid.NewGuid(),
            ChallengeLevel: "Moderate",
            Attachments: new[]
            {
                new TaskAttachmentRecord("spec.pdf", "application/pdf", AttachmentKind.BinaryDocument, 2048, "abc123", 512),
                new TaskAttachmentRecord("notes.md", "text/markdown", AttachmentKind.TextFile, 256, "def456", 64)
            },
            AttachmentPhases: AttachmentPhases.Discovery | AttachmentPhases.CodeGen);

        var doc = TaskRecordBsonMapper.ToBsonDocument(record);
        Assert.NotNull(doc);
        Assert.Equal(record.Id, doc["_id"].AsGuid);
        Assert.Equal("Implement feature", doc["Title"].AsString);
        Assert.Equal("Completed", doc["Status"].AsString);

        var deserialized = TaskRecordBsonMapper.FromBsonDocument(doc);

        Assert.Equal(record.Attachments, deserialized.Attachments);
        Assert.Equal(record with { Attachments = null }, deserialized with { Attachments = null });
    }

    [Theory]
    [InlineData("{\"Plan\":{\"ChallengeLevel\":\"Challenging\"}}", "Challenging")]
    [InlineData("malformed json {[", null)]
    public void TaskRecord_PostDeserialize_ExtractsLegacyChallengeLevelFromGraphJson_OrLeavesItNullWhenMalformed(string graphJson, string? expected)
    {
        var doc = new BsonDocument
        {
            ["_id"] = Guid.NewGuid(),
            ["SessionId"] = Guid.NewGuid(),
            ["Sequence"] = 1,
            ["Title"] = "Legacy task",
            ["UserPrompt"] = "prompt",
            ["Status"] = "Completed",
            ["StartedAtUtc"] = DateTime.UtcNow,
            ["ChallengeLevel"] = BsonValue.Null,
            ["GraphJson"] = graphJson
        };

        var record = TaskRecordBsonMapper.FromBsonDocument(doc);

        Assert.Equal(expected, record.ChallengeLevel);
    }

    [Fact]
    public void SessionRecord_RoundtripBsonDocument_PreservesAllFields()
    {
        var latestTaskId = Guid.NewGuid();
        var session = new SessionRecord(
            Id: Guid.NewGuid(),
            Title: "Sprint 42 Refactoring",
            WorkspaceKey: "ws-key-123",
            WorkspaceRootPath: "C:\\Dev\\WonderBuild",
            CreatedAtUtc: new DateTime(2026, 10, 19, 8, 0, 0, DateTimeKind.Utc),
            UpdatedAtUtc: new DateTime(2026, 10, 20, 18, 30, 0, DateTimeKind.Utc),
            TaskCount: 12,
            LatestTaskId: latestTaskId,
            NextSequence: 13,
            Tokens: new SessionTokenTotals(1000, 500, 200),
            Context: SessionContextState.Empty,
            SchemaVersion: 1);

        var doc = SessionRecordBsonMapper.ToBsonDocument(session);
        Assert.NotNull(doc);
        Assert.Equal(session.Id, doc["_id"].AsGuid);
        Assert.Equal("Sprint 42 Refactoring", doc["Title"].AsString);
        Assert.Equal(12, doc["TaskCount"].AsInt32);

        var restored = SessionRecordBsonMapper.FromBsonDocument(doc);

        Assert.Equal(session, restored);
    }

    [Fact]
    public void TaskContextSnapshot_RoundtripBsonDocument_PreservesAllFields()
    {
        var snapshot = new TaskContextSnapshot(
            Id: Guid.NewGuid(),
            TaskId: Guid.NewGuid(),
            L0Ref: "ref-l0",
            L1Ref: "ref-l1",
            R0Ref: "ref-r0",
            R1Ref: "ref-r1",
            SessionPrefixHash: "hash-abc",
            CacheVerdict: "Hit",
            ActualCachedTokens: 256,
            ExpectedCacheableTokens: 512);

        var doc = TaskContextSnapshotBsonMapper.ToBsonDocument(snapshot);
        Assert.NotNull(doc);
        Assert.Equal(snapshot.Id, doc["_id"].AsGuid);
        Assert.Equal(snapshot.TaskId, doc["TaskId"].AsGuid);
        Assert.Equal("ref-l0", doc["L0Ref"].AsString);
        Assert.Equal(256, doc["ActualCachedTokens"].AsInt32);
        Assert.Equal(512, doc["ExpectedCacheableTokens"].AsInt32);

        var restored = TaskContextSnapshotBsonMapper.FromBsonDocument(doc);

        Assert.Equal(snapshot, restored);
    }

    [Fact]
    public void PlanRecord_BookmarkedChange_RoundTripsAndOlderPlansLoadWithout()
    {
        var bookmark = new PlanChangeBookmark(Guid.NewGuid(), "alt-1", "m2");
        var plan = new PlanRecord(Guid.NewGuid(), Guid.NewGuid(), "goal", DateTime.UtcNow, DateTime.UtcNow, null, null, false,
            Array.Empty<PlannedTask>(), BookmarkedChange: bookmark);

        var doc = PlanRecordBsonMapper.ToBsonDocument(plan);
        Assert.Equal(bookmark, PlanRecordBsonMapper.FromBsonDocument(doc).BookmarkedChange);

        doc.Remove("BookmarkedChange"); // the shape an older version saved
        Assert.Null(PlanRecordBsonMapper.FromBsonDocument(doc).BookmarkedChange);
    }

    [Fact]
    public void PlanRecord_SavedBeforeLaterFieldsExisted_LoadsWithTheirDefaults()
    {
        var task = new PlannedTask(Guid.NewGuid(), 0, "Add Water", null, null, null, false, null, null, PlanTaskStatus.Applied, Guid.NewGuid(),
            IsPinned: true, HoldsForErrors: true, NewFiles: new[] { "Water.cs" });
        var plan = new PlanRecord(Guid.NewGuid(), Guid.NewGuid(), "goal", DateTime.UtcNow, DateTime.UtcNow, null, null, false, new[] { task },
            Challenges: new[] { new PlanRootChallenge("Risk", "desc", "High", PassToTasks: true) },
            State: PlanState.Approved, GraphLayoutOrientation: "TopDown");

        // The shape an older version saved: fields added since are missing, not null.
        var doc = PlanRecordBsonMapper.ToBsonDocument(plan);
        doc.Remove("GraphLayoutOrientation");
        doc["Challenges"].AsArray[0].AsDocument.Remove("PassToTasks");
        var taskDoc = doc["Tasks"].AsArray[0].AsDocument;
        foreach (var key in new[] { "IsPinned", "HoldsForErrors", "NewFiles" }) taskDoc.Remove(key);

        var restored = PlanRecordBsonMapper.FromBsonDocument(doc);

        Assert.False(restored.Challenges![0].PassToTasks);
        Assert.Null(restored.GraphLayoutOrientation);
        Assert.Equal(task with { IsPinned = false, HoldsForErrors = false, NewFiles = null }, restored.Tasks[0] with { DependsOn = null, ExpectedFiles = null, ActualFiles = null, Warnings = null });
    }

    [Fact]
    public void PlannedTask_Check_RoundTripsAndOlderTasksLoadWithout()
    {
        var task = new PlannedTask(Guid.NewGuid(), 0, "Add Water", null, null, null, false, null, null, PlanTaskStatus.Pending, null,
            Check: "Run the app: water flows.");
        var plan = new PlanRecord(Guid.NewGuid(), Guid.NewGuid(), "goal", DateTime.UtcNow, DateTime.UtcNow, null, null, false, new[] { task });

        var doc = PlanRecordBsonMapper.ToBsonDocument(plan);
        Assert.Equal("Run the app: water flows.", PlanRecordBsonMapper.FromBsonDocument(doc).Tasks[0].Check);

        doc["Tasks"].AsArray[0].AsDocument.Remove("Check"); // the shape a version before 1.0.3 saved
        Assert.Null(PlanRecordBsonMapper.FromBsonDocument(doc).Tasks[0].Check);
    }
}
