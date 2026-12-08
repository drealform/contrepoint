using WonderBuild.Core.History;
using WonderBuild.Core.Llm;
using WonderBuild.Core.Models;

namespace WonderBuild.Core.Tests.History;

/// <summary>
/// <see cref="SessionHistoryService.ActiveSessionSwitched"/> is raised only when another session becomes active, never for
/// an update of the active session's own record: the plan view follows it to bring a plan to the front, and a task start
/// must not put the session's plan back in front of that task.
/// </summary>
public sealed class SessionSwitchEventTests
{
    private readonly EphemeralInMemorySessionRepository _repo = new();

    [Fact]
    public async Task Startup_Create_Switch_AndDeletingTheActiveSession_AreSwitches()
    {
        var service = new SessionHistoryService(_repo);
        var switched = Record(service);

        await service.InitializeAsync(null, null);
        var first = service.ActiveSession!;
        Assert.Equal(new[] { first.Id }, switched);

        var second = await service.CreateNewSessionAsync("Second", null, null);
        await service.SwitchSessionAsync(first.Id);
        await service.DeleteSessionAsync(first.Id);

        Assert.Equal(new[] { first.Id, second.Id, first.Id, second.Id }, switched);
    }

    [Fact]
    public async Task A_workspace_switch_is_a_switch_but_staying_in_the_same_workspace_is_not()
    {
        var service = new SessionHistoryService(_repo);
        await service.InitializeAsync("key-a", "C:/A");
        var switched = Record(service);

        Assert.False(await service.SwitchToWorkspaceAsync("key-a", "C:/A"));
        Assert.Empty(switched);

        Assert.True(await service.SwitchToWorkspaceAsync("key-b", "C:/B"));
        Assert.Equal(new[] { service.ActiveSession!.Id }, switched);
    }

    [Fact]
    public async Task Updates_of_the_active_session_change_it_but_are_not_switches()
    {
        var service = new SessionHistoryService(_repo);
        await service.InitializeAsync(null, null);
        var session = service.ActiveSession!;
        var switched = Record(service);
        int changed = 0;
        service.ActiveSessionChanged += _ => changed++;

        var task = await service.BeginTaskAsync(NewTask("first"));
        await service.BeginTaskAsync(NewTask("second"));
        await service.RenameSessionAsync(session.Id, "Renamed");
        await service.SetJournalCompactionAsync(session.Id, null);
        await service.DeleteTaskAsync(task.Id);
        await service.DeleteAllTasksAsync(session.Id);

        Assert.Equal(6, changed);
        Assert.Empty(switched);
    }

    private static List<Guid> Record(SessionHistoryService service)
    {
        var switched = new List<Guid>();
        service.ActiveSessionSwitched += s => switched.Add(s!.Id);
        return switched;
    }

    private static TaskStartInfo NewTask(string prompt) =>
        new(Guid.NewGuid(), prompt, null, null, null, null, null, PromptType.Task, DateTime.UtcNow);
}
