using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using WonderBuild.Core.Attributes;
using WonderBuild.Core.Configuration;
using WonderBuild.Core.History;
using WonderBuild.Core.Ipc;
using WonderBuild.Core.Logging;
using WonderBuild.Core.Models;
using WonderBuild.Core.Telemetry;
using WonderBuild.Presentation.Abstractions;
using WonderBuild.Presentation.Common.Abstractions;

namespace WonderBuild.Presentation.ViewModels.Components;

[GenViewModel]
public sealed partial class LlmDispatchTelemetryViewModel : ViewModelBase
{
    private static readonly WonderBuild.Core.Llm.ModelProviderConfig DefaultProfile = new();

    public Guid DispatchId { get; }
    public string PhaseName { get; }
    public string ProfileName { get; }
    public string Model { get; }
    public DateTime Timestamp { get; }
    public long DurationMs { get; }
    public long TtfsMs { get; }
    public int InputTokens { get; }
    public int OutputTokens { get; }
    public int CachedTokens { get; }
    public double IngestionTokensPerSec { get; }
    public double GenerationTokensPerSec { get; }
    public bool IsSuccess { get; }
    public bool WasCancelled { get; }
    public bool IsFallback { get; }
    public string? ErrorMessage { get; }

    public double CacheHitRate => InputTokens > 0 ? ((double)CachedTokens / InputTokens) * 100.0 : 0.0;
    public double DurationSeconds => Math.Max(0.001, DurationMs / 1000.0);
    public double WarningThresholdSeconds { get; }
    public double DangerThresholdSeconds { get; }
    public string LatencySeverity { get; }
    public string LatencyStatusText { get; }
    public string LatencyBadgeColorHex => LatencySeverity switch
    {
        "Danger" => "#F85149",
        "Warning" => "#D29922",
        "None" => "#8B949E",
        _ => "#3FB950"
    };
    public string LatencyBadgeBackgroundHex => LatencySeverity switch
    {
        "Danger" => "#3D1B1F",
        "Warning" => "#352514",
        "None" => "#121824",
        _ => "#1B3320"
    };

    public string OutcomeText => WasCancelled ? "Cancelled" : IsSuccess ? "Succeeded" : "Failed";
    public string DisplayText => $"{Timestamp:HH:mm:ss} · {PhaseName} · {Model} · {OutcomeText}";
    public string DispatchDetail => $"{DisplayText} · {ProfileName}{(IsFallback ? " (fallback)" : string.Empty)} · {DurationMs:N0} ms"
        + (string.IsNullOrWhiteSpace(ErrorMessage) ? string.Empty : $"\n{ErrorMessage}");
    public string LatencyThresholdDetail => $"Warning at {WarningThresholdSeconds:0.#} s · Danger at {DangerThresholdSeconds:0.#} s";

    public bool IsSlowWarning => LatencySeverity == "Warning";
    public bool IsSlowDanger => LatencySeverity == "Danger";

    public LlmDispatchTelemetryViewModel(LlmDispatchTelemetry telemetry, WonderBuild.Core.Configuration.UserSettings settings)
    {
        ArgumentNullException.ThrowIfNull(telemetry);
        DispatchId = telemetry.DispatchId;
        PhaseName = telemetry.PhaseName;
        ProfileName = telemetry.ProfileName;
        Model = telemetry.ModelName;
        Timestamp = telemetry.TimestampUtc.ToLocalTime();
        DurationMs = telemetry.TotalElapsedMs;
        TtfsMs = telemetry.TtfsMs;
        InputTokens = telemetry.InputTokens;
        OutputTokens = telemetry.OutputTokens;
        CachedTokens = telemetry.CachedTokens;
        IngestionTokensPerSec = telemetry.IngestionTokensPerSec;
        GenerationTokensPerSec = telemetry.GenerationTokensPerSec;
        IsSuccess = telemetry.WasSuccessful;
        WasCancelled = telemetry.WasCancelled;
        IsFallback = telemetry.IsFallback;
        ErrorMessage = telemetry.ErrorMessage;

        ArgumentNullException.ThrowIfNull(settings);
        // The profile that made the call sets what is slow for it; a profile since removed reads as the defaults.
        var profile = settings.AgentProfiles.FirstOrDefault(p =>
            string.Equals(p.ProfileName, telemetry.ProfileName, StringComparison.OrdinalIgnoreCase)) ?? DefaultProfile;
        var (warn, danger) = profile.GetLatencyThresholds(telemetry.PhaseId);
        WarningThresholdSeconds = warn;
        DangerThresholdSeconds = danger;

        double sec = telemetry.EffectiveTotalElapsedSeconds;
        if (WasCancelled)
        {
            LatencySeverity = "None";
            LatencyStatusText = "Cancelled";
        }
        else if (sec >= danger)
        {
            LatencySeverity = "Danger";
            LatencyStatusText = $"Danger (≥{danger:0.#} s)";
        }
        else if (sec >= warn)
        {
            LatencySeverity = "Warning";
            LatencyStatusText = $"Warning (≥{warn:0.#} s)";
        }
        else
        {
            LatencySeverity = "Nominal";
            LatencyStatusText = "Within threshold";
        }
    }
}

