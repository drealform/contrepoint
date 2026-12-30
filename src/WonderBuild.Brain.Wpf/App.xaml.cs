using WonderBuild.Brain.Wpf.Themes;
using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using Microsoft.Extensions.DependencyInjection;
using Serilog;
using WonderBuild.Brain.Wpf.Audio;
using WonderBuild.Brain.Wpf.Common;
using WonderBuild.Brain.Wpf.Views;
using WonderBuild.Persistence.LiteDb;
using WonderBuild.Core.Audio;
using WonderBuild.Core.Audio.Windows;
using WonderBuild.Core.Configuration;
using WonderBuild.Core.Ipc;
using WonderBuild.Core.Logging;
using WonderBuild.Presentation;
using WonderBuild.Presentation.Architecture;
using WonderBuild.Presentation.Staging;
using WonderBuild.Presentation.Abstractions;
using WonderBuild.Presentation.Common.Abstractions;
using WonderBuild.Presentation.Services;
using WonderBuild.Presentation.ViewModels;

namespace WonderBuild.Brain.Wpf;

public partial class App : Application
{
    public static IServiceProvider? Services { get; private set; }
    private readonly AppFontSizes _fontSizes = new();
    private Action<WonderBuild.Core.Configuration.UserSettings>? _onSettingsChangedHandler;
    private IBrainInstanceLock? _instanceLock;
    private IAsyncDisposable? _automationAgent;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        BrainLaunchOptions launchOptions;
        try
        {
            launchOptions = BrainLaunchOptions.Current;
        }
        catch (ArgumentException ex)
        {
            AppLogger.Initialize();
            LogFatalCrash(ex, "Launch arguments");
            Shutdown(1);
            return;
        }

        if (launchOptions.ProfileRoot != null)
        {
            AppLogger.OverrideLogPath = Path.Combine(launchOptions.ProfileRoot, "Logs");
        }

        AppLogger.Initialize();
        StartupTimeline.Start(DescribePowerLine());
        // LiteDB's one-time cost (library load, type mappings, engine code) on a worker, before the real open needs it.
        _ = Task.Run(LiteDbSessionRepository.WarmUp);
        // The tools' schema code, so registering them while the prompts load (on this thread) is cheap.
        _ = Task.Run(WonderBuild.Core.Orchestration.Schemas.OrchestrationToolInitializer.WarmUp);

        // Check if DB or IPC channel is occupied by another running instance (WPF or Godot)
        var dbPath = BrainInstanceLockService.GetDefaultDatabasePath();
        _fontSizes.Apply(Resources, UserSettingsManager.Instance.Current);
        IBrainInstanceLock? instanceLock = null;
        while (!BrainInstanceLockService.TryAcquire(dbPath, out instanceLock, out var conflictReason, launchOptions.InstanceMutexName))
        {
            if (launchOptions.IsUnattended)
            {
                Log.Error("[Automation] Instance lock unavailable, exiting without dialog: {Reason}", conflictReason);
                AppLogger.Shutdown();
                Shutdown(2);
                return;
            }

            var choice = PromptWithoutLastWindowShutdown(
                () => InstanceConflictDialog.Prompt(conflictReason ?? "Another instance of Contrepoint is already running."));
            if (choice == InstanceConflictChoice.Exit)
            {
                Shutdown();
                return;
            }
        }
        _instanceLock = instanceLock;
        StartupTimeline.Mark("instance lock");

        // Read-aloud context menu for TextBoxes, RichTextBoxes and explicitly styled TextBlocks
        GlobalReadAloudMenu.Register();

        // Trap background & first-chance exceptions across all threads
        AppDomain.CurrentDomain.FirstChanceException += (s, args) =>
        {
            // Debug-only lines: in Release they are not written, so skip the stack-trace capture too.
            if (!Log.IsEnabled(Serilog.Events.LogEventLevel.Debug)) return;
            if (args.Exception is not FileNotFoundException &&
                args.Exception is not ResourceReferenceKeyNotFoundException &&
                args.Exception is not OperationCanceledException) // Routine control flow on Stop/cancel — not an error
            {
                // At first chance the exception's own trace holds only the throwing frame. For a cross-thread access
                // that frame is always WPF's own check (ObservableCollection.OnCollectionChanged, VerifyAccess), so log
                // the live call stack instead: it names the caller that touched a UI object off the Dispatcher thread.
                bool crossThread =
                    (args.Exception is NotSupportedException && args.Exception.Message.Contains("Dispatcher thread", StringComparison.Ordinal)) ||
                    (args.Exception is InvalidOperationException && args.Exception.Message.Contains("different thread owns it", StringComparison.Ordinal));
                // The same for a disposed object: the throwing frame is the BCL's own check (SemaphoreSlim.WaitAsync,
                // CancellationTokenSource), so the live stack is what names the service still using it.
                bool useLiveStack = crossThread || args.Exception is ObjectDisposedException;
                string? stack = useLiveStack ? new System.Diagnostics.StackTrace(1, false).ToString() : args.Exception.StackTrace;
                Serilog.Log.Debug("[FirstChanceException] {Type}: {Message}\n{Stack}",
                    args.Exception.GetType().Name, args.Exception.Message, stack);
            }
        };

