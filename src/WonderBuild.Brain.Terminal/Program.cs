using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Extensions.DependencyInjection;
using Serilog;
using WonderBuild.Core.Configuration;
using WonderBuild.Core.History;
using WonderBuild.Core.Ipc;
using WonderBuild.Core.Logging;
using WonderBuild.Persistence.LiteDb;
using WonderBuild.Presentation;
using WonderBuild.Presentation.Abstractions;
using WonderBuild.Presentation.Architecture;
using WonderBuild.Presentation.Services;
using WonderBuild.Presentation.Staging;
using WonderBuild.Presentation.ViewModels;

namespace WonderBuild.Brain.Terminal;

/// <summary>
/// Contrepoint.Terminal: the smallest front end (docs/manual.md, "The terminal"). It shares the profile, the history and
/// the editor connection with the two apps, so only one of the three runs on a profile at a time.
/// </summary>
public static class Program
{
    private const int FailedExitCode = 1;
    private const int SelfTestFailedExitCode = 2;

    /// <summary>How long closing may take: the last history and settings are written in it.</summary>
    private static readonly TimeSpan CloseTimeout = TimeSpan.FromSeconds(4);

    public static int Main()
    {
        BrainLaunchOptions options;
        try
        {
            options = BrainLaunchOptions.Current;
        }
        catch (ArgumentException ex)
        {
            Console.Error.WriteLine(ex.Message);
            return FailedExitCode;
        }

        if (options.ProfileRoot != null) AppLogger.OverrideLogPath = Path.Combine(options.ProfileRoot, "Logs");
        if (!options.IsSelfTest && (Console.IsInputRedirected || Console.IsOutputRedirected))
        {
            Console.Error.WriteLine("Contrepoint.Terminal needs a terminal: its input and output cannot be redirected.");
            return FailedExitCode;
        }

        AppLogger.Initialize();
        TaskScheduler.UnobservedTaskException += (_, args) =>
        {
            Log.Error(args.Exception, "Unobserved task exception (the app goes on)");
            args.SetObserved();
        };
        try
        {
            var dispatcher = new TerminalDispatcher();
            return dispatcher.Run(() => RunAsync(options, dispatcher));
        }
        catch (Exception ex)
        {
            Log.Fatal(ex, "[Terminal] Failed.");
            Console.Error.WriteLine($"Contrepoint stopped: {ex.Message}\nLogs: {AppLogger.LogPath}");
            return options.IsSelfTest ? SelfTestFailedExitCode : FailedExitCode;
        }
        finally
        {
            AppLogger.Shutdown();
        }
    }