[GenViewModel]
public sealed partial class HealthTaskItemViewModel : ViewModelBase
{
    private readonly IReadOnlyList<TaskLlmCallRecord> _llmCalls;
    private string? _callDetails;
    public int Sequence { get; }
    public Guid TaskId { get; }
    public DateTime StartedAt { get; }
    public string StartedText => StartedAt.ToString("g");
    public string Title { get; }
    public TaskRunStatus Status { get; }
    public string StatusText => Status.ToString();
    public string ModelName { get; }
    public string? ProfileName { get; }
    public long InputTokens { get; }
    public long OutputTokens { get; }
    public long CachedTokens { get; }
    public long DurationMs { get; }
    public int MutationsApplied { get; }
    public int MutationsTotal { get; }
    public int MutationsFailed { get; }
    public string? ErrorMessage { get; }

    public bool HasError => !string.IsNullOrWhiteSpace(ErrorMessage);
    public string DurationText => DurationMs > 0 ? FormatDuration(DurationMs) : "—";
    internal static string FormatDuration(long durationMs) => durationMs switch
    {
        < 1_000 => $"{durationMs:N0} ms",
        < 60_000 => $"{durationMs / 1000.0:0.#} s",
        _ => $"{durationMs / 60_000}m {durationMs / 1_000 % 60}s"
    };
    public string IssueText => HasError ? ErrorMessage! : MutationsFailed > 0 ? $"{MutationsFailed} changes failed" : string.Empty;
    public string DetailText => string.Join(" · ",
        string.IsNullOrWhiteSpace(ProfileName) ? ModelName : $"{ProfileName} / {ModelName}",
        $"{InputTokens:N0} input · {OutputTokens:N0} output · {CachedTokens:N0} cached tokens",
        MutationsTotal == 0 ? "No changes" : $"{MutationsApplied}/{MutationsTotal} changes applied");
    public string CallDetails => _callDetails ??= FormatCallDetails();

    private string FormatCallDetails()
    {
        if (_llmCalls.Count == 0) return "No LLM call details recorded.";

        var text = new StringBuilder();
        foreach (var call in _llmCalls)
        {
            if (text.Length > 0) text.AppendLine().AppendLine();
            string outcome = call.Succeeded ? "Succeeded" : "Unsuccessful";
            string fallback = call.IsFallback ? " · Fallback" : string.Empty;
            text.AppendLine($"{call.Phase} · {FormatDuration(call.ElapsedMs)} · {outcome}{fallback}");
            text.Append($"{call.ProfileName} / {call.ModelName} · {call.InputTokens:N0} input · {call.OutputTokens:N0} output · {call.CachedTokens:N0} cached");
            if (!string.IsNullOrWhiteSpace(call.ErrorMessage)) text.AppendLine().Append(call.ErrorMessage);
        }
        return text.ToString();
    }

    public string StatusColorHex => Status switch
    {
        TaskRunStatus.Completed => "#4EC9B0",
        TaskRunStatus.Failed => "#F85149",
        TaskRunStatus.Running => "#58A6FF",
        TaskRunStatus.Cancelled => "#E3B341",
        _ => "#8B949E"
    };

    public string StatusBackgroundHex => Status switch
    {
        TaskRunStatus.Completed => "#122A26",
        TaskRunStatus.Failed => "#2E1518",
        TaskRunStatus.Running => "#13233A",
        TaskRunStatus.Cancelled => "#2E2412",
        _ => "#161B22"
    };

    public HealthTaskItemViewModel(TaskRecord record)
    {
        ArgumentNullException.ThrowIfNull(record);
        Sequence = record.Sequence;
        TaskId = record.Id;
        StartedAt = record.StartedAtUtc.ToLocalTime();
        Title = !string.IsNullOrWhiteSpace(record.Title) ? record.Title : $"Task #{record.Sequence}";
        Status = record.Status;
        ModelName = record.ModelName ?? "Model unavailable";
        ProfileName = record.ProfileName;
        InputTokens = record.Usage.InputTokens;
        OutputTokens = record.Usage.OutputTokens;
        CachedTokens = record.Usage.CachedTokens;
        DurationMs = record.DurationMs ?? 0;
        MutationsApplied = record.MutationSummary.AppliedMutations;
        MutationsTotal = record.MutationSummary.TotalMutations;
        MutationsFailed = record.MutationSummary.FailedMutations;
        ErrorMessage = record.ErrorMessage;
        _llmCalls = record.LlmCalls ?? Array.Empty<TaskLlmCallRecord>();
    }
}

[GenViewModel]
public sealed partial class SystemHealthViewModel : ViewModelBase, IDisposable
{
    private const int RecentTaskLimit = 100;
    private readonly IEditorPeripheral _peripheral;
    private readonly ISessionRepository _sessionRepository;
    private readonly IClipboardService _clipboard;
    private readonly IUiDispatcher _dispatcher;
    private readonly ILogAnalysisDialogService _logAnalysisDialog;
    private readonly IPeripheralSyncCoordinator _peripheralSync;
    private readonly AgentConfigViewModel _agentConfig;
    private readonly SystemHealthTelemetryStore _telemetryStore;

    private readonly Action _onTelemetryChangedHandler;
    private readonly System.ComponentModel.PropertyChangedEventHandler _onSyncPropertyChangedHandler;
    private readonly Action _onActiveProfileChangedHandler;
    private int _refreshVersion;
    private bool _disposed;
    public event Action<Guid>? OpenTaskRequested;

