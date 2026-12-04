using WonderBuild.Core.History;
using WonderBuild.Presentation.Common;
using WonderBuild.Presentation.ViewModels.Components;

namespace WonderBuild.Presentation.Tests;

public sealed class SessionManagerViewModelTests
{
    private static readonly DateTime Now = new(2026, 11, 20, 12, 0, 0, DateTimeKind.Utc);

    private static SessionRecord Session(string title, int daysAgo, int tasks, string? workspaceRoot = null) => new(
        Guid.NewGuid(), title, workspaceRoot, workspaceRoot, Now.AddDays(-daysAgo - 1), Now.AddDays(-daysAgo), tasks, null, tasks + 1,
        SessionTokenTotals.Empty, SessionContextState.Empty);

    private static SessionManagerViewModel Dialog(
        IReadOnlyList<SessionRecord> sessions,
        Guid? currentId = null,
        bool confirm = true,
        Func<IReadOnlyList<Guid>, SessionBatchDeleteResult>? delete = null,
        Func<Guid, string, Task<SessionRecord>>? rename = null) =>
        new(sessions, currentId,
            (_, _) => Task.FromResult(confirm),
            ids => Task.FromResult(delete?.Invoke(ids) ?? new SessionBatchDeleteResult(ids, null)),
            rename ?? ((id, title) => Task.FromResult(sessions.Single(s => s.Id == id) with { Title = title, UpdatedAtUtc = Now })));

    [Fact]
    public void SelectAll_SkipsTheCurrentSession_AndSummarizesTasks()
    {
        var current = Session("Current", 0, 5);
        var dialog = Dialog([current, Session("Old", 30, 2), Session("Older", 60, 3)], current.Id);

        dialog.SelectAllCommand.Execute(null);

        Assert.Equal(2, dialog.SelectedCount);
        Assert.False(dialog.Items.Single(i => i.IsCurrent).IsSelected);
        Assert.Equal("2 selected · 5 tasks", dialog.SelectionSummary);

        dialog.Items.Single(i => i.IsCurrent).IsSelected = true;
        Assert.False(dialog.Items.Single(i => i.IsCurrent).IsSelected);
    }

    // An absolute workspace folder on every OS; the dialog names it by its last segment.
    private static string Workspace(string name) => Path.Combine(Path.GetTempPath(), "ws", name);

    [Fact]
    public void Sorting_ReordersTheRows()
    {
        var dialog = Dialog([Session("b", 10, 1, Workspace("zeta")), Session("a", 1, 9, Workspace("alpha")), Session("c", 50, 4)]);

        Assert.Equal(["a", "b", "c"], dialog.Items.Select(i => i.Title));
        dialog.SelectedSortIndex = 1;
        Assert.Equal(["c", "b", "a"], dialog.Items.Select(i => i.Title));
        dialog.SelectedSortIndex = 3;
        Assert.Equal(["alpha", "No workspace", "zeta"], dialog.Items.Select(i => i.WorkspaceLabel));
        dialog.SelectedSortIndex = 4;
        Assert.Equal([9, 4, 1], dialog.Items.Select(i => i.TaskCount));
    }

    [Fact]
    public async Task DeclinedConfirmation_DeletesNothing()
    {
        int calls = 0;
        var dialog = Dialog([Session("Old", 30, 2)], confirm: false, delete: ids => { calls++; return new(ids, null); });
        dialog.SelectAllCommand.Execute(null);

        await ((AsyncRelayCommand)dialog.DeleteSelectedCommand).ExecuteAsync();

        Assert.Equal(0, calls);
        Assert.Single(dialog.Items);
    }

    [Fact]
    public async Task Delete_RemovesOnlyTheDeletedRows_AndReportsTheRest()
    {
        var kept = Session("Has a running plan task", 3, 1);
        var gone = Session("Old", 30, 2);
        var dialog = Dialog([kept, gone], delete: _ => new([gone.Id], "Skipped 1: a task is running."));
        dialog.SelectAllCommand.Execute(null);

        await ((AsyncRelayCommand)dialog.DeleteSelectedCommand).ExecuteAsync();

        Assert.Equal(kept.Id, Assert.Single(dialog.Items).Id);
        Assert.Equal("Deleted 1 session. Skipped 1: a task is running.", dialog.StatusText);
        Assert.False(dialog.IsDeleting);
    }

    [Fact]
    public async Task Close_CompletesClosedOnce()
    {
        var dialog = Dialog([Session("Old", 30, 2)]);
        int requests = 0;
        dialog.RequestClose += () => requests++;

        dialog.CloseCommand.Execute(null);
        dialog.NotifyClosed();

        await dialog.Closed;
        Assert.Equal(1, requests);
    }

