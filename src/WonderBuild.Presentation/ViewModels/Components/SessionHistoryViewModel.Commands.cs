using System.Collections.ObjectModel;
using System.Windows.Input;
using Microsoft.Extensions.Logging;
using WonderBuild.Core.Attributes;
using WonderBuild.Core.Configuration;
using WonderBuild.Core.History;
using WonderBuild.Presentation.Services;

namespace WonderBuild.Presentation.ViewModels.Components;

/// <summary>The [GenCommand] methods (the command generator handles one declaration per class): session, task and commit commands.</summary>
public sealed partial class SessionHistoryViewModel
{
    [GenCommand(Name = "DeleteTaskCommand")]
    private async Task DeleteTaskAsync(TaskTabViewModel? tab)
    {
        if (tab == null) return;

        if (tab.IsRunning || !_historyBridge.Gate.CanSwitchTask)
        {
            _logSink?.AppendLog($"[Session] Cannot delete task while active or locked ({_historyBridge.Gate.LockReason ?? "Running"}).");
            return;
        }

        var planId = tab.PlanId;
        if (planId is { } plan && await _planTabs.DeleteBlockedReasonAsync(plan, tab.IsPlanHead ? null : tab.Id) is { } blocked)
        {
            _logSink?.AppendLog($"[Session] {blocked}");
            return;
        }

        string question = tab.IsPlanHead
            ? $"Delete the plan's tab #{tab.Sequence:D2} (\"{tab.Title}\")?\nThe plan is deleted with it; its task runs stay in history as ordinary tasks.\nThis action cannot be undone."
            : $"Delete Task #{tab.Sequence:D2} (\"{tab.Title}\")?\nThis action cannot be undone.";
        bool confirmed = _confirmationService != null
            ? await _confirmationService.ConfirmAsync("Confirm Delete Task", question)
            : ConfirmDeleteTaskFunc?.Invoke(tab) ?? true;

        if (!confirmed)
        {
            return;
        }

        try
        {
            var taskId = tab.Id;
            var seq = tab.Sequence;
            var title = tab.Title;
            bool isPlanHead = tab.IsPlanHead;
            // The plan is settled first, re-checked under its gate (a task may have started during the confirmation).
            string? refused = await Task.Run(async () =>
            {
                if (!_historyBridge.Gate.CanSwitchTask)
                {
                    return $"Cannot delete task while locked ({_historyBridge.Gate.LockReason ?? "Running"}).";
                }

                if (planId is { } deletedFrom)
                {
                    var reason = isPlanHead
                        ? await _planTabs.DeletePlanWithTabAsync(deletedFrom)
                        : await _planTabs.DetachTaskTabAsync(deletedFrom, taskId);
                    if (reason != null) return reason;
                }

                await _historyBridge.DeleteTaskAsync(taskId);
                return null;
            });
            if (refused != null)
            {
                _logSink?.AppendLog($"[Session] {refused}");
                return;
            }

            if (isPlanHead) await RefreshTaskTabsAsync(); // the plan's task tabs lost their PlanId: no band, no link
            _logSink?.AppendLog($"[Session] Deleted task #{seq:D2} (\"{title}\")");
        }
        catch (Exception ex)
        {
            _logger?.LogWarning(ex, "[SessionHistoryViewModel] Failed to delete task {TaskId}.", tab.Id);
            _logSink?.AppendLog($"[Session Error] Failed to delete task: {ex.Message}");
        }
    }

