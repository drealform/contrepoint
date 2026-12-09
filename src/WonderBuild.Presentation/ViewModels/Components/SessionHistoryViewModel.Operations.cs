using System.Collections.ObjectModel;
using System.Windows.Input;
using Microsoft.Extensions.Logging;
using WonderBuild.Core.Attributes;
using WonderBuild.Core.Configuration;
using WonderBuild.Core.History;
using WonderBuild.Presentation.Services;

namespace WonderBuild.Presentation.ViewModels.Components;

/// <summary>Switching sessions and tasks, the session manager operations, and the task deletion callback.</summary>
public sealed partial class SessionHistoryViewModel
{
    /// <summary>The session manager's rename; a failure reaches the manager, which shows it.</summary>
    internal async Task<SessionRecord> RenameFromManagerAsync(Guid sessionId, string title)
    {
        var updated = await _historyBridge.RenameSessionAsync(sessionId, title);
        _logSink?.AppendLog($"[Session] Renamed session to '{updated.Title}'");
        await RefreshSessionListAsync();
        return updated;
    }

    /// <summary>
    /// The session manager's delete. Each session's plans go first, as for Delete all tasks (decision 48); a session
    /// whose plan has a task with live work is skipped and named in the result.
    /// </summary>
    internal async Task<SessionBatchDeleteResult> DeleteInactiveSessionsAsync(IReadOnlyList<Guid> sessionIds)
    {
        var deletedCount = 0;
        var skipped = new List<string>();
        string? problem = null;
        try
        {
            await Task.Run(async () =>
            {
                if (!_historyBridge.Gate.CanDeleteSession)
                {
                    throw new InvalidOperationException($"Cannot delete sessions: {_historyBridge.Gate.LockReason}");
                }

                if (_historyBridge.Service.ActiveSession is { } active && sessionIds.Contains(active.Id))
                {
                    throw new InvalidOperationException("The active session cannot be deleted with other sessions.");
                }

                foreach (var sessionId in sessionIds)
                {
                    if (!_historyBridge.Gate.CanDeleteSession)
                    {
                        throw new InvalidOperationException($"Cannot delete sessions: {_historyBridge.Gate.LockReason}");
                    }

                    if (_historyBridge.Service.ActiveSession?.Id == sessionId)
                    {
                        throw new InvalidOperationException("The active session cannot be deleted with other sessions.");
                    }

                    if (await _planTabs.DeleteSessionPlansAsync(sessionId) is { } reason)
                    {
                        skipped.Add(reason);
                        continue;
                    }

                    await _historyBridge.DeleteInactiveSessionsAsync(new[] { sessionId });
                    deletedCount++;
                }
            });
            _logSink?.AppendLog($"[Session] Deleted {deletedCount} session(s) from the session manager");
        }
        catch (Exception ex)
        {
            _logger?.LogWarning(ex, "[SessionHistoryViewModel] Deleting sessions failed.");
            _logSink?.AppendLog($"[Session Error] Failed to delete sessions: {ex.Message}");
            problem = $"Stopped: {ex.Message}";
        }

        // A failed batch may have deleted some sessions: what is still stored is the truth.
        var remaining = (await _historyBridge.ListSessionsAsync(null)).Select(s => s.Id).ToHashSet();
        var deleted = sessionIds.Where(id => !remaining.Contains(id)).ToList();
        if (skipped.Count > 0)
        {
            problem = $"{(problem == null ? string.Empty : problem + " ")}Skipped {skipped.Count}: {skipped[0]}";
        }

        await RefreshSessionListAsync();
        return new SessionBatchDeleteResult(deleted, problem);
    }

    /// <summary>Marks where each plan's run of tabs starts and ends, so the strip draws a plan and its tasks as one group.</summary>
    internal static void GroupPlans(IList<TaskTabViewModel> tabs)
    {
        for (int i = 0; i < tabs.Count; i++)
        {
            tabs[i].ContinuesPlanGroup = i > 0 && tabs[i].PlanId != null && tabs[i].PlanId == tabs[i - 1].PlanId;
            tabs[i].EndsPlanGroup = tabs[i].PlanId != null && (i == tabs.Count - 1 || tabs[i].PlanId != tabs[i + 1].PlanId);
        }
    }

