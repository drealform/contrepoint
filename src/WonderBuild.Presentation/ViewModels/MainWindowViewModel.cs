using WonderBuild.Presentation.Common;
using WonderBuild.Presentation.Services;
using System.Collections.ObjectModel;
using System.Windows.Input;
using WonderBuild.Core.Attributes;
using WonderBuild.Core.Configuration;
using WonderBuild.Core.Ipc;
using WonderBuild.Core.Llm;
using WonderBuild.Core.Logging;
using WonderBuild.Presentation.ViewModels.Components;

namespace WonderBuild.Presentation.ViewModels;

[GenViewModel]
public sealed partial class MainWindowViewModel : ViewModelBase, IAsyncDisposable
{
    private readonly LlmServiceFactory _llmFactory;
    private readonly IUiDispatcher _dispatcher;
    private readonly ISettingsDialogService _settingsDialogService;
    private readonly IHydrationFilesDialogService _hydrationDialogService;    
    private SimulatedHandsServer? _simulatedHandsServer;

    public TokenBudgetViewModel TokenBudget { get; }
    public AgentConfigViewModel AgentConfig { get; }
    public IStagingAreaCoordinator Staging { get; }
    public IPeripheralSyncCoordinator PeripheralSync { get; }
    public PromptExecutionViewModel PromptExecution { get; }
    public IInspectionFocusModal FocusModal { get; }
    public DiagnosticConsoleViewModel Diagnostics { get; }
    public DiagnosticConsoleViewModel DiagnosticConsole => Diagnostics;
    public SystemHealthViewModel Health { get; }
    private CancellationTokenSource? _healthNavigationLifetime = new();
    private int _openingHealthTask;
    public SessionHistoryViewModel History { get; }
    public ActiveArmingHudViewModel ArmingHud { get; }
    public ILinearManuscriptCoordinator LinearManuscript { get; }

    private readonly UserSettingsManager _settings;

    public bool IsArmed => ArmingHud.IsArmed;
    public bool AreVisualEffectsEnabled => VisualEffects.IsEnabled(_settings.Current);

    // Forwarded Active Focus Properties
    public bool IsFocusModeActive
    {
        get => FocusModal.IsFocusModeActive;
        set => FocusModal.IsFocusModeActive = value;
    }

    public object? InspectionFocusMutation => FocusModal.InspectionFocusMutation;
    public ICommand FocusFirstMutationCommand => FocusModal.FocusFirstMutationCommand;
    public ICommand ExitFocusModeCommand => FocusModal.ExitFocusModeCommand;
    public ICommand LocateAndCopyCommand => FocusModal.LocateAndCopyCommand;
    public ICommand DirectApplyCommand => FocusModal.DirectApplyCommand;
    public ICommand ReArmCommand => FocusModal.ReArmCommand;
    public ICommand ReDirectApplyCommand => FocusModal.ReDirectApplyCommand;
    public ICommand SkipMutationCommand => FocusModal.SkipMutationCommand;

    public ICommand DisarmCommand => FocusModal.DisarmCommand;
    public ICommand MarkDoneCommand => FocusModal.MarkDoneCommand;
    public ICommand AskAboutThisCommand => FocusModal.AskAboutThisCommand;
    public ICommand DiscardCommand => FocusModal.DiscardCommand;
    public ICommand LocateAgainCommand => FocusModal.LocateAgainCommand;
    public ICommand PeekInEditorCommand => FocusModal.PeekInEditorCommand;
    public ICommand DirectApplyAndShowCommand => FocusModal.DirectApplyAndShowCommand;
    public ICommand ShowLastAppliedCommand => FocusModal.ShowLastAppliedCommand;
    public string? LastAppliedSymbol => FocusModal.LastAppliedSymbol;

    public ICommand NavigatePreviousMutationCommand => FocusModal.NavigatePreviousCommand;
    public ICommand NavigateNextMutationCommand => FocusModal.NavigateNextCommand;
    public ICommand RetryFocusMutationCommand => FocusModal.RetryCommand;

    // Forwarded Prompt Properties
    public string UserPrompt
    {
        get => PromptExecution.UserPrompt;
        set => PromptExecution.UserPrompt = value;
    }

    public string AgentResponse => PromptExecution.AgentResponse;
    public bool IsGenerating => PromptExecution.IsGenerating;

    /// <summary>The prompt bar's working spinner (<see cref="PromptExecutionViewModel.IsWorking"/>).</summary>
    public bool IsWorking => PromptExecution.IsWorking;
    public bool CanSendPrompt => PromptExecution.CanSendPrompt;
    public bool CanConfigurePrompt => PromptExecution.CanConfigurePrompt;
    public bool CanCancelGeneration => PromptExecution.CanCancelGeneration;
    public ICommand SendPromptCommand => PromptExecution.SendPromptCommand;
    public ICommand CancelGenerationCommand => PromptExecution.CancelGenerationCommand;
    public bool HasHydrationFiles => PromptExecution.HasHydrationFiles;
    public string ActivePhaseLabel => PromptExecution.ActivePhaseLabel;

    /// <summary>The floating Pause/Stop Reading pill, shown while the narrator reads.</summary>
    public ReadingPillViewModel ReadingPill { get; }

    /// <summary>The errors pill below the prompt: appends the editor's Problems list to the prompt.</summary>
    public ProblemsPillViewModel ProblemsPill { get; }

    /// <summary>The reminder after the trial (null where licensing is not registered); both shells show it as a strip.</summary>
    public LicenseReminderViewModel? LicenseReminder { get; }

