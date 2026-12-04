using WonderBuild.Core.History;
using WonderBuild.Persistence.LiteDb;

namespace WonderBuild.Core.Tests.History;

public sealed class WorkspaceCommitRepositoryTests : IDisposable
{
    private readonly string _dbPath = Path.Combine(Path.GetTempPath(), $"WB_CommitTest_{Guid.NewGuid():N}.db");
    private readonly List<ISessionRepository> _opened = new();

    public void Dispose()
    {
        foreach (var repo in _opened) repo.Dispose();
        try
        {
            if (File.Exists(_dbPath)) File.Delete(_dbPath);
        }
        catch (IOException)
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

    private static WorkspaceCommitRecord NewCommit(Guid sessionId, DateTime createdAtUtc, Guid? afterTaskId) =>
        new(Guid.NewGuid(), sessionId, "0123456789abcdef0123456789abcdef01234567", "fedcba9876543210fedcba9876543210fedcba98",
            "main", "Add the commit marker", createdAtUtc, afterTaskId, new[] { Guid.NewGuid(), Guid.NewGuid() },
            new[] { new CommittedFile("M", "src/A.cs"), new CommittedFile("?", "docs/new file.md") });

    [Theory]
    [MemberData(nameof(Stores))]
    public async Task SaveCommits_StoresARevertAndTheCommitItRevertsTogether(string store)
    {
        var repo = Open(store);
        var sessionId = Guid.NewGuid();
        var commit = NewCommit(sessionId, new DateTime(2026, 11, 19, 10, 0, 0, DateTimeKind.Utc), null);
        await repo.SaveCommitAsync(commit);
        var revert = NewCommit(sessionId, new DateTime(2026, 11, 19, 12, 0, 0, DateTimeKind.Utc), null) with { RevertsCommitId = commit.Id };

        await repo.SaveCommitsAsync(new[] { revert, commit with { RevertedByCommitId = revert.Id } });

        var listed = await repo.ListCommitsAsync(sessionId);
        Assert.Equal(new[] { commit.Id, revert.Id }, listed.Select(c => c.Id));
        Assert.Equal(revert.Id, listed[0].RevertedByCommitId);
        Assert.Equal(commit.Id, listed[1].RevertsCommitId);
    }

    [Theory]
    [MemberData(nameof(Stores))]
    public async Task SaveAndList_RoundTripsEveryField_OldestFirst(string store)
    {
        var repo = Open(store);
        var sessionId = Guid.NewGuid();
        var later = NewCommit(sessionId, new DateTime(2026, 11, 19, 12, 0, 0, DateTimeKind.Utc), Guid.NewGuid());
        var earlier = NewCommit(sessionId, new DateTime(2026, 11, 19, 10, 0, 0, DateTimeKind.Utc), null)
            with { RevertedByCommitId = later.Id };
        await repo.SaveCommitAsync(later with { RevertsCommitId = earlier.Id });
        await repo.SaveCommitAsync(earlier);
        await repo.SaveCommitAsync(NewCommit(Guid.NewGuid(), DateTime.UtcNow, null));

        var listed = await repo.ListCommitsAsync(sessionId);

        Assert.Equal(new[] { earlier.Id, later.Id }, listed.Select(c => c.Id));
        var first = listed[0];
        Assert.Equal(earlier.Sha, first.Sha);
        Assert.Equal(earlier.ParentSha, first.ParentSha);
        Assert.Equal("main", first.Branch);
        Assert.Equal(earlier.Message, first.Message);
        Assert.Null(first.AfterTaskId);
        Assert.Equal(earlier.CoveredTaskIds, first.CoveredTaskIds);
        Assert.Equal(earlier.Files, first.Files);
        Assert.Equal(later.Id, first.RevertedByCommitId);
        Assert.True(first.IsReverted);
        Assert.Equal(earlier.Id, listed[1].RevertsCommitId);
        Assert.Equal(later.AfterTaskId, listed[1].AfterTaskId);
    }

    [Theory]
    [MemberData(nameof(Stores))]
    public async Task DeleteSession_DeletesItsCommits(string store)
    {
        var repo = Open(store);
        var sessionId = Guid.NewGuid();
        await repo.SaveSessionAsync(new SessionRecord() with { Id = sessionId, Title = "S" });
        await repo.SaveCommitAsync(NewCommit(sessionId, DateTime.UtcNow, null));

        await repo.DeleteSessionAsync(sessionId);

        Assert.Empty(await repo.ListCommitsAsync(sessionId));
    }
}
