using System;
using System.Collections.Generic;
using System.Collections.Specialized;
using System.ComponentModel;
using Godot;
using WonderBuild.Brain.Godot.Common;
using WonderBuild.Brain.Godot.Themes;
using WonderBuild.Brain.Godot.Views.Components;
using WonderBuild.Core.Configuration;
using WonderBuild.Presentation.Common;
using WonderBuild.Presentation.ViewModels;

namespace WonderBuild.Brain.Godot.Views;

/// <summary>
/// Model Benchmark modal overlay bound to <see cref="ModelBenchmarkViewModel"/>. The card is centred and follows the
/// window size; the case list / inspector and the results / comparison areas are split panes the user can drag.
/// Sections: setup (subject and judge), the run's scorecard, the cases with their checks and answers, and saved runs
/// with a comparison table.
/// </summary>
public sealed partial class ModelBenchmarkModalViewNode : Control
{
    private const int TitleSize = 16;
    private const int BodySize = 12;
    private const int CaptionSize = 11;
    private const int StatValueSize = 16;

    private static readonly string[] CaseColumns = { "Group", "Case", "Quality", "Mech", "Judge", "Speed", "Time" };
    private static readonly string[] CategoryColumns = { "Group", "Cases", "Clean", "Quality", "Speed", "Median" };
    private static readonly string[] ComparisonColumns = { "Case", "Base Q", "Q", "Δ Q", "Base time", "Time", "New drift" };

    private readonly List<Action> _uiTeardowns = new();
    private readonly List<Label> _captionLabels = new();
    private readonly List<Label> _bodyLabels = new();
    private readonly List<OptionButton> _dropdowns = new();
    private readonly List<TextEdit> _editors = new();
    private readonly List<PanelContainer> _sections = new();
    private readonly List<PanelContainer> _statTiles = new();
    private readonly List<Tree> _trees = new();

    private ModelBenchmarkViewModel? _viewModel;
    private CelestialThemeDescriptor _palette = CelestialThemePalette.Get(CelestialGraphTheme.CopernicanHeliocentric);
    private bool _suppressCallbacks;

    private PanelContainer _modalCard = null!;
    private Label _titleLabel = null!;
    private Label _subtitleLabel = null!;

    private OptionButton _subjectDropdown = null!;
    private OptionButton _thinkingDropdown = null!;
    private OptionButton _filterDropdown = null!;
    private OptionButton _judgeModeDropdown = null!;
    private OptionButton _judgeProfileDropdown = null!;
    private OptionButton _judgeThinkingDropdown = null!;
    private Button _runBtn = null!;
    private Button _cancelBtn = null!;
    private Label _statusLabel = null!;
    private PromptBarWorkingSpinner _spinner = null!;
    private SegmentedProgressStrip _progressStrip = null!;
    private Label _progressCountLabel = null!;
    private Label _selfJudgeWarningLabel = null!;
    private Label _errorLabel = null!;

    private Control _summarySection = null!;
    private Label _qualityValue = null!;
    private Label _speedValue = null!;
    private Label _cleanValue = null!;
    private Label _medianValue = null!;
    private Label _ttftValue = null!;
    private Label _tokPerSecValue = null!;
    private Tree _categoryTree = null!;
    private Label _tokensLabel = null!;
    private Label _advisoryLabel = null!;
    private Label _issuesLabel = null!;

    private Tree _casesTree = null!;
    private Button _rejudgeCaseBtn = null!;
    private Button _rejudgeFlaggedBtn = null!;
    private TabContainer _inspectorTabs = null!;
    private TextEdit _detailsText = null!;
    private TextEdit _rawAnswerText = null!;
    private TextEdit _goldenAnswerText = null!;

    private OptionButton _historyDropdown = null!;
    private OptionButton _baselineDropdown = null!;
    private Button _deleteRunBtn = null!;
    private Label _comparisonTitle = null!;
    private HBoxContainer _comparisonChips = null!;
    private Label _comparisonDeltas = null!;
    private Tree _comparisonTree = null!;
    private Label _comparisonEmptyLabel = null!;

    private TabContainer _pageTabs = null!;
    private OptionButton _boardGroupDropdown = null!;
    private OptionButton _boardLevelDropdown = null!;
    private OptionButton _boardMetricDropdown = null!;
    private HBoxContainer _boardLegend = null!;
    private Label _boardTitle = null!;
    private LeaderboardBarChart _boardChart = null!;
    private Label _boardEmptyLabel = null!;
    private Label _boardNote = null!;
    private Button _boardResetBtn = null!;
    private Button _boardCountAllBtn = null!;

