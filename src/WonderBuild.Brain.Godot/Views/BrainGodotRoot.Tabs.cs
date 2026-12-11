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
/// Exported node wiring, lazy view/modal creation, workspace tabs and shell theme.
/// </summary>
public partial class BrainGodotRoot
{
    private void ValidateAndWireExportedNodes()
    {
        ArgumentNullException.ThrowIfNull(_shellBackground);
        ArgumentNullException.ThrowIfNull(_sessionBar);
        ArgumentNullException.ThrowIfNull(_taskStrip);
        ArgumentNullException.ThrowIfNull(_historicalBanner);
        ArgumentNullException.ThrowIfNull(_returnToLatestBtn);
        ArgumentNullException.ThrowIfNull(_workspaceTabs);
        ArgumentNullException.ThrowIfNull(_stagingGraphView);
        ArgumentNullException.ThrowIfNull(_linearManuscriptView);
        ArgumentNullException.ThrowIfNull(_promptCompositionView);
        ArgumentNullException.ThrowIfNull(_diagnosticsPage);
        ArgumentNullException.ThrowIfNull(_activeArmingHudView);
        ArgumentNullException.ThrowIfNull(_promptBarView);
        ArgumentNullException.ThrowIfNull(_focusSpotlightModal);
        ArgumentNullException.ThrowIfNull(_hydrationModal);
        ArgumentNullException.ThrowIfNull(_confirmationDialog);
        ArgumentNullException.ThrowIfNull(_instanceConflictDialog);
        ArgumentNullException.ThrowIfNull(_audioPlayerNode);

        _returnToLatestBtn.Pressed += OnReturnToLatestPressed;
        _uiTeardowns.Add(GodotVfxHelper.AttachButtonJuice(_returnToLatestBtn));

        _workspaceTabs.TabChanged += OnWorkspaceTabChanged;

        // The Health tab's page exists from the start (its tab title shows); its view is built when the tab is first
        // shown (EnsureHealthView), as are the log analysis, commit and Quick Ask modals when first opened.
        _healthPage = new ScrollContainer
        {
            Name = "HealthPage",
            FollowFocus = true,
            VerticalScrollMode = ScrollContainer.ScrollMode.Auto
        };
        _workspaceTabs.AddChild(_healthPage);
        _architecturePage = new MarginContainer
        {
            Name = "ArchitecturePage",
            SizeFlagsHorizontal = SizeFlags.ExpandFill,
            SizeFlagsVertical = SizeFlags.ExpandFill
        };
        _workspaceTabs.AddChild(_architecturePage);
        ConfigureWorkspaceTabOrderAndTitles(_healthPage, _architecturePage);
        ApplyArchitectureTabVisibility(UserSettingsManager.Instance.Current.EnableArchitectureDag);
        ApplyShellTheme(UserSettingsManager.Instance.Current.GraphTheme);

        _planEditor = new PlanTaskEditorModalNode { Name = "PlanTaskEditor" };
        AddChild(_planEditor);

        // Reading pill floats over the workspace's bottom-left corner. It sits just before the Focus Spotlight
        // in draw order, so it is above the graph but every modal (scene or code-added) still covers it.
        _readingPill = new ReadingPillViewNode();
        AddChild(_readingPill);
        MoveChild(_readingPill, _focusSpotlightModal.GetIndex());
        _readingPill.TrackWorkspace(_workspaceTabs);

        _promptDialog = new PromptDialogModalNode { Name = "PromptDialogModal" };
        AddChild(_promptDialog);
        GetWindow().FilesDropped += OnWindowFilesDropped;

        // Inspect (focus) mode leaves the header row uncovered, as in WPF (its backdrop starts below the header).
        _sessionBar.Resized += AlignFocusSpotlightBelowHeader;
        _uiTeardowns.Add(() => { if (IsInstanceValid(_sessionBar)) _sessionBar.Resized -= AlignFocusSpotlightBelowHeader; });
        Callable.From(AlignFocusSpotlightBelowHeader).CallDeferred();
    }

    private void AlignFocusSpotlightBelowHeader()
    {
        if (!IsInstanceValid(_sessionBar) || !IsInstanceValid(_focusSpotlightModal)) return;
        _focusSpotlightModal.OffsetTop = _sessionBar.GetGlobalRect().End.Y - GetGlobalRect().Position.Y;
    }

    /// <summary>Builds and binds the Health view the first time its tab is the current one.</summary>
    private void EnsureHealthView()
    {
        if (_healthView != null || _healthPage == null || _workspaceTabs.GetCurrentTabControl() != _healthPage) return;

        _healthView = new HealthViewNode { Name = "Health", SizeFlagsHorizontal = SizeFlags.ExpandFill, SizeFlagsVertical = SizeFlags.ExpandFill };
        _healthPage.AddChild(_healthView);
        if (_viewModel != null) _healthView.Bind(_viewModel.Health);
    }