    [Fact]
    public void SelectOldest_ChecksTheLeastRecentlyActive_WhateverTheSort_SkippingTheCurrentSession()
    {
        var current = Session("Current", 400, 1);
        var dialog = Dialog([current, Session("a", 1, 1), Session("b", 2, 1), Session("c", 3, 1)], current.Id);
        dialog.SelectOldestCount = 2;

        dialog.SelectOldestCommand.Execute(null);
        Assert.Equal(["b", "c"], dialog.Items.Where(i => i.IsSelected).Select(i => i.Title).Order());

        dialog.SelectedSortIndex = 2;
        dialog.SelectOldestCount = 1;
        dialog.SelectOldestCommand.Execute(null);
        Assert.Equal("c", Assert.Single(dialog.Items, i => i.IsSelected).Title);

        dialog.SelectOldestCount = 0;
        Assert.Equal(1, dialog.SelectOldestCount);
    }

    [Fact]
    public void WorkspaceFilter_ShowsOneWorkspace_AndUnchecksTheRowsItHides()
    {
        var dialog = Dialog([Session("a", 1, 1, Workspace("alpha")), Session("b", 2, 1, Workspace("beta")), Session("c", 3, 1, Workspace("alpha")), Session("d", 4, 1)]);
        Assert.Equal(["All workspaces", "alpha", "beta", "No workspace"], dialog.WorkspaceOptions);

        dialog.SelectAllCommand.Execute(null);
        dialog.SelectedWorkspaceIndex = 1;

        Assert.Equal(["a", "c"], dialog.Items.Select(i => i.Title));
        Assert.Equal("2 of 4 sessions", dialog.HeaderText);
        Assert.Equal("2 selected · 2 tasks", dialog.SelectionSummary);

        dialog.SelectedWorkspaceIndex = 3;
        Assert.Equal("d", Assert.Single(dialog.Items).Title);
        dialog.SelectedWorkspaceIndex = 0;
        Assert.Equal(4, dialog.Items.Count);
        Assert.DoesNotContain(dialog.Items, i => i.IsSelected);
    }

    [Fact]
    public void ToolTip_ListsTheFirstFiveTasks_AndHowManyMore()
    {
        var session = Session("Seven tasks", 2, 7, @"C:\ws\alpha");
        var tasks = Enumerable.Range(1, 5).Select(i => new TaskHeaderRecord(
            Guid.NewGuid(), session.Id, i, $"Task {i}", null, Now, Now, TaskRunStatus.Completed, default!)).ToList();
        var dialog = new SessionManagerViewModel([session, Session("Empty", 3, 0)], null,
            (_, _) => Task.FromResult(true), ids => Task.FromResult(new SessionBatchDeleteResult(ids, null)),
            (_, _) => throw new InvalidOperationException(),
            new Dictionary<Guid, IReadOnlyList<TaskHeaderRecord>> { [session.Id] = tasks });

        string tip = dialog.Items.Single(i => i.Id == session.Id).ToolTip;
        Assert.StartsWith("Seven tasks\nC:\\ws\\alpha\n\n#1 Task 1 · Completed · ", tip);
        Assert.Contains("#5 Task 5", tip);
        Assert.EndsWith("+2 more", tip);
        Assert.EndsWith("No tasks", dialog.Items.Single(i => i.Title == "Empty").ToolTip);
    }

    [Fact]
    public async Task Rename_SavesTheTrimmedTitle_AndKeepsTheRowInPlace()
    {
        var old = Session("Old name", 30, 2);
        var dialog = Dialog([Session("Newer", 1, 1), old]);
        var item = dialog.Items[1];

        dialog.StartRenameCommand.Execute(item);
        Assert.True(item.IsRenaming);
        Assert.Equal("Old name", item.EditingTitle);
        item.EditingTitle = "  Webhook spike  ";
        await ((AsyncRelayCommand<SessionManagerItemViewModel>)dialog.CommitRenameCommand).ExecuteAsync(item);

        Assert.False(item.IsRenaming);
        Assert.Equal("Webhook spike", item.Title);
        Assert.Same(item, dialog.Items[1]);
        Assert.Equal("Renamed to \"Webhook spike\".", dialog.StatusText);
    }

    [Fact]
    public async Task Rename_EmptyOrUnchangedOrCancelled_SavesNothing_AndAFailureIsShown()
    {
        int calls = 0;
        var dialog = Dialog([Session("Name", 3, 1)], rename: (_, _) =>
        {
            calls++;
            throw new InvalidOperationException("disk full");
        });
        var item = Assert.Single(dialog.Items);
        var commit = (AsyncRelayCommand<SessionManagerItemViewModel>)dialog.CommitRenameCommand;

        dialog.StartRenameCommand.Execute(item);
        item.EditingTitle = "   ";
        await commit.ExecuteAsync(item);
        dialog.StartRenameCommand.Execute(item);
        await commit.ExecuteAsync(item);
        dialog.StartRenameCommand.Execute(item);
        item.EditingTitle = "Other";
        dialog.CancelRenameCommand.Execute(item);
        await commit.ExecuteAsync(item);
        Assert.Equal(0, calls);

        dialog.StartRenameCommand.Execute(item);
        item.EditingTitle = "Other";
        await commit.ExecuteAsync(item);
        Assert.Equal(1, calls);
        Assert.Equal("Name", item.Title);
        Assert.Equal("Rename failed: disk full", dialog.StatusText);
    }
}
