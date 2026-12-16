using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Godot;
using Microsoft.Extensions.DependencyInjection;
using Serilog;
using WonderBuild.Brain.Godot.Adapters;
using WonderBuild.Brain.Godot.Common;
using WonderBuild.Brain.Godot.Effects;
using WonderBuild.Brain.Godot.Themes;
using WonderBuild.Brain.Godot.Views.Components;
using WonderBuild.Core.Audio;
using WonderBuild.Core.Configuration;
using WonderBuild.Core.Ipc;
using WonderBuild.Core.Logging;
using WonderBuild.Persistence.LiteDb;
using WonderBuild.Presentation;
using WonderBuild.Presentation.Abstractions;
using WonderBuild.Presentation.Common.Abstractions;
using WonderBuild.Presentation.Common.Interop;
using WonderBuild.Presentation.Services;
using WonderBuild.Presentation.Architecture;
using WonderBuild.Presentation.Staging;
using WonderBuild.Presentation.Staging.ViewModels.Components;
using WonderBuild.Presentation.Staging.ViewModels.Manuscript;
using WonderBuild.Presentation.ViewModels;
using WonderBuild.Presentation.ViewModels.Components;

namespace WonderBuild.Brain.Godot.Views;

/// <summary>
/// Root Godot scene composition node &amp; Dependency Injection bootstrapper for WonderBuild Brain.
/// Analogous to WPF's App + MainWindow, orchestrating all views, overlays, keyboard shortcuts, and lifecycle teardown.
/// </summary>
[GlobalClass]
public partial class BrainGodotRoot : Control
{
    private readonly List<Action> _uiTeardowns = new();
    private readonly CancellationTokenSource _lifetime = new();
    private GodotFontSizes _fontSizes = null!;
    private GodotCheckBoxTheme _checkBoxTheme = null!;
    private GodotTooltipTheme _tooltipTheme = null!;
    private ServiceProvider? _serviceProvider;
    private MainWindowViewModel? _viewModel;
    private SessionHistoryViewModel? _subscribedHistory;
    private IGraphThemeService? _themeService;
    private Action<UserSettings>? _settingsChangedHandler;
    private Action<CelestialGraphTheme>? _shellThemeChangedHandler;
    private bool _suppressTabCallback;
    private CelestialGraphTheme? _shellTheme;
    private float _displayScale = 1f;
    private const int MinimumWindowWidth = 800;  // UI units, as WPF's MinWidth: the header row fits without cutting
    private const int MinimumWindowHeight = 600; // UI units, as WPF's MinHeight: the map stays usable over the prompt bar
    private bool _closing;

    // Main Layout Views
    [Export] private ColorRect _shellBackground = null!;
    [Export] private SessionBarViewNode _sessionBar = null!;
    [Export] private TaskStripViewNode _taskStrip = null!;
    [Export] private PanelContainer _historicalBanner = null!;
    [Export] private Button _returnToLatestBtn = null!;
    [Export] private TabContainer _workspaceTabs = null!;
    [Export] private StagingGraphViewNode _stagingGraphView = null!;
    [Export] private LinearManuscriptViewNode _linearManuscriptView = null!;
    [Export] private PromptCompositionViewNode _promptCompositionView = null!;
    [Export] private Control _diagnosticsPage = null!;
    [Export] private ActiveArmingHudViewNode _activeArmingHudView = null!;
    [Export] private PromptBarViewNode _promptBarView = null!;

    // Modal Overlays & Services
    [Export] private FocusSpotlightModalViewNode _focusSpotlightModal = null!;
    private SettingsModalViewNode? _settingsModal;
    private DiagnosticsConsoleViewNode? _diagnosticsConsoleView;
    [Export] private HydrationFilesModalViewNode _hydrationModal = null!;
    [Export] private ConfirmationDialog _confirmationDialog = null!;
    [Export] private ConfirmationDialog _instanceConflictDialog = null!;
    [Export] private GodotAudioPlayer _audioPlayerNode = null!;
    private ScrollContainer? _healthPage;
    private HealthViewNode? _healthView;
    private Control? _architecturePage;
    private ArchitectureTabViewNode? _architectureView;
    private PlanTaskEditorModalNode? _planEditor;
    private LogAnalysisModalViewNode? _logAnalysisModal;
    private ModelBenchmarkModalViewNode? _benchmarkModal;
    private CommitDialogModalViewNode? _commitDialogModal;
    private QuickAddModelModalNode? _quickAddModal;
    private SessionManagerModalViewNode? _sessionManagerModal;
    private QuickAskPanelNode? _quickAskPanel;
    private ReadingPillViewNode? _readingPill;
    private PromptDialogModalNode _promptDialog = null!;
    private IBrainInstanceLock? _instanceLock;
    private WindowsWindowPlacement? _windowPlacement;

