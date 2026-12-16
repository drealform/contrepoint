using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Threading.Tasks;
using Godot;
using WonderBuild.Brain.Godot.Common;
using WonderBuild.Brain.Godot.Effects;
using WonderBuild.Brain.Godot.Themes;
using WonderBuild.Core.Configuration;
using WonderBuild.Presentation.Common;
using WonderBuild.Presentation.ViewModels;

namespace WonderBuild.Brain.Godot.Views;

/// <summary>
/// Log Tail Analysis Modal Overlay for Godot.
/// Binds to <see cref="LogAnalysisViewModel"/> displaying scanned error/warning diagnostics.
/// </summary>
public partial class LogAnalysisModalViewNode : Control
{
    private const string DangerHex = "#F14C4C";
    private const string WarningHex = "#E5C07B";
    private const string BrassBrightHex = "#C5A059";
    private const string GroupBadgeBgHex = "#1E2A3A";
    private const string GroupBadgeBorderHex = "#3B82F6";
    private const string GroupBadgeTextHex = "#60A5FA";
    private const string DetailsBgHex = "#080B10";
    private const string DetailsTextHex = "#C5C8C6";
    private const string BorderDarkHex = "#232B3A";

    private readonly List<Action> _uiTeardowns = new();
    private readonly List<Action> _itemTeardowns = new();
    private LogAnalysisViewModel? _viewModel;
    private Action? _requestCloseHandler;
    private CelestialThemeDescriptor _palette = CelestialThemePalette.Get(CelestialGraphTheme.CopernicanHeliocentric);

    private ColorRect _backdrop = null!;
    private PanelContainer _modalCard = null!;
    private Label _titleLabel = null!;
    private TextureRect _titleIcon = null!;
    private Label _pathLabel = null!;
    private PanelContainer _errorBadge = null!;
    private Label _errorBadgeLabel = null!;
    private PanelContainer _warningBadge = null!;
    private Label _warningBadgeLabel = null!;
    private Button _filterAllBtn = null!;
    private Button _filterErrorsBtn = null!;
    private Button _filterWarningsBtn = null!;
    private PanelContainer _contentPanel = null!;
    private ScrollContainer _issuesScroll = null!;
    private VBoxContainer _issuesStack = null!;
    private CenterContainer _emptyState = null!;
    private Label _emptyMessage = null!;
    private Label _footerStatsLabel = null!;
    private Button _copyAllBtn = null!;
    private Button _closeBtn = null!;

    public override void _Ready()
    {
        this.WithAutomationId("LogAnalysis", "Log analysis");
        BuildUiHierarchy();
    }

    public void OpenModal(LogAnalysisViewModel viewModel)
    {
        ArgumentNullException.ThrowIfNull(viewModel);
        Unbind();

        _viewModel = viewModel;
        _requestCloseHandler = CloseModal;
        _viewModel.RequestClose += _requestCloseHandler;
        _viewModel.PropertyChanged += OnViewModelPropertyChanged;

        Visible = true;
        MoveToFront(); // above a floating Quick Ask panel opened earlier (it moves itself to the front)
        _palette = CelestialThemePalette.Get(UserSettingsManager.Instance.Current.GraphTheme);
        ApplyPalette();
        RefreshHeader();
        RefreshFilterButtons();
        PopulateIssues();
        GodotVfxHelper.PlayPopIn(_modalCard, 0.18);
        _closeBtn.GrabFocus();
    }

    public void CloseModal()
    {
        Unbind();
        Visible = false;
    }

    public void Unbind()
    {
        ClearIssueRows();
        if (_viewModel != null)
        {
            if (_requestCloseHandler != null)
            {
                _viewModel.RequestClose -= _requestCloseHandler;
                _requestCloseHandler = null;
            }
            _viewModel.PropertyChanged -= OnViewModelPropertyChanged;
            _viewModel = null;
        }
    }

    public override void _UnhandledKeyInput(InputEvent @event)
    {
        if (!Visible || _viewModel == null || @event is not InputEventKey { Pressed: true, Echo: false } keyEvent)
        {
            return;
        }

        if (keyEvent.Keycode == Key.Escape)
        {
            OnClosePressed();
            GetViewport().SetInputAsHandled();
        }
    }