    private readonly WonderBuild.Presentation.Licensing.LicenseService? _license;
    public IReadOnlyList<string> HydrationFiles => PromptExecution.HydrationFiles;
    public string HydrationFilesButtonText => PromptExecution.HydrationFilesButtonText;
    public bool CanShowHydrationFiles => PromptExecution.HasHydrationFiles;

    // Forwarded Multimodal Attachment Properties & Commands
    public ObservableCollection<PromptAttachmentItemViewModel> Attachments => PromptExecution.Attachments;
    public bool HasAttachments => PromptExecution.HasAttachments;

    public bool PassAttachmentsToDiscovery
    {
        get => PromptExecution.PassAttachmentsToDiscovery;
        set => PromptExecution.PassAttachmentsToDiscovery = value;
    }

    public bool PassAttachmentsToCodeGen
    {
        get => PromptExecution.PassAttachmentsToCodeGen;
        set => PromptExecution.PassAttachmentsToCodeGen = value;
    }

    public ICommand AttachFilesCommand => PromptExecution.AttachFilesCommand;
    public ICommand PasteClipboardAttachmentCommand => PromptExecution.PasteClipboardAttachmentCommand;
    public ICommand ClearAttachmentsCommand => PromptExecution.ClearAttachmentsCommand;

    public Task AddAttachmentFilesAsync(IEnumerable<string> filePaths) => PromptExecution.AddAttachmentFilesAsync(filePaths);

    [GenCommand(nameof(CanShowHydrationFiles), Name = "ShowHydrationFilesCommand")]
    public void ShowHydrationFiles()
    {
        _hydrationDialogService.ShowDialog(PromptExecution.HydrationFiles);
    }

    /// <summary>The prompt bar's open-file chip shows while the editor has a file open.</summary>
    public bool HasOpenEditorFile => !string.IsNullOrWhiteSpace(ActiveFilePath);

    public string AttachOpenFileText => HasOpenEditorFile ? "+ " + Path.GetFileName(ActiveFilePath) : string.Empty;

    public string AttachOpenFileToolTip => HasOpenEditorFile
        ? $"Attach {ActiveFilePath} from the editor (its selection only, when text is selected)."
        : string.Empty;

    private bool CanAttachOpenFile() => HasOpenEditorFile && PeripheralSync.IsConnected && PromptExecution.CanConfigurePrompt;

    /// <summary>Attaches the editor's open file, or its selection, as typed now (unsaved edits included).</summary>
    [GenCommand(nameof(CanAttachOpenFile), Name = "AttachOpenFileCommand")]
    public async Task AttachOpenFileAsync()
    {
        try
        {
            var editor = await PeripheralSync.Peripheral.GetActiveEditorContextAsync();
            var attachment = EditorFileAttachment.Create(editor, PeripheralSync.WorkspaceRootPath);
            if (attachment == null)
            {
                Status = "The editor has no open file with text to attach.";
                return;
            }

            PromptExecution.AddAttachment(attachment);
        }
        catch (Exception ex)
        {
            Status = $"Could not attach the open file: {ex.Message}";
        }
    }

    // Forwarded Diagnostics Console Properties
    public string DiagnosticsLog => Diagnostics.DiagnosticsLog;
    public bool IsLogViewSelected
    {
        get => Diagnostics.IsLogViewSelected;
        set => Diagnostics.IsLogViewSelected = value;
    }
    public bool IsRawPlanViewSelected
    {
        get => Diagnostics.IsRawPlanViewSelected;
        set => Diagnostics.IsRawPlanViewSelected = value;
    }

    public bool IsCompositionViewSelected
    {
        get => Diagnostics.IsCompositionViewSelected;
        set
        {
            Diagnostics.IsCompositionViewSelected = value;
            OnPropertyChanged();
        }
    }

    public PromptCompositionViewModel Composition => Diagnostics.Composition;

    /// <summary>The Context window card of the prompt bar.</summary>
    public ContextWindowViewModel ContextWindow { get; }

    public string DisplayedDiagnosticsText => Diagnostics.DisplayedDiagnosticsText;
    public ICommand ClearDiagnosticsLogCommand => Diagnostics.ClearDiagnosticsLogCommand;
    public ICommand CopyDiagnosticsLogCommand => Diagnostics.CopyDiagnosticsLogCommand;

    [GenProp]
    private string _title = "Contrepoint";

    [GenProp]
    [AlsoNotify(nameof(IsStatusError))]
    private string _status = "Initializing...";

    public bool IsStatusError => !string.IsNullOrEmpty(_status) &&
        (_status.StartsWith("Error", StringComparison.OrdinalIgnoreCase) ||
         _status.StartsWith("Failed", StringComparison.OrdinalIgnoreCase));

    [GenProp]
    private string _activeFilePath = string.Empty;

    /// <summary>
    /// The workspace tabs in display order (both shells build them in this order): architecture, staging graph, Linear
    /// Codex, composition, health, diagnostics. Architecture is first but hidden while <see cref="IsArchitectureDagEnabled"/>
    /// is off; the selection is saved by name (<see cref="WorkspaceTabNames"/>), never by position.
    /// </summary>
    public const int ArchitectureTabIndex = 0;
    public const int GraphTabIndex = 1;
    public const int CodexTabIndex = 2;
    private const int HealthTabIndex = 4;
    public const int LastWorkspaceTabIndex = 5;

    /// <summary>Saved names of the tabs, by index.</summary>
    public static readonly IReadOnlyList<string> WorkspaceTabNames = new[] { "Architecture", "Graph", "Codex", "Composition", "Health", "Diagnostics" };

    // The order an older build saved SelectedWorkspaceTabIndex in, to read a choice saved before tabs were named.
    private static readonly string[] LegacyWorkspaceTabOrder = { "Graph", "Codex", "Composition", "Health", "Diagnostics", "Architecture" };