    [GenCommand(nameof(CanDeleteAllTasks), Name = "DeleteAllTasksCommand")]
    private async Task DeleteAllTasksAsync()
    {
        var session = _historyBridge.Service.ActiveSession;
        if (session == null || TaskTabs.Count == 0) return;

        if (!_historyBridge.Gate.CanSwitchTask || TaskTabs.Any(t => t.IsRunning))
        {
            _logSink?.AppendLog($"[Session] Cannot delete tasks while active or locked ({_historyBridge.Gate.LockReason ?? "Running"}).");
            return;
        }

        bool confirmed = _confirmationService != null
            ? await _confirmationService.ConfirmAsync(
                "Confirm Delete All Tasks",
                $"Delete all {TaskTabs.Count} task(s) in session \"{session.Title}\"?\nThis action cannot be undone.")
            : ConfirmDeleteAllTasksFunc?.Invoke() ?? true;

        if (!confirmed) return;

        try
        {
            var sessionId = session.Id;
            var count = TaskTabs.Count;
            // H2: the session's plans go first (decision 48), so no open view or active plan writes one back.
            string? refused = await Task.Run(async () =>
            {
                if (!_historyBridge.Gate.CanSwitchTask)
                {
                    return _historyBridge.Gate.LockReason ?? "Running";
                }

                if (await _planTabs.DeleteSessionPlansAsync(sessionId) is { } reason) return reason;
                await _historyBridge.DeleteAllTasksAsync(sessionId);
                return null;
            });
            if (refused != null)
            {
                _logSink?.AppendLog($"[Session] Cannot delete all tasks: {refused}");
                return;
            }

            _dispatcher.Invoke(() =>
            {
                TaskTabs.Clear();
                _selectedTaskTab = null;
                OnPropertyChanged(nameof(SelectedTaskTab));
                RaiseCommandStates();
            });
            await RefreshCommitMarkersAsync(sessionId);
            _logSink?.AppendLog($"[Session] Deleted all {count} task(s) in session '{session.Title}'");
        }
        catch (Exception ex)
        {
            _logger?.LogWarning(ex, "[SessionHistoryViewModel] Failed to delete all tasks in session {SessionId}.", session.Id);
            _logSink?.AppendLog($"[Session Error] Failed to delete all tasks: {ex.Message}");
        }
    }    

    [GenCommand(nameof(CanCreateSession))]
    private async Task CreateNewSessionAsync()
    {
        IsRenamingSession = false;
        string? wsKey = _peripheralSync.WorkspaceKey;
        string? wsRoot = _peripheralSync.WorkspaceRootPath;
        var session = await _historyBridge.CreateSessionAsync(null, wsKey, wsRoot);
        _logSink?.AppendLog($"[Session] Created new session '{session.Title}'");

        await RefreshSessionListAsync();
        await RefreshTaskTabsAsync();
    }

    [GenCommand(nameof(CanDeleteCurrentSession))]
    private async Task DeleteCurrentSessionAsync()
    {
        if (SelectedSession == null) return;

        var sessionToDelete = SelectedSession;
        bool isNonEmpty = sessionToDelete.TaskCount > 0 || TaskTabs.Count > 0;
        if (isNonEmpty)
        {
            bool confirmed = _confirmationService != null
                ? await _confirmationService.ConfirmAsync(
                    "Confirm Delete Session",
                    $"Delete session \"{sessionToDelete.Title}\" and its {sessionToDelete.TaskCount} task(s)? This action cannot be undone.")
                : ConfirmDeleteSessionFunc?.Invoke(sessionToDelete) ?? true;

            if (!confirmed)
            {
                return;
            }
        }

        IsRenamingSession = false;
        var title = sessionToDelete.Title;
        var sessionId = sessionToDelete.Id;
        // The session's plans go first, as for Delete all tasks and the session manager (decision 48): no active plan or
        // open view writes one back, and a plan with live work refuses the delete.
        string? refused = await Task.Run(async () =>
        {
            if (!_historyBridge.Gate.CanDeleteSession)
            {
                return _historyBridge.Gate.LockReason ?? "the session is busy";
            }

            if (await _planTabs.DeleteSessionPlansAsync(sessionId) is { } reason) return reason;
            await _historyBridge.DeleteSessionAsync(sessionId);
            return null;
        });
        if (refused != null)
        {
            _logSink?.AppendLog($"[Session] Cannot delete session '{title}': {refused}");
            return;
        }

        _logSink?.AppendLog($"[Session] Deleted session '{title}'");

        await RefreshSessionListAsync();
        await RefreshTaskTabsAsync();
    }

