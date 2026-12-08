using LiteDB;
using WonderBuild.Persistence.LiteDb;

namespace WonderBuild.Core.Tests.History;

/// <summary>Deleted history leaves free pages in the file; the database gives them back at most once a week when it opens.</summary>
public sealed class LiteDbCompactionTests : IDisposable
{
    private readonly string _dbPath = Path.Combine(Path.GetTempPath(), $"WB_CompactionTest_{Guid.NewGuid():N}.db");

    public void Dispose()
    {
        foreach (var file in Directory.GetFiles(Path.GetTempPath(), Path.GetFileNameWithoutExtension(_dbPath) + "*"))
        {
            try { File.Delete(file); } catch (IOException) { }
        }
    }

    /// <summary>Writes about 20 MB, deletes it again, and dates the last compaction <paramref name="daysAgo"/> back.</summary>
    private long FillAndDeleteHistory(int daysAgo)
    {
        using (LiteDbSessionRepository.OpenOrCreate(_dbPath)) { }

        using (var db = new LiteDatabase(new ConnectionString { Filename = _dbPath, Connection = ConnectionType.Direct }))
        {
            var bulk = db.GetCollection("bulk");
            string payload = new('x', 10_000);
            bulk.InsertBulk(Enumerable.Range(0, 200).Select(i => new BsonDocument { ["_id"] = i, ["text"] = payload }));
            db.DropCollection("bulk");

            var meta = db.GetCollection("meta");
            var app = meta.FindById("app");
            app["last_compacted_utc"] = DateTime.UtcNow.AddDays(-daysAgo);
            meta.Update(app);
            db.Checkpoint();
        }
        return new FileInfo(_dbPath).Length;
    }

    [Fact]
    public void A_database_not_compacted_for_a_week_gives_its_free_space_back_on_open()
    {
        long before = FillAndDeleteHistory(daysAgo: 8);

        using (var repo = LiteDbSessionRepository.OpenOrCreate(_dbPath)) Assert.False(repo.IsEphemeralFallback);

        long after = new FileInfo(_dbPath).Length;
        Assert.True(after < before / 4, $"expected the file to shrink from {before:N0} bytes, it is {after:N0}");
    }

    [Fact]
    public void A_database_compacted_within_the_week_is_left_as_it_is()
    {
        long before = FillAndDeleteHistory(daysAgo: 1);

        using (LiteDbSessionRepository.OpenOrCreate(_dbPath)) { }

        Assert.Equal(before, new FileInfo(_dbPath).Length);
    }

    [Fact]
    public async Task WarmUp_DoesNotDisturbConcurrentOpen_AndWritesNoWorkingDirFiles()
    {
        var beforeFiles = Directory.GetFiles(Environment.CurrentDirectory).ToHashSet();

        var warmUp = Task.Run(LiteDbSessionRepository.WarmUp);
        using var repo = LiteDbSessionRepository.OpenOrCreate(_dbPath);
        await warmUp;

        Assert.False(repo.IsEphemeralFallback);
        var exclusions = await repo.GetExclusionsAsync("WARMUP_WS", "C:/Dev/WarmUp");
        Assert.Equal("WARMUP_WS", exclusions.Id);
        Assert.DoesNotContain(Directory.GetFiles(Environment.CurrentDirectory), f => !beforeFiles.Contains(f));
    }
}