    public override void _ExitTree()
    {
        Unbind();
        for (int i = 0; i < _uiTeardowns.Count; i++)
        {
            _uiTeardowns[i].Invoke();
        }
        _uiTeardowns.Clear();

        base._ExitTree();
    }

    private void BuildUiHierarchy()
    {
        SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
        MouseFilter = MouseFilterEnum.Stop;
        Visible = false;

        _backdrop = new ColorRect
        {
            Color = new Color(0.02f, 0.03f, 0.05f, 0.85f),
            MouseFilter = MouseFilterEnum.Ignore,
            Material = GodotVfxHelper.AreEffectsEnabled ? GodotShaderLibrary.CreateSpotlightBackdropMaterial() : null
        };
        AddChild(_backdrop);
        _backdrop.SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);

        var centerContainer = new CenterContainer();
        AddChild(centerContainer);
        centerContainer.SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);

        _modalCard = new PanelContainer();
        centerContainer.AddChild(_modalCard);
        var cardBody = ModalCardFit.Attach(_modalCard, new Vector2(800, 540));

        var mainVBox = new VBoxContainer();
        mainVBox.AddThemeConstantOverride("separation", 14);
        ModalCardFit.AddContent(cardBody, mainVBox);

        mainVBox.AddChild(BuildHeader());
        mainVBox.AddChild(BuildContentArea());
        mainVBox.AddChild(BuildFooter());
    }

    private Control BuildHeader()
    {
        var headerHBox = new HBoxContainer();
        headerHBox.AddThemeConstantOverride("separation", 12);

        var titleBox = new VBoxContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill };
        titleBox.AddThemeConstantOverride("separation", 4);
        headerHBox.AddChild(titleBox);

        var titleRow = new HBoxContainer();
        titleRow.AddThemeConstantOverride("separation", 8);
        titleBox.AddChild(titleRow);
        _titleIcon = LineIconTextures.Rect(LineIcons.Telescope, Colors.White, 18);
        titleRow.AddChild(_titleIcon);
        _titleLabel = CreateLabel("Log Tail Diagnostics", 16);
        titleRow.AddChild(_titleLabel);

        _pathLabel = CreateLabel(string.Empty, 11);
        _pathLabel.TextOverrunBehavior = TextServer.OverrunBehavior.TrimEllipsis;
        _pathLabel.ClipText = true;
        _pathLabel.MouseFilter = MouseFilterEnum.Pass;
        titleBox.AddChild(_pathLabel);

        var actionsHBox = new HBoxContainer { SizeFlagsVertical = SizeFlags.ShrinkCenter };
        actionsHBox.AddThemeConstantOverride("separation", 6);
        headerHBox.AddChild(actionsHBox);

        _errorBadge = CreatePill(out _errorBadgeLabel);
        actionsHBox.AddChild(_errorBadge);
        _warningBadge = CreatePill(out _warningBadgeLabel);
        actionsHBox.AddChild(_warningBadge);
        actionsHBox.AddChild(new Control { CustomMinimumSize = new Vector2(6, 0) });

        _filterAllBtn = CreateWiredButton("All", OnFilterAllPressed).WithAutomationId("LogAnalysis.FilterAll");
        actionsHBox.AddChild(_filterAllBtn);
        _filterErrorsBtn = CreateWiredButton("Errors", OnFilterErrorsPressed).WithAutomationId("LogAnalysis.FilterErrors");
        actionsHBox.AddChild(_filterErrorsBtn);
        _filterWarningsBtn = CreateWiredButton("Warnings", OnFilterWarningsPressed).WithAutomationId("LogAnalysis.FilterWarnings");
        actionsHBox.AddChild(_filterWarningsBtn);

        return headerHBox;
    }

    private Control BuildContentArea()
    {
        _contentPanel = new PanelContainer { SizeFlagsVertical = SizeFlags.ExpandFill };

        _issuesScroll = new ScrollContainer { HorizontalScrollMode = ScrollContainer.ScrollMode.Disabled };
        _contentPanel.AddChild(_issuesScroll);

        _issuesStack = new VBoxContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill };
        _issuesStack.AddThemeConstantOverride("separation", 6);
        _issuesScroll.AddChild(_issuesStack);

        _emptyState = new CenterContainer { Visible = false };
        _contentPanel.AddChild(_emptyState);

        var emptyVBox = new VBoxContainer();
        emptyVBox.AddThemeConstantOverride("separation", 8);
        _emptyState.AddChild(emptyVBox);

        var checkLabel = CreateLabel("✓", 32);
        checkLabel.HorizontalAlignment = HorizontalAlignment.Center;
        checkLabel.AddThemeColorOverride("font_color", GodotStyleFactory.ParseHex(_palette.SecondaryAccentHex));
        emptyVBox.AddChild(checkLabel);

        _emptyMessage = CreateLabel("No errors or warnings detected in the analyzed log tail.", 13);
        _emptyMessage.HorizontalAlignment = HorizontalAlignment.Center;
        emptyVBox.AddChild(_emptyMessage);

        return _contentPanel;
    }

    private Control BuildFooter()
    {
        var footerHBox = new HBoxContainer();
        footerHBox.AddThemeConstantOverride("separation", 8);

        _footerStatsLabel = CreateLabel(string.Empty, 11);
        _footerStatsLabel.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        footerHBox.AddChild(_footerStatsLabel);

        _copyAllBtn = CreateWiredButton("Copy All Issues", OnCopyAllPressed).WithAutomationId("LogAnalysis.CopyAll");
        footerHBox.AddChild(_copyAllBtn);

        _closeBtn = CreateWiredButton("Close", OnClosePressed).WithAutomationId("LogAnalysis.Close");
        _closeBtn.TooltipText = "Close (Esc)";
        footerHBox.AddChild(_closeBtn);

        return footerHBox;
    }

    private void ApplyPalette()
    {
        var border = GodotStyleFactory.ParseHex(_palette.CardBorderColorHex);
        var textBright = GodotStyleFactory.ParseHex(_palette.PrimaryTextHex);
        var textMuted = GodotStyleFactory.ParseHex(_palette.MutedTextHex);
        var danger = GodotStyleFactory.ParseHex(DangerHex);
        var warning = GodotStyleFactory.ParseHex(WarningHex);

        _modalCard.AddThemeStyleboxOverride("panel", GodotStyleFactory.CreateCardStyle(
            _palette,
            bgOverride: GodotStyleFactory.ParseHex(_palette.CanvasBackgroundHex),
            cornerRadius: 6,
            padX: 18,
            padY: 18));
        _contentPanel.AddThemeStyleboxOverride("panel", GodotStyleFactory.CreateBadgeStyle(
            GodotStyleFactory.ParseHex(_palette.CardBackgroundHex), border, cornerRadius: 6, padX: 4, padY: 4));

        _titleLabel.AddThemeColorOverride("font_color", textBright);
        _titleIcon.SelfModulate = textBright;
        _pathLabel.AddThemeColorOverride("font_color", textMuted);
        _emptyMessage.AddThemeColorOverride("font_color", textMuted);
        _footerStatsLabel.AddThemeColorOverride("font_color", textMuted);

        _errorBadge.AddThemeStyleboxOverride("panel", GodotStyleFactory.CreateBadgeStyle(GodotStyleFactory.WithAlpha(DangerHex, 0.2f), danger, cornerRadius: 10, padX: 8, padY: 3));
        _errorBadgeLabel.AddThemeColorOverride("font_color", danger);
        _warningBadge.AddThemeStyleboxOverride("panel", GodotStyleFactory.CreateBadgeStyle(GodotStyleFactory.WithAlpha(WarningHex, 0.2f), warning, cornerRadius: 10, padX: 8, padY: 3));
        _warningBadgeLabel.AddThemeColorOverride("font_color", warning);

        ApplySecondaryButtonTheme(_copyAllBtn, false, 14, 6);
        ApplySecondaryButtonTheme(_closeBtn, false, 18, 6);
    }

    private void ApplySecondaryButtonTheme(Button button, bool isSelected, int padX, int padY)
    {
        var bg = GodotStyleFactory.ParseHex(_palette.CardHeaderBackgroundHex);
        var accent = GodotStyleFactory.ParseHex(_palette.PrimaryAccentHex);
        var border = isSelected ? accent : GodotStyleFactory.ParseHex(_palette.CardBorderColorHex);
        var text = GodotStyleFactory.ParseHex(isSelected ? _palette.PrimaryTextHex : _palette.SecondaryTextHex);
        GodotStyleFactory.ApplyButtonTheme(button, isSelected ? bg.Lightened(0.08f) : bg, border, text, cornerRadius: 3, padX: padX, padY: padY);
    }

    private void RefreshHeader()
    {
        if (_viewModel == null) return;

        _pathLabel.Text = $"File: {_viewModel.LogFilePath}";
        _pathLabel.TooltipText = _viewModel.LogFilePath;
        _errorBadgeLabel.Text = $"{_viewModel.ErrorCount} Errors";
        _warningBadgeLabel.Text = $"{_viewModel.WarningCount} Warnings";
        _footerStatsLabel.Text = $"Scanned last {_viewModel.TotalLinesAnalyzed} log lines.";
    }

    private void RefreshFilterButtons()
    {
        if (_viewModel == null) return;

        ApplySecondaryButtonTheme(_filterAllBtn, _viewModel.IsAllFilterSelected, 10, 4);
        ApplySecondaryButtonTheme(_filterErrorsBtn, _viewModel.IsErrorsFilterSelected, 10, 4);
        ApplySecondaryButtonTheme(_filterWarningsBtn, _viewModel.IsWarningsFilterSelected, 10, 4);
    }

    private void OnViewModelPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(LogAnalysisViewModel.IsAllFilterSelected)
            or nameof(LogAnalysisViewModel.IsErrorsFilterSelected)
            or nameof(LogAnalysisViewModel.IsWarningsFilterSelected))
        {
            RefreshFilterButtons();
        }
    }

    private void PopulateIssues()
    {
        ClearIssueRows();
        if (_viewModel == null) return;

        bool hasIssues = _viewModel.HasIssues;
        _emptyState.Visible = !hasIssues;
        _issuesScroll.Visible = hasIssues;
        _copyAllBtn.Disabled = !hasIssues;

        for (int i = 0; i < _viewModel.DisplayedIssues.Count; i++)
        {
            _issuesStack.AddChild(BuildIssueRow(_viewModel.DisplayedIssues[i]));
        }
    }

    private Control BuildIssueRow(LogIssueItemViewModel issue)
    {
        string levelHex = issue.IsError ? DangerHex : WarningHex;
        var rowPanel = new PanelContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill };
        var rowStyle = GodotStyleFactory.CreateBadgeStyle(
            GodotStyleFactory.ParseHex(_palette.CardHeaderBackgroundHex),
            GodotStyleFactory.ParseHex(levelHex),
            cornerRadius: 4,
            padX: 8,
            padY: 6);
        rowStyle.BorderWidthLeft = 2;
        rowStyle.BorderWidthTop = 0;
        rowStyle.BorderWidthRight = 0;
        rowStyle.BorderWidthBottom = 0;
        rowPanel.AddThemeStyleboxOverride("panel", rowStyle);

        var rowVBox = new VBoxContainer();
        rowVBox.AddThemeConstantOverride("separation", 6);
        rowPanel.AddChild(rowVBox);

        var topHBox = new HBoxContainer();
        topHBox.AddThemeConstantOverride("separation", 8);
        rowVBox.AddChild(topHBox);

        topHBox.AddChild(CreateMonoLabel(issue.Timestamp.ToString("HH:mm:ss.fff"), 11, _palette.MutedTextHex));
        topHBox.AddChild(CreateLevelBadge(issue.Level, levelHex, issue.IsError));
        topHBox.AddChild(CreateSubsystemBlock(issue));

        var msgLabel = CreateLabel(issue.Message, 12);
        msgLabel.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        msgLabel.AutowrapMode = TextServer.AutowrapMode.WordSmart;
        msgLabel.EnableTextContextMenu();
        msgLabel.AddThemeColorOverride("font_color", GodotStyleFactory.ParseHex(_palette.PrimaryTextHex));
        topHBox.AddChild(msgLabel);

        var detailsPanel = issue.HasExpandableContent ? CreateDetailsPanel(issue) : null;
        topHBox.AddChild(CreateRowActions(issue, detailsPanel));
        if (detailsPanel != null)
        {
            rowVBox.AddChild(detailsPanel);
        }

        return rowPanel;
    }

    private Control CreateLevelBadge(string level, string levelHex, bool isError)
    {
        var badge = new PanelContainer { SizeFlagsVertical = SizeFlags.ShrinkCenter };
        var bg = GodotStyleFactory.WithAlpha(levelHex, isError ? 0.27f : 0.2f);
        var style = GodotStyleFactory.CreateBadgeStyle(bg, bg, cornerRadius: 3, padX: 5, padY: 1);
        badge.AddThemeStyleboxOverride("panel", style);
        badge.AddChild(CreateMonoLabel(level, 10, levelHex));
        return badge;
    }

    private Control CreateSubsystemBlock(LogIssueItemViewModel issue)
    {
        var box = new HBoxContainer { SizeFlagsVertical = SizeFlags.ShrinkCenter };
        box.AddThemeConstantOverride("separation", 6);
        box.AddChild(CreateMonoLabel($"[{issue.Subsystem}]", 11, BrassBrightHex));

        if (issue.IsGrouped)
        {
            var badge = new PanelContainer { SizeFlagsVertical = SizeFlags.ShrinkCenter };
            badge.AddThemeStyleboxOverride("panel", GodotStyleFactory.CreateBadgeStyle(
                GodotStyleFactory.ParseHex(GroupBadgeBgHex),
                GodotStyleFactory.ParseHex(GroupBadgeBorderHex),
                cornerRadius: 3,
                padX: 4,
                padY: 1));
            badge.AddChild(CreateMonoLabel(issue.GroupBadgeText, 10, GroupBadgeTextHex));
            box.AddChild(badge);
        }

        return box;
    }

    private PanelContainer CreateDetailsPanel(LogIssueItemViewModel issue)
    {
        var panel = new PanelContainer { Visible = issue.IsExpanded };
        var bg = GodotStyleFactory.ParseHex(DetailsBgHex);
        panel.AddThemeStyleboxOverride("panel", GodotStyleFactory.CreateBadgeStyle(bg, GodotStyleFactory.ParseHex(BorderDarkHex), cornerRadius: 3, padX: 8, padY: 8));

        var details = new TextEdit
        {
            Text = issue.DetailsText,
            Editable = false,
            WrapMode = TextEdit.LineWrappingMode.Boundary,
            ScrollFitContentHeight = true,
            SizeFlagsHorizontal = SizeFlags.ExpandFill
        };
        var empty = new StyleBoxEmpty();
        details.AddThemeStyleboxOverride("normal", empty);
        details.AddThemeStyleboxOverride("read_only", empty);
        details.AddThemeStyleboxOverride("focus", empty);
        details.AddThemeColorOverride("font_readonly_color", GodotStyleFactory.ParseHex(DetailsTextHex));
        details.AddThemeColorOverride("font_color", GodotStyleFactory.ParseHex(DetailsTextHex));
        details.AddThemeFontOverride("font", GodotFonts.Mono);
        details.SetAppFontSize(11);
        panel.AddChild(details.WithAutomationId("LogAnalysis.IssueDetails", "Issue details"));
        return panel;
    }

    private Control CreateRowActions(LogIssueItemViewModel issue, PanelContainer? detailsPanel)
    {
        var actions = new HBoxContainer { SizeFlagsVertical = SizeFlags.ShrinkCenter };
        actions.AddThemeConstantOverride("separation", 4);

        if (detailsPanel != null)
        {
            var detailsBtn = CreateRowButton("Details", issue.IsExpanded);
            void OnDetailsPressed() => issue.ToggleExpand();
            void OnIssuePropertyChanged(object? sender, PropertyChangedEventArgs e)
            {
                if (e.PropertyName != nameof(LogIssueItemViewModel.IsExpanded) || !GodotObject.IsInstanceValid(detailsPanel)) return;
                detailsPanel.Visible = issue.IsExpanded;
                ApplySecondaryButtonTheme(detailsBtn, issue.IsExpanded, 6, 2);
            }

            detailsBtn.Pressed += OnDetailsPressed;
            issue.PropertyChanged += OnIssuePropertyChanged;
            TrackRowButton(detailsBtn, OnDetailsPressed);
            _itemTeardowns.Add(() => issue.PropertyChanged -= OnIssuePropertyChanged);
            actions.AddChild(detailsBtn.WithAutomationId("LogAnalysis.ExpandIssue"));
        }

        var copyBtn = CreateRowButton("Copy", false);
        copyBtn.TooltipText = "Copy issue to clipboard";
        void OnCopyPressed() => ObserveClipboardTask(issue.CopyIssueAsync(), "CopyIssueAsync");
        copyBtn.Pressed += OnCopyPressed;
        TrackRowButton(copyBtn, OnCopyPressed);
        actions.AddChild(copyBtn.WithAutomationId("LogAnalysis.CopyIssue"));

        return actions;
    }

    private Button CreateRowButton(string text, bool isSelected)
    {
        var btn = new Button { Text = text };
        btn.SetAppFontSize(10);
        ApplySecondaryButtonTheme(btn, isSelected, 6, 2);
        return btn;
    }

    private void TrackRowButton(Button btn, Action onPressed)
    {
        var juice = GodotVfxHelper.AttachButtonJuice(btn);
        _itemTeardowns.Add(() =>
        {
            juice.Invoke();
            if (GodotObject.IsInstanceValid(btn))
            {
                btn.Pressed -= onPressed;
            }
        });
    }

    private Button CreateWiredButton(string text, Action onPressed)
    {
        var btn = new Button { Text = text };
        btn.SetAppFontSize(12);
        btn.Pressed += onPressed;
        _uiTeardowns.Add(() => { if (GodotObject.IsInstanceValid(btn)) btn.Pressed -= onPressed; });
        _uiTeardowns.Add(GodotVfxHelper.AttachButtonJuice(btn));
        return btn;
    }

    private static PanelContainer CreatePill(out Label label)
    {
        var pill = new PanelContainer { SizeFlagsVertical = SizeFlags.ShrinkCenter };
        label = CreateLabel(string.Empty, 11);
        pill.AddChild(label);
        return pill;
    }

    private static Label CreateLabel(string text, int fontSize)
    {
        var label = new Label { Text = text };
        label.SetAppFontSize(fontSize);
        return label;
    }

    private Label CreateMonoLabel(string text, int fontSize, string colorHex)
    {
        var label = CreateLabel(text, fontSize);
        label.SizeFlagsVertical = SizeFlags.ShrinkCenter;
        label.AddThemeFontOverride("font", GodotFonts.Mono);
        label.AddThemeColorOverride("font_color", GodotStyleFactory.ParseHex(colorHex));
        return label;
    }

    private static void ObserveClipboardTask(Task task, string operation)
    {
        task.ContinueWith(
            t => GD.PrintErr($"[LogAnalysisModalViewNode] {operation} failed: {t.Exception?.GetBaseException().Message}"),
            TaskContinuationOptions.OnlyOnFaulted);
    }

    private void ClearIssueRows()
    {
        for (int i = 0; i < _itemTeardowns.Count; i++)
        {
            _itemTeardowns[i].Invoke();
        }
        _itemTeardowns.Clear();

        if (_issuesStack == null) return;
        foreach (Node child in _issuesStack.GetChildren())
        {
            child.QueueFree();
        }
    }

    private void OnFilterAllPressed()
    {
        _viewModel?.FilterAll();
        PopulateIssues();
    }

    private void OnFilterErrorsPressed()
    {
        _viewModel?.FilterErrors();
        PopulateIssues();
    }

    private void OnFilterWarningsPressed()
    {
        _viewModel?.FilterWarnings();
        PopulateIssues();
    }

    private void OnCopyAllPressed()
    {
        if (_viewModel == null) return;
        ObserveClipboardTask(_viewModel.CopyAllIssuesAsync(), "CopyAllIssuesAsync");
    }

    private void OnClosePressed()
    {
        if (_viewModel != null)
        {
            _viewModel.Close();
        }
        else
        {
            CloseModal();
        }
    }
}