    // --- IPC Indicators ---
    [GenProp] private string _ipcLampStatus = "Fault"; // Nominal, Degraded, Fault
    [GenProp] private string _ipcStatusText = "Disconnected";
    [GenProp] private string _ipcStatusDetail = "No editor link activity recorded";
    [GenProp] private string _ipcPipeName = WonderBuild.Core.Configuration.BrainLaunchOptions.DefaultHandsPipeName;
    [GenProp] private long _ipcLastRttMs;
    [GenProp] private long _ipcTotalCommands;
    [GenProp] private long _ipcTotalTimeouts;
    [GenProp] private long _ipcTotalErrors;
    [GenProp] private int _ipcPendingRequests;
    [GenProp] private string _ipcActiveFilePath = "No active editor file";
    [GenProp] private bool _ipcIsConnected;

    // --- LiteDB Indicators ---
    [GenProp] private string _databaseLampStatus = "Neutral";
    [GenProp] private string _databaseStatusText = "Checking history…";
    [GenProp] private string _databaseStatusDetail = string.Empty;
    [GenProp] private string _databaseMode = "Unknown";
    [GenProp] private string _databasePath = string.Empty;
    [GenProp] private string _databaseFileSizeText = "0 KB";
    [GenProp] private int _databaseSessionCount;
    [GenProp] private int _databaseTaskCount;
    [GenProp] private int _databaseContextCount;
    [GenProp] private int _databaseBlobCount;

    // --- LLM Diagnostics & Speed Readouts ---
    [GenProp] private string _llmLampStatus = "Neutral";
    [GenProp] private string _llmStatusText = "No calls yet";
    [GenProp] private string _llmStatusNote = string.Empty;
    [GenProp] private string _llmLastCallMetrics = string.Empty;
    [GenProp] private string _llmStatusDetail = string.Empty;
    [GenProp] private string _activeProfileName = "Default";
    [GenProp] private string _activeModelName = "Unknown";
    [GenProp] private string _activeProvider = "Unknown";
    [GenProp] private string _ttfsDisplay = "—";
    [GenProp] private string _ingestionSpeedDisplay = "—";
    [GenProp] private string _generationSpeedDisplay = "—";
    [GenProp] private string _cacheHitDisplay = "—";
    [GenProp] private LlmDispatchTelemetryViewModel? _selectedDispatch;

    partial void OnSelectedDispatchChanged(LlmDispatchTelemetryViewModel? value)
    {
        TtfsDisplay = value?.TtfsMs > 0 ? $"{value.TtfsMs} ms" : "—";
        IngestionSpeedDisplay = value?.IngestionTokensPerSec > 0 ? $"{value.IngestionTokensPerSec:N0} tok/s" : "—";
        GenerationSpeedDisplay = value?.GenerationTokensPerSec > 0 ? $"{value.GenerationTokensPerSec:N0} tok/s" : "—";
        CacheHitDisplay = value?.InputTokens > 0 ? $"{value.CacheHitRate:F1}%" : "—";
    }

    public ObservableCollection<LlmDispatchTelemetryViewModel> RecentDispatches { get; } = new();
    public ObservableCollection<PromptRetryItemViewModel> RecentRetries { get; } = new();
    public ObservableCollection<Phase1MissingFileItemViewModel> RecentMissingFiles { get; } = new();
    public ObservableCollection<LlmDispatchTelemetryViewModel> LatencyAnomalies { get; } = new();

    // --- Problem Analysis & Drift Tracker ---
    [GenProp] private int _phase1MissingFilesCount;
    [GenProp, AlsoNotify(nameof(SlowCallsTabText))] private int _slowPromptsCount;
    [GenProp] private int _warningPromptsCount;
    [GenProp] private int _dangerPromptsCount;
    [GenProp, AlsoNotify(nameof(LedgerScopeDisplay))] private string _healthViewMode = "Tasks";
    [GenProp, AlsoNotify(nameof(LedgerScopeDisplay)), AlsoNotify(nameof(RetriesTabText))]
    private string _retriesCountDisplay = "No retry attempts recorded";
    [GenProp, AlsoNotify(nameof(LedgerScopeDisplay))] private string _missingFilesCountDisplay = "No context requests recorded";
    [GenProp] private string _contextRequestsTabText = "Context requests";
    [GenProp, AlsoNotify(nameof(LedgerScopeDisplay))] private string _latencyAnomaliesCountDisplay = "No LLM calls recorded";
    [GenProp] private int _jsonRepairsCount;
    [GenProp] private string _lastStabilizationReason = "None";
    [GenProp] private int _stageFailoversCount;
    [GenProp] private int _errorRetriesCount;
    [GenProp] private int _mutationsDisarmedCount;
    [GenProp] private string _lastDisarmedReason = "None";
    [GenProp] private string _astTokensDisplay = "0 tokens";
    [GenProp] private string _astFilesDisplay = "0 files";

    // --- Log Diagnostics ---
    [GenProp] private int _logTailErrorsCount;
    [GenProp] private int _logTailWarningsCount;
    [GenProp] private int _logTailTotalAnalyzed;
    [GenProp] private string _latestLogFilePath = string.Empty;

