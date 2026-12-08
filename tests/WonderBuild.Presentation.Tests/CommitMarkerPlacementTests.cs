using System.Collections.Generic;
using System.Linq;
using Microsoft.Extensions.DependencyInjection;
using WonderBuild.Core.History;
using WonderBuild.Presentation.Abstractions;
using WonderBuild.Presentation.Common;
using WonderBuild.Presentation.ViewModels.Components;

namespace WonderBuild.Presentation.Tests;

public sealed class CommitMarkerPlacementTests
{
    private static TaskTabViewModel Tab(int sequence, DateTime started) =>
        new(new TaskHeaderRecord(Guid.NewGuid(), Guid.Empty, sequence, $"T{sequence}", null, started, started,
            TaskRunStatus.Completed, TaskMutationSummary.Empty));

    private static WorkspaceCommitRecord Commit(DateTime at, Guid? afterTaskId, params Guid[] covered) =>
        new WorkspaceCommitRecord() with
        {
            Id = Guid.NewGuid(), Sha = Guid.NewGuid().ToString("N")[..12], Message = "m", CreatedAtUtc = at,
            AfterTaskId = afterTaskId, CoveredTaskIds = covered
        };

    [Fact]
    public void Markers_FollowTheirTask_LeadWhenMadeBeforeAnyTask_AndAStandingRevertMarksCoveredTabs()
    {
        var vm = PresentationHost.Create().GetRequiredService<SessionHistoryViewModel>();
        var t0 = new DateTime(2026, 11, 19, 10, 0, 0, DateTimeKind.Utc);
        var first = Tab(1, t0.AddMinutes(1));
        var second = Tab(2, t0.AddMinutes(3));
        vm.TaskTabs.Add(first);
        vm.TaskTabs.Add(second);

        var early = Commit(t0, null);
        var onFirst = Commit(t0.AddMinutes(2), first.Id, first.Id);
        var revert = Commit(t0.AddMinutes(4), second.Id) with { RevertsCommitId = onFirst.Id };
        var gone = Commit(t0.AddMinutes(5), Guid.NewGuid());
        onFirst = onFirst with { RevertedByCommitId = revert.Id };

        vm.ApplyCommitMarkers(new[] { early, onFirst, revert, gone });

        Assert.Equal(new[] { early.Id }, vm.LeadingCommits.Select(m => m.Id));
        Assert.Equal(new[] { onFirst.Id }, first.CommitsAfter.Select(m => m.Id));
        Assert.Equal(new[] { revert.Id, gone.Id }, second.CommitsAfter.Select(m => m.Id));
        Assert.Equal(revert.ShortSha, first.RevertedByCommit);
        Assert.Equal("REVERTED", first.StateBadgeText);
        Assert.Null(second.RevertedByCommit);
        Assert.False(first.CommitsAfter[0].CanRevert);
        Assert.Equal("↺", second.CommitsAfter[0].Glyph);

        // Reverting the revert puts the changes back: the tab is no longer marked.
        var undo = Commit(t0.AddMinutes(6), second.Id) with { RevertsCommitId = revert.Id };
        vm.ApplyCommitMarkers(new[] { early, onFirst, revert with { RevertedByCommitId = undo.Id }, gone, undo });

        Assert.Null(first.RevertedByCommit);
        Assert.Single(first.CommitsAfter);
    }

    [Fact]
    public async Task RevertCommitCommand_RequiresCanRevert_UnlockedGate_AndWorkspaceRoot()
    {
        var sp = PresentationHost.Create();
        var history = sp.GetRequiredService<SessionHistoryService>();
        var gate = sp.GetRequiredService<ISessionInteractionGate>();
        var vm = sp.GetRequiredService<SessionHistoryViewModel>();

        var t0 = new DateTime(2026, 11, 19, 10, 0, 0, DateTimeKind.Utc);
        var active = new CommitMarkerViewModel(Commit(t0, null), null);
        var reverted = new CommitMarkerViewModel(Commit(t0, null) with { RevertedByCommitId = Guid.NewGuid() }, "deadbee");

        // No active session yet -> workspace root missing
        Assert.False(vm.RevertCommitCommand.CanExecute(active));

        // Session without workspace root
        await history.CreateNewSessionAsync("no-ws", "k", null);
        Assert.False(vm.RevertCommitCommand.CanExecute(active));

        // Session with workspace root
        await history.CreateNewSessionAsync("with-ws", "k", @"C:\repo");
        Assert.True(vm.RevertCommitCommand.CanExecute(active));
        Assert.False(vm.RevertCommitCommand.CanExecute(reverted));
        // Null parameter stays allowed while unlocked with a workspace (WPF MenuItem evaluates Command before DataContext propagates).
        Assert.True(vm.RevertCommitCommand.CanExecute(null));

        // Gate locked
        gate.SetExecutingSwitch(true);
        Assert.False(vm.RevertCommitCommand.CanExecute(active));
        Assert.False(vm.RevertCommitCommand.CanExecute(null));
        gate.SetExecutingSwitch(false);
        Assert.True(vm.RevertCommitCommand.CanExecute(active));
    }