    /// <summary>Builds and binds the Architecture tab view the first time its tab is shown (zero startup cost).</summary>
    private void EnsureArchitectureView()
    {
        if (_architectureView != null || _architecturePage == null || _viewModel == null ||
            !_viewModel.IsArchitectureDagEnabled || _workspaceTabs.GetCurrentTabControl() != _architecturePage)
        {
            return;
        }

        if (_viewModel.Architecture is not ArchTabViewModel archVm || _themeService == null) return;
        _architectureView = new ArchitectureTabViewNode
        {
            Name = "Architecture",
            SizeFlagsHorizontal = SizeFlags.ExpandFill,
            SizeFlagsVertical = SizeFlags.ExpandFill
        };
        _architecturePage.AddChild(_architectureView);
        _architectureView.Bind(archVm, _themeService);
        // Loading is owned by MainWindowViewModel (tab selection); this shell only reports visibility (SyncArchitectureTabActive).
    }

    /// <summary>
    /// Tells the Architecture view model whether its tab is the one shown, so hidden-tab changes only mark the canvas
    /// dirty and the next activation redraws it once. Runs after the view model's tab index is set, so a load started
    /// by that index change is redrawn by this activation rather than twice.
    /// </summary>
    private void SyncArchitectureTabActive()
    {
        if (_viewModel?.Architecture is not { } arch) return;
        bool active = _architecturePage != null && _workspaceTabs != null && _viewModel.IsArchitectureDagEnabled &&
                      _workspaceTabs.GetCurrentTabControl() == _architecturePage;
        if (arch.IsTabActive != active) arch.IsTabActive = active;
    }

    private void ApplyArchitectureTabVisibility(bool enabled)
    {
        if (_architecturePage == null || _workspaceTabs == null) return;
        int idx = _workspaceTabs.GetTabIdxFromControl(_architecturePage);
        if (idx >= 0)
        {
            _workspaceTabs.SetTabHidden(idx, !enabled);
        }
    }

    private void EnsureDiagnosticsView()
    {
        if (_diagnosticsConsoleView != null || _viewModel == null || _workspaceTabs.GetCurrentTabControl() != _diagnosticsPage) return;

        var scene = GD.Load<PackedScene>("res://Scenes/DiagnosticsConsoleView.tscn")
            ?? throw new InvalidOperationException("The diagnostics view scene could not be loaded.");
        _diagnosticsConsoleView = scene.Instantiate<DiagnosticsConsoleViewNode>();
        _diagnosticsPage.AddChild(_diagnosticsConsoleView);
        _diagnosticsConsoleView.Bind(_viewModel.Diagnostics);
    }

    private SettingsModalViewNode EnsureSettingsModal()
    {
        if (_settingsModal != null) return _settingsModal;

        var scene = GD.Load<PackedScene>("res://Scenes/SettingsModalView.tscn")
            ?? throw new InvalidOperationException("The settings modal scene could not be loaded.");
        _settingsModal = scene.Instantiate<SettingsModalViewNode>();
        _settingsModal.Name = "SettingsModal";
        AddChild(_settingsModal);
        MoveChild(_settingsModal, _hydrationModal.GetIndex());
        return _settingsModal;
    }

    private LogAnalysisModalViewNode EnsureLogAnalysisModal()
    {
        if (_logAnalysisModal == null)
        {
            _logAnalysisModal = new LogAnalysisModalViewNode();
            AddChild(_logAnalysisModal);
        }
        return _logAnalysisModal;
    }

    private ModelBenchmarkModalViewNode EnsureModelBenchmarkModal()
    {
        if (_benchmarkModal == null)
        {
            _benchmarkModal = new ModelBenchmarkModalViewNode { Name = "ModelBenchmark" };
            AddChild(_benchmarkModal);
        }
        return _benchmarkModal;
    }

    private CommitDialogModalViewNode EnsureCommitDialogModal()
    {
        if (_commitDialogModal == null)
        {
            _commitDialogModal = new CommitDialogModalViewNode { Name = "CommitDialog" };
            AddChild(_commitDialogModal);
        }
        return _commitDialogModal;
    }

    private QuickAddModelModalNode EnsureQuickAddModal()
    {
        if (_quickAddModal == null)
        {
            _quickAddModal = new QuickAddModelModalNode { Name = "QuickAddModel" };
            AddChild(_quickAddModal);
        }
        return _quickAddModal;
    }

    private SessionManagerModalViewNode EnsureSessionManagerModal()
    {
        if (_sessionManagerModal == null)
        {
            _sessionManagerModal = new SessionManagerModalViewNode { Name = "SessionManager" };
            AddChild(_sessionManagerModal);
        }
        return _sessionManagerModal;
    }

    private QuickAskPanelNode EnsureQuickAskPanel()
    {
        if (_quickAskPanel == null)
        {
            _quickAskPanel = new QuickAskPanelNode { Name = "QuickAsk" };
            AddChild(_quickAskPanel);
        }
        return _quickAskPanel;
    }