    public MainWindowViewModel? ViewModel => _viewModel;

    public override void _EnterTree()
    {
        // Registered when the assembly loaded (GodotLaunchArguments); this only retries one that failed there.
        GodotLaunchArguments.Use();
        // First code of the app to read the launch options (the settings read them for the profile root).
        if (!TryReadLaunchOptions()) return;
        var settings = UserSettingsManager.Instance.Current;
        WpfColors.ApplyTheme(settings.GraphTheme);
        _fontSizes = new GodotFontSizes(this, settings);
        _checkBoxTheme = new GodotCheckBoxTheme(this);
        _tooltipTheme = new GodotTooltipTheme(this);
    }

    public override void _Notification(int what)
    {
        if (what == NotificationApplicationFocusIn && _viewModel?.IsFocusModeActive == true)
        {
            _serviceProvider?.GetService<ICueSoundPlayer>().PlayIfEnabled(UserSettingsManager.Instance.Current, CueSound.FocusReturn);
        }
        else if (what == NotificationWMDpiChange && IsInsideTree())
        {
            // Moved to a screen with another display scaling: rescale the UI and the window with it, as WPF does.
            ApplyDisplayScale(GetWindow(), initial: false);
        }
    }

    /// <summary>
    /// Run from source, Godot loads this assembly from memory, so BuildInfo cannot see its file; point it at the C# build
    /// output Godot runs (an export has no such folder and keeps its Release build stamp).
    /// </summary>
    private static void UseSourceBuildForBuildDate()
    {
        string built = ProjectSettings.GlobalizePath($"res://.godot/mono/temp/bin/Debug/{typeof(BrainGodotRoot).Assembly.GetName().Name}.dll");
        if (System.IO.File.Exists(built)) WonderBuild.Core.BuildInfo.AppAssemblyFile = built;
    }

    private MainThreadStallWatchdog? _stallWatchdog;

    public override void _Ready()
    {
        if (_launchOptionsInvalid) return; // reported and quitting (TryReadLaunchOptions)
        ShellInputGate.SetSource(AreShellShortcutsBlocked);
        var launchOptions = BrainLaunchOptions.Current;
        if (launchOptions.ProfileRoot is { } profileRoot)
        {
            AppLogger.OverrideLogPath = System.IO.Path.Combine(profileRoot, "Logs");
        }
        UseSourceBuildForBuildDate();
        AppLogger.Initialize();
        HookUnhandledExceptionLogging();
        string adapter = RenderingServer.GetVideoAdapterName();
        Serilog.Log.Information("Godot {GodotVersion}, display {DisplayServer}, rendering {Rendering}, adapter {Adapter}",
            Engine.GetVersionInfo()["string"].AsString(), DisplayServer.GetName(), RenderingServer.GetCurrentRenderingDriverName(), adapter);
        WonderBuild.Presentation.Common.VisualEffects.ReportRenderer(adapter);
        if (WonderBuild.Presentation.Common.VisualEffects.SoftwareRendering)
        {
            Serilog.Log.Information("Software rendering ({Adapter}): visual effects are off, since each shader would pause the app the first time it is drawn.", adapter);
        }
        StartupTimeline.Start();
        _stallWatchdog = new MainThreadStallWatchdog();
        // LiteDB's one-time cost (library load, type mappings, engine code) on a worker, before the real open needs it.
        _ = Task.Run(LiteDbSessionRepository.WarmUp);
        // The tools' schema code, so registering them while the prompts load is cheap.
        _ = Task.Run(WonderBuild.Core.Orchestration.Schemas.OrchestrationToolInitializer.WarmUp);
        if (launchOptions.IsSelfTest)
        {
            // Headless, the button under the virtual cursor opens its tooltip, and a tooltip shown at exit makes Godot
            // print two disconnect errors on Linux and macOS. The self-test checks start-up and the key store, never input.
            GetViewport().GuiDisableInput = true;
        }
        ConfigureWindowResizeAndReflow();
        GodotGlobalTextContextMenu.Initialize(this);

        ValidateAndWireExportedNodes();
        ShowStartupSplash();
        // Low-processor mode draws only on change; this caps how often idle animations cause a change.
        AddChild(new GodotFrameBudget());
        _ = StartAsync(launchOptions, _lifetime.Token);
    }

