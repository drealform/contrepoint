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
using WonderBuild.Presentation.Common;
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
/// Startup sequence: lock check, history warm-up, prompt loading and settings sync.
/// </summary>
public partial class BrainGodotRoot
{
    private async Task StartAsync(BrainLaunchOptions options, CancellationToken cancellationToken)
    {
        try
        {
            // The splash copy is drawn before the startup work holds the main thread (StartupSplashNode).
            await WaitForDrawnFrameAsync(cancellationToken);
            StartupTimeline.Mark("first frame");
            await StartupWithLockCheckAsync(options, cancellationToken);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
        }
        catch (Exception ex)
        {
            Log.Fatal(ex, "[BrainGodotRoot] Failed to start.");
            if (options.IsSelfTest)
            {
                GD.PrintErr($"SELF-TEST FAILED: the app did not start: {ex.Message}");
                QuitApp(SelfTestFailedExitCode);
                return;
            }
            if (options.IsUnattended)
            {
                // Nobody is there to close an alert (WB_UNATTENDED=1): report and exit like WPF does.
                GD.PrintErr($"STARTUP FAILED: {ex.Message}");
                QuitApp(SelfTestFailedExitCode);
                return;
            }
            OS.Alert($"{ex.Message}\n\nLogs: {AppLogger.LogPath}", "Contrepoint – startup failed");
            QuitApp(1);
        }
    }

    private async Task StartupWithLockCheckAsync(BrainLaunchOptions options, CancellationToken cancellationToken)
    {
        var dbPath = BrainInstanceLockService.GetDefaultDatabasePath();
        while (!BrainInstanceLockService.TryAcquire(dbPath, out _instanceLock, out var conflictReason, options.InstanceMutexName))
        {
            if (options.IsUnattended)
            {
                throw new InvalidOperationException($"Another instance holds this profile ({conflictReason}); run the self-test or an unattended start with --profile-root.");
            }
            var choice = await ShowInstanceConflictDialogAsync(
                conflictReason ?? "Another instance of Contrepoint is already running.").WaitAsync(cancellationToken);
            cancellationToken.ThrowIfCancellationRequested();
            if (choice == InstanceConflictChoice.Exit)
            {
                QuitApp();
                return;
            }
        }

        StartupTimeline.Mark("instance lock");
        SyncProjectSettingsToUserSettings();
        InitializeDependencyInjection();
        StartupTimeline.Mark("services built");

        // The history database opens (~200 ms) on a worker while the prompts load; the main view model needs it next.
        var historyWarmup = Task.Run(WarmUpHistoryDatabase, cancellationToken);

        // Prompts load before the main view model is bound, so nothing can be sent with unloaded prompts.
        if (!await LoadPromptsAsync(options, cancellationToken))
        {
            cancellationToken.ThrowIfCancellationRequested();
            QuitApp();
            return;
        }
        cancellationToken.ThrowIfCancellationRequested();
        StartupTimeline.Mark("LoadPrompts");

        await historyWarmup;
        cancellationToken.ThrowIfCancellationRequested();
        BindMainViewModel();
        StartupTimeline.Mark("main view model bound");
        FinishWindowFrame();
        // The bound app (and the frame) are drawn under the splash once before it fades, so neither shows half done.
        await WaitForDrawnFrameAsync(cancellationToken);
        DismissStartupSplash(fade: VisualEffects.IsEnabled(UserSettingsManager.Instance.Current));
        AttachAutomationAgent(options);

        if (options.IsSelfTest) await RunSelfTestAsync(options.SelfTestSkipsKeyStore, cancellationToken);
    }

    private const int SelfTestFailedExitCode = 2;

    private StartupSplashNode? _startupSplash;

    /// <summary>
    /// Covers the window with the boot splash until the main view model is bound. Any startup dialog (another instance,
    /// a prompt-load question) takes it away at once, since it would sit over the dialog.
    /// </summary>
    private void ShowStartupSplash()
    {
        _startupSplash = new StartupSplashNode(_displayScale);
        AddChild(_startupSplash);
        _promptDialog.VisibilityChanged += OnPromptDialogVisibilityChanged;
    }

    private void OnPromptDialogVisibilityChanged()
    {
        if (_promptDialog.Visible) DismissStartupSplash(fade: false);
    }

    private bool _windowFrameFinished;

    /// <summary>
    /// The window's frame, then its saved placement, once the splash is about to go: Godot's splash window is plain and
    /// borderless, and the frame arriving earlier changed its edge under the logo. The placement comes after the frame
    /// because it is saved with the frame's invisible borders; restored first, the frame would add them again.
    /// </summary>
    private void FinishWindowFrame()
    {
        if (_windowFrameFinished) return;
        _windowFrameFinished = true;
        _sessionBar.InstallWindowFrame();
        if (OperatingSystem.IsWindows() && !BrainLaunchOptions.Current.IsUnattended) RestoreWindowPlacement();
    }

    private void DismissStartupSplash(bool fade)
    {
        FinishWindowFrame(); // a startup dialog dismisses the splash early: the window is finished for it too
        if (_startupSplash == null) return;
        if (IsInstanceValid(_promptDialog)) _promptDialog.VisibilityChanged -= OnPromptDialogVisibilityChanged;
        if (IsInstanceValid(_startupSplash)) _startupSplash.Dismiss(fade);
        _startupSplash = null;
    }

