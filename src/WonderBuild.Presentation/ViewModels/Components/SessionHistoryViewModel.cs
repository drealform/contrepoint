using System.Collections.ObjectModel;
using System.Windows.Input;
using WonderBuild.Core.Attributes;
using WonderBuild.Core.Configuration;
using WonderBuild.Core.History;
using WonderBuild.Presentation.Services;

namespace WonderBuild.Presentation.ViewModels.Components;

[GenViewModel]
public sealed partial class SessionHistoryViewModel : ViewModelBase, IDisposable, IAsyncDisposable
{
    private readonly TaskSnapshotCoordinator _historyBridge;
    private readonly IPeripheralSyncCoordinator _peripheralSync;
    private readonly IUiDispatcher _dispatcher;
    private readonly IPlanTabDeletion _planTabs;
    private readonly WorkspaceCommitCoordinator _commits;
    private readonly IClipboardService _clipboard;
    private readonly ISessionManagerDialogService _sessionManagerDialog;
    private readonly IDiagnosticsLogSink? _logSink;

    // The latest tab refresh; an older one that finishes later does not apply its tabs.
    private int _tabsRefresh;

    // The latest commit-marker refresh, likewise.
    private int _commitsRefresh;
    private readonly object _tabsLock = new();
    private readonly IUserConfirmationService? _confirmationService;

    public ObservableCollection<SessionRecord> AvailableSessions { get; } = new();
    public ObservableCollection<TaskTabViewModel> TaskTabs { get; } = new();

    /// <summary>Workspace commits drawn before the first tab: made before any task, or after a task since deleted.</summary>
    public ObservableCollection<CommitMarkerViewModel> LeadingCommits { get; } = new();

    public Func<SessionRecord, bool>? ConfirmDeleteSessionFunc { get; set; }
    public Func<TaskTabViewModel, bool>? ConfirmDeleteTaskFunc { get; set; }    
    public Func<bool>? ConfirmDeleteAllTasksFunc { get; set; }    

    [GenProp]
    private bool _isRenamingSession;

    partial void OnIsRenamingSessionChanged(bool value) => RaiseCommandStates();

    [GenProp]
    private string _editingSessionTitle = string.Empty;

    [GenProp]
    private SessionRecord? _selectedSession;

    partial void OnSelectedSessionChanged(SessionRecord? value)
    {
        if (value != null && value.Id != _historyBridge.Service.ActiveSession?.Id)
        {
            IsRenamingSession = false;
            SafeFireAndForget(SwitchSessionCommandAsync(value.Id));
        }
    }

    [GenProp]
    private TaskTabViewModel? _selectedTaskTab;

    partial void OnSelectedTaskTabChanged(TaskTabViewModel? value)
    {
        RaiseCommandStates();
        if (value != null && value.Id != _historyBridge.CurrentViewingTaskId) SafeFireAndForget(SwitchTaskCommandAsync(value.Id));
    }

    [GenProp]
    private bool _filterByWorkspace = true;
    private bool _historyInitialized;
    private bool _workspaceFollowPending;
    private readonly SessionSwitchState? _switchState;

    [GenProp]
    private bool _isTimelineCollapsed;

    partial void OnFilterByWorkspaceChanged(bool value) => _ = RefreshSessionListAsync();

    public bool IsViewingHistoricalTask => _historyBridge.IsViewingHistoricalTask;
    /// <summary>
    /// The session bar's workspace: "Not connected" after a lost editor or one that left; "Standalone Workspace" only
    /// before any.
    /// </summary>
    public string? WorkspaceName => _peripheralSync.IsConnectionLost || _peripheralSync.HasEditorLeft
        ? NotConnectedLabel
        : _peripheralSync.WorkspaceName ?? "Standalone Workspace";

    public const string NotConnectedLabel = "Not connected";
    public bool HasWorkspace => !string.IsNullOrEmpty(_peripheralSync.WorkspaceRootPath);

    public bool CanSwitchSession => _historyBridge.Gate.CanSwitchSession;
    public bool CanCreateSession => _historyBridge.Gate.CanCreateSession;
    public bool CanDeleteCurrentSession => _historyBridge.Gate.CanDeleteSession && SelectedSession != null;
    public bool CanManageSessions => _historyBridge.Gate.CanDeleteSession;
    public bool CanDeleteAllTasks => _historyBridge.Gate.CanSwitchTask && TaskTabs.Count > 0;
    public bool CanStartRenameSession => SelectedSession != null && !IsRenamingSession;
    public bool CanCommitRenameSession => SelectedSession != null && IsRenamingSession;
    public bool CanOpenTaskFromHistory => _historyBridge.Gate.CanSwitchTask;

