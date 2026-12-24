using System.Collections.ObjectModel;
using System.Windows.Input;
using WonderBuild.Core.Attributes;
using WonderBuild.Core.Configuration;
using WonderBuild.Core.History;
using WonderBuild.Presentation.Services;

namespace WonderBuild.Presentation.ViewModels.Components;

/// <summary>Reactions to coordinator, gate, peripheral and settings events.</summary>
public sealed partial class SessionHistoryViewModel
{
    private void OnGateStateChanged() => _dispatcher.Invoke(() =>
    {
        OnPropertyChanged(nameof(CanCommitAllChanges));
        OnPropertyChanged(nameof(CanSwitchSession));
        OnPropertyChanged(nameof(CanCreateSession));
        OnPropertyChanged(nameof(CanDeleteCurrentSession));
        OnPropertyChanged(nameof(CanDeleteAllTasks));
        OnPropertyChanged(nameof(CanReturnToLatestTask));
        OnPropertyChanged(nameof(CanOpenTaskFromHistory));
        RaiseCommandStates();

        // A workspace change that arrived during the run is followed now.
        if (_workspaceFollowPending && _filterByWorkspace && _historyBridge.Gate.CanSwitchSession) SafeFireAndForget(FollowWorkspaceAsync());
    });

    private void OnActiveSessionChanged(SessionRecord? session)
    {
        _dispatcher.Invoke(() =>
        {
            _ = RefreshSessionListAsync();
            OnPropertyChanged(nameof(CanCommitAllChanges));
            RaiseCommandStates();
            if (session == null || TaskTabs.Any(t => t.SessionId != session.Id) || LeadingCommits.Any(c => c.Record.SessionId != session.Id))
            {
                _ = RefreshTaskTabsAsync();
            }
            else
            {
                SafeFireAndForget(RefreshCommitMarkersAsync(session.Id));
            }
        });
    }

    private void OnActiveTaskChanged(TaskRecord? task)
    {
        _dispatcher.Invoke(() =>
        {
            if (task != null)
            {
                var existing = TaskTabs.FirstOrDefault(t => t.Id == task.Id);
                if (existing != null)
                {
                    existing.Status = task.Status;
                    existing.MutationSummary = task.MutationSummary;
                    existing.RunDetails = TaskTabViewModel.DescribeRun(task.ToHeaderRecord());
                    if (!string.IsNullOrWhiteSpace(task.ChallengeLevel)) existing.ChallengeLevel = task.ChallengeLevel;
                }
                else
                {
                    TaskTabs.Add(new TaskTabViewModel(task) { TimelineTheme = _settings.Current.GraphTheme });
                }

                var viewingId = _historyBridge.CurrentViewingTaskId ?? task.Id;
                foreach (var t in TaskTabs)
                {
                    t.IsSelected = t.Id == viewingId;
                }

                _selectedTaskTab = TaskTabs.FirstOrDefault(t => t.Id == viewingId);
                OnPropertyChanged(nameof(SelectedTaskTab));
            }
            else
            {
                TaskTabs.Clear();
                _selectedTaskTab = null;
                OnPropertyChanged(nameof(SelectedTaskTab));
            }
            OnPropertyChanged(nameof(IsViewingHistoricalTask));
            RaiseCommandStates();
        });

        if (task == null && _historyBridge.Service.ActiveSession is { } session)
        {
            SafeFireAndForget(RefreshCommitMarkersAsync(session.Id));
        }
    }

    private void OnCoordinatorPropertyChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(TaskSnapshotCoordinator.IsViewingHistoricalTask)
            or nameof(TaskSnapshotCoordinator.CurrentViewingTaskId))
        {
            _dispatcher.Invoke(() => OnPropertyChanged(nameof(IsViewingHistoricalTask)));
        }
    }

    private void OnPeripheralPropertyChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(IPeripheralSyncCoordinator.WorkspaceKey)
            or nameof(IPeripheralSyncCoordinator.WorkspaceName))
        {
            _dispatcher.Invoke(() =>
            {
                OnPropertyChanged(nameof(WorkspaceName));
                OnPropertyChanged(nameof(HasWorkspace));
                // Only the key change follows: a switch also renames the workspace, and a second follow would end
                // the switch gate's hold while the first is still restoring.
                if (e.PropertyName == nameof(IPeripheralSyncCoordinator.WorkspaceKey) && _filterByWorkspace)
                {
                    SafeFireAndForget(FollowWorkspaceAsync());
                }
            });
        }
        else if (e.PropertyName is nameof(IPeripheralSyncCoordinator.IsConnectionLost) or nameof(IPeripheralSyncCoordinator.HasEditorLeft))
        {
            _dispatcher.Invoke(() => OnPropertyChanged(nameof(WorkspaceName)));
        }
    }

    /// <summary>
    /// After the editor links another workspace, makes that workspace's last active session (else a new one) active,
    /// so its tasks and conversation journal never land in another workspace's session. Before initialization the
    /// startup restore makes the same choice.
    /// </summary>
    private async Task FollowWorkspaceAsync()
    {
        string? key = _peripheralSync.WorkspaceKey;
        if (_historyInitialized && !string.IsNullOrEmpty(key))
        {
            if (!_historyBridge.Gate.CanSwitchSession)
            {
                // Followed once the gate reopens (OnGateStateChanged), so the next task is never recorded in the old workspace's session.
                _workspaceFollowPending = true;
                LogSession($"[Session] Workspace changed while busy ({_historyBridge.Gate.LockReason ?? "Running"}); the session follows when the run ends.");
            }
            else
            {
                _workspaceFollowPending = false;
                // Marked here, on the UI thread, so a run started before the background switch takes the gate waits too.
                bool switched;
                using (_switchState?.Begin())
                {
                    switched = await Task.Run(() => _historyBridge.SwitchToWorkspaceAsync(key, _peripheralSync.WorkspaceRootPath));
                }

                if (switched)
                {
                    await RefreshTaskTabsAsync();
                    LogSession($"[Session] Workspace changed; active session is now '{_historyBridge.Service.ActiveSession?.Title}'");
                }
                else
                {
                    // SwitchToWorkspaceAsync is false only when the active session already belongs to the workspace.
                    LogSession($"[Session] Workspace changed; no switch, the active session '{_historyBridge.Service.ActiveSession?.Title}' already belongs to it.");
                }
            }
        }

        await RefreshSessionListAsync();
    }

    private void OnSettingsChanged(UserSettings settings)
    {
        _dispatcher.Invoke(() =>
        {
            foreach (var tab in TaskTabs) tab.TimelineTheme = settings.GraphTheme;
            if (IsTimelineCollapsed != settings.IsTimelineCollapsed) IsTimelineCollapsed = settings.IsTimelineCollapsed;
            SafeFireAndForget(RefreshTaskTabsAsync());
        });
    }

    public void RefreshDecorators()
    {
        foreach (var tab in TaskTabs) tab.RefreshDecorators();
    }    

    public const string SaveFailedTitle = "History is not being saved";

    public static string SaveFailedMessage(string reason) =>
        "You can go on working, but tasks from now on may be missing after you close Contrepoint.\n\n" +
        "Check that the disk is not full and that no other program is using the file, then restart Contrepoint.\n\n" +
        $"Reason: {reason}";

    public const string UnreadableTitle = "History could not be opened";
    public const string OpenBackupsChoice = "Open backups";

    public static string UnreadableMessage(string? reason) =>
        "The history file may be damaged. Contrepoint works, but nothing from this run is kept.\n\n" +
        "To go back to a backup: close Contrepoint, move history.db and history-log.db away, and rename the newest " +
        "history-backup file to history.db.\n\n" +
        $"Reason: {reason}";

    private void OnSaveFailed(Exception error) => ShowHistoryError(SaveFailedTitle, SaveFailedMessage(error.GetBaseException().Message));

    /// <summary>
    /// Tells the user about the history file, with a button that opens the backups when there are any. Shown from another
    /// thread: a failed save is raised under the history's lock, which must not wait for the dialog.
    /// </summary>
    private void ShowHistoryError(string title, string message)
    {
        if (_confirmationService is not { } dialogs) return;
        SafeFireAndForget(Task.Run(async () =>
        {
            bool canOpen = _shell != null && _backups?.Find().Count > 0;
            string[] choices = canOpen ? [OpenBackupsChoice, HostAttachPolicy.OkChoice] : [HostAttachPolicy.OkChoice];
            int choice = await dialogs.ChooseAsync(title, message, choices);
            if (canOpen && choice == 0) _shell!.OpenFolder(_backups!.Folder);
        }));
    }

    private void SafeFireAndForget(Task task)
    {
        task.ContinueWith(t =>
        {
            if (t.IsFaulted && t.Exception != null)
            {
                Serilog.Log.Error(t.Exception, "[SessionHistoryViewModel] Unobserved background operation failed.");
                _logSink?.AppendLog($"[Session Error] Background operation failed: {t.Exception.GetBaseException().Message}");
            }
        }, TaskContinuationOptions.OnlyOnFaulted);
    }
}
