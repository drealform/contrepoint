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
/// Main view model binding, title/tab sync, dialogs and teardown.
/// </summary>
public partial class BrainGodotRoot
{
    private void BindMainViewModel()
    {
        try
        {
            var provider = _serviceProvider ?? throw new InvalidOperationException("The services are not built.");
            _viewModel = provider.GetRequiredService<MainWindowViewModel>();
            BindViewModel(_viewModel);

            _viewModelInitialization = InitializeViewModelSafeAsync(_viewModel);
        }
        catch (Exception ex)
        {
            Log.Fatal(ex, "[BrainGodotRoot] Failed to initialize Godot Brain UI.");
            throw;
        }
    }

    /// <summary>The main view model's startup step; ends with its exception, or null. The self-test waits for it.</summary>
    private Task<Exception?>? _viewModelInitialization;

    private static async Task<Exception?> InitializeViewModelSafeAsync(MainWindowViewModel viewModel)
    {
        try
        {
            await viewModel.InitializeAsync();
            return null;
        }
        catch (Exception ex)
        {
            Log.Error(ex, "[BrainGodotRoot] Error during MainWindowViewModel.InitializeAsync");
            return ex;
        }
    }

    private void BindViewModel(MainWindowViewModel vm)
    {
        _viewModel = vm;
        _viewModel.PropertyChanged += OnMainWindowViewModelPropertyChanged;

        _subscribedHistory = vm.History;
        _subscribedHistory.PropertyChanged += OnHistoryPropertyChanged;

        _sessionBar.Bind(vm.History, vm.OpenQuickAskCommand, vm.OpenSettingsCommand, vm.Composition.Journal?.CompactJournalCommand);
        _taskStrip.Bind(vm.History);

        if (vm.Staging is StagingAreaCoordinatorViewModel stagingVm && _themeService != null)
        {
            _stagingGraphView.Bind(stagingVm, _themeService, vm.IsGenerating);
        }

        if (vm.LinearManuscript is LinearManuscriptCoordinator manuscriptVm)
        {
            _linearManuscriptView.Bind(manuscriptVm, mut => (vm.Staging as StagingAreaCoordinatorViewModel)?.ActivateVertex(mut));
        }

        _promptCompositionView.Bind(vm.Composition);
        _diagnosticsConsoleView?.Bind(vm.Diagnostics);
        _activeArmingHudView.Bind(vm.ArmingHud);
        var services = _serviceProvider ?? throw new InvalidOperationException("The services are not built.");
        _promptBarView.Bind(vm, services.GetRequiredService<PromptDictation>);
        _focusSpotlightModal.Bind(vm);
        _healthView?.Bind(vm.Health); // null until the Health tab is first shown (EnsureHealthView binds it then)
        _planEditor?.Bind(vm.Plan.Editor);
        _readingPill?.Bind(vm.ReadingPill);
        BindLicenceReminder(vm.LicenseReminder);

        SyncWindowTitleAndTabs();
        _promptBarView.FocusPromptInput();
    }

    private void OnMainWindowViewModelPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (_viewModel == null) return;