    /// <summary>
    /// The tab <paramref name="settings"/> saved, as an index in today's order; a tab that is not available (Architecture
    /// while the switch is off, or an unknown name) falls back to the staging graph.
    /// </summary>
    public static int ResolveSavedWorkspaceTab(UserSettings settings)
    {
        string? name = settings.SelectedWorkspaceTab;
        if (string.IsNullOrWhiteSpace(name))
        {
            int legacy = settings.SelectedWorkspaceTabIndex;
            name = legacy >= 0 && legacy < LegacyWorkspaceTabOrder.Length ? LegacyWorkspaceTabOrder[legacy] : null;
        }

        int index = name == null ? -1 : IndexOfWorkspaceTab(name);
        return IsWorkspaceTabAvailable(index, settings.EnableArchitectureDag) ? index : GraphTabIndex;
    }

    private static int IndexOfWorkspaceTab(string name)
    {
        for (int i = 0; i < WorkspaceTabNames.Count; i++)
        {
            if (string.Equals(WorkspaceTabNames[i], name, StringComparison.OrdinalIgnoreCase)) return i;
        }
        return -1;
    }

    private static bool IsWorkspaceTabAvailable(int index, bool architectureEnabled) =>
        index >= (architectureEnabled ? ArchitectureTabIndex : GraphTabIndex) && index <= LastWorkspaceTabIndex;

    /// <summary>Master switch for the Architecture DAG tab and cross-tab chips.</summary>
    public bool IsArchitectureDagEnabled => _settings.Current.EnableArchitectureDag;

    /// <summary>Lazy-loaded Architecture DAG workspace tab ViewModel.</summary>
    public IArchTabCoordinator? Architecture { get; }

    [GenProp]
    private int _selectedWorkspaceTabIndex;

    partial void OnSelectedWorkspaceTabIndexChanged(int value)
    {
        if (!IsWorkspaceTabAvailable(value, IsArchitectureDagEnabled)) return;
        if (value == HealthTabIndex) _ = Health.RefreshHealthAsync();
        // The one EnsureLoadedAsync owner for both shells (the views only report whether the tab is shown, through
        // IsTabActive); the task never faults, failures show in the tab's status.
        if (value == ArchitectureTabIndex && IsArchitectureDagEnabled && Architecture != null) _ = Architecture.EnsureLoadedAsync();

        string name = WorkspaceTabNames[value];
        _ = _settings.UpdateIfChangedAsync(settings =>
        {
            if (string.Equals(settings.SelectedWorkspaceTab, name, StringComparison.Ordinal)) return false;
            settings.SelectedWorkspaceTab = name;
            return true;
        }, notify: true);
    }

    public IUserIntentRouter Intents { get; }

    private void OnCommandError(Exception ex)
    {
        Serilog.Log.Error(ex, "[Command] Unhandled exception in a UI command");
        Diagnostics.AppendLog($"[{DateTime.Now:HH:mm:ss}] [ERROR] [Command] {ex.GetType().Name}: {ex.Message}");
    }

    /// <summary>Checks applied plans for new errors and offers one follow-up fix task.</summary>
    public CorrectionPassService CorrectionPass { get; }

    // Revise on a change set runs its task again with the user's note; owned here so it lives with the window.
    private readonly ChangeSetRevisionService _revisions;

    /// <summary>The plan view (Plan prompts); created with the window so planning answers are saved from the start.</summary>
    public PlanViewModel Plan { get; }

    // Shows the plan in the staging graph and the Linear Codex at the right moments; owned here so it lives with the window.
    private readonly PlanGraphLink _planGraph;

    // Keeps the plan tabs' progress beads current; owned here so it lives with the window.
    private readonly PlanTabProgress _planTabProgress;