    // --- Tasks Status Ledger ---
    private readonly List<HealthTaskItemViewModel> _allRecentTasks = new();
    private string? _taskLedgerUnavailableText = "Loading task runs…";
    public ObservableCollection<HealthTaskItemViewModel> RecentTasks { get; } = new();

    [GenProp] private HealthTaskItemViewModel? _selectedRecentTask;
    [GenProp] private bool _taskNavigationAvailable;
    [GenProp] private string _taskSearchQuery = string.Empty;
    [GenProp] private string _taskStatusFilter = "All";
    [GenProp, AlsoNotify(nameof(LedgerScopeDisplay))] private string _tasksCountDisplay = "Loading task runs…";

    public string RetriesTabText => RecentRetries.Count == 0 ? "Retries" : $"Retries ({RecentRetries.Count})";
    public string SlowCallsTabText => SlowPromptsCount == 0 ? "Slow calls" : $"Slow calls ({SlowPromptsCount})";

    public string LedgerScopeDisplay => HealthViewMode switch
    {
        "Retries" => RetriesCountDisplay,
        "MissingFiles" => MissingFilesCountDisplay,
        "LatencyAnomalies" => LatencyAnomaliesCountDisplay,
        _ => TasksCountDisplay
    };

    partial void OnTaskSearchQueryChanged(string value) => ApplyTaskFilters();
    partial void OnTaskStatusFilterChanged(string value) => ApplyTaskFilters();
    partial void OnSelectedRecentTaskChanged(HealthTaskItemViewModel? value) => RaiseCommandStates();
    partial void OnTaskNavigationAvailableChanged(bool value) => RaiseCommandStates();
    partial void OnHealthViewModeChanged(string value) => RaiseCommandStates();

    private bool CanOpenSelectedTask => !_disposed && TaskNavigationAvailable && HealthViewMode == "Tasks" && SelectedRecentTask != null;

    [GenCommand(nameof(CanOpenSelectedTask), Name = "OpenSelectedTaskCommand")]
    private void OpenSelectedTask()
    {
        if (CanOpenSelectedTask && SelectedRecentTask is { } task) OpenTaskRequested?.Invoke(task.TaskId);
    }

    [GenCommand(Name = "SetHealthViewModeCommand")]
    public void SetHealthViewMode(string? mode)
    {
        HealthViewMode = mode ?? "Tasks";
    }

    [GenCommand(Name = "SetTaskStatusFilterCommand")]
    public void SetTaskStatusFilter(string? filter)
    {
        TaskStatusFilter = filter ?? "All";
    }

    [GenCommand(Name = "CopySelectedTaskErrorCommand")]
    public async Task CopySelectedTaskErrorAsync()
    {
        if (SelectedRecentTask != null && !string.IsNullOrWhiteSpace(SelectedRecentTask.ErrorMessage))
        {
            await _clipboard.SetTextAsync(SelectedRecentTask.ErrorMessage);
        }
    }

    [GenCommand(Name = "CopySelectedTaskTitleCommand")]
    public async Task CopySelectedTaskTitleAsync()
    {
        if (SelectedRecentTask != null && !string.IsNullOrWhiteSpace(SelectedRecentTask.Title))
        {
            await _clipboard.SetTextAsync(SelectedRecentTask.Title);
        }
    }

