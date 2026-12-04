using WonderBuild.Core.History;
using WonderBuild.Persistence.LiteDb;

namespace WonderBuild.Core.Tests.History;

/// <summary>The startup warm-up runs on a worker while the real database opens; it must not disturb that open.</summary>
public sealed class LiteDbWarmUpTests : IDisposable
{
    private readonly string _dbPath = Path.Combine(Path.GetTempPath(), $"WB_WarmUpTest_{Guid.NewGuid():N}.db");

    public void Dispose()
    {
        try
        {
            if (File.Exists(_dbPath)) File.Delete(_dbPath);
        }
        catch { }
    }

    [Fact]
    public async Task A_repository_opened_during_the_warm_up_works()
    {
        var warmUp = Task.Run(LiteDbSessionRepository.WarmUp);
        using var repo = LiteDbSessionRepository.OpenOrCreate(_dbPath);
        await warmUp;

        Assert.False(repo.IsEphemeralFallback);
        var exclusions = await repo.GetExclusionsAsync("WARMUP_WS", "C:/Dev/WarmUp");
        Assert.Equal("WARMUP_WS", exclusions.Id);
    }

    [Fact]
    public void The_warm_up_writes_no_file_in_the_working_folder()
    {
        var before = Directory.GetFiles(Environment.CurrentDirectory).ToHashSet();

        LiteDbSessionRepository.WarmUp();

        Assert.DoesNotContain(Directory.GetFiles(Environment.CurrentDirectory), f => !before.Contains(f));
    }
}