    public MainWindowViewModel(
        IUiDispatcher dispatcher,
        LlmServiceFactory llmFactory,
        IPeripheralSyncCoordinator peripheralSync,
        TokenBudgetViewModel tokenBudget,
        AgentConfigViewModel agentConfig,
        IStagingAreaCoordinator coordinator,
        ILinearManuscriptCoordinator linearManuscript,
        IInspectionFocusModal focusModal,
        PromptExecutionViewModel promptExecution,
        DiagnosticConsoleViewModel diagnostics,
        SystemHealthViewModel health,
        SessionHistoryViewModel history,
        ActiveArmingHudViewModel armingHud,
        IUserIntentRouter intents,
        ISettingsDialogService settingsDialogService,
        IHydrationFilesDialogService hydrationDialogService,
        CorrectionPassService correctionPass,
        ChangeSetRevisionService revisions,
        QuickAskLauncher quickAsk,
        PlanViewModel plan,
        PlanGraphLink planGraph,
        PlanTabProgress planTabProgress,
        ReadingPillViewModel readingPill,
        ProblemsPillViewModel problemsPill,
        ContextWindowViewModel contextWindow,
        UserSettingsManager settings,
        IArchTabCoordinator? architecture = null,
        HostAttachCoordinator? hostAttach = null,
        InAppEditorHosts? editorHosts = null,
        WonderBuild.Presentation.Licensing.LicenseService? license = null,
        LicenseReminderViewModel? licenseReminder = null,
        FirstStartQuickAdd? firstStartQuickAdd = null,
        NarrationNotice? narrationNotice = null)
    {
        _settings = settings ?? throw new ArgumentNullException(nameof(settings));
        ContextWindow = contextWindow ?? throw new ArgumentNullException(nameof(contextWindow));
        Architecture = architecture;
        _firstStartQuickAdd = firstStartQuickAdd;
        _license = license;
        LicenseReminder = licenseReminder;
        // Get a key on the reminder: the checkout opens in the browser and Settings › Licence here, ready for the key.
        if (licenseReminder != null) licenseReminder.LicenceTabRequested += () => _ = OpenSettingsOnAsync(SettingsTabNames.Licence);
        // Read without a working voice: Settings › Audio & Notifications. Not over an open Settings, whose edits it would drop.
        if (narrationNotice != null)
        {
            narrationNotice.AudioTabRequested += () =>
            {
                if (_openSettingsCount == 0) _ = OpenSettingsOnAsync(SettingsTabNames.Audio);
            };
        }
        _hostAttach = hostAttach;
        _editorHosts = editorHosts;
        ReadingPill = readingPill ?? throw new ArgumentNullException(nameof(readingPill));
        ProblemsPill = problemsPill ?? throw new ArgumentNullException(nameof(problemsPill));
        _planGraph = planGraph ?? throw new ArgumentNullException(nameof(planGraph));
        _planTabProgress = planTabProgress ?? throw new ArgumentNullException(nameof(planTabProgress));
        CorrectionPass = correctionPass ?? throw new ArgumentNullException(nameof(correctionPass));
        _revisions = revisions ?? throw new ArgumentNullException(nameof(revisions));
        _quickAsk = quickAsk ?? throw new ArgumentNullException(nameof(quickAsk));
        Plan = plan ?? throw new ArgumentNullException(nameof(plan));
        _dispatcher = dispatcher ?? throw new ArgumentNullException(nameof(dispatcher));
        _llmFactory = llmFactory ?? throw new ArgumentNullException(nameof(llmFactory));
        _settingsDialogService = settingsDialogService ?? throw new ArgumentNullException(nameof(settingsDialogService));
        _hydrationDialogService = hydrationDialogService ?? throw new ArgumentNullException(nameof(hydrationDialogService));
        PeripheralSync = peripheralSync ?? throw new ArgumentNullException(nameof(peripheralSync));
        TokenBudget = tokenBudget ?? throw new ArgumentNullException(nameof(tokenBudget));
        AgentConfig = agentConfig ?? throw new ArgumentNullException(nameof(agentConfig));
        Staging = coordinator ?? throw new ArgumentNullException(nameof(coordinator));
        LinearManuscript = linearManuscript ?? throw new ArgumentNullException(nameof(linearManuscript));
        FocusModal = focusModal ?? throw new ArgumentNullException(nameof(focusModal));
        PromptExecution = promptExecution ?? throw new ArgumentNullException(nameof(promptExecution));
        Diagnostics = diagnostics ?? throw new ArgumentNullException(nameof(diagnostics));
        CommandErrors.UnhandledError = OnCommandError;
        Health = health ?? throw new ArgumentNullException(nameof(health));
        History = history ?? throw new ArgumentNullException(nameof(history));
        Health.TaskNavigationAvailable = History.CanOpenTaskFromHistory;
        ArmingHud = armingHud ?? throw new ArgumentNullException(nameof(armingHud));
        Intents = intents ?? throw new ArgumentNullException(nameof(intents));

        PeripheralSync.PropertyChanged += OnPeripheralSyncPropertyChanged;
        Staging.StatusReported += OnStagingStatusReported;
        Staging.MutationFocusRequested += EnterFocusModeFor;
        Staging.PlanTaskFocusRequested += OnPlanTaskFocusRequested;
        Staging.HydrationFilesRequested += OnStagingHydrationFilesRequested;
        PromptExecution.StatusUpdated += OnPromptStatusUpdated;
        History.StatusReported += OnHistoryStatusReported;
        if (Composition.Journal is { } journal) journal.PropertyChanged += OnJournalPropertyChanged;
        PromptExecution.TaskFinished += OnPromptTaskFinished;
        ArmingHud.PropertyChanged += OnArmingHudPropertyChanged;
        FocusModal.PropertyChanged += OnFocusModalPropertyChanged;
        PromptExecution.PropertyChanged += OnPromptExecutionPropertyChanged;
        Diagnostics.PropertyChanged += OnDiagnosticsPropertyChanged;
        History.PropertyChanged += OnHistoryPropertyChanged;
        Health.OpenTaskRequested += OnHealthTaskOpenRequested;
        AgentConfig.ActiveProfileChanged += OnActiveProfileChanged;

        _selectedWorkspaceTabIndex = ResolveSavedWorkspaceTab(_settings.Current);
        // Health / Architecture refresh only when shown; a restored tab bypasses OnSelectedWorkspaceTabIndexChanged.
        if (_selectedWorkspaceTabIndex == HealthTabIndex) _ = Health.RefreshHealthAsync();
        if (_selectedWorkspaceTabIndex == ArchitectureTabIndex && IsArchitectureDagEnabled && Architecture != null) _ = Architecture.EnsureLoadedAsync();
        if (Architecture != null)
        {
            Architecture.ActivationRequested += OnArchitectureActivationRequested;
            Architecture.JumpToStagingRequested += OnArchitectureJumpToStagingRequested;
        }
        Staging.ChangeSetSettled += OnStagingChangeSetSettled;
        Staging.SelectedSessionChanged += OnStagingSelectedSessionChanged;
        Plan.PlanOpened += OnPlanOpened;
        _architectureDagEnabled = _settings.Current.EnableArchitectureDag;
        _settings.SettingsChanged += OnSettingsChanged;
    }

    /// <summary>The Architecture switch as of the last settings change; its overlays are recomputed only when it flips.</summary>
    private bool _architectureDagEnabled;

