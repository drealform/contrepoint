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
/// Dependency injection container setup.
/// </summary>
public partial class BrainGodotRoot
{
    // Looked up once: the input handler records every click and key press for Linux editor activation.
    private GodotHostDockingService? _hostDocking;

    /// <summary>
    /// On Windows, dictation records through Windows itself (the WPF Brain's recorder), which converts any microphone
    /// to the 16 kHz mono Whisper needs. Godot's own input there accepts only 1- or 2-channel microphones and freezes
    /// on others (a laptop's 4-channel array). Other platforms use Godot's input.
    /// </summary>
    private IMicrophoneRecorder CreateMicrophoneRecorder()
    {
        if (OperatingSystem.IsWindows()) return new WonderBuild.Core.Audio.Windows.WindowsMicrophoneRecorder();

        var godotRecorder = new GodotMicrophoneRecorder();
        AddChild(godotRecorder);
        return godotRecorder;
    }

    /// <summary>
    /// INVARIANT: on Windows Godot runs without audio of its own (<c>audio/driver/driver.windows="Dummy"</c> in
    /// project.godot): its output stream stays open while the app runs, and Windows does not sleep while a stream is
    /// open. Every sound there goes through Windows (<see cref="WonderBuild.Core.Audio.Windows.WindowsSoundPlayback"/>); one played
    /// through a Godot node is silent. GNOME and KDE do not stay awake for a stream, so elsewhere Godot plays.
    /// </summary>
    private IAudioPlayer CreateAudioPlayer() =>
        OperatingSystem.IsWindows() ? new WonderBuild.Core.Audio.Windows.WindowsAudioPlayer() : _audioPlayerNode;

    /// <inheritdoc cref="CreateAudioPlayer"/>
    private ICueSoundPlayer CreateCueSoundPlayer()
    {
        if (OperatingSystem.IsWindows()) return new WindowsCueSoundPlayer();

        var player = new GodotCueSoundPlayer();
        AddChild(player);
        return player;
    }