    [Fact]
    public async Task PushChangesCommand_RequiresUnlockedGate_AndWorkspaceRoot()
    {
        var sp = PresentationHost.Create();
        var history = sp.GetRequiredService<SessionHistoryService>();
        var gate = sp.GetRequiredService<ISessionInteractionGate>();
        var vm = sp.GetRequiredService<SessionHistoryViewModel>();

        Assert.False(vm.PushChangesCommand.CanExecute(null));

        await history.CreateNewSessionAsync("no-ws", "k", null);
        Assert.False(vm.PushChangesCommand.CanExecute(null));

        await history.CreateNewSessionAsync("with-ws", "k", @"C:\repo");
        Assert.True(vm.PushChangesCommand.CanExecute(null));

        gate.SetExecutingSwitch(true);
        Assert.False(vm.PushChangesCommand.CanExecute(null));
        gate.SetExecutingSwitch(false);
        Assert.True(vm.PushChangesCommand.CanExecute(null));
    }

    [Fact]
    public async Task SwitchingBetweenEmptySessions_AndClearingActiveSession_UpdatesLeadingCommits()
    {
        var sp = PresentationHost.Create();
        var repo = sp.GetRequiredService<ISessionRepository>();
        var history = sp.GetRequiredService<SessionHistoryService>();
        var vm = sp.GetRequiredService<SessionHistoryViewModel>();

        var first = await history.CreateNewSessionAsync("first", "k", @"C:\repo");
        var second = await history.CreateNewSessionAsync("second", "k", @"C:\repo");
        var firstCommit = Commit(new DateTime(2026, 11, 19, 10, 0, 0, DateTimeKind.Utc), null) with { SessionId = first.Id };
        await repo.SaveCommitAsync(firstCommit);

        // Switch from empty `second` to empty `first` -> loads `first`'s leading commit
        await history.SwitchSessionAsync(first.Id);
        await Eventually.WaitAsync(() => vm.LeadingCommits.Count == 1);
        Assert.Equal(new[] { firstCommit.Id }, vm.LeadingCommits.Select(m => m.Id));

        // Switch back to empty `second` -> clears `LeadingCommits`
        await history.SwitchSessionAsync(second.Id);
        await Eventually.WaitAsync(() => vm.LeadingCommits.Count == 0);
        Assert.Empty(vm.LeadingCommits);

        // Switch back to `first` again, then delete all sessions (ActiveSession == null) -> clears `LeadingCommits`
        await history.SwitchSessionAsync(first.Id);
        await Eventually.WaitAsync(() => vm.LeadingCommits.Count == 1);
        Assert.Single(vm.LeadingCommits);

        await history.DeleteSessionAsync(first.Id);
        await history.DeleteSessionAsync(second.Id);
        await Eventually.WaitAsync(() => vm.LeadingCommits.Count == 0);
        Assert.Empty(vm.LeadingCommits);
    }

    [Fact]
    public async Task DeleteAllTasks_MovesExistingCommitsToLeadingCommits()
    {
        var sp = PresentationHost.Create();
        var repo = sp.GetRequiredService<ISessionRepository>();
        var history = sp.GetRequiredService<SessionHistoryService>();
        var vm = sp.GetRequiredService<SessionHistoryViewModel>();

        var session = await history.CreateNewSessionAsync("s", "k", @"C:\repo");
        var t0 = new DateTime(2026, 11, 19, 10, 0, 0, DateTimeKind.Utc);
        var task = new TaskRecord() with
        {
            Id = Guid.NewGuid(), SessionId = session.Id, Sequence = 1, Title = "T1", UserPrompt = "T1",
            StartedAtUtc = t0, CompletedAtUtc = t0, Status = TaskRunStatus.Completed
        };
        await repo.SaveTaskAsync(task);
        var commit = Commit(t0.AddMinutes(1), task.Id) with { SessionId = session.Id };
        await repo.SaveCommitAsync(commit);

        await vm.RefreshTaskTabsAsync();
        Assert.Single(vm.TaskTabs);
        Assert.Equal(new[] { commit.Id }, vm.TaskTabs[0].CommitsAfter.Select(m => m.Id));
        Assert.Empty(vm.LeadingCommits);

        await ((AsyncRelayCommand)vm.DeleteAllTasksCommand).ExecuteAsync();

        Assert.Empty(vm.TaskTabs);
        Assert.Equal(new[] { commit.Id }, vm.LeadingCommits.Select(m => m.Id));
    }

    [Fact]
    public void BridgesPlanGroupOverCommits_ReflectsPlanMembershipEndsFlagAndTrailingCommits()
    {
        var t0 = new DateTime(2026, 11, 19, 10, 0, 0, DateTimeKind.Utc);
        var header = new TaskHeaderRecord(Guid.NewGuid(), Guid.Empty, 1, "T1", null, t0, t0,
            TaskRunStatus.Completed, TaskMutationSummary.Empty, PlanId: Guid.NewGuid());
        var tab = new TaskTabViewModel(header);
        var changed = new List<string?>();
        tab.PropertyChanged += (_, e) => changed.Add(e.PropertyName);

        Assert.False(tab.BridgesPlanGroupOverCommits);

        var marker = new CommitMarkerViewModel(Commit(t0.AddMinutes(1), tab.Id), null);
        tab.CommitsAfter.Add(marker);
        Assert.True(tab.BridgesPlanGroupOverCommits);
        Assert.Contains(nameof(TaskTabViewModel.BridgesPlanGroupOverCommits), changed);

        changed.Clear();
        tab.EndsPlanGroup = true;
        Assert.False(tab.BridgesPlanGroupOverCommits);
        Assert.Contains(nameof(TaskTabViewModel.BridgesPlanGroupOverCommits), changed);

        tab.EndsPlanGroup = false;
        Assert.True(tab.BridgesPlanGroupOverCommits);

        tab.CommitsAfter.Clear();
        Assert.False(tab.BridgesPlanGroupOverCommits);
    }
}