    [GenCommand(Name = "ResetRuntimeTokensCommand")]
    private void ResetRuntimeTokens() => TokenBudget.ResetRuntimeTotals();

    // Moves the Brain between editor windows (docs/hands-protocol.md, "Control pipe"); owned here so it lives with the window.
    private readonly HostAttachCoordinator? _hostAttach;
    private readonly InAppEditorHosts? _editorHosts;

    // Quick Ask (docs/quick-ask.md): a question on the side, opened here and from the staging area's requests.
    private readonly QuickAskLauncher _quickAsk;

    /// <summary>Opens Quick Ask with no change in context (the toolbar button, Ctrl+Shift+Q).</summary>
    [GenCommand(Name = "OpenQuickAskCommand")]
    private Task OpenQuickAskAsync() => _quickAsk.OpenAsync(QuickAskSubject.Nothing);

    [GenCommand(Name = "OpenSettingsCommand")]
    private Task OpenSettingsAsync() => OpenSettingsOnAsync(null);

    private int _openSettingsCount;

    /// <summary>Opens Settings and, once it closed after a Save, takes up the saved settings.</summary>
    private async Task OpenSettingsOnAsync(string? startTab)
    {
        _openSettingsCount++;
        try
        {
            if (await _settingsDialogService.ShowDialogAsync(startTab) != true) return;
            AgentConfig.RefreshFromSettings();
            UpdateStatusFromCurrentClient();
            _ = History.RefreshTaskTabsAsync();
        }
        catch (Exception ex)
        {
            Serilog.Log.Error(ex, "[MainWindowViewModel] Settings could not be opened or its changes taken up.");
        }
        finally
        {
            _openSettingsCount--;
        }
    }

    // First start (no profile yet): offers Quick add once the window is up; null where it is not registered (tests).
    private readonly FirstStartQuickAdd? _firstStartQuickAdd;

    /// <summary>
    /// With no profile in the settings, shows Quick add and takes up the profile it saved. Never under --self-test,
    /// which has nobody to answer a dialog.
    /// </summary>
    private async Task OfferFirstStartQuickAddAsync()
    {
        if (_firstStartQuickAdd == null || WonderBuild.Core.Configuration.BrainLaunchOptions.Current.IsSelfTest) return;
        try
        {
            if (!await _firstStartQuickAdd.OfferWhenNoProfilesAsync()) return;
            await _dispatcher.InvokeAsync(() =>
            {
                AgentConfig.RefreshFromSettings();
                UpdateStatusFromCurrentClient();
                if (_firstStartQuickAdd.KeyError is { } keyError)
                    Status = $"The model was added, but its API key was not saved: {keyError} Enter it in Settings.";
            });
        }
        catch (Exception ex)
        {
            Serilog.Log.Error(ex, "[MainWindowViewModel] Quick add at first start failed.");
        }
    }

    public async Task InitializeAsync()
    {
        await _dispatcher.InvokeAsync(() => Status = "Initializing...");

        var args = WonderBuild.Core.Configuration.BrainLaunchOptions.CommandLine;
        bool simulateHands = args.Any(a => string.Equals(a, "--simulate-hands", StringComparison.OrdinalIgnoreCase));

        if (simulateHands)
        {
            try
            {
                _simulatedHandsServer = new SimulatedHandsServer();
                await _simulatedHandsServer.StartAsync();
            }
            catch (Exception ex)
            {
                Serilog.Log.Warning(ex, "[MainWindowViewModel] Failed to start SimulatedHandsServer.");
            }
        }

        try
        {
            await Task.Run(async () =>
            {
                // Only the simulated editor still serves the Hands pipe itself (the 1.0.2 way): editors since 1.0.3 connect to
                // the editor pipe below, so no start waits 2.5 s for an editor that is not coming, and the editor that
                // started the app connects before the history loads (fixes-1.1.0, item 17).
                if (simulateHands)
                {
                    try
                    {
                        await PeripheralSync.StartAsync(timeoutMs: 2500);
                    }
                    catch (Exception ex)
                    {
                        Serilog.Log.Warning(ex, "[MainWindowViewModel] PeripheralSync startup warning.");
                    }
                    StartupTimeline.Mark("PeripheralSync.StartAsync");
                }

                // From here an editor window can find this Brain and ask for it.
                var launch = WonderBuild.Core.Configuration.BrainLaunchOptions.Current;
                _hostAttach?.Start(WonderBuild.Core.Ipc.BrainControlProtocol.ControlPipeName(launch.ProfileRoot, launch.HandsPipeName));
                // Thin editor plugins (Neovim) connect to the Hands host inside the app; their sessions go through the
                // same attach rules. Each profile watches its own WSL discovery folder, as it serves its own pipe.
                if (_hostAttach != null && _editorHosts != null)
                {
                    // An editor the app asks to open a folder drops and comes back on it: that drop is no lost connection.
                    if (PeripheralSync is IHostSwitchTarget switchTarget)
                    {
                        _editorHosts.ReopenExpected += pipe => switchTarget.ExpectReopen(pipe, ExpectedReopens.Window);
                    }
                    // A question answered after its window went (the folder closed meanwhile) does not dial its pipe.
                    _hostAttach.IsWindowGone = _editorHosts.IsSessionGone;
                    string editorPipe = WonderBuild.Hands.Host.Remote.EditorProtocol.PipeName(launch.ProfileRoot, launch.HandsPipeName);
                    _editorHosts.Start(
                        editorPipe,
                        _hostAttach.RequestAttach,
                        wslFolder: WonderBuild.Hands.Host.Remote.WslEditorDiscovery.FolderFor(launch.ProfileRoot),
                        // Windows: plugins check the pipe is this app's by the token in this file (same profile folder rule).
                        pipeTokenFile: WonderBuild.Hands.Host.Remote.EditorPipeToken.FileFor(launch.ProfileRoot, editorPipe));
                }

                await _llmFactory.InitializeFromSettingsAsync();
                StartupTimeline.Mark("LLM factory initialized");
                await History.InitializeAsync();
                StartupTimeline.Mark("History.InitializeAsync");

                // Without a key, a key-benefit theme left in the settings (the old default, a removed key) goes back
                // to the free one before the window settles on it.
                if (_license != null)
                {
                    try
                    {
                        await _license.EnforceKeyBenefitsAsync();
                    }
                    catch (Exception ex)
                    {
                        Serilog.Log.Warning(ex, "[MainWindowViewModel] Key benefits could not be checked at startup.");
                    }
                }
            });
        }
        catch (Exception ex)
        {
            Serilog.Log.Error(ex, "[MainWindowViewModel] Background initialization failed.");
            await _dispatcher.InvokeAsync(() => Status = $"Startup warning: {ex.Message}");
        }

        await _dispatcher.InvokeAsync(() =>
        {
            try
            {
                AgentConfig.RefreshFromSettings();
            }
            catch (Exception ex)
            {
                Serilog.Log.Error(ex, "[MainWindowViewModel] Failed to refresh agent settings.");
            }

            if (!PeripheralSync.IsConnected && (string.IsNullOrEmpty(Status) || Status == "Initializing..."))
            {
                UpdateStatusFromCurrentClient();
            }

            if (History.IsEphemeralFallback)
            {
                Status = History.IsUnreadable
                    ? "The history could not be opened; nothing from this run is kept."
                    : $"Database locked ({History.FallbackReason ?? "another instance running"}). Running in ephemeral mode.";
            }

            _startupPrompt = UserPrompt ?? string.Empty;
        });
        // The first run already follows what was pinned on the map, whether or not its tab is opened.
        if (Architecture != null) await Architecture.FollowStoredMapAsync();
        StartupTimeline.Mark("InitializeAsync done");

        // Not awaited: startup is done, and the dialog stays up for as long as the user takes.
        _ = _dispatcher.InvokeAsync(() => { _ = OfferFirstStartQuickAddAsync(); });
    }