    private void InitializeDependencyInjection()
    {
        try
        {
            var services = new ServiceCollection();

            var dispatcher = new GodotUiDispatcher();
            var confirmService = new GodotUserConfirmationService(dispatcher);
            confirmService.RegisterDialogHandler(ShowConfirmationDialogAsync);
            confirmService.RegisterChoiceHandler(ShowChoiceDialogAsync);
            confirmService.RegisterChoiceWithCheckHandler(ShowChoiceWithCheckDialogAsync);

            var clipboard = new GodotClipboardService(dispatcher);
            var hydrationDialogService = new GodotHydrationFilesDialogService(clipboard);
            hydrationDialogService.RegisterModalHost(vm => _hydrationModal.OpenModal(vm));

            services.AddSingleton<IUiDispatcher>(dispatcher);
            services.AddSingleton<IClipboardService>(clipboard);
            services.AddSingleton<IUserConfirmationService>(confirmService);
            services.AddSingleton<ITextViewerService>(new GodotTextViewerService(dispatcher, this));
            services.AddSingleton<IMicrophoneRecorder>(CreateMicrophoneRecorder());
            services.AddPromptDictation();
            var cueSoundPlayer = CreateCueSoundPlayer();
            services.AddSingleton(cueSoundPlayer);
            services.AddSingleton((ICueSoundPreviewer)cueSoundPlayer);
            services.AddSingleton<ITaskbarAttention>(new GodotTaskbarAttention());
            services.AddSingleton<IDesktopNotificationService>(sp => new GodotDesktopNotificationService(
                () => IsInstanceValid(this) ? GetWindow() : null,
                onClicked: () => sp.GetRequiredService<IHostDockingService>().RequestFocus()));
            services.AddSingleton<IHydrationFilesDialogService>(hydrationDialogService);
            services.AddSingleton<IClipboardAttachmentProvider, GodotClipboardAttachmentProvider>();

            var logAnalysisDialogService = new GodotLogAnalysisDialogService(clipboard);
            logAnalysisDialogService.RegisterModalHost(vm => EnsureLogAnalysisModal().OpenModal(vm));
            services.AddSingleton<ILogAnalysisDialogService>(logAnalysisDialogService);

            services.AddSingleton<IBenchmarkDialogService>(sp =>
            {
                var factory = sp.GetRequiredService<Func<ModelBenchmarkViewModel>>();
                var svc = new GodotBenchmarkDialogService(factory);
                svc.RegisterModalHost(vm => EnsureModelBenchmarkModal().OpenModal(vm));
                return svc;
            });

            var quickAddService = new GodotQuickAddModelDialogService(dispatcher);
            quickAddService.RegisterModalHost(isFirstStart => EnsureQuickAddModal().ShowAsync(isFirstStart));
            services.AddSingleton<IQuickAddModelDialogService>(quickAddService);

            var commitDialogService = new GodotCommitDialogService(dispatcher);
            commitDialogService.RegisterModalHost(vm => EnsureCommitDialogModal().OpenModal(vm));
            services.AddSingleton<ICommitDialogService>(commitDialogService);

            var sessionManagerService = new GodotSessionManagerDialogService(dispatcher);
            sessionManagerService.RegisterModalHost(vm => EnsureSessionManagerModal().OpenModal(vm));
            services.AddSingleton<ISessionManagerDialogService>(sessionManagerService);
            services.AddSingleton(CreateAudioPlayer());
            services.AddSingleton<INarratorVoiceProvider>(sp =>
            {
                var uiDisp = sp.GetRequiredService<IUiDispatcher>();
                var player = sp.GetRequiredService<IAudioPlayer>();
                return new WonderBuild.Presentation.Services.Audio.EdgeNeuralNarratorProvider(uiDisp, player);
            });
            services.AddSingleton<INarratorVoiceProvider, WonderBuild.Presentation.Services.Audio.LlmAudioApiNarratorProvider>();
            services.AddSingleton<INarratorVoiceProvider, WonderBuild.Presentation.Services.Audio.PhononNarratorProvider>();
            services.AddSingleton<IGraphThemeService, GodotGraphThemeService>();
            services.AddSingleton<IHostDockingService>(sp => new GodotHostDockingService(
                () => IsInstanceValid(this) ? GetWindow() : null,
                CloseFromHost,
                sp.GetRequiredService<IEditorPeripheral>(),
                suppressFocusRequests: BrainLaunchOptions.Current.IsAutomationEnabled,
                confirmClose: ConfirmExitAsync,
                notifyIfUnfocused: (title, message) => sp.GetService<IDesktopNotificationService>()?.NotifyIfUnfocused(title, message)));
            services.AddSingleton<IFileFolderPickerService, GodotFileFolderPickerService>();

            var quickAskService = new GodotQuickAskWindowService(dispatcher);
            quickAskService.RegisterHost(quickAsk => EnsureQuickAskPanel().Open(quickAsk));
            services.AddSingleton<WonderBuild.Presentation.Services.IQuickAskWindowService>(quickAskService);

            services.AddTransient<Func<SettingsViewModel>>(sp => sp.GetRequiredService<SettingsViewModel>);
            services.AddSingleton<ISettingsDialogService>(sp =>
            {
                var factory = sp.GetRequiredService<Func<SettingsViewModel>>();
                var svc = new GodotSettingsDialogService(factory);
                svc.RegisterModalHost(vm => EnsureSettingsModal().OpenModal(vm));
                return svc;
            });

            services.AddLiteDbSessionRepository();
            services.AddBrainPresentationStaging();
            services.AddBrainPresentationArchitecture();
            services.AddBrainPresentation();

            _serviceProvider = services.BuildServiceProvider();
            _hostDocking = _serviceProvider.GetRequiredService<IHostDockingService>() as GodotHostDockingService;

            _ = _serviceProvider.GetRequiredService<Narrator>();

            _themeService = _serviceProvider.GetRequiredService<IGraphThemeService>();
            _shellThemeChangedHandler = ApplyShellTheme;
            _themeService.ThemeChanged += _shellThemeChangedHandler;
            _themeService.ApplyTheme(UserSettingsManager.Instance.Current.GraphTheme);

            var themeService = _themeService;
            _settingsChangedHandler = settings => dispatcher.Invoke(() =>
            {
                if (_lifetime.IsCancellationRequested) return;
                if (_fontSizes.ApplySettings(settings))
                {
                    _stagingGraphView.RefreshFontSizes();
                    _architectureView?.RefreshFontSizes();
                    _taskStrip.RefreshFontSizes();
                }
                themeService.ApplyTheme(settings.GraphTheme);
                _stagingGraphView.ApplyVisualEffects(!settings.DisableVisualEffects && !WonderBuild.Presentation.Common.VisualEffects.SoftwareRendering);
                _architectureView?.ApplyVisualEffects(!settings.DisableVisualEffects && !WonderBuild.Presentation.Common.VisualEffects.SoftwareRendering);
                _stagingGraphView.ApplyEdgeEffects(!settings.DisableEdgeEffects);
                _architectureView?.ApplyEdgeEffects(!settings.DisableEdgeEffects);
                ApplyArchitectureTabVisibility(settings.EnableArchitectureDag);
            });
            UserSettingsManager.Instance.SettingsChanged += _settingsChangedHandler;
        }
        catch (Exception ex)
        {
            Log.Fatal(ex, "[BrainGodotRoot] Failed to initialize Godot Brain UI.");
            throw;
        }
    }
}
