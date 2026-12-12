using System.Text.Json;
using LiteDB;
using WonderBuild.Architecture;
using WonderBuild.Core.History;
using WonderBuild.Persistence.LiteDb;

namespace WonderBuild.Architecture.Tests;

public sealed class WorkspaceArchitectureRepositoryTests : IDisposable
{
    private readonly string _dbPath = Path.Combine(Path.GetTempPath(), $"WB_ArchTest_{Guid.NewGuid():N}.db");
    private readonly List<ISessionRepository> _opened = new();

    public void Dispose()
    {
        foreach (var repo in _opened)
        {
            repo.Dispose();
        }

        try
        {
            if (File.Exists(_dbPath)) File.Delete(_dbPath);
        }
        catch
        {
        }
    }

    public static TheoryData<string> Stores => new() { "litedb", "memory" };

    private ISessionRepository Open(string store)
    {
        ISessionRepository repo = store == "litedb"
            ? LiteDbSessionRepository.OpenOrCreate(_dbPath)
            : new EphemeralInMemorySessionRepository("test");
        Assert.False(store == "litedb" && repo.IsEphemeralFallback, repo.FallbackReason);
        _opened.Add(repo);
        return repo;
    }

    /// <summary>The architecture repository as registered: LiteDB's shares the session database; memory is its own store.</summary>
    private IWorkspaceArchitectureRepository OpenArchitecture(string store) =>
        Open(store) is LiteDbSessionRepository liteDb
            ? liteDb.ArchitectureRepository
            : new InMemoryWorkspaceArchitectureRepository();

    [Fact]
    public void OpeningSessionRepository_DoesNotTouchWorkspaceArchitectureCollection_WhenUnused()
    {
        var repo = Open("litedb");
        repo.Dispose();
        _opened.Remove(repo);

        using var raw = new LiteDatabase(_dbPath);
        Assert.DoesNotContain(LiteDbWorkspaceArchitectureRepository.CollectionName, raw.GetCollectionNames());
    }

