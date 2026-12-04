using WonderBuild.Core.History;

namespace WonderBuild.Core.Tests.History;

public sealed class SessionRenameTests
{
    [Fact]
    public async Task Rename_ChangesTheTitle_AndKeepsTheLastActiveTime()
    {
        var repo = new EphemeralInMemorySessionRepository();
        var service = new SessionHistoryService(repo);
        await service.InitializeAsync();

        // An inactive old session, as the session manager renames it (startup touches only the active one).
        var lastActive = new DateTime(2026, 9, 9, 12, 0, 0, DateTimeKind.Utc);
        var old = new SessionRecord(Guid.NewGuid(), "Old name", null, null, lastActive.AddDays(-1), lastActive, 0, null, 1,
            SessionTokenTotals.Empty, SessionContextState.Empty);
        await repo.SaveSessionAsync(old);

        var renamed = await service.RenameSessionAsync(old.Id, "  Labelled  ");

        var stored = (await repo.GetSessionAsync(old.Id))!;
        Assert.Equal("Labelled", stored.Title);
        Assert.Equal(lastActive, stored.UpdatedAtUtc);
        Assert.Equal(lastActive, renamed.UpdatedAtUtc);
    }
}