    private Button _copyBtn = null!;
    private Button _closeBtn = null!;

    public override void _Ready()
    {
        this.WithAutomationId("ModelBenchmark", "Model benchmark");
        Visible = false;
        // Anchors and offsets: anchors alone leave the overlay zero-sized, which put the "centred" card at the corner.
        SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
        MouseFilter = MouseFilterEnum.Stop;

        BuildLayout();

        var viewport = GetViewport();
        viewport.SizeChanged += OnViewportSizeChanged;
        _uiTeardowns.Add(() => { if (GodotObject.IsInstanceValid(viewport)) viewport.SizeChanged -= OnViewportSizeChanged; });
    }

    public void OpenModal(ModelBenchmarkViewModel viewModel)
    {
        ArgumentNullException.ThrowIfNull(viewModel);
        Unbind();

        _viewModel = viewModel;
        _viewModel.PropertyChanged += OnViewModelPropertyChanged;
        _viewModel.CaseResults.CollectionChanged += OnCasesChanged;
        _viewModel.SavedRuns.CollectionChanged += OnSavedRunsChanged;
        _viewModel.AvailableReasoningLevels.CollectionChanged += OnReasoningLevelsChanged;
        _viewModel.AvailableJudgeReasoningLevels.CollectionChanged += OnReasoningLevelsChanged;
        _viewModel.RequestClose += OnRequestClose;

        _palette = CelestialThemePalette.Get(UserSettingsManager.Instance.Current.GraphTheme);
        ApplyPalette();
        FitCardToViewport();
        SyncAllFromViewModel();

        Visible = true;
        MoveToFront();
        _closeBtn.GrabFocus();
    }

    public void Unbind()
    {
        if (_viewModel != null)
        {
            _viewModel.PropertyChanged -= OnViewModelPropertyChanged;
            _viewModel.CaseResults.CollectionChanged -= OnCasesChanged;
            _viewModel.SavedRuns.CollectionChanged -= OnSavedRunsChanged;
            _viewModel.AvailableReasoningLevels.CollectionChanged -= OnReasoningLevelsChanged;
            _viewModel.AvailableJudgeReasoningLevels.CollectionChanged -= OnReasoningLevelsChanged;
            _viewModel.RequestClose -= OnRequestClose;
            _viewModel.Dispose();
            _viewModel = null;
        }
        Visible = false;
    }

    public override void _UnhandledKeyInput(InputEvent @event)
    {
        if (!Visible || _viewModel == null || @event is not InputEventKey { Pressed: true, Echo: false } keyEvent)
        {
            return;
        }

        if (keyEvent.Keycode == Key.Escape)
        {
            _viewModel.CloseCommand.Execute(null);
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

    private void OnRequestClose() => Unbind();

    private void OnViewportSizeChanged()
    {
        if (Visible) FitCardToViewport();
    }

    /// <summary>The card takes most of the window (never less than a usable minimum, never more than the window).</summary>
    private void FitCardToViewport()
    {
        Vector2 vp = GetViewportRect().Size;
        float w = Mathf.Min(Mathf.Max(vp.X * 0.92f, 900f), vp.X - 24f);
        float h = Mathf.Min(Mathf.Max(vp.Y * 0.9f, 600f), vp.Y - 24f);
        _modalCard.CustomMinimumSize = new Vector2(Mathf.Min(w, 1600f), Mathf.Min(h, 1150f));
    }

    private void OnViewModelPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        switch (e.PropertyName)
        {
            case nameof(ModelBenchmarkViewModel.SelectedHistoryRun):
            case nameof(ModelBenchmarkViewModel.BaselineHistoryRun):
                SyncHistorySelection();
                break;
            case nameof(ModelBenchmarkViewModel.CurrentRun):
                SyncSummary();
                break;
            case nameof(ModelBenchmarkViewModel.Comparison):
                SyncComparison();
                break;
            case nameof(ModelBenchmarkViewModel.SelectedCase):
                SelectCaseRow();
                SyncSelectedCaseEditors();
                break;
            case nameof(ModelBenchmarkViewModel.CurrentCaseTitle):
            case nameof(ModelBenchmarkViewModel.CurrentCaseStage):
                SyncCasesTree();
                break;
            case nameof(ModelBenchmarkViewModel.Leaderboard):
                SyncLeaderboard();
                break;
            case nameof(ModelBenchmarkViewModel.SelectedReasoningEffort):
            case nameof(ModelBenchmarkViewModel.SelectedJudgeReasoningEffort):
                SyncThinkingDropdowns();
                break;
        }
        SyncStatus();
    }

    private void OnCasesChanged(object? sender, NotifyCollectionChangedEventArgs e) => SyncCasesTree();

    private void OnSavedRunsChanged(object? sender, NotifyCollectionChangedEventArgs e) => SyncHistoryLists();

    private void OnReasoningLevelsChanged(object? sender, NotifyCollectionChangedEventArgs e) => SyncThinkingDropdowns();

    // --- Layout ---

    private void BuildLayout()
    {
        var backdrop = new ColorRect { Color = new Color(0.02f, 0.03f, 0.05f, 0.78f), MouseFilter = MouseFilterEnum.Stop };
        AddChild(backdrop);
        backdrop.SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);

        var center = new CenterContainer();
        AddChild(center);
        center.SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);