    /// <summary>
    /// Returns once a frame has been drawn: the first ProcessFrame comes before that frame's drawing, the second after it.
    /// (Not FramePostDraw: a headless run, such as the self-test, may never draw.)
    /// </summary>
    private async Task WaitForDrawnFrameAsync(CancellationToken cancellationToken)
    {
        for (int i = 0; i < 2; i++)
        {
            await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
            cancellationToken.ThrowIfCancellationRequested();
        }
    }

    /// <summary>
    /// --self-test: the app got this far (services, prompts, history, main view model, a few frames drawn), its main view
    /// model's startup step finished cleanly, then the key store keeps, reads and deletes a probe key. Prints the result
    /// and quits: 0 passed, 2 failed.
    /// </summary>
    private async Task RunSelfTestAsync(bool skipKeyStore, CancellationToken cancellationToken)
    {
        for (int i = 0; i < 3; i++)
        {
            await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
            cancellationToken.ThrowIfCancellationRequested();
        }

        if (await AppSelfTest.CheckInitializationAsync(_viewModelInitialization, AppSelfTest.InitializationTimeout, cancellationToken) is { } startupProblem)
        {
            Log.Error("[SelfTest] Failed: {Problem}", startupProblem);
            GD.PrintErr($"SELF-TEST FAILED: {startupProblem}");
            QuitApp(SelfTestFailedExitCode);
            return;
        }

        string? keyStoreProblem = skipKeyStore ? null : await Task.Run(() => AppSelfTest.CheckKeyStore(UserSettingsManager.Instance), cancellationToken);
        if (keyStoreProblem == null)
        {
            Log.Information(skipKeyStore
                ? "[SelfTest] Passed: started (key store not checked)."
                : "[SelfTest] Passed: started, and the key store kept, read and deleted a probe key.");
            GD.Print("SELF-TEST PASSED");
            QuitApp(0);
        }
        else
        {
            Log.Error("[SelfTest] Failed: the key store: {Problem}", keyStoreProblem);
            GD.PrintErr($"SELF-TEST FAILED: the key store: {keyStoreProblem}");
            QuitApp(SelfTestFailedExitCode);
        }
    }

    /// <summary>
    /// Opens the history database ahead of the main view model. A failure is only logged: resolving it again while
    /// binding fails the same way and is reported there, as before.
    /// </summary>
    private void WarmUpHistoryDatabase()
    {
        try
        {
            _serviceProvider?.GetRequiredService<WonderBuild.Core.History.ISessionRepository>();
        }
        catch (Exception ex)
        {
            Log.Warning(ex, "[BrainGodotRoot] The history database could not be opened ahead of startup.");
        }
    }

    /// <summary>
    /// Loads the user's prompt files; false when the user chose Quit or the load failed (reported). An unattended run
    /// (the self-test, WB_UNATTENDED=1) has nobody to ask: a problem throws, so startup fails with a non-zero exit code.
    /// </summary>
    private async Task<bool> LoadPromptsAsync(BrainLaunchOptions options, CancellationToken cancellationToken)
    {
        var loader = _serviceProvider?.GetRequiredService<PromptLoadCoordinator>()
            ?? throw new InvalidOperationException("The services are not built.");
        if (options.IsUnattended)
        {
            loader.LoadUnattended();
            return true;
        }

        try
        {
            return await loader.LoadAsync(cancellationToken);
        }
        catch (OperationCanceledException)
        {
            return false;
        }
        catch (Exception ex)
        {
            Log.Fatal(ex, "[BrainGodotRoot] The prompts could not be loaded.");
            OS.Alert($"{ex.Message}\n\nLogs: {AppLogger.LogPath}", "Contrepoint - prompts could not be loaded");
            return false;
        }
    }

    private async Task<InstanceConflictChoice> ShowInstanceConflictDialogAsync(string message)
    {
        try
        {
            int choice = await _promptDialog.ShowChoiceAsync(
                "Contrepoint — Instance Already Running",
                $"{message}\n\nPlease close the other running instance and click Retry, or click Exit to quit.",
                ["⟳ Retry", "✕ Exit"],
                _lifetime.Token,
                allowEscape: false,
                isWarning: true,
                automationId: "InstanceConflictDialog",
                preferredWidth: 520f);
            return choice == 0 ? InstanceConflictChoice.Retry : InstanceConflictChoice.Exit;
        }
        catch (OperationCanceledException)
        {
            return InstanceConflictChoice.Exit;
        }
    }

    private static void SyncProjectSettingsToUserSettings()
    {
        try
        {
            if (ProjectSettings.HasSetting("audio/narrator/edge_voice"))
            {
                var defaultVoice = ProjectSettings.GetSetting("audio/narrator/edge_voice").AsString();
                if (!string.IsNullOrWhiteSpace(defaultVoice) &&
                    string.IsNullOrWhiteSpace(UserSettingsManager.Instance.Current.EdgeNarratorVoice))
                {
                    UserSettingsManager.Instance.Current.EdgeNarratorVoice = defaultVoice;
                }
            }
        }
        catch (Exception ex)
        {
            Log.Warning(ex, "[BrainGodotRoot] Failed to sync ProjectSettings to UserSettings.");
        }
    }
}