    private static async Task<int> RunAsync(BrainLaunchOptions options, TerminalDispatcher dispatcher)
    {
        if (!BrainInstanceLockService.TryAcquire(BrainInstanceLockService.GetDefaultDatabasePath(), out var instanceLock, out var reason, options.InstanceMutexName))
        {
            Console.Error.WriteLine($"{reason ?? "Contrepoint is already open."}\nClose the open Contrepoint app first: only one runs at a time.");
            return options.IsSelfTest ? SelfTestFailedExitCode : FailedExitCode;
        }

        using (instanceLock)
        {
            var host = new TerminalHost();
            var services = BuildServices(dispatcher, host);
            var closed = new ManualResetEventSlim();
            try
            {
                var prompts = services.GetRequiredService<PromptLoadCoordinator>();
                if (options.IsSelfTest) return await SelfTestAsync(options, services, prompts);

                // The questions a load may ask (a prompt file with a problem) come before there is a screen to ask on, so
                // it starts with the default text; the apps ask.
                prompts.LoadUnattended();
                var main = services.GetRequiredService<MainWindowViewModel>();
                var app = new TerminalApp(main, services.GetRequiredService<ICodeHighlightingService>(), services.GetRequiredService<FirstStartQuickAdd>(), dispatcher, host);

                Console.OutputEncoding = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false);
                Console.TreatControlCAsInput = true;
                Term.EnableAnsi();
                // The terminal tab was closed: the history is still written.
                void OnClosing(PosixSignalContext context)
                {
                    context.Cancel = true;
                    dispatcher.Enqueue(app.Quit);
                    closed.Wait(CloseTimeout);
                }
                using var hangUp = PosixSignalRegistration.Create(PosixSignal.SIGHUP, OnClosing);
                using var terminate = PosixSignalRegistration.Create(PosixSignal.SIGTERM, OnClosing);

                await main.InitializeAsync();
                StartReadingKeys(dispatcher, app);
                await app.RunAsync();
                return 0;
            }
            finally
            {
                // On a worker, with this thread free: view models may still ask it to run something.
                var closing = Task.Run(async () => await services.DisposeAsync());
                if (await Task.WhenAny(closing, Task.Delay(CloseTimeout)) != closing) Log.Warning("[Terminal] Closing the services timed out.");
                else if (closing.Exception is { } error) Log.Warning(error, "[Terminal] Closing the services failed.");
                closed.Set();
            }
        }
    }

    private static ServiceProvider BuildServices(TerminalDispatcher dispatcher, TerminalHost host)
    {
        var services = new ServiceCollection();
        services.AddSingleton<IUiDispatcher>(dispatcher);
        services.AddSingleton<IHostDockingService>(host);
        services.AddSingleton<IUserConfirmationService>(host);
        services.AddSingleton<IClipboardService>(host);
        services.AddSingleton<ISettingsDialogService>(host);
        services.AddSingleton<IHydrationFilesDialogService>(host);
        services.AddSingleton<ICommitDialogService>(host);
        services.AddSingleton<ISessionManagerDialogService>(host);
        services.AddLiteDbSessionRepository();
        services.AddBrainPresentationStaging();
        services.AddBrainPresentationArchitecture();
        services.AddBrainPresentation();
        return services.BuildServiceProvider();
    }

    // INVARIANT: keys are read on their own thread, one at a time: a read blocks until a key comes.
    private static void StartReadingKeys(TerminalDispatcher dispatcher, TerminalApp app)
    {
        var reader = new Thread(() =>
        {
            try
            {
                while (true)
                {
                    var info = Console.ReadKey(intercept: true);
                    var key = new TermKey(info, Console.KeyAvailable);
                    dispatcher.Enqueue(() => app.OnKey(key));
                }
            }
            catch (Exception ex) when (ex is InvalidOperationException or IOException)
            {
                Log.Warning(ex, "[Terminal] No more keys can be read.");
                dispatcher.Enqueue(app.Quit);
            }
        }) { IsBackground = true, Name = "Terminal keys" };
        reader.Start();
    }

    /// <summary>--self-test, as in the two apps: it starts, the history database opens, and the key store keeps, reads and deletes a probe key.</summary>
    private static async Task<int> SelfTestAsync(BrainLaunchOptions options, IServiceProvider services, PromptLoadCoordinator prompts)
    {
        prompts.LoadUnattended();
        var main = services.GetRequiredService<MainWindowViewModel>();
        async Task<Exception?> StartAsync()
        {
            try
            {
                await main.InitializeAsync();
                return null;
            }
            catch (Exception ex)
            {
                return ex;
            }
        }

        string? problem = await AppSelfTest.CheckInitializationAsync(StartAsync(), AppSelfTest.InitializationTimeout)
            ?? (main.History.IsEphemeralFallback ? $"the history database cannot be opened: {main.History.FallbackReason}" : null)
            ?? (options.SelfTestSkipsKeyStore ? null : await Task.Run(() => AppSelfTest.CheckKeyStore(UserSettingsManager.Instance)));
        if (problem == null) Log.Information("[SelfTest] Passed.");
        else Log.Error("[SelfTest] Failed: {Problem}", problem);
        Console.WriteLine(problem == null ? "Self-test passed." : $"Self-test failed: {problem}");
        return problem == null ? 0 : SelfTestFailedExitCode;
    }
}
