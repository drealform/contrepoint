using WonderBuild.Core.History;

namespace WonderBuild.Core.Tests.History;

/// <summary>Sessions belong to one workspace: startup and a workspace change pick that workspace's session.</summary>
public sealed class WorkspaceSessionTests
{
    private const string WorkspaceA = "key-a";
    private const string WorkspaceB = "key-b";
    private static readonly DateTime Noon = new(2026, 11, 20, 12, 0, 0, DateTimeKind.Utc);

    private readonly EphemeralInMemorySessionRepository _repo = new();

    [Fact]
    public async Task Startup_InAWorkspaceWithoutSessions_StartsANewOne_NotTheSavedSessionOfAnotherWorkspace()
    {
        var other = await Saved(WorkspaceA, Noon, current: true);

        var service = new SessionHistoryService(_repo);
        await service.InitializeAsync(WorkspaceB, "C:/B");

        var active = service.ActiveSession!;
        Assert.NotEqual(other.Id, active.Id);
        Assert.Equal(WorkspaceB, active.WorkspaceKey);
        Assert.Equal("C:/B", active.WorkspaceRootPath);
        Assert.Equal(active.Id, await _repo.GetCurrentSessionIdAsync());
    }

    [Fact]
    public async Task Startup_AfterAnotherWorkspace_ResumesThisWorkspacesLastActiveSession()
    {
        await Saved(WorkspaceA, Noon.AddDays(-2));
        var latest = await Saved(WorkspaceA, Noon.AddDays(-1));
        await Saved(WorkspaceB, Noon, current: true);

        var service = new SessionHistoryService(_repo);
        await service.InitializeAsync(WorkspaceA, "C:/A");

        Assert.Equal(latest.Id, service.ActiveSession!.Id);
        Assert.Equal(latest.Id, await _repo.GetCurrentSessionIdAsync());
    }

    [Fact]
    public async Task Startup_InTheSavedSessionsWorkspace_RestoresIt_EvenWhenAnotherIsNewer()
    {
        var saved = await Saved(WorkspaceA, Noon.AddDays(-1), current: true);
        await Saved(WorkspaceA, Noon);

        var service = new SessionHistoryService(_repo);
        await service.InitializeAsync(WorkspaceA, "C:/A");

        Assert.Equal(saved.Id, service.ActiveSession!.Id);
    }

    [Fact]
    public async Task Startup_WithoutAWorkspaceFilter_RestoresTheSavedSession_WhateverItsWorkspace()
    {
        var saved = await Saved(WorkspaceA, Noon, current: true);

        var service = new SessionHistoryService(_repo);
        await service.InitializeAsync(null, null);

        Assert.Equal(saved.Id, service.ActiveSession!.Id);
    }

    [Fact]
    public async Task SwitchToWorkspace_CreatesOrResumesThatWorkspacesSession_AndIgnoresItsOwnWorkspace()
    {
        var sessionA = await Saved(WorkspaceA, Noon, current: true);
        var service = new SessionHistoryService(_repo);
        await service.InitializeAsync(WorkspaceA, "C:/A");

        Assert.False(await service.SwitchToWorkspaceAsync(WorkspaceA, "C:/A"));
        Assert.Equal(sessionA.Id, service.ActiveSession!.Id);

        Assert.True(await service.SwitchToWorkspaceAsync(WorkspaceB, "C:/B"));
        var sessionB = service.ActiveSession!;
        Assert.Equal(WorkspaceB, sessionB.WorkspaceKey);
        Assert.Null(service.ActiveTask);
        Assert.Equal(sessionB.Id, await _repo.GetCurrentSessionIdAsync());

        Assert.True(await service.SwitchToWorkspaceAsync(WorkspaceA, "C:/A"));
        Assert.Equal(sessionA.Id, service.ActiveSession!.Id);
        Assert.Equal(2, (await service.ListSessionsAsync(null)).Count);
    }

    [Fact]
    public async Task DeleteInactiveSessions_DeletesGivenAndRefusesActiveBatch()
    {
        var service = new SessionHistoryService(_repo);
        await service.InitializeAsync(null, null);
        var first = service.ActiveSession!;
        var second = await service.CreateNewSessionAsync("Second", null, null);
        var current = await service.CreateNewSessionAsync("Current", null, null);

        await Assert.ThrowsAsync<InvalidOperationException>(() => service.DeleteInactiveSessionsAsync([first.Id, current.Id]));
        Assert.Equal(3, (await service.ListSessionsAsync(null)).Count);

        await service.DeleteInactiveSessionsAsync([first.Id, second.Id]);
        var remaining = await service.ListSessionsAsync(null);
        Assert.Equal(current.Id, Assert.Single(remaining).Id);
        Assert.Equal(current.Id, service.ActiveSession!.Id);
    }

    [Fact]
    public async Task Rename_ChangesTheTitle_AndKeepsTheLastActiveTime()
    {
        var service = new SessionHistoryService(_repo);
        await service.InitializeAsync();
        var lastActive = new DateTime(2026, 9, 9, 12, 0, 0, DateTimeKind.Utc);
        var old = new SessionRecord(Guid.NewGuid(), "Old name", null, null, lastActive.AddDays(-1), lastActive, 0, null, 1,
            SessionTokenTotals.Empty, SessionContextState.Empty);
        await _repo.SaveSessionAsync(old);

        var renamed = await service.RenameSessionAsync(old.Id, "  Labelled  ");

        var stored = (await _repo.GetSessionAsync(old.Id))!;
        Assert.Equal("Labelled", stored.Title);
        Assert.Equal(lastActive, stored.UpdatedAtUtc);
        Assert.Equal(lastActive, renamed.UpdatedAtUtc);
    }

    private async Task<SessionRecord> Saved(string workspaceKey, DateTime lastActiveUtc, bool current = false)
    {
        var session = new SessionRecord(Guid.NewGuid(), $"Session {workspaceKey} {lastActiveUtc:dd}", workspaceKey, $"C:/{workspaceKey}",
            lastActiveUtc, lastActiveUtc, 0, null, 1, SessionTokenTotals.Empty, SessionContextState.Empty);
        await _repo.SaveSessionAsync(session);
        if (current) await _repo.SetCurrentSessionIdAsync(session.Id);
        return session;
    }
}