    /// <summary>Opens the session manager over every stored session, whatever the workspace filter.</summary>
    [GenCommand(nameof(CanManageSessions))]
    private async Task ManageSessionsAsync()
    {
        var confirmation = _confirmationService
            ?? throw new InvalidOperationException("The session manager needs a confirmation service.");

        IsRenamingSession = false;
        var sessions = await _historyBridge.ListSessionsAsync(null);
        var previews = new Dictionary<Guid, IReadOnlyList<TaskHeaderRecord>>(sessions.Count);
        foreach (var session in sessions.Where(s => s.TaskCount > 0))
        {
            var headers = await _historyBridge.ListTaskHeadersAsync(session.Id);
            previews[session.Id] = headers.OrderBy(h => h.Sequence).Take(SessionManagerItemViewModel.PreviewTaskCount).ToList();
        }

        var dialog = new SessionManagerViewModel(
            sessions,
            _historyBridge.Service.ActiveSession?.Id,
            (title, message) => confirmation.ConfirmAsync(title, message),
            DeleteInactiveSessionsAsync,
            RenameFromManagerAsync,
            previews);

        await _sessionManagerDialog.ShowAsync(dialog);
    }

    [GenCommand(nameof(CanStartRenameSession))]
    private void StartRenameSession()
    {
        var session = SelectedSession ?? _historyBridge.Service.ActiveSession;
        if (session == null) return;

        EditingSessionTitle = session.Title;
        IsRenamingSession = true;
    }

    [GenCommand(nameof(CanCommitRenameSession))]
    private async Task CommitRenameSessionAsync()
    {
        var session = SelectedSession ?? _historyBridge.Service.ActiveSession;
        if (session == null)
        {
            IsRenamingSession = false;
            return;
        }

        string trimmed = EditingSessionTitle?.Trim() ?? string.Empty;
        if (string.IsNullOrWhiteSpace(trimmed) || string.Equals(trimmed, session.Title, StringComparison.Ordinal))
        {
            IsRenamingSession = false;
            return;
        }

        try
        {
            var updated = await _historyBridge.RenameSessionAsync(session.Id, trimmed);
            IsRenamingSession = false;
            await RefreshSessionListAsync();
            _logSink?.AppendLog($"[Session] Renamed session to '{updated.Title}'");
        }
        catch (Exception ex)
        {
            _logger?.LogWarning(ex, "[SessionHistoryViewModel] Failed to rename session.");
            _logSink?.AppendLog($"[Session Error] Failed to rename session: {ex.Message}");
        }
    }

    [GenCommand]
    private void CancelRenameSession()
    {
        IsRenamingSession = false;
        EditingSessionTitle = SelectedSession?.Title ?? string.Empty;
    }

    [GenCommand(Name = "SelectTaskTabCommand")]
    private async Task OnTaskTabClickedAsync(TaskTabViewModel? tab)
    {
        if (tab == null) return;
        if (SelectedTaskTab?.Id == tab.Id && _historyBridge.CurrentViewingTaskId == tab.Id)
        {
            return;
        }
        await SwitchTaskCommandAsync(tab.Id);
    }

    /// <summary>A plan task's link back to its plan: opens the plan's own tab, which shows the plan.</summary>
    [GenCommand(Name = "OpenPlanOfTabCommand")]
    private async Task OpenPlanOfTabAsync(TaskTabViewModel? tab)
    {
        if (tab?.PlanId is not { } planId) return;
        var head = TaskTabs.FirstOrDefault(t => t.IsPlanHead && t.PlanId == planId);
        if (head != null) await OnTaskTabClickedAsync(head);
    }

    [GenCommand(nameof(CanSelectPreviousTask), Name = "SelectPreviousTaskCommand")]
    public void SelectPreviousTask()
    {
        if (CanSelectPreviousTask) SelectedTaskTab = TaskTabs[TaskTabs.IndexOf(SelectedTaskTab!) - 1];
    }

    [GenCommand(nameof(CanSelectNextTask), Name = "SelectNextTaskCommand")]
    public void SelectNextTask()
    {
        if (CanSelectNextTask) SelectedTaskTab = TaskTabs[TaskTabs.IndexOf(SelectedTaskTab!) + 1];
    }