        if (e.PropertyName == nameof(MainWindowViewModel.IsGenerating))
        {
            _stagingGraphView.UpdateGenerationState(_viewModel.IsGenerating);
        }
        else if (e.PropertyName is nameof(MainWindowViewModel.Title)
                 or nameof(MainWindowViewModel.SelectedWorkspaceTabIndex)
                 or nameof(MainWindowViewModel.IsArchitectureDagEnabled))
        {
            ApplyArchitectureTabVisibility(_viewModel.IsArchitectureDagEnabled);
            SyncWindowTitleAndTabs();
        }
    }

    private void OnHistoryPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (_subscribedHistory == null) return;
        if (e.PropertyName == nameof(SessionHistoryViewModel.IsViewingHistoricalTask))
        {
            _historicalBanner.Visible = _subscribedHistory.IsViewingHistoricalTask;
        }
    }

    private void SyncWindowTitleAndTabs()
    {
        if (_viewModel == null || !IsInsideTree()) return;

        try
        {
            DisplayServer.WindowSetTitle(_viewModel.Title ?? "Contrepoint");
        }
        catch
        {
            // Headless / test environment guard
        }

        int targetTab = Math.Clamp(_viewModel.SelectedWorkspaceTabIndex, 0, _workspaceTabs.GetTabCount() - 1);
        if (_workspaceTabs.CurrentTab != targetTab)
        {
            _suppressTabCallback = true;
            _workspaceTabs.CurrentTab = targetTab;
            _suppressTabCallback = false;
        }

        EnsureHealthView();
        EnsureDiagnosticsView();
        EnsureArchitectureView();
        SyncArchitectureTabActive();
        _historicalBanner.Visible = _viewModel.History.IsViewingHistoricalTask;
    }

    private void OnWorkspaceTabChanged(long tabIdx)
    {
        EnsureHealthView();
        EnsureDiagnosticsView();
        EnsureArchitectureView();
        if (_suppressTabCallback || _viewModel == null)
        {
            SyncArchitectureTabActive();
            return;
        }
        _viewModel.SelectedWorkspaceTabIndex = (int)tabIdx;
        SyncArchitectureTabActive();
    }

    private void OnReturnToLatestPressed()
    {
        if (_viewModel?.History.ReturnToLatestTaskCommand.CanExecute(null) == true)
        {
            _viewModel.History.ReturnToLatestTaskCommand.Execute(null);
        }
    }

    private Task<bool> ShowConfirmationDialogAsync(string title, string message, CancellationToken ct) =>
        _promptDialog.ShowConfirmAsync(title, message, ct);

    private Task<int> ShowChoiceDialogAsync(string title, string message, IReadOnlyList<string> choices, CancellationToken ct) =>
        _promptDialog.ShowChoiceAsync(title, message, choices, ct, allowEscape: false);

    private Task<(int Choice, bool Checked)> ShowChoiceWithCheckDialogAsync(
        string title, string message, IReadOnlyList<string> choices, string checkLabel, CancellationToken ct) =>
        _promptDialog.ShowChoiceWithCheckAsync(title, message, choices, checkLabel, ct);

    private void TeardownAll()
    {
        _promptBarView?.CancelDictation();
        for (int i = 0; i < _uiTeardowns.Count; i++)
        {
            _uiTeardowns[i].Invoke();
        }
        _uiTeardowns.Clear();

        if (_settingsChangedHandler != null)
        {
            UserSettingsManager.Instance.SettingsChanged -= _settingsChangedHandler;
            _settingsChangedHandler = null;
        }

        if (_themeService != null && _shellThemeChangedHandler != null)
        {
            _themeService.ThemeChanged -= _shellThemeChangedHandler;
            _shellThemeChangedHandler = null;
        }

        _healthView?.Unbind();
        _architectureView?.Unbind();
        _planEditor?.Unbind();
        _logAnalysisModal?.Unbind();
        _benchmarkModal?.Unbind();
        _commitDialogModal?.Unbind();
        _quickAddModal?.Unbind();
        _readingPill?.Unbind();
        UnbindLicenceReminder();

        if (_subscribedHistory != null)
        {
            _subscribedHistory.PropertyChanged -= OnHistoryPropertyChanged;
            _subscribedHistory = null;
        }

        if (_viewModel != null)
        {
            _viewModel.PropertyChanged -= OnMainWindowViewModelPropertyChanged;
            _viewModel = null;
        }

        if (_workspaceTabs != null) _workspaceTabs.TabChanged -= OnWorkspaceTabChanged;
        if (_returnToLatestBtn != null) _returnToLatestBtn.Pressed -= OnReturnToLatestPressed;
        _promptDialog?.CancelPending();

        if (GetWindow() != null)
        {
            GetWindow().CloseRequested -= OnCloseRequested;
            GetWindow().FilesDropped -= OnWindowFilesDropped;
        }

        if (_serviceProvider != null)
        {
            var sp = _serviceProvider;
            _serviceProvider = null;
            try
            {
                GodotUiDispatcher.IsShuttingDown = true;
                var teardownTask = Task.Run(async () => await sp.DisposeAsync());
                if (!teardownTask.Wait(TimeSpan.FromSeconds(3)))
                {
                    Log.Warning("[BrainGodotRoot] Service provider teardown timed out after 3 seconds.");
                }
            }
            catch (Exception ex)
            {
                Log.Warning(ex, "[BrainGodotRoot] Error during ServiceProvider disposal.");
            }
        }

        if (_instanceLock != null)
        {
            _instanceLock.Dispose();
            _instanceLock = null;
        }

        AppLogger.Shutdown();
    }
}