    /// <summary>A notice for the status bar, e.g. why a task on the timeline could not be opened.</summary>
    public event Action<string>? StatusReported;
    public bool CanReturnToLatestTask => CanOpenTaskFromHistory;
    public bool CanSelectPreviousTask => TaskTabs.Count > 1 && SelectedTaskTab != null && TaskTabs.IndexOf(SelectedTaskTab) > 0;
    public bool CanSelectNextTask => TaskTabs.Count > 1 && SelectedTaskTab != null && TaskTabs.IndexOf(SelectedTaskTab) < TaskTabs.Count - 1;

    public bool IsEphemeralFallback => _historyBridge.Service.IsEphemeralFallback;
    public string? FallbackReason => _historyBridge.Service.FallbackReason;
    public bool IsUnreadable => _historyBridge.Service.IsUnreadable;

    private readonly UserSettingsManager _settings;
    private readonly HistoryBackups? _backups;
    private readonly IExternalBrowserService? _shell;

    public SessionHistoryViewModel(
        TaskSnapshotCoordinator historyBridge,
        IPeripheralSyncCoordinator peripheralSync,
        IUiDispatcher dispatcher,
        IPlanTabDeletion planTabs,
        WorkspaceCommitCoordinator commits,
        IClipboardService clipboard,
        ISessionManagerDialogService sessionManagerDialog,
        UserSettingsManager settings,
        IDiagnosticsLogSink? logSink = null,
        IUserConfirmationService? confirmationService = null,
        SessionSwitchState? switchState = null,
        HistoryBackups? backups = null,
        IExternalBrowserService? shell = null)
    {
        _backups = backups;
        _shell = shell;
        _switchState = switchState;
        _settings = settings ?? throw new ArgumentNullException(nameof(settings));
        _historyBridge = historyBridge ?? throw new ArgumentNullException(nameof(historyBridge));
        _planTabs = planTabs ?? throw new ArgumentNullException(nameof(planTabs));
        _commits = commits ?? throw new ArgumentNullException(nameof(commits));
        _clipboard = clipboard ?? throw new ArgumentNullException(nameof(clipboard));
        _sessionManagerDialog = sessionManagerDialog ?? throw new ArgumentNullException(nameof(sessionManagerDialog));
        _peripheralSync = peripheralSync ?? throw new ArgumentNullException(nameof(peripheralSync));
        _dispatcher = dispatcher ?? throw new ArgumentNullException(nameof(dispatcher));
        _logSink = logSink;
        _confirmationService = confirmationService;

        TaskTabs.CollectionChanged += (_, _) => GroupPlans(TaskTabs);
        _historyBridge.Gate.GateStateChanged += OnGateStateChanged;
        _historyBridge.Service.ActiveSessionChanged += OnActiveSessionChanged;
        _historyBridge.Service.ActiveTaskChanged += OnActiveTaskChanged;
        _historyBridge.Service.TaskRecordUpdated += OnActiveTaskChanged;
        _historyBridge.Service.TaskDeleted += OnTaskDeleted;
        _historyBridge.Service.SaveFailed += OnSaveFailed;
        _historyBridge.PropertyChanged += OnCoordinatorPropertyChanged;
        _peripheralSync.PropertyChanged += OnPeripheralPropertyChanged;
        _commits.CommitsChanged += OnCommitsChanged;
        _commits.BusyStateChanged += OnCommitsBusyChanged;

        _isTimelineCollapsed = _settings.Current.IsTimelineCollapsed;
        _settings.SettingsChanged += OnSettingsChanged;
    }

    /// <summary>A [Session] line for the in-app console and the log file, so the file shows what the history did.</summary>
    private void LogSession(string line)
    {
        _logSink?.AppendLog(line);
        Serilog.Log.Information("{SessionLine:l}", line);
    }

    public async Task InitializeAsync(CancellationToken ct = default)
    {
        try
        {
            string? wsKey = _filterByWorkspace ? _peripheralSync.WorkspaceKey : null;
            string? wsRoot = _peripheralSync.WorkspaceRootPath;

            // Not awaited: the app goes on starting while the user reads it.
            if (IsUnreadable) ShowHistoryError(UnreadableTitle, UnreadableMessage(FallbackReason));

            await _historyBridge.Service.InitializeAsync(wsKey, wsRoot, ct);
            await _historyBridge.RestoreInitialSessionStateAsync(ct);
            await RefreshSessionListAsync(ct);
            await RefreshTaskTabsAsync(ct);
            _historyInitialized = true;

            LogSession($"[Session] Initialized active session '{_historyBridge.Service.ActiveSession?.Title ?? "None"}'");

            // The editor that started the app often links its workspace while the history loads, and the follow skips a
            // change made before _historyInitialized: follow it now when it is not the workspace loaded (fixes-1.1.0 item 17).
            if (_filterByWorkspace && !string.Equals(_peripheralSync.WorkspaceKey, wsKey, StringComparison.Ordinal))
            {
                await FollowWorkspaceAsync();
            }
        }
        catch (Exception ex)
        {
            Serilog.Log.Error(ex, "[SessionHistoryViewModel] Initialization failed.");
            _logSink?.AppendLog($"[Session Error] Initialization failed: {ex.Message}");
        }
    }