    private const int LaunchOptionsInvalidExitCode = 1; // as WPF (App.OnStartup)
    private static bool _unhandledExceptionLoggingHooked;
    private bool _launchOptionsInvalid;

    /// <summary>
    /// Reads <see cref="BrainLaunchOptions.Current"/>; on bad launch arguments or environment (ArgumentException) logs it
    /// as fatal to the default log folder, tells the user (not on an unattended run) and quits with exit code 1, as WPF does.
    /// Without this the exception reached Godot, which printed it and opened the window unwired, with no log file.
    /// </summary>
    private bool TryReadLaunchOptions()
    {
        try
        {
            _ = BrainLaunchOptions.Current;
            return true;
        }
        catch (ArgumentException ex)
        {
            _launchOptionsInvalid = true;
            try
            {
                AppLogger.Initialize();
                Log.Fatal(ex, "Fatal application crash intercepted from {Source}", "Launch arguments");
                AppLogger.Shutdown();
            }
            catch (Exception logEx)
            {
                GD.PrintErr($"The log could not be written: {logEx.Message}");
            }

            GD.PrintErr($"STARTUP FAILED: {ex.Message}");
            if (!LooksUnattended()) OS.Alert($"{ex.Message}\n\nLogs: {AppLogger.LogPath}", "Contrepoint – invalid launch arguments");
            QuitApp(LaunchOptionsInvalidExitCode);
            return false;
        }
    }

    /// <summary>
    /// The options could not be parsed, so <see cref="BrainLaunchOptions.IsUnattended"/> is unknown: any unattended sign
    /// (WB_UNATTENDED set to anything but 0, or a self-test argument) counts, so no alert waits for a click nobody gives.
    /// </summary>
    private static bool LooksUnattended()
    {
        string? unattended = System.Environment.GetEnvironmentVariable(BrainLaunchOptions.UnattendedEnv)?.Trim();
        if (!string.IsNullOrEmpty(unattended) && unattended != "0") return true;
        return Array.Exists(BrainLaunchOptions.CommandLine, a =>
            string.Equals(a, BrainLaunchOptions.SelfTestArg, StringComparison.OrdinalIgnoreCase) ||
            string.Equals(a, BrainLaunchOptions.SelfTestNoKeyStoreArg, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>
    /// Logs exceptions no one caught, as WPF does (App.OnStartup), without changing what happens to the process: an
    /// unhandled one still ends it (the log is flushed first), an unobserved task's is still left unobserved.
    /// </summary>
    private static void HookUnhandledExceptionLogging()
    {
        if (_unhandledExceptionLoggingHooked) return;
        _unhandledExceptionLoggingHooked = true;
        AppDomain.CurrentDomain.UnhandledException += OnUnhandledException;
        TaskScheduler.UnobservedTaskException += OnUnobservedTaskException;
    }

    private static void OnUnhandledException(object sender, UnhandledExceptionEventArgs e)
    {
        try
        {
            Log.Fatal(e.ExceptionObject as Exception, "Fatal application crash intercepted from {Source}", "AppDomain.UnhandledException");
            if (e.IsTerminating) AppLogger.Shutdown(); // the async sink's queue is written before the process ends
        }
        catch
        {
            // Nowhere left to report to.
        }
    }

    private static void OnUnobservedTaskException(object? sender, UnobservedTaskExceptionEventArgs e)
    {
        try
        {
            Log.Error(e.Exception, "Unobserved task exception (the app goes on)");
        }
        catch
        {
            // Nowhere left to report to.
        }
    }
}