    private async Task SwitchSessionCommandAsync(Guid sessionId)
    {
        if (!_historyBridge.Gate.CanSwitchSession)
        {
            return;
        }

        try
        {
            await Task.Run(async () =>
            {
                await _historyBridge.SwitchSessionAsync(sessionId);
            });
            await RefreshTaskTabsAsync();
            _logSink?.AppendLog($"[Session] Switched active session to '{_historyBridge.Service.ActiveSession?.Title}'");
        }
        catch (Exception ex)
        {
            _logger?.LogWarning(ex, "[SessionHistoryViewModel] Failed to switch session.");
            _logSink?.AppendLog($"[Session Error] Failed to switch session: {ex.Message}");
        }
    }

    internal Task<bool> OpenTaskFromHistoryAsync(Guid taskId, CancellationToken ct)
    {
        var sessionId = _historyBridge.Service.ActiveSession?.Id;
        return TaskTabs.Any(tab => tab.Id == taskId && tab.SessionId == sessionId)
            ? SwitchTaskCommandAsync(taskId, ct)
            : Task.FromResult(false);
    }

    private async Task<bool> SwitchTaskCommandAsync(Guid taskId, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        if (_historyBridge.CurrentViewingTaskId == taskId && SelectedTaskTab?.Id == taskId) return true;
        if (!CanOpenTaskFromHistory)
        {
            // Said, not swallowed: a click on the timeline that does nothing must say what holds it.
            string notice = $"Cannot switch task: {_historyBridge.Gate.LockReason ?? "the session is busy"}";
            _logSink?.AppendLog($"[Session] {notice}");
            StatusReported?.Invoke(notice);
            return false;
        }

        try
        {
            await Task.Run(() => _historyBridge.LoadTaskAsync(taskId, ct), ct);
            bool opened = await _dispatcher.InvokeAsync(() => SelectOpenedTask(taskId, ct));
            if (!opened) return false;
            _logSink?.AppendLog($"[Session] Loaded task snapshot for '{_selectedTaskTab?.Title}'");
            return true;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            _logger?.LogWarning(ex, "[SessionHistoryViewModel] Failed to load historical task.");
            _logSink?.AppendLog($"[Session Error] Failed to load historical task: {ex.Message}");
            return false;
        }
    }

    private bool SelectOpenedTask(Guid taskId, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (_historyBridge.CurrentViewingTaskId != taskId) return false;

        foreach (var tab in TaskTabs)
        {
            tab.IsSelected = tab.Id == taskId;
        }
        _selectedTaskTab = TaskTabs.FirstOrDefault(tab => tab.Id == taskId);
        OnPropertyChanged(nameof(SelectedTaskTab));
        OnPropertyChanged(nameof(IsViewingHistoricalTask));
        return _selectedTaskTab != null;
    }

    private void OnTaskDeleted(Guid deletedTaskId)
    {
        _dispatcher.Invoke(() =>
        {
            var tab = TaskTabs.FirstOrDefault(t => t.Id == deletedTaskId);
            if (tab != null) TaskTabs.Remove(tab);

            if (_selectedTaskTab?.Id == deletedTaskId)
            {
                var viewingId = _historyBridge.CurrentViewingTaskId;
                _selectedTaskTab = TaskTabs.FirstOrDefault(t => t.Id == viewingId);
                OnPropertyChanged(nameof(SelectedTaskTab));
            }
            OnPropertyChanged(nameof(IsViewingHistoricalTask));
            RaiseCommandStates();
        });

        if (_historyBridge.Service.ActiveSession is { } session) SafeFireAndForget(RefreshCommitMarkersAsync(session.Id));
    }
}