    private void ConfigureWorkspaceTabOrderAndTitles(Control healthPage, Control architecturePage)
    {
        // Same order as MainWindowViewModel's tab indices: Architecture first (hidden while its switch is off).
        _workspaceTabs.MoveChild(healthPage, _diagnosticsPage.GetIndex());
        _workspaceTabs.MoveChild(architecturePage, 0);

        ConfigureWorkspaceTab(_stagingGraphView, "Visual Staging Area", "VisualStagingAreaTab");
        ConfigureWorkspaceTab(_linearManuscriptView, "Linear Codex", "LinearCodexTab");
        // INVARIANT: the page scrolls instead of the window growing when its minimum height (vial, segment panel) and a
        // long prompt do not fit; a tab page's minimum height adds to the window's.
        var compositionPage = _promptCompositionView.GetParent<Control>();
        if (compositionPage is ScrollContainer compositionScroll)
        {
            compositionScroll.HorizontalScrollMode = ScrollContainer.ScrollMode.Auto;
        }
        ConfigureWorkspaceTab(compositionPage, "Prompt Composition", "PromptCompositionTab");
        ConfigureWorkspaceTab(healthPage, "Health", "HealthTab");
        ConfigureWorkspaceTab(_diagnosticsPage, "Diagnostics", "DiagnosticsTab");
        ConfigureWorkspaceTab(architecturePage, "Architecture map", "ArchitectureTab");
    }

    private void ConfigureWorkspaceTab(Control page, string title, string automationId)
    {
        int index = _workspaceTabs.GetTabIdxFromControl(page);
        _workspaceTabs.SetTabTitle(index, title);
        _workspaceTabs.SetTabMetadata(index, automationId);
    }

    private void ApplyShellTheme(CelestialGraphTheme theme)
    {
        // Startup applies the saved theme before the services exist and the theme service applies it again: skip the
        // repeat (~50 ms). Views created in between style themselves from WpfColors when they are ready.
        if (_shellTheme == theme) return;
        _shellTheme = theme;
        WpfColors.ApplyTheme(theme);
        // Only the checkboxes restyle; the window theme is left alone (see GodotCheckBoxTheme).
        _checkBoxTheme.Apply();
        _tooltipTheme.Apply();
        var brushes = StagingGraphBrushSet.Get(theme);
        _shellBackground.Color = brushes.SurfaceBackground;
        _taskStrip?.ApplyTheme();
        _sessionBar?.ApplyTheme();
        _promptBarView?.ApplyTheme();
        _readingPill?.ApplyTheme();
        _focusSpotlightModal?.ApplyTheme();
        _activeArmingHudView?.ApplyTheme();
        _promptCompositionView?.ApplyTheme();
        ApplyLicenceReminderTheme();
        StagingGraphStyleKit.ApplySecondaryButton(_returnToLatestBtn, brushes, 10, 0);

        var tabUnselected = CreateTabStyle(brushes.PanelBackground, brushes.BorderDark, 1);
        var tabHovered = CreateTabStyle(brushes.ControlDarkBackground, brushes.BorderDark, 1);
        var tabSelected = CreateTabStyle(brushes.CanvasBackground, brushes.AccentPrimary, 0);
        tabSelected.BorderWidthTop = 2;

        _workspaceTabs.AddThemeStyleboxOverride("tab_unselected", tabUnselected);
        _workspaceTabs.AddThemeStyleboxOverride("tab_hovered", tabHovered);
        _workspaceTabs.AddThemeStyleboxOverride("tab_selected", tabSelected);
        _workspaceTabs.AddThemeStyleboxOverride("tab_disabled", CreateTabStyle(brushes.ControlDarkDisabled, brushes.BorderDark, 1));
        _workspaceTabs.AddThemeStyleboxOverride("tab_focus", new StyleBoxEmpty());
        _workspaceTabs.AddThemeStyleboxOverride("tabbar_background", new StyleBoxEmpty());
        _workspaceTabs.AddThemeStyleboxOverride("panel", new StyleBoxFlat
        {
            BgColor = brushes.CanvasBackground,
            BorderColor = brushes.BorderMuted,
            BorderWidthTop = 1,
            BorderWidthBottom = 1
        });
        _workspaceTabs.AddThemeColorOverride("font_unselected_color", brushes.TextMuted);
        _workspaceTabs.AddThemeColorOverride("font_hovered_color", brushes.TextPrimary);
        _workspaceTabs.AddThemeColorOverride("font_selected_color", brushes.TextBright);
        _workspaceTabs.AddThemeColorOverride("font_disabled_color", brushes.TextDisabled);
        _workspaceTabs.AddThemeFontOverride("font", GodotFonts.SemiBold);
        _workspaceTabs.SetAppFontSize(12);
        _workspaceTabs.AddThemeConstantOverride("side_margin", 0);
    }

    private static StyleBoxFlat CreateTabStyle(Color background, Color border, int sideBorderWidth) => new()
    {
        BgColor = background,
        BorderColor = border,
        BorderWidthLeft = sideBorderWidth,
        BorderWidthTop = Math.Max(1, sideBorderWidth),
        BorderWidthRight = sideBorderWidth,
        CornerRadiusTopLeft = 3,
        CornerRadiusTopRight = 3,
        ContentMarginLeft = 14,
        ContentMarginRight = 14,
        ContentMarginTop = 6,
        ContentMarginBottom = 6
    };
}
