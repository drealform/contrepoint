using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using WonderBuild.Core.Attributes;
using WonderBuild.Core.Configuration;
using WonderBuild.Core.History;
using WonderBuild.Core.Llm;
using WonderBuild.Core.Llm.PromptCache;
using WonderBuild.Core.Models;
using WonderBuild.Core.Orchestration;
using WonderBuild.Core.Orchestration.Pipelines;
using WonderBuild.Core.Orchestration.Tasks;
using WonderBuild.Core.Telemetry;
using WonderBuild.Presentation.Abstractions;
using WonderBuild.Presentation.Common;
using WonderBuild.Presentation.Common.Abstractions;
using WonderBuild.Presentation.Segments;
using WonderBuild.Presentation.ViewModels.Components;

namespace WonderBuild.Presentation.Services;

[GenViewModel]
public sealed partial class PromptPipelineCoordinator : ViewModelBase, IPlanTaskExecutor, IPlanDraftSource, ITaskPromptRunner, ICorrectionPipeline, IDisposable
{
    private readonly PromptExecutionEngine _executionEngine;
    private readonly TaskRunner _runner;
    private readonly AgentConfigViewModel _agentConfig;
    private readonly TokenBudgetViewModel _tokenBudget;
    private readonly IStagingAreaCoordinator _staging;
    private readonly IUiDispatcher _dispatcher;
    private readonly DiagnosticConsoleViewModel _diagnostics;
    private readonly IPeripheralSyncCoordinator _peripheralSync;
    private readonly ICodeHighlightingService _codeHighlighter;
    private readonly IClipboardService _clipboard;
    private readonly IUserConfirmationService? _confirmationService;
    private readonly ProblemsPromptTracker? _problemsTracker;
    private readonly ICueSoundPlayer? _cueSounds;
    private readonly ITaskbarAttention? _taskbarAttention;
    private readonly IDesktopNotificationService? _desktopNotifications;
    private readonly SessionSwitchState? _switchState;
    private readonly UsageGapPreferences? _usageGapPreferences;
    private readonly SessionHistoryService? _history;
    private readonly IUserSettingsSource _settings;

    /// <summary>How long a run waits for a session switch before it is refused; it never starts during a switch.</summary>
    internal TimeSpan SessionSwitchLimit { get; set; } = TimeSpan.FromMinutes(2);

    private CancellationTokenSource? _switchWaitCts;

    /// <summary>A sent run is waiting for a session switch to end (Send is off, Stop cancels the wait).</summary>
    public bool IsWaitingForSessionSwitch => Volatile.Read(ref _switchWaitCts) != null;

    private readonly SystemHealthTelemetryStore _telemetry;

    private CancellationTokenSource? _generationCts;
    private ExecutionRunContext? _activeRun;

    // --- Lifecycle Event Sockets ---
    public event Action<TaskStartInfo>? TaskStarting;
    public event Action<ChangeSet, string>? ChangeSetMaterialized;
    public event Action<TaskGraphSnapshot>? GraphSnapshotUpdated;
    public event Action<TaskCompletionInfo>? TaskFinished;
    public event Action<string>? StatusUpdated;

    /// <summary>A Plan prompt's planning call answered (accepted or rejected); the plan view takes it from here.</summary>
    public event Action<PlanDraftReceived>? PlanDrafted;

    [GenProp(isPrivateSet: true)]
    private Guid? _currentTaskId;

    [GenProp]
    private bool _isGenerating;

    // INVARIANT: the panels below are the selected session's run (RunDisplayState); a run writes only its own session's,
    // and raises their change only while its session is the selected one.

    /// <summary>The selected session's run answer; a history restore of the selected session sets it.</summary>
    public string AgentResponse
    {
        get => _staging.SelectedDisplay.AgentResponse;
        set
        {
            var display = _staging.SelectedDisplay;
            if (string.Equals(display.AgentResponse, value, StringComparison.Ordinal)) return;
            display.AgentResponse = value;
            OnPropertyChanged();
        }
    }

    public IReadOnlyList<string> HydrationFiles => _staging.SelectedDisplay.HydrationFiles;
    public bool HasHydrationFiles => _staging.SelectedDisplay.HasHydrationFiles;

    public string HydrationFilesButtonText => _staging.SelectedDisplay.HasHydrationFiles
        ? $"{SymbolGlyphs.Hydration} Hydration Files ({_staging.SelectedDisplay.HydrationFiles.Count})"
        : $"{SymbolGlyphs.Hydration} Hydration Files";

    /// <summary>
    /// The phase the selected session's run is in (see <see cref="PromptPhaseLabels"/>), or, while the generating run
    /// fills another session, which run generates in the background; empty while idle.
    /// </summary>
    public string ActivePhaseLabel => Volatile.Read(ref _activeRun) is { } run && !run.Staging.IsSelected
        ? PromptPhaseLabels.Background(run.Display.PhaseLabel)
        : _staging.SelectedDisplay.PhaseLabel;

