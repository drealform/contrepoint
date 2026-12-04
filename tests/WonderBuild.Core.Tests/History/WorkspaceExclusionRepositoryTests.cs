using WonderBuild.Core.Configuration;
using WonderBuild.Core.History;
using WonderBuild.Persistence.LiteDb;

namespace WonderBuild.Core.Tests.History;

public sealed class WorkspaceExclusionRepositoryTests : IDisposable
{
    private readonly string _dbPath;
    private readonly ISessionRepository _repo;

    public WorkspaceExclusionRepositoryTests()
    {
        _dbPath = Path.Combine(Path.GetTempPath(), $"WB_ExclusionTest_{Guid.NewGuid():N}.db");
        _repo = LiteDbSessionRepository.OpenOrCreate(_dbPath);
    }

    public void Dispose()
    {
        _repo.Dispose();
        try
        {
            if (File.Exists(_dbPath)) File.Delete(_dbPath);
        }
        catch { }
    }

    [Fact]
    public async Task GetExclusionsAsync_WhenWorkspaceNotPresent_InitializesWithDefaults()
    {
        string workspaceKey = "TEST_WORKSPACE_1";
        string root = "C:/Dev/TestApp";

        var record = await _repo.GetExclusionsAsync(workspaceKey, root);

        Assert.NotNull(record);
        Assert.Equal(workspaceKey, record.Id);
        Assert.Equal(root, record.WorkspaceRoot);
        Assert.Equal(WorkspaceExclusionDefaults.DefaultPatterns.Count, record.Exclusions.Count);
        Assert.Contains("**/bin/**", record.Exclusions);
        Assert.Contains("**/app.js", record.Exclusions);
    }

    [Fact]
    public async Task SaveExclusionsAsync_PersistsExclusionsAndSelectedScopeNames()
    {
        string workspaceKey = "TEST_WORKSPACE_SELECTED_SCOPES";
        string root = "C:/Dev/ScopeApp";

        var customRecord = new WorkspaceExclusionRecord
        {
            Id = workspaceKey,
            WorkspaceRoot = root,
            Exclusions = new List<string> { "custom.js", "**/temp/**" },
            Scopes = new List<WorkspaceScopeDefinition>
            {
                new() { Name = "Core", FolderPatterns = new List<string> { "src/Core/**" } },
                new() { Name = "UI", FolderPatterns = new List<string> { "src/UI/**" } }
            },
            SelectedScopeNames = new List<string> { "UI" },
            UpdatedAtUtc = DateTime.UtcNow
        };

        await _repo.SaveExclusionsAsync(customRecord);

        var retrieved = await _repo.GetExclusionsAsync(workspaceKey);
        Assert.NotNull(retrieved);
        Assert.Equal(new[] { "custom.js", "**/temp/**" }, retrieved.Exclusions);
        Assert.NotNull(retrieved.SelectedScopeNames);
        Assert.Single(retrieved.SelectedScopeNames);
        Assert.Equal("UI", retrieved.SelectedScopeNames[0]);
    }

    [Fact]
    public async Task ListWorkspaceExclusionsAsync_ReturnsAllStoredRecords()
    {
        await _repo.GetExclusionsAsync("WS_A", "C:/Dev/A");
        await _repo.GetExclusionsAsync("WS_B", "C:/Dev/B");

        var all = await _repo.ListWorkspaceExclusionsAsync();
        Assert.Equal(2, all.Count);
    }

    [Fact]
    public async Task WorkspacesOnThePreviousAstThresholdDefault_MoveToTheNewDefaultOnce()
    {
        string path = Path.Combine(Path.GetTempPath(), $"WB_AstMigration_{Guid.NewGuid():N}.db");
        try
        {
            using (var repo = LiteDbSessionRepository.OpenOrCreate(path))
            {
                await repo.SaveExclusionsAsync(new WorkspaceExclusionRecord { Id = "old", LargeAstTokenThreshold = 10_000 });
                await repo.SaveExclusionsAsync(new WorkspaceExclusionRecord { Id = "chosen", LargeAstTokenThreshold = 12_000 });
            }
            using (var db = new LiteDB.LiteDatabase(path))
            {
                var meta = db.GetCollection("meta");
                var app = meta.FindById("app");
                app.Remove("ast_threshold_default_moved");
                meta.Update(app);
            }

            using (var repo = LiteDbSessionRepository.OpenOrCreate(path))
            {
                Assert.Equal(25_000, (await repo.GetExclusionsAsync("old")).LargeAstTokenThreshold);
                Assert.Equal(12_000, (await repo.GetExclusionsAsync("chosen")).LargeAstTokenThreshold);
                await repo.SaveExclusionsAsync(new WorkspaceExclusionRecord { Id = "picked", LargeAstTokenThreshold = 10_000 });
            }

            using (var repo = LiteDbSessionRepository.OpenOrCreate(path))
            {
                Assert.Equal(10_000, (await repo.GetExclusionsAsync("picked")).LargeAstTokenThreshold);
            }
        }
        finally
        {
            try { File.Delete(path); } catch { }
        }
    }
}