    public async Task RefreshSessionListAsync(CancellationToken ct = default)
    {
        string? key = _filterByWorkspace ? _peripheralSync.WorkspaceKey : null;
        var sessions = await _historyBridge.ListSessionsAsync(key, ct);

        _dispatcher.Invoke(() =>
        {
            AvailableSessions.Clear();
            foreach (var s in sessions)
            {
                AvailableSessions.Add(s);
            }

            var currentActive = _historyBridge.Service.ActiveSession;
            _selectedSession = currentActive != null
                ? AvailableSessions.FirstOrDefault(s => s.Id == currentActive.Id)
                : AvailableSessions.FirstOrDefault();

            OnPropertyChanged(nameof(SelectedSession));
            RaiseCommandStates();
        });
    }

    /// <summary>
    /// Reloads the tabs of the active session. Refreshes may overlap (start-up, a session switch, a settings change):
    /// only the latest one applies its tabs, and one at a time, so tabs are never listed twice or from an older read.
    /// </summary>
    public async Task RefreshTaskTabsAsync(CancellationToken ct = default)
    {
        int refresh = Interlocked.Increment(ref _tabsRefresh);
        var activeSession = _historyBridge.Service.ActiveSession;
        if (activeSession == null)
        {
            Interlocked.Increment(ref _commitsRefresh);
            _dispatcher.Invoke(() =>
            {
                lock (_tabsLock)
                {
                    if (refresh != Volatile.Read(ref _tabsRefresh)) return;
                    TaskTabs.Clear();
                    LeadingCommits.Clear();
                    _selectedTaskTab = null;
                    OnPropertyChanged(nameof(SelectedTaskTab));
                    OnPropertyChanged(nameof(CanCommitAllChanges));
                    RaiseCommandStates();
                }
            });
            return;
        }

        var headers = await _historyBridge.ListTaskHeadersAsync(activeSession.Id, ct);

        _dispatcher.Invoke(() =>
        {
            lock (_tabsLock)
            {
                if (refresh == Volatile.Read(ref _tabsRefresh)) ApplyTaskTabs(activeSession, headers);
            }
        });

        await RefreshCommitMarkersAsync(activeSession.Id, ct);
    }

    private void ApplyTaskTabs(SessionRecord activeSession, IReadOnlyList<TaskHeaderRecord> headers)
    {
        var viewingId = _historyBridge.CurrentViewingTaskId ?? activeSession.LatestTaskId;
        var theme = _settings.Current.GraphTheme;
        TaskTabs.Clear();
        foreach (var h in headers)
        {
            var tab = new TaskTabViewModel(h)
            {
                IsSelected = h.Id == viewingId,
                TimelineTheme = theme
            };
            TaskTabs.Add(tab);
        }

        _selectedTaskTab = TaskTabs.FirstOrDefault(t => t.Id == viewingId);
        OnPropertyChanged(nameof(SelectedTaskTab));
        OnPropertyChanged(nameof(CanCommitAllChanges));
        RaiseCommandStates();
    }

    public void Dispose() => DisposeAsync().AsTask().GetAwaiter().GetResult();

    public async ValueTask DisposeAsync()
    {
        _settings.SettingsChanged -= OnSettingsChanged;
        _historyBridge.Gate.GateStateChanged -= OnGateStateChanged;
        _historyBridge.Service.ActiveSessionChanged -= OnActiveSessionChanged;
        _historyBridge.Service.ActiveTaskChanged -= OnActiveTaskChanged;
        _historyBridge.Service.TaskRecordUpdated -= OnActiveTaskChanged;
        _historyBridge.Service.TaskDeleted -= OnTaskDeleted;
        _historyBridge.Service.SaveFailed -= OnSaveFailed;
        _historyBridge.PropertyChanged -= OnCoordinatorPropertyChanged;
        _peripheralSync.PropertyChanged -= OnPeripheralPropertyChanged;
        _commits.CommitsChanged -= OnCommitsChanged;
        _commits.BusyStateChanged -= OnCommitsBusyChanged;

        await _historyBridge.DisposeAsync();
    }    
}