    [Theory]
    [MemberData(nameof(Stores))]
    public async Task ArchitectureRecord_RoundTripsEveryField_AndSupportsDelete(string store)
    {
        var repo = OpenArchitecture(store);
        var anchor = new ArchAnchor(
            RelativeFilePath: "src/WonderBuild.Core/License/PolarLicenseService.cs",
            SymbolPath: "PolarLicenseService.ValidateAsync",
            SymbolKind: "method",
            SignatureHash: "ABCD1234",
            LastKnownStartLine: 18,
            LastKnownEndLine: 44,
            SyncedCommitSha: "0123456789abcdef0123456789abcdef01234567");

        var step = new ArchStepNode(
            Id: "step:validate",
            SubsystemId: "sub:src/wonderbuild.core",
            Title: "Validate Polar Token",
            BehaviorSummary: "Validates Polar token; fails open offline into trial banner",
            Kind: ArchStepKind.Decision,
            Anchors: new[] { anchor },
            InvariantNote: "Never block startup on network timeout",
            IsUserPinned: true,
            SavedX: 140.5,
            SavedY: 220.0);

        var level1 = new ArchLevel1Graph(
            SubsystemId: "sub:src/wonderbuild.core",
            Steps: new[] { step },
            Edges: new[]
            {
                new ArchStepEdge("e1", "step:validate", "step:fallback", "HTTP 401 / offline", IsErrorBranch: true)
            },
            Portals: new[]
            {
                new ArchExternalPortal("p1", "sub:src/wonderbuild.persistence.litedb", "step:save", "Persistence.LiteDb ▸ SaveLicenseRecord")
            },
            MappedFiles: new[] { "src/WonderBuild.Core/License/PolarLicenseService.cs" },
            SyncedCommitSha: "0123456789abcdef0123456789abcdef01234567",
            SyncedAtUtc: new DateTime(2026, 11, 26, 12, 0, 0, DateTimeKind.Utc),
            AllowedDivergenceKeys: new[] { "step:validate->step:cache" });

        var record = new WorkspaceArchitectureRecord(
            WorkspaceKey: "WS_KEY_1",
            WorkspaceRoot: "C:/Dev/MyApp",
            Subsystems: new[]
            {
                new ArchSubsystemNode(
                    Id: "sub:src/wonderbuild.core",
                    Title: "Core Domain",
                    Summary: "Domain & runtime subsystem",
                    FolderPatterns: new[] { "src/WonderBuild.Core/**" },
                    RootPath: "src/WonderBuild.Core",
                    Tier: ArchSubsystemTier.Primary,
                    FileCount: 42,
                    ContractSymbolRatio: 0.35,
                    InvariantNote: "Keep domain platform-agnostic",
                    IsUserPinned: true,
                    SavedX: 100.0,
                    SavedY: 180.0,
                    Level1Graph: level1),
                new ArchSubsystemNode(
                    Id: "sub:src/wonderbuild.billing",
                    Title: "Billing Subsystem",
                    Summary: "Billing integration",
                    FolderPatterns: new[] { "src/WonderBuild.Billing/**" },
                    RootPath: "src/WonderBuild.Billing",
                    Tier: ArchSubsystemTier.Primary,
                    SavedX: 520.0,
                    SavedY: 180.0)
            },
            SubsystemEdges: new[]
            {
                new ArchSubsystemEdge("edge:1", "sub:src/wonderbuild.core", "sub:src/wonderbuild.billing", 0, Array.Empty<string>())
            },
            SelectedNodeIds: new[] { "sub:src/wonderbuild.core" },
            NodeScopeMode: ArchNodeScopeMode.StrictNode,
            LastSyncedCommitSha: "0123456789abcdef0123456789abcdef01234567",
            UpdatedAtUtc: new DateTime(2026, 11, 26, 12, 5, 0, DateTimeKind.Utc))
        {
            SubsystemGroups = new[]
            {
                new ArchSubsystemGroup("grp:core", "Core", null, new[] { "sub:src/wonderbuild.core", "sub:src/wonderbuild.billing" },
                    OutsidePositions: new[] { new ArchOutsideCardPosition("portal:in:sub:src/wonderbuild.ui", 640.5, 120.0) })
            }
        };

        await repo.SaveArchitectureAsync(record);
        var loaded = await repo.GetArchitectureAsync("WS_KEY_1");

        Assert.NotNull(loaded);
        Assert.Equal("WS_KEY_1", loaded!.WorkspaceKey);
        Assert.Equal(ArchNodeScopeMode.StrictNode, loaded.NodeScopeMode);
        Assert.Equal(new[] { "sub:src/wonderbuild.core" }, loaded.SelectedNodeIds);
        Assert.Equal(2, loaded.Subsystems.Count);

        var loadedCore = loaded.Subsystems.Single(s => s.Id == "sub:src/wonderbuild.core");
        Assert.True(loadedCore.IsUserPinned);
        Assert.Equal(100.0, loadedCore.SavedX);
        Assert.Equal(180.0, loadedCore.SavedY);
        Assert.NotNull(loadedCore.Level1Graph);
        Assert.Equal("Validate Polar Token", loadedCore.Level1Graph!.Steps[0].Title);
        Assert.True(loadedCore.Level1Graph.Edges[0].IsErrorBranch);
        Assert.Equal("Persistence.LiteDb ▸ SaveLicenseRecord", loadedCore.Level1Graph.Portals![0].Label);
        Assert.Equal(new ArchOutsideCardPosition("portal:in:sub:src/wonderbuild.ui", 640.5, 120.0),
            Assert.Single(loaded.SubsystemGroups!.Single().OutsidePositions!));

        await repo.DeleteArchitectureAsync("WS_KEY_1");
        Assert.Null(await repo.GetArchitectureAsync("WS_KEY_1"));
    }

#pragma warning disable CS0618
    [Fact]
    public async Task LegacyStoredMap_WithIntentStepsAndRemovedFields_StillLoadsAndStrips()
    {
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
#pragma warning restore CS0618
}