        TaskScheduler.UnobservedTaskException += (s, args) =>
        {
            // The app goes on (the exception is observed here): an error in the log, not a crash. LogFatalCrash would
            // shut the logger down and show a crash dialog, leaving the rest of the session unlogged.
            Log.Error(args.Exception, "Unobserved task exception (the app goes on)");
            args.SetObserved();
        };

        AppDomain.CurrentDomain.UnhandledException += (s, args) =>
        {
            LogFatalCrash(args.ExceptionObject as Exception, "AppDomain.UnhandledException");
        };

        DispatcherUnhandledException += (s, args) =>
        {
            LogFatalCrash(args.Exception, "DispatcherUnhandledException");
            args.Handled = false;
        };

        try
        {
            var serviceCollection = new ServiceCollection();
            ConfigureServices(serviceCollection);
            Services = serviceCollection.BuildServiceProvider();
            StartupTimeline.Mark("BuildServiceProvider");
            OpenHistoryDatabaseInBackground(Services);

            // Resolve Narrator to trigger registration of all INarratorVoiceProviders
            _ = Services.GetRequiredService<Narrator>();
            StartupTimeline.Mark("Narrator resolved");

            // Initialize and apply Celestial Graph Theme from saved settings
            var themeService = Services.GetRequiredService<IGraphThemeService>();
            themeService.ApplyTheme(WonderBuild.Core.Configuration.UserSettingsManager.Instance.Current.GraphTheme);
            StartupTimeline.Mark("ApplyTheme");

            _onSettingsChangedHandler = settings =>
            {
                Dispatcher.Invoke(() =>
                {
                    _fontSizes.Apply(Resources, settings);
                    themeService.ApplyTheme(settings.GraphTheme);
                });
            };
            WonderBuild.Core.Configuration.UserSettingsManager.Instance.SettingsChanged += _onSettingsChangedHandler;

            // Prompts load before the main window exists, so nothing can be sent with unloaded prompts.
            if (!LoadPrompts(launchOptions))
            {
                Shutdown();
                return;
            }
            StartupTimeline.Mark("LoadPrompts");

            // Resolve ViewModel and instantiate MainWindow cleanly without container recursion
            var viewModel = Services.GetRequiredService<MainWindowViewModel>();
            StartupTimeline.Mark("MainWindowViewModel resolved");
            var mainWindow = new MainWindow(viewModel);
            StartupTimeline.Mark("MainWindow constructed");
            MainWindow = mainWindow;
            mainWindow.Show();
            StartupTimeline.Mark("MainWindow.Show");

            if (launchOptions.IsAutomationEnabled)
            {
                _automationAgent = AutomationAgentLoader.Attach(launchOptions, Services);
                Log.Information("[Automation] Agent attached on pipe '{Pipe}'.", launchOptions.AutomationPipeName);
                StartupTimeline.Mark("automation attached");
            }

            if (launchOptions.IsSelfTest)
            {
                _ = RunSelfTestAsync(mainWindow.Initialization, launchOptions.SelfTestSkipsKeyStore);
            }
        }
        catch (Exception ex)
        {
            LogFatalCrash(ex, "App.OnStartup Initialization");
            // No main window is left to close (a failure after Show can only come from the automation attach), so
            // without this the process would stay up, windowless, holding the instance lock. A self-test reports its
            // documented failure code.
            Shutdown(launchOptions.IsSelfTest ? SelfTestFailedExitCode : 3);
        }
    }

    private const int SelfTestFailedExitCode = 2;

    /// <summary>
    /// --self-test (as in the Godot app): the main window got shown and rendered, its view model's startup step finished
    /// cleanly, then the key store keeps, reads and deletes a probe key. Logs the result and exits: 0 passed, 2 failed.
    /// </summary>
    private async Task RunSelfTestAsync(Task<Exception?> initialization, bool skipKeyStore)
    {
        try
        {
            // Let the first layout and render pass run.
            await Dispatcher.InvokeAsync(() => { }, System.Windows.Threading.DispatcherPriority.ContextIdle);

            if (await AppSelfTest.CheckInitializationAsync(initialization, AppSelfTest.InitializationTimeout) is { } startupProblem)
            {
                Log.Error("[SelfTest] Failed: {Problem}", startupProblem);
                Shutdown(SelfTestFailedExitCode);
                return;
            }

            string? keyStoreProblem = skipKeyStore ? null : await Task.Run(() => AppSelfTest.CheckKeyStore(UserSettingsManager.Instance));
            if (keyStoreProblem == null)
            {
                Log.Information(skipKeyStore
                    ? "[SelfTest] Passed: started (key store not checked)."
                    : "[SelfTest] Passed: started, and the key store kept, read and deleted a probe key.");
                Shutdown(0);
            }
            else
            {
                Log.Error("[SelfTest] Failed: the key store: {Problem}", keyStoreProblem);
                Shutdown(SelfTestFailedExitCode);
            }
        }
        catch (Exception ex)
        {
            Log.Error(ex, "[SelfTest] Failed.");
            Shutdown(SelfTestFailedExitCode);
        }
    }

    /// <summary>
    /// Opens LiteDB (first open ~180 ms: loading the library, the file and its index checks) on a worker thread while
    /// the prompts load, so the main window's view model gets the open repository instead of opening it on the UI thread.
    /// </summary>
    private static void OpenHistoryDatabaseInBackground(IServiceProvider services)
    {
        // INVARIANT: the repository is a DI singleton, so a resolve racing this one waits for it and gets the same instance.
        _ = Task.Run(() =>
        {
            try
            {
                // Not a StartupTimeline mark: one from this thread would split the UI thread's step timings.
                var watch = System.Diagnostics.Stopwatch.StartNew();
                services.GetRequiredService<WonderBuild.Core.History.ISessionRepository>();
                Log.Information("[Startup] History database opened in the background in {Elapsed} ms.", watch.ElapsedMilliseconds);
            }
            catch (Exception ex)
            {
                // Not fatal here: the window's own resolve hits the same error and reports it.
                Log.Warning(ex, "[Startup] Opening the history database in the background failed.");
            }
        });
    }

    private static string DescribePowerLine() => SystemParameters.PowerLineStatus switch
    {
        PowerLineStatus.Online => "on power",
        PowerLineStatus.Offline => "on battery",
        _ => "power line unknown",
    };

    private static void ConfigureServices(IServiceCollection services)
    {
        // 1. WPF Platform Adapters
        services.AddSingleton<IUiDispatcher, WpfUiDispatcher>();
        services.AddSingleton<IClipboardService, WpfClipboardService>();
        services.AddSingleton<IUserConfirmationService, WpfUserConfirmationService>();
        services.AddSingleton<IMicrophoneRecorder, WindowsMicrophoneRecorder>();
        services.AddPromptDictation();
        services.AddTransient<Func<SettingsViewModel>>(sp => sp.GetRequiredService<SettingsViewModel>);
        services.AddSingleton<ISettingsDialogService, WpfSettingsDialogService>();
        services.AddSingleton<IHydrationFilesDialogService, WpfHydrationFilesDialogService>();
        services.AddSingleton<ICommitDialogService, WpfCommitDialogService>();
        services.AddSingleton<ISessionManagerDialogService, WpfSessionManagerDialogService>();
        services.AddSingleton<ILogAnalysisDialogService, WpfLogAnalysisDialogService>();
        services.AddSingleton<IBenchmarkDialogService, WpfBenchmarkDialogService>();
        services.AddSingleton<IQuickAddModelDialogService, WpfQuickAddModelDialogService>();
        services.AddSingleton<ITextViewerService, WpfTextViewerService>();
        services.AddSingleton<WonderBuild.Presentation.Services.IQuickAskWindowService, WpfQuickAskWindowService>();
        services.AddSingleton<WpfCueSoundPlayer>();
        services.AddSingleton<ICueSoundPlayer>(sp => sp.GetRequiredService<WpfCueSoundPlayer>());
        services.AddSingleton<ICueSoundPreviewer>(sp => sp.GetRequiredService<WpfCueSoundPlayer>());
        services.AddSingleton<ITaskbarAttention, WpfTaskbarAttention>();
        services.AddSingleton<IDesktopNotificationService>(sp => new WpfDesktopNotificationService(
            onClicked: () => sp.GetRequiredService<IHostDockingService>().RequestFocus()));
        services.AddSingleton<IFileFolderPickerService, WpfFileFolderPickerService>();
        services.AddSingleton<IGraphThemeService, GraphThemeService>();
        services.AddSingleton<IClipboardAttachmentProvider, WpfClipboardAttachmentProvider>();

        // 2. Audio & Speech Voice Providers (Resolved by Narrator in Presentation)
        services.AddSingleton<INarratorVoiceProvider, WindowsOfflineNarratorProvider>();
        services.AddSingleton<INarratorVoiceProvider>(sp =>
        {
            var dispatcher = sp.GetRequiredService<IUiDispatcher>();
            return new EdgeNeuralNarratorProvider(dispatcher);
        });
        services.AddSingleton<IAudioPlayer, WonderBuild.Core.Audio.Windows.WindowsAudioPlayer>();
        services.AddSingleton<INarratorVoiceProvider, WonderBuild.Presentation.Services.Audio.LlmAudioApiNarratorProvider>();
        services.AddSingleton<INarratorVoiceProvider, WonderBuild.Presentation.Services.Audio.PhononNarratorProvider>();

        // 3. Register Presentation & Core Services
        services.AddLiteDbSessionRepository();
        services.AddBrainPresentationStaging();
        services.AddBrainPresentationArchitecture();
        services.AddBrainPresentation();

        // 4. Host Docking Service (lazily resolves MainWindow at runtime without circular DI lock)
        services.AddSingleton<IHostDockingService>(sp =>
        {
            return new WpfHostDockingService(
                () => Application.Current?.MainWindow,
                suppressFocusRequests: BrainLaunchOptions.Current.IsAutomationEnabled,
                // Lazily: the editor link depends on services that may depend on docking.
                peripheral: () => sp.GetService<WonderBuild.Core.Ipc.IEditorPeripheral>());
        });
    }

    /// <summary>
    /// Loads the user's prompt files; the problems and prompts-changed dialogs can return false (Quit). An unattended
    /// run (WB_UNATTENDED=1) has nobody to ask: it fails with the problem list and only logs prompt changes.
    /// </summary>
    private bool LoadPrompts(BrainLaunchOptions launchOptions)
    {
        var loader = Services!.GetRequiredService<PromptLoadCoordinator>();
        if (launchOptions.IsUnattended)
        {
            loader.LoadUnattended();
            return true;
        }

        return PromptWithoutLastWindowShutdown(() =>
        {
            // INVARIANT: on the UI thread the dialog runs inline through ShowDialog, so the load completes synchronously.
            var load = loader.LoadAsync(CancellationToken.None);
            if (!load.IsCompleted)
            {
                throw new InvalidOperationException("The prompt load did not complete synchronously on the UI thread at startup.");
            }

            return load.GetAwaiter().GetResult();
        });
    }

    /// <summary>
    /// Runs a startup dialog before any main window exists. Closing it would otherwise end the app (OnLastWindowClose),
    /// even when the user picked a choice that continues, such as Retry.
    /// </summary>
    private T PromptWithoutLastWindowShutdown<T>(Func<T> prompt)
    {
        var shutdownMode = ShutdownMode;
        ShutdownMode = ShutdownMode.OnExplicitShutdown;
        try
        {
            return prompt();
        }
        finally
        {
            ShutdownMode = shutdownMode;
        }
    }

    protected override void OnExit(ExitEventArgs e)
    {
        try
        {
            WpfUiDispatcher.IsShuttingDown = true;
            DisposeAutomationAgent();
            _instanceLock?.Dispose();
            _instanceLock = null;

            if (_onSettingsChangedHandler != null)
            {
                WonderBuild.Core.Configuration.UserSettingsManager.Instance.SettingsChanged -= _onSettingsChangedHandler;
                _onSettingsChangedHandler = null;
            }
            if (Services is IAsyncDisposable asyncDisposable)
            {
                // Offload disposal to thread pool to avoid blocking the WPF UI thread
                var teardownTask = Task.Run(async () => await asyncDisposable.DisposeAsync());
                if (!teardownTask.Wait(TimeSpan.FromSeconds(3)))
                {
                    Serilog.Log.Warning("[App.OnExit] Service provider teardown timed out after 3 seconds.");
                }
            }
            else if (Services is IDisposable disposable)
            {
                disposable.Dispose();
            }
        }
        catch (Exception ex)
        {
            Serilog.Log.Warning(ex, "[App.OnExit] Error during service provider teardown.");
        }
        finally
        {
            AppLogger.Shutdown();
            base.OnExit(e);
        }
    }

    private void DisposeAutomationAgent()
    {
        if (_automationAgent == null) return;

        var teardown = Task.Run(async () => await _automationAgent.DisposeAsync());
        if (!teardown.Wait(TimeSpan.FromSeconds(2)))
        {
            Log.Warning("[App.OnExit] Automation agent teardown timed out after 2 seconds.");
        }
        _automationAgent = null;
    }

    private static void LogFatalCrash(Exception? ex, string source)
    {
        try
        {
            Log.Fatal(ex, "Fatal application crash intercepted from {Source}", source);

            if (IsUnattended())
            {
                WriteCrashReport(ex, source);
                AppLogger.Shutdown();
                return;
            }

            AppLogger.Shutdown();

            MessageBox.Show(
                $"Fatal Contrepoint error ({source}):\n\n{ex?.Message}\n\nLogs saved to:\n{AppLogger.LogPath}",
                "Contrepoint - Crash",
                MessageBoxButton.OK,
                MessageBoxImage.Error);
        }
        catch
        {
            // Defensive safeguard against secondary fault
        }
    }

    private static bool IsUnattended()
    {
        try
        {
            return BrainLaunchOptions.Current.IsUnattended;
        }
        catch (ArgumentException)
        {
            return false;
        }
    }

    private static void WriteCrashReport(Exception? ex, string source)
    {
        var report = new
        {
            Source = source,
            Type = ex?.GetType().FullName,
            ex?.Message,
            Stack = ex?.ToString(),
            ProcessId = Environment.ProcessId,
            UtcTime = DateTime.UtcNow
        };

        Directory.CreateDirectory(AppLogger.LogPath);
        string file = Path.Combine(AppLogger.LogPath, $"crash-{Environment.ProcessId}-{DateTime.UtcNow:yyyyMMddHHmmssfff}.json");
        File.WriteAllText(file, System.Text.Json.JsonSerializer.Serialize(report, new System.Text.Json.JsonSerializerOptions { WriteIndented = true }));
    }

    // --- App.xaml Context Menu Event Handlers ---

    private void OnCopyTextBlockMenuItem_Click(object sender, RoutedEventArgs e)
    {
        if (sender is MenuItem menuItem && 
            menuItem.Parent is ContextMenu contextMenu)
        {
            string? textToCopy = null;
            if (Views.MarkdownTextView.Of(contextMenu.PlacementTarget) is { } answer)
            {
                textToCopy = answer.TextToCopy;
            }
            else if (contextMenu.PlacementTarget is TextBlock textBlock)
            {
                textToCopy = (textBlock.Tag as string) ?? textBlock.Text;
            }
            else if (contextMenu.PlacementTarget is FrameworkElement fe)
            {
                textToCopy = fe.Tag as string;
            }

            if (!string.IsNullOrEmpty(textToCopy))
            {
                try
                {
                    Clipboard.SetText(textToCopy);
                }
                catch
                {
                    // Handles Win32 clipboard locked/busy race conditions
                }
            }
        }
    }

    private async void OnReadTextBlockMenuItem_Click(object sender, RoutedEventArgs e)
    {
        if (Narrator.Instance.IsSpeaking)
        {
            Narrator.Instance.Stop();
            return;
        }

        if (sender is MenuItem menuItem &&
            menuItem.Parent is ContextMenu contextMenu)
        {
            string? textToSpeak = null;
            if (Views.MarkdownTextView.Of(contextMenu.PlacementTarget) is { } answer)
            {
                textToSpeak = answer.TextToRead;
            }
            else if (contextMenu.PlacementTarget is TextBlock textBlock)
            {
                textToSpeak = (textBlock.Tag as string) ?? textBlock.Text;
            }
            else if (contextMenu.PlacementTarget is FrameworkElement fe)
            {
                textToSpeak = fe.Tag as string;
            }

            if (!string.IsNullOrWhiteSpace(textToSpeak))
            {
                await Narrator.Instance.SpeakAsync(textToSpeak);
            }
        }
    }
}