    public bool HandleIntent(UserIntentAction action) => Intents.TryExecuteIntent(action);

    private string _startupPrompt = string.Empty;

    public bool ShouldConfirmClose()
    {
        if (PromptExecution.IsGenerating)
        {
            return true;
        }

        if (PromptExecution.HasExecutedPrompt)
        {
            return true;
        }

        if (!string.IsNullOrWhiteSpace(UserPrompt) && !string.Equals(UserPrompt, _startupPrompt, StringComparison.Ordinal))
        {
            return true;
        }

        return false;
    }

    private void OnActiveProfileChanged()
    {
        UpdateStatusFromCurrentClient();
        var profile = AgentConfig.GetActiveProfileConfig();
        TokenBudget.RefreshContextLimitDisplay(profile?.ContextWindow ?? 16384, profile?.ProfileName);
    }

    private void UpdateStatusFromCurrentClient()
    {
        var client = _llmFactory.Current;
        Status = client != null
            ? $"Ready | Active: {AgentConfig.SelectedProfileName} ({client.DefaultModel})"
            : "Connected | No agent profiles configured.";
    }

    public void EnterFocusModeFor(IMutationVertexProjection vertex)
    {
        FocusModal.EnterFocusModeFor(vertex);
    }

    private void OnPeripheralSyncPropertyChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(IPeripheralSyncCoordinator.ConnectionStatus))
        {
            Status = PeripheralSync.ConnectionStatus;
            if (!PeripheralSync.IsConnected && !PeripheralSync.ConnectionStatus.StartsWith("Attempting", StringComparison.OrdinalIgnoreCase))
            {
                Title = "Contrepoint";
            }
            RaiseCommandStates();
        }
        else if (e.PropertyName == nameof(IPeripheralSyncCoordinator.ActiveFilePath))
        {
            ActiveFilePath = PeripheralSync.ActiveFilePath;
            var fileName = !string.IsNullOrEmpty(ActiveFilePath) ? Path.GetFileName(ActiveFilePath) : "None";
            Title = $"Contrepoint - Synced: {fileName}";
            Status = $"Active File: {fileName} (v{PeripheralSync.ActiveFileVersion})";
            OnPropertyChanged(nameof(HasOpenEditorFile));
            OnPropertyChanged(nameof(AttachOpenFileText));
            OnPropertyChanged(nameof(AttachOpenFileToolTip));
            RaiseCommandStates();
        }
    }

    private void OnStagingHydrationFilesRequested(IReadOnlyList<string> files) =>
        _hydrationDialogService.ShowDialog(files is { Count: > 0 } ? files : PromptExecution.HydrationFiles);
    private void OnStagingStatusReported(string statusMsg) => Status = statusMsg;
    private void OnPromptStatusUpdated(string statusMsg) => Status = statusMsg;
    private void OnHistoryStatusReported(string statusMsg) => _dispatcher.Invoke(() => Status = statusMsg);

    /// <summary>Compact Journal can start from the Tools menu, away from its tab: its progress and result also show in the prompt's status.</summary>
    private void OnJournalPropertyChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(JournalCompactionViewModel.StatusText)
            && sender is JournalCompactionViewModel { StatusText: { Length: > 0 } text })
        {
            Status = text;
        }
    }
    private void OnPromptTaskFinished(WonderBuild.Core.Models.TaskCompletionInfo completionInfo)
    {
        _ = Health.RefreshHealthAsync();
        Architecture?.RefreshOverlaysAndStagingChips();
    }

    private void OnStagingChangeSetSettled()
    {
        if (IsArchitectureDagEnabled && Architecture != null)
        {
            _ = Architecture.RefreshAsync();
        }
    }

    private void OnStagingSelectedSessionChanged() => Architecture?.RefreshOverlaysAndStagingChips();

    private void OnArchitectureActivationRequested() => _dispatcher.Invoke(() =>
    {
        if (IsArchitectureDagEnabled)
        {
            SelectedWorkspaceTabIndex = ArchitectureTabIndex;
        }
    });

    private void OnArchitectureJumpToStagingRequested() => _dispatcher.Invoke(() =>
    {
        SelectedWorkspaceTabIndex = GraphTabIndex;
    });

    private void OnHistoryPropertyChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(SessionHistoryViewModel.CanOpenTaskFromHistory))
        {
            Health.TaskNavigationAvailable = History.CanOpenTaskFromHistory;
        }
        if (SelectedWorkspaceTabIndex == HealthTabIndex && e.PropertyName == nameof(SessionHistoryViewModel.SelectedSession))
        {
            _ = Health.RefreshHealthAsync();
        }
    }

    private async void OnHealthTaskOpenRequested(Guid taskId)
    {
        if (_healthNavigationLifetime is not { } lifetime || SelectedWorkspaceTabIndex != HealthTabIndex) return;
        if (Interlocked.CompareExchange(ref _openingHealthTask, 1, 0) != 0) return;
        var ct = CancellationToken.None;
        try
        {
            ct = lifetime.Token;
            bool opened = await History.OpenTaskFromHistoryAsync(taskId, ct);
            await _dispatcher.InvokeAsync(() =>
            {
                if (ct.IsCancellationRequested || SelectedWorkspaceTabIndex != HealthTabIndex) return;
                if (opened) SelectedWorkspaceTabIndex = GraphTabIndex;
                else Status = "Could not open the selected task run.";
            });
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
        }
        catch (Exception ex)
        {
            Serilog.Log.Error(ex, "[Health] Failed to open task {TaskId}", taskId);
        }
        finally
        {
            Volatile.Write(ref _openingHealthTask, 0);
        }
    }

    private void OnFocusModalPropertyChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(IInspectionFocusModal.IsFocusModeActive))
        {
            OnPropertyChanged(nameof(IsFocusModeActive));
        }
        else if (e.PropertyName == nameof(IInspectionFocusModal.InspectionFocusMutation))
        {
            OnPropertyChanged(nameof(InspectionFocusMutation));
        }
    }

    private void OnPromptExecutionPropertyChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(PromptExecutionViewModel.AgentResponse))
        {
            OnPropertyChanged(nameof(AgentResponse));
            Diagnostics.NotifyAgentResponseChanged();
        }
        else if (e.PropertyName == nameof(PromptExecutionViewModel.IsGenerating))
        {
            OnPropertyChanged(nameof(IsGenerating));
        }
        else if (e.PropertyName == nameof(PromptExecutionViewModel.IsWorking))
        {
            OnPropertyChanged(nameof(IsWorking));
        }
        else if (e.PropertyName is nameof(PromptExecutionViewModel.CanConfigurePrompt) or nameof(PromptExecutionViewModel.CanSendPrompt)
            or nameof(PromptExecutionViewModel.CanCancelGeneration))
        {
            OnPropertyChanged(e.PropertyName);
            if (e.PropertyName == nameof(PromptExecutionViewModel.CanConfigurePrompt)) RaiseCommandStates();
        }
        else if (e.PropertyName == nameof(PromptExecutionViewModel.UserPrompt))
        {
            OnPropertyChanged(nameof(UserPrompt));
            AgentConfig.ArchScope.UpdateArchPinSuggestions(PromptExecution.UserPrompt);
        }
        else if (e.PropertyName == nameof(PromptExecutionViewModel.HasAttachments))
        {
            OnPropertyChanged(nameof(HasAttachments));
        }
        else if (e.PropertyName == nameof(PromptExecutionViewModel.PassAttachmentsToDiscovery))
        {
            OnPropertyChanged(nameof(PassAttachmentsToDiscovery));
        }
        else if (e.PropertyName == nameof(PromptExecutionViewModel.PassAttachmentsToCodeGen))
        {
            OnPropertyChanged(nameof(PassAttachmentsToCodeGen));
        }
        else if (e.PropertyName == nameof(PromptExecutionViewModel.ActivePhaseLabel))
        {
            OnPropertyChanged(nameof(ActivePhaseLabel));
        }
        else if (e.PropertyName == nameof(PromptExecutionViewModel.HasHydrationFiles))
        {
            OnPropertyChanged(nameof(HasHydrationFiles));
            OnPropertyChanged(nameof(CanShowHydrationFiles));
            RaiseCommandStates();
        }
        else if (e.PropertyName == nameof(PromptExecutionViewModel.HydrationFiles))
        {
            OnPropertyChanged(nameof(HydrationFiles));
        }
        else if (e.PropertyName == nameof(PromptExecutionViewModel.HydrationFilesButtonText))
        {
            OnPropertyChanged(nameof(HydrationFilesButtonText));
        }
    }

    private void OnDiagnosticsPropertyChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(DiagnosticConsoleViewModel.DiagnosticsLog))
        {
            OnPropertyChanged(nameof(DiagnosticsLog));
        }
        else if (e.PropertyName == nameof(DiagnosticConsoleViewModel.IsLogViewSelected))
        {
            OnPropertyChanged(nameof(IsLogViewSelected));
            OnPropertyChanged(nameof(IsRawPlanViewSelected));
        }
        else if (e.PropertyName == nameof(DiagnosticConsoleViewModel.DisplayedDiagnosticsText))
        {
            OnPropertyChanged(nameof(DisplayedDiagnosticsText));
        }
    }

    private void OnArmingHudPropertyChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(ActiveArmingHudViewModel.IsArmed))
        {
            OnPropertyChanged(nameof(IsArmed));
        }
    }

    /// <summary>A planned task's node was opened in the graph: its editor shows over the graph.</summary>
    private void OnPlanTaskFocusRequested(IPlanTaskNode task) => _dispatcher.Invoke(() => Plan.Editor.Open(task));

    /// <summary>A new draft or a plan opened from history comes to the front.</summary>
    private void OnPlanOpened() => _dispatcher.Invoke(() =>
    {
        // The plan shows in the graph and the Linear Codex; from any other tab, go to the graph.
        if (SelectedWorkspaceTabIndex is not (GraphTabIndex or CodexTabIndex)) SelectedWorkspaceTabIndex = GraphTabIndex;
    });

    private void OnSettingsChanged(UserSettings settings)
    {
        _dispatcher.Invoke(() =>
        {
            OnPropertyChanged(nameof(IsArchitectureDagEnabled));
            AgentConfig.RefreshFromSettings();
            Plan.RefreshFromSettings();
            // Leave a tab that is no longer available (Architecture, when its switch is turned off) for the saved one.
            // INVARIANT: never follow the saved tab otherwise. Every tab change saves the tab in the background and every
            // save raises this event; a save that lands after a newer click (two quick clicks, or any other setting saved
            // mid-switch) would carry the older tab back, its own save would carry the newer one back, and the tabs
            // switched between the two forever.
            if (!IsWorkspaceTabAvailable(SelectedWorkspaceTabIndex, settings.EnableArchitectureDag))
            {
                SelectedWorkspaceTabIndex = ResolveSavedWorkspaceTab(settings);
            }
            // The projection reads no other setting and its colors do not follow the theme: recomputing the overlays on
            // every save cost up to 50 ms and rebuilt the architecture graph.
            bool dagChanged = settings.EnableArchitectureDag != _architectureDagEnabled;
            _architectureDagEnabled = settings.EnableArchitectureDag;
            if (dagChanged) Architecture?.RefreshOverlaysAndStagingChips();
            if (dagChanged && _architectureDagEnabled) _ = Architecture?.FollowStoredMapAsync();
            OnPropertyChanged(nameof(AreVisualEffectsEnabled));
        });
    }

    public async ValueTask DisposeAsync()
    {
        using var healthNavigationLifetime = Interlocked.Exchange(ref _healthNavigationLifetime, null);
        healthNavigationLifetime?.Cancel();
        await Plan.FlushAsync(); // a draft edit made just before closing is still waiting to be saved

        PeripheralSync.PropertyChanged -= OnPeripheralSyncPropertyChanged;
        Staging.StatusReported -= OnStagingStatusReported;
        Staging.MutationFocusRequested -= EnterFocusModeFor;
        Staging.PlanTaskFocusRequested -= OnPlanTaskFocusRequested;
        Staging.HydrationFilesRequested -= OnStagingHydrationFilesRequested;
        PromptExecution.StatusUpdated -= OnPromptStatusUpdated;
        History.StatusReported -= OnHistoryStatusReported;
        if (Composition.Journal is { } journal) journal.PropertyChanged -= OnJournalPropertyChanged;
        PromptExecution.TaskFinished -= OnPromptTaskFinished;
        ArmingHud.PropertyChanged -= OnArmingHudPropertyChanged;
        FocusModal.PropertyChanged -= OnFocusModalPropertyChanged;
        PromptExecution.PropertyChanged -= OnPromptExecutionPropertyChanged;
        Diagnostics.PropertyChanged -= OnDiagnosticsPropertyChanged;
        History.PropertyChanged -= OnHistoryPropertyChanged;
        Health.OpenTaskRequested -= OnHealthTaskOpenRequested;
        AgentConfig.ActiveProfileChanged -= OnActiveProfileChanged;
        _settings.SettingsChanged -= OnSettingsChanged;
        Plan.PlanOpened -= OnPlanOpened;
        Staging.ChangeSetSettled -= OnStagingChangeSetSettled;
        Staging.SelectedSessionChanged -= OnStagingSelectedSessionChanged;
        if (Architecture != null)
        {
            Architecture.ActivationRequested -= OnArchitectureActivationRequested;
            Architecture.JumpToStagingRequested -= OnArchitectureJumpToStagingRequested;
            Architecture.Dispose();
        }
        _planGraph.Dispose();
        _planTabProgress.Dispose();
        _revisions.Dispose();
        _quickAsk.Dispose();

        ArmingHud.Dispose();
        FocusModal.Unbind();
        PromptExecution.Dispose();
        if (CommandErrors.UnhandledError == OnCommandError) CommandErrors.UnhandledError = null;
        LinearManuscript.Dispose();
        Health.Dispose();

        await History.DisposeAsync();
        Diagnostics.Dispose(); // after history: a run still being saved reads its log from here
        if (_editorHosts != null) await _editorHosts.DisposeAsync();
        if (_hostAttach != null) await _hostAttach.DisposeAsync();
        await PeripheralSync.DisposeAsync();

        if (_simulatedHandsServer != null)
        {
            await _simulatedHandsServer.DisposeAsync();
            _simulatedHandsServer = null;
        }
    }
}