    private void ApplyTaskFilters()
    {
        Guid? selectedId = SelectedRecentTask?.TaskId;
        RecentTasks.Clear();

        var query = _allRecentTasks.AsEnumerable();

        if (!string.Equals(TaskStatusFilter, "All", StringComparison.OrdinalIgnoreCase))
        {
            if (string.Equals(TaskStatusFilter, "Errors", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(TaskStatusFilter, "Failed", StringComparison.OrdinalIgnoreCase))
            {
                query = query.Where(t => t.Status == TaskRunStatus.Failed || t.HasError || t.MutationsFailed > 0);
            }
            else if (Enum.TryParse<TaskRunStatus>(TaskStatusFilter, true, out var status))
            {
                query = query.Where(t => t.Status == status);
            }
        }

        if (!string.IsNullOrWhiteSpace(TaskSearchQuery))
        {
            string term = TaskSearchQuery.Trim();
            query = query.Where(t =>
                t.Title.Contains(term, StringComparison.OrdinalIgnoreCase) ||
                t.ModelName.Contains(term, StringComparison.OrdinalIgnoreCase) ||
                (t.ErrorMessage != null && t.ErrorMessage.Contains(term, StringComparison.OrdinalIgnoreCase)) ||
                t.Sequence.ToString().Contains(term, StringComparison.OrdinalIgnoreCase));
        }

        HealthTaskItemViewModel? selected = null;
        foreach (var t in query)
        {
            RecentTasks.Add(t);
            if (t.TaskId == selectedId) selected = t;
        }

        SelectedRecentTask = selected;
        string count = RecentTasks.Count == _allRecentTasks.Count
            ? $"Current session · {RecentTasks.Count} task runs"
            : $"Current session · {RecentTasks.Count} of {_allRecentTasks.Count} task runs";
        if (_allRecentTasks.Count == RecentTaskLimit)
            count += $" (latest {RecentTaskLimit})";
        TasksCountDisplay = _taskLedgerUnavailableText ?? count;
    }

    private readonly IUserSettingsSource _settings;

    public SystemHealthViewModel(
        IEditorPeripheral peripheral,
        ISessionRepository sessionRepository,
        IClipboardService clipboard,
        IUiDispatcher dispatcher,
        ILogAnalysisDialogService logAnalysisDialog,
        IPeripheralSyncCoordinator peripheralSync,
        AgentConfigViewModel agentConfig,
        IUserSettingsSource settings)
    {
        _settings = settings ?? throw new ArgumentNullException(nameof(settings));
        _peripheral = peripheral ?? throw new ArgumentNullException(nameof(peripheral));
        _sessionRepository = sessionRepository ?? throw new ArgumentNullException(nameof(sessionRepository));
        _clipboard = clipboard ?? throw new ArgumentNullException(nameof(clipboard));
        _dispatcher = dispatcher ?? throw new ArgumentNullException(nameof(dispatcher));
        _logAnalysisDialog = logAnalysisDialog ?? throw new ArgumentNullException(nameof(logAnalysisDialog));
        _peripheralSync = peripheralSync ?? throw new ArgumentNullException(nameof(peripheralSync));
        _agentConfig = agentConfig ?? throw new ArgumentNullException(nameof(agentConfig));
        _telemetryStore = SystemHealthTelemetryStore.Instance;

        _onTelemetryChangedHandler = () => _dispatcher.Invoke(SyncTelemetryFromStore);
        _onSyncPropertyChangedHandler = (s, e) => _dispatcher.Invoke(SyncIpcSnapshot);
        _onActiveProfileChangedHandler = () => _dispatcher.Invoke(SyncProfileConfig);

        _telemetryStore.TelemetryChanged += _onTelemetryChangedHandler;
        _peripheralSync.PropertyChanged += _onSyncPropertyChangedHandler;
        _agentConfig.ActiveProfileChanged += _onActiveProfileChangedHandler;

        // No refresh here: it reads the log tail and the database on the UI thread, and the Health tab is rarely the
        // first one shown. MainWindowViewModel refreshes when the tab is shown (and at startup when it is the selected one).
    }

    [GenCommand(Name = "RefreshHealthCommand")]
    private Task RefreshHealth() => RefreshHealthAsync();

    public async Task RefreshHealthAsync(CancellationToken ct = default)
    {
        if (_disposed || ct.IsCancellationRequested) return;
        var version = Interlocked.Increment(ref _refreshVersion);
        // The log file and the database are read on a worker thread; only the results are applied on the UI thread.
        var logTail = await Task.Run(ReadLogTail);
        await _dispatcher.InvokeAsync(() =>
        {
            if (!IsCurrentRefresh(version, ct)) return;
            SyncProfileConfig();
            SyncIpcSnapshot();
            SyncTelemetryFromStore();
            if (logTail != null) ApplyLogTail(logTail);
        });

        if (!IsCurrentRefresh(version, ct)) return;
        await RefreshDatabaseSnapshotAsync(version, ct);
        if (!IsCurrentRefresh(version, ct)) return;
        await RefreshRecentTasksAsync(version, ct);
    }

    [GenCommand(Name = "PingIpcCommand")]
    private Task PingIpc() => PingIpcAsync(CancellationToken.None);

    public async Task PingIpcAsync(CancellationToken ct = default)
    {
        if (_disposed || ct.IsCancellationRequested) return;
        // Without a linked editor there is nothing to dial: editors since 1.0.3 connect to the app's editor pipe, and the
        // old Hands pipe only answers 1.0.2 extensions (a 2.5 s wait for nothing). The snapshot shows the state as it is.
        if (_peripheralSync.IsConnected)
        {
            await _peripheralSync.RefreshWorkspaceInfoAsync(ct);
        }
        await _dispatcher.InvokeAsync(() =>
        {
            if (!_disposed && !ct.IsCancellationRequested) SyncIpcSnapshot();
        });
    }

    [GenCommand(Name = "OpenLogsFolderCommand")]
    public void OpenLogsFolder()
    {
        var logDir = AppLogger.LogPath;
        if (!Directory.Exists(logDir))
        {
            Directory.CreateDirectory(logDir);
        }

        try
        {
            Process.Start(new ProcessStartInfo(logDir) { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            Serilog.Log.Error(ex, "[Health] Failed to open logs directory in Explorer: {Path}", logDir);
        }
    }

    [GenCommand(Name = "AnalyzeLogTailCommand")]
    public void AnalyzeLogTail()
    {
        var result = LogTailAnalyzer.AnalyzeTail(AppLogger.LogPath, 1000);
        LogTailErrorsCount = result.ErrorCount;
        LogTailWarningsCount = result.WarningCount;
        LogTailTotalAnalyzed = result.TotalLinesAnalyzed;
        LatestLogFilePath = result.LogFilePath;

        _logAnalysisDialog.ShowDialog(result);
    }

    [GenCommand(Name = "CopyDiagnosticBundleCommand")]
    public async Task CopyDiagnosticBundleAsync()
    {
        var sb = new StringBuilder();
        sb.AppendLine("# Contrepoint System Health Diagnostic Report");
        sb.AppendLine($"Generated: {DateTime.UtcNow:yyyy-MM-dd HH:mm:ss} UTC");
        sb.AppendLine();
        sb.AppendLine("## 1. Subsystem Status");
        sb.AppendLine($"- IPC Bridge: {IpcStatusText} (Pipe: {IpcPipeName}, RTT: {IpcLastRttMs}ms, Cmds: {IpcTotalCommands}, Pending: {IpcPendingRequests}, Timeouts: {IpcTotalTimeouts}, Errors: {IpcTotalErrors})");
        sb.AppendLine($"- Active File: {IpcActiveFilePath}");
        sb.AppendLine($"- History: {DatabaseStatusText} ({DatabaseStatusDetail}; Mode: {DatabaseMode}, Size: {DatabaseFileSizeText}, Sessions: {DatabaseSessionCount}, Tasks: {DatabaseTaskCount}, Contexts: {DatabaseContextCount}, Blobs: {DatabaseBlobCount})");
        if (!string.IsNullOrEmpty(DatabasePath)) sb.AppendLine($"- Database path: {DatabasePath}");
        sb.AppendLine($"- LLM: {LlmStatusText} (Configured profile: {ActiveProfileName}, Model: {ActiveModelName}, Provider: {ActiveProvider})");
        sb.AppendLine();
        sb.AppendLine("## 2. LLM Performance (Last Selected Dispatch)");
        if (SelectedDispatch is { } dispatch) sb.AppendLine($"- {dispatch.DispatchDetail}");
        sb.AppendLine($"- TTFS: {TtfsDisplay} | Prefill Ingestion: {IngestionSpeedDisplay} | Decode Generation: {GenerationSpeedDisplay} | Cache Hit: {CacheHitDisplay}");
        sb.AppendLine();
        sb.AppendLine("## 3. Stability & Drift Metrics");
        sb.AppendLine($"- JSON Stabilizer Repairs: {JsonRepairsCount} (Last reason: {LastStabilizationReason})");
        sb.AppendLine($"- Stage Failovers: {StageFailoversCount} (Last: {_telemetryStore.LastFailoverReason ?? "None"}) | Error Retries: {ErrorRetriesCount}");
        sb.AppendLine($"- Mutations Disarmed: {MutationsDisarmedCount} (Last reason: {LastDisarmedReason})");
        sb.AppendLine($"- Workspace outline: {AstTokensDisplay} across {AstFilesDisplay}");
        sb.AppendLine();
        sb.AppendLine("## 4. Log Tail Analysis (Last 1000 lines)");
        sb.AppendLine($"- Errors: {LogTailErrorsCount} | Warnings: {LogTailWarningsCount} | Analyzed: {LogTailTotalAnalyzed} lines");
        sb.AppendLine($"- Latest Log File: {LatestLogFilePath}");
        sb.AppendLine();
        sb.AppendLine($"## 5. Recent LLM Calls ({RecentDispatches.Count} retained)");
        foreach (var d in RecentDispatches)
        {
            sb.AppendLine($"- {d.DisplayText} — {d.DurationMs}ms [{d.LatencyStatusText}] | In: {d.InputTokens} tok ({d.IngestionTokensPerSec:N0} tok/s) | Out: {d.OutputTokens} tok ({d.GenerationTokensPerSec:N0} tok/s) | TTFS: {d.TtfsMs}ms");
        }
        sb.AppendLine();
        sb.AppendLine($"## 6. Retries ({RetriesCountDisplay})");
        foreach (var r in RecentRetries)
        {
            sb.AppendLine($"- {r.SummaryText}");
        }
        sb.AppendLine();
        sb.AppendLine($"## 7. Design Context Requests ({MissingFilesCountDisplay})");
        foreach (var mf in RecentMissingFiles)
        {
            string path = mf.WorkspacePath == null ? string.Empty : $" → {mf.WorkspacePath}";
            sb.AppendLine($"- [{mf.TimestampText}] {mf.FilePath}{path} · {mf.StatusText}");
        }
        sb.AppendLine();
        sb.AppendLine($"## 8. Slow LLM Calls ({LatencyAnomaliesCountDisplay})");
        foreach (var a in LatencyAnomalies)
        {
            sb.AppendLine($"- [{a.PhaseName}] {a.DurationMs}ms [{a.LatencyStatusText}] Model: {a.Model}");
        }

        await _clipboard.SetTextAsync(sb.ToString());
    }

    private void SyncProfileConfig()
    {
        var cfg = _agentConfig.GetActiveProfileConfig();
        ActiveProfileName = cfg?.ProfileName ?? _agentConfig.SelectedProfileName ?? "Default";
        ActiveModelName = cfg?.ModelName ?? "Unknown";
        ActiveProvider = cfg?.ProviderId ?? "Unknown";
    }

    private void SyncIpcSnapshot()
    {
        var snapshot = _peripheral.GetHealthSnapshot();
        IpcIsConnected = snapshot.IsConnected;
        IpcPipeName = snapshot.PipeName;
        IpcLastRttMs = snapshot.LastRoundTripMs;
        IpcTotalCommands = snapshot.TotalCommandsSent;
        IpcTotalTimeouts = snapshot.TotalTimeouts;
        IpcTotalErrors = snapshot.TotalErrors;
        IpcPendingRequests = snapshot.PendingRequestCount;
        IpcActiveFilePath = !string.IsNullOrWhiteSpace(_peripheralSync.ActiveFilePath) ? _peripheralSync.ActiveFilePath : "No active file";

        IpcLampStatus = snapshot.IsConnected ? "Nominal" : "Fault";
        IpcStatusText = snapshot.IsConnected ? "Connected" : "Disconnected";
        IpcStatusDetail = snapshot.LastActivityUtc is { } activity
            ? $"Last link activity {activity.ToLocalTime():g}"
            : "No editor link activity recorded";
    }

    private void SyncTelemetryFromStore()
    {
        JsonRepairsCount = _telemetryStore.JsonStabilizationRepairs;
        LastStabilizationReason = _telemetryStore.LastStabilizationReason ?? "None";
        StageFailoversCount = _telemetryStore.StageFailovers;
        MutationsDisarmedCount = _telemetryStore.MutationsDisarmed;
        LastDisarmedReason = _telemetryStore.LastDisarmedReason ?? "None";
        AstTokensDisplay = $"{_telemetryStore.LastAstTokens:N0} tokens";
        AstFilesDisplay = $"{_telemetryStore.LastAstFileCount} files";
        SyncRetryLedger();
        SyncContextLedger();
        SyncDispatchLedger();
    }

    private void SyncRetryLedger()
    {
        RecentRetries.Clear();
        foreach (var r in _telemetryStore.GetRecentRetries())
        {
            RecentRetries.Add(new PromptRetryItemViewModel(r));
        }
        ErrorRetriesCount = _telemetryStore.ErrorRetries;
        RetriesCountDisplay = ErrorRetriesCount == 0
            ? "No retry attempts recorded"
            : $"Showing {RecentRetries.Count} of {ErrorRetriesCount} retry attempts since launch";
    }

    private void SyncContextLedger()
    {
        var missingRecords = _telemetryStore.GetPhase1MissingFiles();
        RecentMissingFiles.Clear();
        var rows = new List<Phase1MissingFileItemViewModel>();
        foreach (var rec in missingRecords)
        {
            var outcomes = rec.Outcomes ?? rec.MissingFiles.Select(
                file => new Phase1ContextFileOutcome(file, null, Phase1ContextFileStatus.Requested));
            foreach (var outcome in outcomes)
            {
                rows.Add(new Phase1MissingFileItemViewModel(rec.RecordId, rec.TimestampUtc, outcome));
            }
        }
        foreach (var row in rows.OrderBy(row => row.Status)) RecentMissingFiles.Add(row);
        Phase1MissingFilesCount = _telemetryStore.Phase1MissingFilesEventsCount;
        ContextRequestsTabText = missingRecords.Count == 0 ? "Context requests" : $"Context requests ({missingRecords.Count})";
        MissingFilesCountDisplay = missingRecords.Count == 0
            ? "No context requests recorded"
            : $"Showing {RecentMissingFiles.Count} requested file entries from {missingRecords.Count} of {Phase1MissingFilesCount} design requests since launch";
    }

    private void SyncDispatchLedger()
    {
        Guid? previousSelection = SelectedDispatch?.DispatchId;
        bool followLatest = previousSelection == null ||
            (RecentDispatches.Count > 0 && RecentDispatches[0].DispatchId == previousSelection);
        var dispatches = _telemetryStore.GetRecentDispatches(20);
        RecentDispatches.Clear();
        LatencyAnomalies.Clear();
        foreach (var d in dispatches)
        {
            var vm = new LlmDispatchTelemetryViewModel(d, _settings.Current);
            RecentDispatches.Add(vm);
            if (vm.IsSlowWarning || vm.IsSlowDanger)
            {
                LatencyAnomalies.Add(vm);
            }
        }
        WarningPromptsCount = LatencyAnomalies.Count(x => x.LatencySeverity == "Warning");
        DangerPromptsCount = LatencyAnomalies.Count(x => x.LatencySeverity == "Danger");
        SlowPromptsCount = LatencyAnomalies.Count;
        LatencyAnomaliesCountDisplay = RecentDispatches.Count == 0
            ? "No LLM calls recorded"
            : $"{SlowPromptsCount} slow out of the last {RecentDispatches.Count} calls · Warning {WarningPromptsCount} · Danger {DangerPromptsCount}";

        var latest = RecentDispatches.FirstOrDefault();
        SelectedDispatch = followLatest ? latest :
            RecentDispatches.FirstOrDefault(x => x.DispatchId == previousSelection) ?? latest;
        ApplyLatestCallStatus(latest);
    }

    private void ApplyLatestCallStatus(LlmDispatchTelemetryViewModel? latest)
    {
        LlmLampStatus = latest is null || latest.WasCancelled ? "Neutral" : latest.IsSuccess ? "Nominal" : "Degraded";
        string fallback = latest?.IsFallback == true ? " on fallback" : string.Empty;
        LlmStatusText = latest is null ? "No calls yet" : $"Last call {latest.OutcomeText.ToLowerInvariant()}{fallback} · {latest.Timestamp:HH:mm:ss}";
        LlmStatusNote = latest == null ? string.Empty
            : string.IsNullOrWhiteSpace(latest.ErrorMessage) ? $"{latest.PhaseName} · {latest.Model}" : latest.ErrorMessage;
        if (latest == null)
        {
            LlmLastCallMetrics = string.Empty;
        }
        else
        {
            string ttfs = latest.TtfsMs > 0 ? HealthTaskItemViewModel.FormatDuration(latest.TtfsMs) : "—";
            string total = latest.DurationMs > 0 ? HealthTaskItemViewModel.FormatDuration(latest.DurationMs) : "—";
            string tps = latest.GenerationTokensPerSec > 0 ? $"{latest.GenerationTokensPerSec:N0}" : "—";
            LlmLastCallMetrics = $"TTFS {ttfs} · Total {total} · TPS {tps}";
        }
        LlmStatusDetail = latest?.DispatchDetail ?? string.Empty;
    }

    private async Task RefreshDatabaseSnapshotAsync(int version, CancellationToken ct)
    {
        try
        {
            // The repository runs LiteDB synchronously on the calling thread, so it is called from a worker thread.
            var db = await Task.Run(() => _sessionRepository.GetDatabaseHealthSnapshotAsync(ct), ct);
            await _dispatcher.InvokeAsync(() =>
            {
                if (IsCurrentRefresh(version, ct)) ApplyDatabaseSnapshot(db);
            });
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
        }
        catch (Exception ex)
        {
            Serilog.Log.Error(ex, "[Health] Failed to query database health snapshot");
            await _dispatcher.InvokeAsync(() =>
            {
                if (!IsCurrentRefresh(version, ct)) return;
                DatabaseLampStatus = "Fault";
                DatabaseStatusText = "History check failed";
                DatabaseStatusDetail = ex.Message;
            });
        }
    }

    private void ApplyDatabaseSnapshot(DatabaseHealthSnapshot db)
    {
        DatabaseMode = db.IsDirectMode ? "Direct LiteDB" : "In-Memory Fallback";
        DatabasePath = db.DatabasePath;
        DatabaseFileSizeText = FormatFileSize(db.FileSizeBytes);
        DatabaseSessionCount = db.SessionCount;
        DatabaseTaskCount = db.TaskCount;
        DatabaseContextCount = db.ContextSnapshotCount;
        DatabaseBlobCount = db.BlobCount;
        DatabaseLampStatus = db.IsDirectMode ? "Nominal" : "Degraded";
        DatabaseStatusText = db.IsDirectMode ? "Stored on disk" : "History is temporary";
        string checkedAt = $"Checked {db.LastCheckedUtc.ToLocalTime():g}";
        DatabaseStatusDetail = db.IsDirectMode ? checkedAt : $"{db.FallbackReason ?? "Using in-memory storage"} · {checkedAt}";
    }

    private static LogAnalysisResult? ReadLogTail()
    {
        try
        {
            return LogTailAnalyzer.AnalyzeTail(AppLogger.LogPath, 1000);
        }
        catch (Exception ex)
        {
            Serilog.Log.Error(ex, "[Health] Failed to parse log tail");
            return null;
        }
    }

    private void ApplyLogTail(LogAnalysisResult result)
    {
        LogTailErrorsCount = result.ErrorCount;
        LogTailWarningsCount = result.WarningCount;
        LogTailTotalAnalyzed = result.TotalLinesAnalyzed;
        LatestLogFilePath = result.LogFilePath;
    }

    private async Task RefreshRecentTasksAsync(int version, CancellationToken ct)
    {
        try
        {
            var (sessionId, tasks) = await Task.Run(async () =>
            {
                var current = await _sessionRepository.GetCurrentSessionIdAsync(ct);
                IReadOnlyList<TaskRecord> found = current is { } id
                    ? await _sessionRepository.ListTasksAsync(id, ct)
                    : Array.Empty<TaskRecord>();
                return (current, found);
            }, ct);
            await _dispatcher.InvokeAsync(() =>
            {
                if (IsCurrentRefresh(version, ct)) ApplyRecentTasks(tasks, sessionId == null ? "No current session" : null);
            });
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
        }
        catch (Exception ex)
        {
            Serilog.Log.Error(ex, "[Health] Failed to load recent tasks for health ledger");
            await _dispatcher.InvokeAsync(() =>
            {
                if (!IsCurrentRefresh(version, ct)) return;
                ApplyRecentTasks(Array.Empty<TaskRecord>(), "Task runs could not be loaded");
            });
        }
    }

    private void ApplyRecentTasks(IReadOnlyList<TaskRecord> tasks, string? unavailableText)
    {
        _taskLedgerUnavailableText = unavailableText;
        _allRecentTasks.Clear();
        foreach (var task in tasks.OrderByDescending(x => x.Sequence).Take(RecentTaskLimit))
        {
            _allRecentTasks.Add(new HealthTaskItemViewModel(task));
        }
        ApplyTaskFilters();
    }

    private bool IsCurrentRefresh(int version, CancellationToken ct) =>
        !_disposed && !ct.IsCancellationRequested && version == Volatile.Read(ref _refreshVersion);

    private static string FormatFileSize(long bytes)
    {
        if (bytes < 1024) return $"{bytes} B";
        if (bytes < 1024 * 1024) return $"{bytes / 1024.0:F1} KB";
        return $"{bytes / (1024.0 * 1024.0):F2} MB";
    }

    public void Dispose()
    {
        _disposed = true;
        _telemetryStore.TelemetryChanged -= _onTelemetryChangedHandler;
        _peripheralSync.PropertyChanged -= _onSyncPropertyChangedHandler;
        _agentConfig.ActiveProfileChanged -= _onActiveProfileChangedHandler;
    }
}
