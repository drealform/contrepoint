using WonderBuild.Core.History;

namespace WonderBuild.Core.Tests.History;

public sealed class DeleteInactiveSessionsTests
{
    private readonly EphemeralInMemorySessionRepository _repo = new();
    private readonly SessionHistoryService _service;

    public DeleteInactiveSessionsTests()
    {
        _service = new SessionHistoryService(_repo);
    }

    [Fact]
    public async Task DeletesTheGivenSessions_AndLeavesTheActiveOneActive()
    {
        await _service.InitializeAsync(null, null);
        var first = _service.ActiveSession!;
        var second = await _service.CreateNewSessionAsync("Second", null, null);
        var current = await _service.CreateNewSessionAsync("Current", null, null);

        await _service.DeleteInactiveSessionsAsync([first.Id, second.Id]);

        var remaining = await _service.ListSessionsAsync(null);
        Assert.Equal(current.Id, Assert.Single(remaining).Id);
        Assert.Equal(current.Id, _service.ActiveSession!.Id);
    }

    [Fact]
    public async Task ABatchHoldingTheActiveSession_IsRefusedAndDeletesNothing()
    {
        await _service.InitializeAsync(null, null);
        var other = _service.ActiveSession!;
        var current = await _service.CreateNewSessionAsync("Current", null, null);

        await Assert.ThrowsAsync<InvalidOperationException>(() => _service.DeleteInactiveSessionsAsync([other.Id, current.Id]));

        Assert.Equal(2, (await _service.ListSessionsAsync(null)).Count);
    }
}