    public bool HasExecutedPrompt { get; private set; }
    public DiagnosticConsoleViewModel Diagnostics => _diagnostics;

    public PromptPipelineCoordinator(
        PromptExecutionEngine executionEngine,
        AgentConfigViewModel agentConfig,
        TokenBudgetViewModel tokenBudget,
        IStagingAreaCoordinator staging,
        IUiDispatcher dispatcher,
        DiagnosticConsoleViewModel diagnostics,
        IPeripheralSyncCoordinator peripheralSync,
        ICodeHighlightingService codeHighlighter,
        IClipboardService clipboard,
        IUserSettingsSource settings,
        IUserConfirmationService? confirmationService = null,
        ProblemsPromptTracker? problemsTracker = null,
        ICueSoundPlayer? cueSounds = null,
        ITaskbarAttention? taskbarAttention = null,
        IDesktopNotificationService? desktopNotifications = null,
        SessionSwitchState? switchState = null,
        UsageGapPreferences? usageGapPreferences = null,
        SessionHistoryService? history = null)
    {
        _history = history;
        _switchState = switchState;
        _usageGapPreferences = usageGapPreferences;
        _problemsTracker = problemsTracker;
        _cueSounds = cueSounds;
        _taskbarAttention = taskbarAttention;
        _desktopNotifications = desktopNotifications;
        _executionEngine = executionEngine ?? throw new ArgumentNullException(nameof(executionEngine));
        _runner = new TaskRunner(executionEngine);
        _agentConfig = agentConfig ?? throw new ArgumentNullException(nameof(agentConfig));
        _tokenBudget = tokenBudget ?? throw new ArgumentNullException(nameof(tokenBudget));
        _staging = staging ?? throw new ArgumentNullException(nameof(staging));
        _dispatcher = dispatcher ?? throw new ArgumentNullException(nameof(dispatcher));
        _diagnostics = diagnostics ?? throw new ArgumentNullException(nameof(diagnostics));
        _peripheralSync = peripheralSync ?? throw new ArgumentNullException(nameof(peripheralSync));
        _codeHighlighter = codeHighlighter ?? throw new ArgumentNullException(nameof(codeHighlighter));
        _clipboard = clipboard ?? throw new ArgumentNullException(nameof(clipboard));
        _settings = settings ?? throw new ArgumentNullException(nameof(settings));
        _confirmationService = confirmationService;

        _telemetry = SystemHealthTelemetryStore.Instance;
        _telemetry.LlmDispatchRecorded += OnLlmDispatchRecorded;
        _staging.SelectedSessionChanged += OnSelectedSessionChanged;
        _staging.OnMutationQueueStateChanged += OnSelectedStagingChanged;
        _peripheralSync.PropertyChanged += OnPeripheralPropertyChanged;
        _agentConfig.PropertyChanged += OnAgentConfigPropertyChanged;
        RefreshAskContextAvailability();
    }

    /// <summary>
    /// The selected session's graph or changes changed (a run started, a task restored, the area cleared, a change
    /// armed, applied or discarded). A plan task held by an armed change may start once none is armed.
    /// </summary>
    private void OnSelectedStagingChanged()
    {
        RaiseHydrationChanged();
        if (Volatile.Read(ref _planTaskHeld) == 1 && !_staging.HasArmedMutations && Interlocked.Exchange(ref _planTaskHeld, 0) == 1)
        {
            PlanTaskHoldReleased?.Invoke();
        }
    }