    [GenCommand(nameof(CanReturnToLatestTask))]
    private async Task ReturnToLatestTaskAsync()
    {
        if (!_historyBridge.Gate.CanSwitchTask)
        {
            return;
        }

        try
        {
            await Task.Run(async () =>
            {
                await _historyBridge.ReturnToLatestTaskAsync();
            });
            _dispatcher.Invoke(() =>
            {
                var latestId = _historyBridge.CurrentViewingTaskId;
                foreach (var t in TaskTabs)
                {
                    t.IsSelected = t.Id == latestId;
                }
                _selectedTaskTab = TaskTabs.FirstOrDefault(t => t.Id == latestId);
                OnPropertyChanged(nameof(SelectedTaskTab));
                OnPropertyChanged(nameof(IsViewingHistoricalTask));
            });
            _logSink?.AppendLog("[Session] Returned to latest active task.");
        }
        catch (Exception ex)
        {
            _logger?.LogWarning(ex, "[SessionHistoryViewModel] Failed to return to latest task.");
            _logSink?.AppendLog($"[Session Error] Failed to return to latest task: {ex.Message}");
        }
    }

    [GenCommand(Name = "RefreshSessionsCommand")]
    private Task RefreshSessionsAsync() => RefreshSessionListAsync();

    [GenCommand(Name = "ToggleTimelineCollapseCommand")]
    private async Task ToggleTimelineCollapseAsync()
    {
        IsTimelineCollapsed = !IsTimelineCollapsed;
        bool collapsed = IsTimelineCollapsed;
        await UserSettingsManager.Instance.UpdateAsync(settings => settings.IsTimelineCollapsed = collapsed);
    }

    [GenCommand(nameof(CanCommitAllChanges), Name = "CommitAllChangesCommand")]
    private async Task CommitAllChangesAsync()
    {
        var commit = await _commits.CommitAllAsync();
        if (commit != null) _logSink?.AppendLog($"[Commit] Committed {commit.ShortSha} on {commit.Branch} ({commit.Files.Count} files).");
        RaiseCommandStates();
    }

    [GenCommand(nameof(CanCommitAllChanges), Name = "PushChangesCommand")]
    private async Task PushChangesAsync()
    {
        var result = await _commits.PushAsync();
        if (result != null)
        {
            _logSink?.AppendLog(result.AlreadyUpToDate
                ? $"[GitPush] '{result.Branch}' is already up to date with '{result.Upstream}'."
                : $"[GitPush] Pushed '{result.Branch}' to '{result.Upstream}'.");
        }
        RaiseCommandStates();
    }

    // Accepts null because WPF evaluates MenuItem.Command.CanExecute(null) before ContextMenu DataContext propagates;
    // WPF also binds IsEnabled="{Binding CanRevert}" on the MenuItem, and RevertCommitAsync guards marker == null.
    private bool CanRevertCommit(CommitMarkerViewModel? marker) =>
        CanCommitAllChanges && (marker == null || marker.CanRevert);

    [GenCommand(nameof(CanRevertCommit), Name = "RevertCommitCommand")]
    private async Task RevertCommitAsync(CommitMarkerViewModel? marker)
    {
        if (marker == null || !marker.CanRevert) return;
        var revert = await _commits.RevertAsync(marker.Record);
        if (revert != null) _logSink?.AppendLog($"[Commit] Reverted {marker.ShortSha} with {revert.ShortSha}.");
        RaiseCommandStates();
    }

    [GenCommand(Name = "ShowCommitChangesCommand")]
    private async Task ShowCommitChangesAsync(CommitMarkerViewModel? marker)
    {
        if (marker != null) await _commits.ShowChangesAsync(marker.Record);
    }

    [GenCommand(Name = "CopyCommitShaCommand")]
    private async Task CopyCommitShaAsync(CommitMarkerViewModel? marker)
    {
        if (marker != null) await _clipboard.SetTextAsync(marker.Record.Sha);
    }
}