        _modalCard = new PanelContainer { CustomMinimumSize = new Vector2(900, 600) };
        center.AddChild(_modalCard);

        var root = new VBoxContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill, SizeFlagsVertical = SizeFlags.ExpandFill };
        root.AddThemeConstantOverride("separation", 10);
        _modalCard.AddChild(root);

        root.AddChild(BuildHeader());

        // "Run" holds one run (setup, scorecard, cases, saved runs); "Leaderboard" ranks every saved run.
        _pageTabs = new TabContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill, SizeFlagsVertical = SizeFlags.ExpandFill };
        _pageTabs.WithAutomationId("Benchmark.Pages", "Benchmark pages");
        root.AddChild(_pageTabs);

        var runPage = new VBoxContainer { Name = "Run", SizeFlagsHorizontal = SizeFlags.ExpandFill, SizeFlagsVertical = SizeFlags.ExpandFill };
        runPage.AddThemeConstantOverride("separation", 10);
        _pageTabs.AddChild(runPage);
        runPage.AddChild(BuildSetupSection());
        _summarySection = BuildSummarySection();
        runPage.AddChild(_summarySection);

        // Cases + inspector above, saved runs + comparison below; the user drags the divider.
        var vsplit = new VSplitContainer { SizeFlagsVertical = SizeFlags.ExpandFill };
        vsplit.AddThemeConstantOverride("separation", 10);
        runPage.AddChild(vsplit);
        vsplit.AddChild(BuildCasesArea());
        vsplit.AddChild(BuildHistorySection());

        _pageTabs.AddChild(BuildLeaderboardPage());

        root.AddChild(BuildFooter());
    }

    private Control BuildLeaderboardPage()
    {
        var page = new VBoxContainer { Name = "Leaderboard", SizeFlagsHorizontal = SizeFlags.ExpandFill, SizeFlagsVertical = SizeFlags.ExpandFill };
        page.AddThemeConstantOverride("separation", 10);

        var section = Section(out var body);
        section.SizeFlagsVertical = SizeFlags.ExpandFill;
        page.AddChild(section);

        var filters = new HBoxContainer();
        filters.AddThemeConstantOverride("separation", 8);
        body.AddChild(filters);

        filters.AddChild(Caption("Cases"));
        _boardGroupDropdown = CreateDropdown("Benchmark.Leaderboard.Group", "Leaderboard cases", idx =>
        {
            if (!_suppressCallbacks && _viewModel != null && idx >= 0 && idx < _viewModel.AvailableCategoryFilters.Count)
                _viewModel.LeaderboardGroup = _viewModel.AvailableCategoryFilters[(int)idx];
        });
        _boardGroupDropdown.CustomMinimumSize = new Vector2(120, 26);
        filters.AddChild(_boardGroupDropdown);

        filters.AddChild(new Control { CustomMinimumSize = new Vector2(6, 0) });
        filters.AddChild(Caption("Thinking"));
        _boardLevelDropdown = CreateDropdown("Benchmark.Leaderboard.Thinking", "Leaderboard thinking level", idx =>
        {
            if (!_suppressCallbacks && _viewModel != null && idx >= 0 && idx < _viewModel.AvailableLeaderboardLevels.Count)
                _viewModel.LeaderboardLevel = _viewModel.AvailableLeaderboardLevels[(int)idx];
        });
        _boardLevelDropdown.CustomMinimumSize = new Vector2(100, 26);
        filters.AddChild(_boardLevelDropdown);

        filters.AddChild(new Control { CustomMinimumSize = new Vector2(6, 0) });
        filters.AddChild(Caption("Rank by"));
        _boardMetricDropdown = CreateDropdown("Benchmark.Leaderboard.Metric", "Leaderboard ranking", idx =>
        {
            if (!_suppressCallbacks && _viewModel != null && idx >= 0 && idx < _viewModel.AvailableLeaderboardMetrics.Count)
                _viewModel.LeaderboardMetric = _viewModel.AvailableLeaderboardMetrics[(int)idx];
        });
        _boardMetricDropdown.CustomMinimumSize = new Vector2(100, 26);
        filters.AddChild(_boardMetricDropdown);

        filters.AddChild(new Control { SizeFlagsHorizontal = SizeFlags.ExpandFill });
        _boardLegend = new HBoxContainer();
        _boardLegend.AddThemeConstantOverride("separation", 4);
        filters.AddChild(_boardLegend);

        _boardTitle = Body(string.Empty);
        _boardTitle.AddThemeFontOverride("font", GodotFonts.SemiBold);
        body.AddChild(_boardTitle);

        var scroll = new ScrollContainer
        {
            SizeFlagsVertical = SizeFlags.ExpandFill,
            HorizontalScrollMode = ScrollContainer.ScrollMode.Disabled
        };
        body.AddChild(scroll);
        _boardChart = new LeaderboardBarChart { SizeFlagsHorizontal = SizeFlags.ExpandFill };
        _boardChart.SetAppFontSize(BodySize);
        _boardChart.WithAutomationId("Benchmark.Leaderboard.Chart", "Leaderboard chart");
        scroll.AddChild(_boardChart);

        _boardEmptyLabel = Caption("No ranked runs for these filters.");
        _boardEmptyLabel.HorizontalAlignment = HorizontalAlignment.Center;
        body.AddChild(_boardEmptyLabel);

        // Reset counts only runs from now on (saved runs are kept); Count all runs undoes it.
        var footer = new HBoxContainer();
        footer.AddThemeConstantOverride("separation", 8);
        body.AddChild(footer);

        _boardNote = Caption(string.Empty);
        _boardNote.AutowrapMode = TextServer.AutowrapMode.WordSmart;
        _boardNote.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        footer.AddChild(_boardNote);

        _boardResetBtn = CreateWiredButton("Reset leaderboard", "Benchmark.Leaderboard.Reset", () => _viewModel?.ResetLeaderboardCommand.Execute(null));
        _boardResetBtn.TooltipText = "Count only runs from now on, e.g. after a prompt or scoring change. Saved runs are kept.";
        _boardResetBtn.SizeFlagsVertical = SizeFlags.ShrinkBegin;
        footer.AddChild(_boardResetBtn);

        _boardCountAllBtn = CreateWiredButton("Count all runs", "Benchmark.Leaderboard.CountAll", () => _viewModel?.CountAllRunsCommand.Execute(null));
        _boardCountAllBtn.TooltipText = "Count every saved run again, including those from before the reset.";
        _boardCountAllBtn.SizeFlagsVertical = SizeFlags.ShrinkBegin;
        footer.AddChild(_boardCountAllBtn);

        return page;
    }

    private Control BuildHeader()
    {
        var box = new VBoxContainer();
        box.AddThemeConstantOverride("separation", 2);
        _titleLabel = new Label { Text = "Model Benchmark" };
        _titleLabel.AddThemeFontOverride("font", GodotFonts.SemiBold);
        _titleLabel.SetAppFontSize(TitleSize);
        box.AddChild(_titleLabel);
        _subtitleLabel = Caption("Runs a profile on fixed hydration, plan and coding cases, scores each answer, and saves the run for comparison.");
        box.AddChild(_subtitleLabel);
        return box;
    }

    private Control BuildSetupSection()
    {
        var section = Section(out var body);

        var fields = new HBoxContainer();
        fields.AddThemeConstantOverride("separation", 18);
        body.AddChild(fields);

        var subjectGroup = FieldGroup(fields, "SUBJECT");
        _subjectDropdown = AddField(subjectGroup, "Profile", "Benchmark.SubjectProfile", 2.2f, idx =>
        {
            if (!_suppressCallbacks && _viewModel != null && idx >= 0 && idx < _viewModel.AvailableProfileNames.Count)
                _viewModel.SelectedSubjectProfile = _viewModel.AvailableProfileNames[(int)idx];
        });
        _thinkingDropdown = AddField(subjectGroup, "Thinking", "Benchmark.Thinking", 1f, idx =>
        {
            if (!_suppressCallbacks && _viewModel != null && idx >= 0 && idx < _viewModel.AvailableReasoningLevels.Count)
                _viewModel.SelectedReasoningEffort = _viewModel.AvailableReasoningLevels[(int)idx];
        });
        _filterDropdown = AddField(subjectGroup, "Cases", "Benchmark.Filter", 1f, idx =>
        {
            if (!_suppressCallbacks && _viewModel != null && idx >= 0 && idx < _viewModel.AvailableCategoryFilters.Count)
                _viewModel.SelectedCategoryFilter = _viewModel.AvailableCategoryFilters[(int)idx];
        });

        var judgeGroup = FieldGroup(fields, "JUDGE");
        _judgeModeDropdown = AddField(judgeGroup, "Mode", "Benchmark.JudgeMode", 1.4f, idx =>
        {
            if (!_suppressCallbacks && _viewModel != null && idx >= 0 && idx < _viewModel.AvailableJudgeModes.Count)
                _viewModel.SelectedJudgeMode = _viewModel.AvailableJudgeModes[(int)idx];
        });
        _judgeProfileDropdown = AddField(judgeGroup, "Profile", "Benchmark.JudgeProfile", 2.2f, idx =>
        {
            if (!_suppressCallbacks && _viewModel != null && idx >= 0 && idx < _viewModel.AvailableProfileNames.Count)
                _viewModel.SelectedJudgeProfile = _viewModel.AvailableProfileNames[(int)idx];
        });
        _judgeThinkingDropdown = AddField(judgeGroup, "Thinking", "Benchmark.JudgeThinking", 1f, idx =>
        {
            if (!_suppressCallbacks && _viewModel != null && idx >= 0 && idx < _viewModel.AvailableJudgeReasoningLevels.Count)
                _viewModel.SelectedJudgeReasoningEffort = _viewModel.AvailableJudgeReasoningLevels[(int)idx];
        });

        var actionRow = new HBoxContainer();
        actionRow.AddThemeConstantOverride("separation", 8);
        body.AddChild(actionRow);

        _runBtn = CreateWiredButton("Run Benchmark", "Benchmark.Run", () => _viewModel?.RunBenchmarkCommand.Execute(null));
        actionRow.AddChild(_runBtn);
        _cancelBtn = CreateWiredButton("Cancel", "Benchmark.Cancel", () => _viewModel?.CancelBenchmarkCommand.Execute(null));
        actionRow.AddChild(_cancelBtn);

        // The app's model-call spinner, shown while the run is waiting on a model.
        var spinnerSlot = new CenterContainer { CustomMinimumSize = new Vector2(18, 0) };
        _spinner = new PromptBarWorkingSpinner { CustomMinimumSize = new Vector2(14, 14), Visible = false };
        spinnerSlot.AddChild(_spinner);
        actionRow.AddChild(spinnerSlot);

        _statusLabel = Body("Ready.");
        _statusLabel.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        _statusLabel.TextOverrunBehavior = TextServer.OverrunBehavior.TrimEllipsis;
        _statusLabel.ClipText = true;
        actionRow.AddChild(_statusLabel);

        // One segment per case, shown only while a run is in progress (an idle empty bar read as a stray scrollbar).
        _progressStrip = new SegmentedProgressStrip
        {
            CustomMinimumSize = new Vector2(280, 8),
            SizeFlagsVertical = SizeFlags.ShrinkCenter,
            Visible = false
        };
        _progressStrip.WithAutomationId("Benchmark.Progress", "Benchmark progress");
        actionRow.AddChild(_progressStrip);
        _progressCountLabel = Body(string.Empty);
        _progressCountLabel.CustomMinimumSize = new Vector2(40, 0);
        _progressCountLabel.HorizontalAlignment = HorizontalAlignment.Right;
        _progressCountLabel.Visible = false;
        actionRow.AddChild(_progressCountLabel);

        _selfJudgeWarningLabel = Body("Self-judged: a different, trusted judge profile gives scores you can compare across models.");
        _selfJudgeWarningLabel.AutowrapMode = TextServer.AutowrapMode.WordSmart;
        _selfJudgeWarningLabel.Visible = false;
        body.AddChild(_selfJudgeWarningLabel);

        _errorLabel = Body(string.Empty);
        _errorLabel.AutowrapMode = TextServer.AutowrapMode.WordSmart;
        _errorLabel.Visible = false;
        body.AddChild(_errorLabel);

        return section;
    }

    private Control BuildSummarySection()
    {
        var section = Section(out var body);

        var row = new HBoxContainer();
        row.AddThemeConstantOverride("separation", 12);
        body.AddChild(row);

        var tiles = new GridContainer { Columns = 3 };
        tiles.AddThemeConstantOverride("h_separation", 6);
        tiles.AddThemeConstantOverride("v_separation", 6);
        row.AddChild(tiles);
        _qualityValue = AddStatTile(tiles, "QUALITY");
        _speedValue = AddStatTile(tiles, "SPEED");
        _cleanValue = AddStatTile(tiles, "CLEAN ANSWERS");
        _medianValue = AddStatTile(tiles, "MEDIAN TIME");
        _ttftValue = AddStatTile(tiles, "FIRST TOKEN");
        _tokPerSecValue = AddStatTile(tiles, "OUTPUT SPEED");

        _categoryTree = CreateTree(CategoryColumns, expandColumn: 0);
        _categoryTree.CustomMinimumSize = new Vector2(380, 0);
        _categoryTree.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        _categoryTree.SelectMode = Tree.SelectModeEnum.Row;
        _categoryTree.FocusMode = FocusModeEnum.None;
        _categoryTree.WithAutomationId("Benchmark.Categories", "Scores by group");
        row.AddChild(_categoryTree);

        _issuesLabel = Body(string.Empty);
        _issuesLabel.AutowrapMode = TextServer.AutowrapMode.WordSmart;
        _issuesLabel.Visible = false;
        body.AddChild(_issuesLabel);

        _advisoryLabel = Body(string.Empty);
        _advisoryLabel.AutowrapMode = TextServer.AutowrapMode.WordSmart;
        body.AddChild(_advisoryLabel);

        _tokensLabel = Caption(string.Empty);
        body.AddChild(_tokensLabel);

        section.Visible = false;
        return section;
    }

    private Control BuildCasesArea()
    {
        var area = new VBoxContainer { SizeFlagsVertical = SizeFlags.ExpandFill, CustomMinimumSize = new Vector2(0, 210) };
        area.AddThemeConstantOverride("separation", 6);

        // Grading again: the selected case, or every case whose judge failed or whose grade is an outlier.
        var toolbar = new HBoxContainer();
        toolbar.AddThemeConstantOverride("separation", 6);
        area.AddChild(toolbar);
        var casesCaption = Caption("CASES");
        casesCaption.AddThemeFontOverride("font", GodotFonts.SemiBold);
        toolbar.AddChild(casesCaption);
        toolbar.AddChild(new Control { SizeFlagsHorizontal = SizeFlags.ExpandFill });
        _rejudgeCaseBtn = CreateWiredButton("Rejudge case", "Benchmark.RejudgeCase", () => _viewModel?.RejudgeSelectedCaseCommand.Execute(null));
        toolbar.AddChild(_rejudgeCaseBtn);
        _rejudgeFlaggedBtn = CreateWiredButton("Rejudge flagged", "Benchmark.RejudgeFlagged", () => _viewModel?.RejudgeFlaggedCommand.Execute(null));
        toolbar.AddChild(_rejudgeFlaggedBtn);

        // Both panes expand, so the split starts at their stretch ratio (the cases table a little wider).
        var split = new HSplitContainer { SizeFlagsVertical = SizeFlags.ExpandFill, CustomMinimumSize = new Vector2(0, 180) };
        split.AddThemeConstantOverride("separation", 10);
        area.AddChild(split);

        _casesTree = CreateTree(CaseColumns, expandColumn: 1);
        _casesTree.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        _casesTree.SizeFlagsStretchRatio = 1.25f;
        _casesTree.WithAutomationId("Benchmark.Cases", "Benchmark cases");
        _casesTree.ItemSelected += OnCaseTreeItemSelected;
        _uiTeardowns.Add(() => { if (GodotObject.IsInstanceValid(_casesTree)) _casesTree.ItemSelected -= OnCaseTreeItemSelected; });
        split.AddChild(_casesTree);

        _inspectorTabs = new TabContainer
        {
            SizeFlagsHorizontal = SizeFlags.ExpandFill,
            SizeFlagsVertical = SizeFlags.ExpandFill,
            SizeFlagsStretchRatio = 1f
        };
        _inspectorTabs.WithAutomationId("Benchmark.Inspector", "Case details");
        split.AddChild(_inspectorTabs);

        _detailsText = CreateReadOnlyEditor("Checks");
        _inspectorTabs.AddChild(_detailsText);
        _rawAnswerText = CreateReadOnlyEditor("Model answer");
        _inspectorTabs.AddChild(_rawAnswerText);
        _goldenAnswerText = CreateReadOnlyEditor("Golden answer");
        _inspectorTabs.AddChild(_goldenAnswerText);

        return area;
    }

    private Control BuildHistorySection()
    {
        var section = Section(out var body);
        section.CustomMinimumSize = new Vector2(0, 190);

        var row = new HBoxContainer();
        row.AddThemeConstantOverride("separation", 8);
        body.AddChild(row);

        row.AddChild(Caption("Saved run"));
        _historyDropdown = CreateDropdown("Benchmark.SavedRun", "Saved run", idx =>
        {
            if (!_suppressCallbacks && _viewModel != null && idx >= 0 && idx < _viewModel.SavedRuns.Count)
                _viewModel.SelectedHistoryRun = _viewModel.SavedRuns[(int)idx];
        });
        _historyDropdown.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        row.AddChild(_historyDropdown);

        _deleteRunBtn = CreateWiredButton("Delete run", "Benchmark.DeleteRun", () => _viewModel?.DeleteSelectedRunCommand.Execute(null));
        _deleteRunBtn.TooltipText = "Delete the selected saved run";
        _deleteRunBtn.SizeFlagsVertical = SizeFlags.ShrinkCenter;
        row.AddChild(_deleteRunBtn);

        row.AddChild(new Control { CustomMinimumSize = new Vector2(10, 0) });
        row.AddChild(Caption("Compare with"));
        _baselineDropdown = CreateDropdown("Benchmark.BaselineRun", "Compare with", idx =>
        {
            if (!_suppressCallbacks && _viewModel != null && idx >= 0 && idx < _viewModel.SavedRuns.Count)
                _viewModel.BaselineHistoryRun = _viewModel.SavedRuns[(int)idx];
        });
        _baselineDropdown.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        row.AddChild(_baselineDropdown);

        var titleRow = new HBoxContainer();
        titleRow.AddThemeConstantOverride("separation", 8);
        body.AddChild(titleRow);
        _comparisonTitle = Body(string.Empty);
        _comparisonTitle.TextOverrunBehavior = TextServer.OverrunBehavior.TrimEllipsis;
        _comparisonTitle.ClipText = true;
        _comparisonTitle.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        titleRow.AddChild(_comparisonTitle);
        _comparisonChips = new HBoxContainer();
        _comparisonChips.AddThemeConstantOverride("separation", 4);
        titleRow.AddChild(_comparisonChips);

        _comparisonDeltas = Body(string.Empty);
        body.AddChild(_comparisonDeltas);

        _comparisonTree = CreateTree(ComparisonColumns, expandColumn: 0);
        _comparisonTree.SizeFlagsVertical = SizeFlags.ExpandFill;
        _comparisonTree.CustomMinimumSize = new Vector2(0, 80);
        _comparisonTree.WithAutomationId("Benchmark.Comparison", "Run comparison");
        body.AddChild(_comparisonTree);

        _comparisonEmptyLabel = Caption("Pick two different saved runs to compare them case by case.");
        body.AddChild(_comparisonEmptyLabel);

        return section;
    }

    private Control BuildFooter()
    {
        var footer = new HBoxContainer { Alignment = BoxContainer.AlignmentMode.End };
        footer.AddThemeConstantOverride("separation", 8);

        _copyBtn = CreateWiredButton("Copy Markdown report", "Benchmark.CopyReport", () => _viewModel?.CopyReportCommand.Execute(null));
        footer.AddChild(_copyBtn);
        _closeBtn = CreateWiredButton("Close", "Benchmark.Close", () => _viewModel?.CloseCommand.Execute(null));
        _closeBtn.TooltipText = "Close (Esc)";
        footer.AddChild(_closeBtn);
        return footer;
    }

    // --- Builders ---

    private PanelContainer Section(out VBoxContainer body)
    {
        var panel = new PanelContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill };
        _sections.Add(panel);
        body = new VBoxContainer();
        body.AddThemeConstantOverride("separation", 8);
        panel.AddChild(body);
        return panel;
    }

    private HBoxContainer FieldGroup(HBoxContainer parent, string title)
    {
        var group = new VBoxContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill };
        group.AddThemeConstantOverride("separation", 4);
        parent.AddChild(group);
        var heading = Caption(title);
        heading.AddThemeFontOverride("font", GodotFonts.SemiBold);
        group.AddChild(heading);
        var row = new HBoxContainer();
        row.AddThemeConstantOverride("separation", 6);
        group.AddChild(row);
        return row;
    }

    private OptionButton AddField(HBoxContainer row, string title, string automationId, float stretch, Action<long> onSelect)
    {
        var box = new VBoxContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill, SizeFlagsStretchRatio = stretch };
        box.AddThemeConstantOverride("separation", 2);
        box.AddChild(Caption(title));
        var opt = CreateDropdown(automationId, title, onSelect);
        opt.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        box.AddChild(opt);
        row.AddChild(box);
        return opt;
    }

    private OptionButton CreateDropdown(string automationId, string accessibleName, Action<long> onSelect)
    {
        // Long items (saved-run labels) must not widen the dialog: clip instead of fitting the longest item.
        var opt = new OptionButton
        {
            FitToLongestItem = false,
            ClipText = true,
            TextOverrunBehavior = TextServer.OverrunBehavior.TrimEllipsis,
            CustomMinimumSize = new Vector2(70, 26)
        };
        opt.WithAutomationId(automationId, accessibleName);
        void Handler(long idx) => onSelect(idx);
        opt.ItemSelected += Handler;
        _uiTeardowns.Add(() => { if (GodotObject.IsInstanceValid(opt)) opt.ItemSelected -= Handler; });
        _dropdowns.Add(opt);
        return opt;
    }

    private Label AddStatTile(GridContainer grid, string caption)
    {
        var tile = new PanelContainer { CustomMinimumSize = new Vector2(118, 0) };
        _statTiles.Add(tile);
        var box = new VBoxContainer();
        box.AddThemeConstantOverride("separation", 0);
        tile.AddChild(box);
        box.AddChild(Caption(caption));
        var value = new Label { Text = "-" };
        value.AddThemeFontOverride("font", GodotFonts.SemiBold);
        value.SetAppFontSize(StatValueSize);
        _bodyLabels.Add(value);
        box.AddChild(value);
        grid.AddChild(tile);
        return value;
    }

    private Tree CreateTree(string[] columns, int expandColumn)
    {
        var tree = new Tree
        {
            Columns = columns.Length,
            HideRoot = true,
            ColumnTitlesVisible = true,
            SelectMode = Tree.SelectModeEnum.Row,
            SizeFlagsVertical = SizeFlags.ExpandFill,
            ScrollHorizontalEnabled = false
        };
        for (int i = 0; i < columns.Length; i++)
        {
            tree.SetColumnTitle(i, columns[i]);
            bool expand = i == expandColumn;
            tree.SetColumnExpand(i, expand);
            tree.SetColumnClipContent(i, true);
            if (!expand)
            {
                tree.SetColumnCustomMinimumWidth(i, columns[i].Length > 6 ? 84 : 62);
            }
            tree.SetColumnTitleAlignment(i, i == expandColumn || i == 0 ? HorizontalAlignment.Left : HorizontalAlignment.Right);
        }
        _trees.Add(tree);
        return tree;
    }

    private Button CreateWiredButton(string text, string automationId, Action onPressed)
    {
        var btn = new Button { Text = text };
        btn.WithAutomationId(automationId, text);
        btn.Pressed += onPressed;
        _uiTeardowns.Add(() => { if (GodotObject.IsInstanceValid(btn)) btn.Pressed -= onPressed; });
        return btn;
    }

    private TextEdit CreateReadOnlyEditor(string name)
    {
        var editor = new TextEdit
        {
            Name = name,
            Editable = false,
            WrapMode = TextEdit.LineWrappingMode.Boundary,
            SizeFlagsHorizontal = SizeFlags.ExpandFill,
            SizeFlagsVertical = SizeFlags.ExpandFill
        };
        _editors.Add(editor);
        return editor;
    }

    private Label Caption(string text)
    {
        var label = new Label { Text = text, VerticalAlignment = VerticalAlignment.Center };
        label.SetAppFontSize(CaptionSize);
        _captionLabels.Add(label);
        return label;
    }

    private Label Body(string text)
    {
        var label = new Label { Text = text, VerticalAlignment = VerticalAlignment.Center };
        label.SetAppFontSize(BodySize);
        _bodyLabels.Add(label);
        return label;
    }
}