    private void OnPeripheralPropertyChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(IPeripheralSyncCoordinator.IsConnected)) RefreshAskContextAvailability();
    }

    private IReadOnlyList<string> SelectedTaskFiles() =>
        AskContextSelection.SelectedTaskFiles(_staging.SelectedDisplay, _staging.CurrentChangeSet);

    private KeptChatHandle? SelectedTaskChat() =>
        AskContextSelection.SelectedTaskChat(_staging.SelectedDisplay, _staging.CurrentChangeSet);

    /// <summary>The Ask's profile may have changed (switched, or its settings saved): Continue chat depends on it.</summary>
    private void OnAgentConfigPropertyChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(AgentConfigViewModel.SelectedProfileName)) RefreshAskContextAvailability();
    }

    private void RefreshAskContextAvailability()
    {
        _agentConfig.SetSelectedTaskContextUnavailableReason(
            AskContextSelection.UnavailableReason(SelectedTaskFiles(), _peripheralSync.IsConnected));
        _agentConfig.SetOwnHydrationUnavailableReason(AskContextSelection.OwnHydrationUnavailableReason(_peripheralSync.IsConnected));
        _agentConfig.SetContinueChatUnavailableReason(
            AskContextSelection.ContinueChatUnavailableReason(SelectedTaskChat(), _agentConfig.GetActiveProfileConfig()));
    }

    /// <summary>Another session is shown: the panels show its run (on the UI dispatcher, raised by the staging area).</summary>
    private void OnSelectedSessionChanged()
    {
        var display = _staging.SelectedDisplay;
        RaiseDisplayChanged();
        _tokenBudget.ShowRunUsage(display.Usage, display.ContextLimit, display.ProfileName);
        _diagnostics.SetCompositions(display.Compositions);
        _diagnostics.UpdateRawPlan(display.AgentResponse);
    }

    private void RaiseDisplayChanged()
    {
        OnPropertyChanged(nameof(AgentResponse));
        OnPropertyChanged(nameof(ActivePhaseLabel));
        RaiseHydrationChanged();
    }

    private void RaiseHydrationChanged()
    {
        OnPropertyChanged(nameof(HydrationFiles));
        OnPropertyChanged(nameof(HasHydrationFiles));
        OnPropertyChanged(nameof(HydrationFilesButtonText));
        RefreshAskContextAvailability();
    }

    private static bool IsShown(ExecutionRunContext run) => run.Staging.IsSelected;

    private void SetResponse(ExecutionRunContext run, string text)
    {
        if (string.Equals(run.Display.AgentResponse, text, StringComparison.Ordinal)) return;
        run.Display.AgentResponse = text;
        if (IsShown(run)) OnPropertyChanged(nameof(AgentResponse));
    }

    private void SetPhase(ExecutionRunContext run, string label)
    {
        run.Display.PhaseLabel = label;
        OnPropertyChanged(nameof(ActivePhaseLabel));
    }

    private void SetHydration(ExecutionRunContext run, IReadOnlyList<string> files, bool reported)
    {
        run.Display.HydrationFiles = files;
        run.Display.HasHydrationFiles = reported;
        if (IsShown(run)) RaiseHydrationChanged();
    }

    /// <summary>
    /// The run kept a proxy chat: its display holds it (an Ask on the selected run continues it), and so does its
    /// change set when it has one (its snapshot keeps it across a restart). A chat kept before the change set arrived
    /// goes into it when it is built (<see cref="ApplyProgress"/>).
    /// </summary>
    private void KeepChat(ExecutionRunContext run, KeptChatHandle chat)
    {
        run.Display.KeepChat(chat);
        if (run.Staging.CurrentChangeSet != null) run.Staging.UpdateKeptChats(run.Display.KeptChats);
        if (IsShown(run)) RefreshAskContextAvailability();
    }

    /// <summary>
    /// Runs on the dispatcher's thread for every LLM call. Calls are attributed to the running task and summarized on
    /// the composition of the phase that made them (a call that finishes before its phase composed is summarized when
    /// the composition arrives).
    /// </summary>
    private void OnLlmDispatchRecorded(LlmDispatchTelemetry telemetry)
    {
        // Every call reports its provider's limits, a Quick Ask or one outside a run included.
        _ = _dispatcher.InvokeAsync(() => _tokenBudget.UpdateProviderUsage(telemetry.UsageLimits));

        var run = Volatile.Read(ref _activeRun);
        if (run == null) return;

        if (telemetry.PhaseName is LlmDispatchPhases.QuickAsk or LlmDispatchPhases.JournalCompaction or LlmDispatchPhases.CommitMessage or LlmDispatchPhases.ArchitectureExtraction) return;
        if (telemetry.PhaseId == LlmDispatchPhases.WarmUp) return; // In Health only: the run's calls and phase summaries stay as before.

        string phase = telemetry.PhaseId ?? run.PromptType.ToString();
        run.LlmCalls.Enqueue(TaskLifecycleMapper.ToLlmCallRecord(telemetry, phase));

        _ = _dispatcher.InvokeAsync(() => PushCallSummary(run, phase));
    }

    private void PushCallSummary(ExecutionRunContext run, string phaseId)
    {
        var calls = run.LlmCalls.Where(c => string.Equals(c.Phase, phaseId, StringComparison.OrdinalIgnoreCase)).ToList();
        if (calls.Count > 0)
        {
            string summary = LlmCallSummaryFormatter.Format(calls);
            run.Display.UpdateComposition(phaseId, record => record with { CallSummary = summary });
            if (IsShown(run)) _diagnostics.UpdateCallSummary(phaseId, summary);
        }
    }

    public void Dispose()
    {
        _telemetry.LlmDispatchRecorded -= OnLlmDispatchRecorded;
        _staging.SelectedSessionChanged -= OnSelectedSessionChanged;
        _staging.OnMutationQueueStateChanged -= OnSelectedStagingChanged;
        _peripheralSync.PropertyChanged -= OnPeripheralPropertyChanged;
        _agentConfig.PropertyChanged -= OnAgentConfigPropertyChanged;
        CancelSessionSwitchWait();
        _generationCts?.Cancel();
        _generationCts?.Dispose();
    }
}
