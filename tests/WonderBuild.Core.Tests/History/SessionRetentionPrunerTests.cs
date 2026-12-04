using System;
using System.Linq;
using System.Threading.Tasks;
using WonderBuild.Core.History;
using Xunit;

namespace WonderBuild.Core.Tests.History;

public sealed class SessionRetentionPrunerTests
{
    private static readonly DateTime Now = new(2026, 11, 11, 12, 0, 0, DateTimeKind.Utc);

    private static async Task<SessionRecord> AddSessionAsync(EphemeralInMemorySessionRepository repo, int daysAgo)
    {
        var session = new SessionRecord
        {
            Id = Guid.NewGuid(),
            Title = $"{daysAgo}d",
            CreatedAtUtc = Now.AddDays(-daysAgo),
            UpdatedAtUtc = Now.AddDays(-daysAgo)
        };
        await repo.SaveSessionAsync(session);
        return session;
    }

    [Fact]
    public async Task DeletesSessionsOlderThanRetentionDays()
    {
        var repo = new EphemeralInMemorySessionRepository();
        var fresh = await AddSessionAsync(repo, 10);
        var stale = await AddSessionAsync(repo, 100);

        var deleted = await new SessionRetentionPruner(repo, repo, maxSessions: 0, retentionDays: 90).PruneAsync(null, Now);

        Assert.Equal(new[] { stale.Id }, deleted);
        Assert.NotNull(await repo.GetSessionAsync(fresh.Id));
        Assert.Null(await repo.GetSessionAsync(stale.Id));
    }

    [Fact]
    public async Task KeepsNewestUpToMaxSessions_CountingTheProtectedSession()
    {
        var repo = new EphemeralInMemorySessionRepository();
        var current = await AddSessionAsync(repo, 50);
        var newest = await AddSessionAsync(repo, 1);
        var middle = await AddSessionAsync(repo, 2);
        var oldest = await AddSessionAsync(repo, 3);

        var deleted = await new SessionRetentionPruner(repo, repo, maxSessions: 3, retentionDays: 0).PruneAsync(current.Id, Now);

        Assert.Equal(new[] { oldest.Id }, deleted);
        var remaining = (await repo.ListSessionsAsync()).Select(s => s.Id).ToHashSet();
        Assert.True(remaining.SetEquals(new[] { current.Id, newest.Id, middle.Id }));
    }

    [Fact]
    public async Task NeverDeletesTheProtectedSession_EvenWhenExpired()
    {
        var repo = new EphemeralInMemorySessionRepository();
        var current = await AddSessionAsync(repo, 400);

        var deleted = await new SessionRetentionPruner(repo, repo, maxSessions: 1, retentionDays: 90).PruneAsync(current.Id, Now);

        Assert.Empty(deleted);
        Assert.NotNull(await repo.GetSessionAsync(current.Id));
    }

    [Fact]
    public async Task RecentPlanActivityKeepsAnOldSession()
    {
        var repo = new EphemeralInMemorySessionRepository();
        var session = await AddSessionAsync(repo, 120);
        await repo.SavePlanAsync(new PlanRecord(
            Guid.NewGuid(), session.Id, "goal", Now.AddDays(-120), Now.AddDays(-5), null, null, false,
            Array.Empty<PlannedTask>()));

        var deleted = await new SessionRetentionPruner(repo, repo, maxSessions: 0, retentionDays: 90).PruneAsync(null, Now);

        Assert.Empty(deleted);
    }

    [Fact]
    public void RejectsNegativeLimits()
    {
        var repo = new EphemeralInMemorySessionRepository();
        Assert.Throws<ArgumentOutOfRangeException>(() => new SessionRetentionPruner(repo, repo, -1, 90));
        Assert.Throws<ArgumentOutOfRangeException>(() => new SessionRetentionPruner(repo, repo, 50, -1));
    }
}
