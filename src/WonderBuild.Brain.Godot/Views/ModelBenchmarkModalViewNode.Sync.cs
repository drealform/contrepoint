using System;
using System.Collections.Generic;
using System.Linq;
using Godot;
using WonderBuild.Benchmarking.Models;
using WonderBuild.Brain.Godot.Themes;
using WonderBuild.Brain.Godot.Views.Components;
using WonderBuild.Presentation.ViewModels;

namespace WonderBuild.Brain.Godot.Views;

public sealed partial class ModelBenchmarkModalViewNode
{
    // --- Theme ---

    private void ApplyPalette()
    {
        var canvasBg = GodotStyleFactory.ParseHex(_palette.CanvasBackgroundHex);
        var cardBg = GodotStyleFactory.ParseHex(_palette.CardBackgroundHex);
        var headerBg = GodotStyleFactory.ParseHex(_palette.CardHeaderBackgroundHex);
        var border = GodotStyleFactory.ParseHex(_palette.CardBorderColorHex);
        var textPrimary = GodotStyleFactory.ParseHex(_palette.PrimaryTextHex);
        var textMuted = GodotStyleFactory.ParseHex(_palette.MutedTextHex);
        var accent = GodotStyleFactory.ParseHex(_palette.SecondaryAccentHex);

        _modalCard.AddThemeStyleboxOverride("panel", GodotStyleFactory.CreateCardStyle(
            _palette, borderOverride: accent, bgOverride: canvasBg, cornerRadius: 8, padX: 18, padY: 16));

        foreach (var section in _sections)
        {
            section.AddThemeStyleboxOverride("panel", GodotStyleFactory.CreateBadgeStyle(cardBg, border, cornerRadius: 6, padX: 12, padY: 10));
        }
        foreach (var tile in _statTiles)
        {
            tile.AddThemeStyleboxOverride("panel", GodotStyleFactory.CreateBadgeStyle(headerBg, border, cornerRadius: 4, padX: 10, padY: 5));
        }

        _titleLabel.AddThemeColorOverride("font_color", textPrimary);
        foreach (var label in _bodyLabels) label.AddThemeColorOverride("font_color", textPrimary);
        foreach (var label in _captionLabels) label.AddThemeColorOverride("font_color", textMuted);
        _errorLabel.AddThemeColorOverride("font_color", WpfColors.AccentDanger);
        _selfJudgeWarningLabel.AddThemeColorOverride("font_color", WpfColors.AccentWarning);
        _issuesLabel.AddThemeColorOverride("font_color", WpfColors.AccentWarning);
        _advisoryLabel.AddThemeColorOverride("font_color", GodotStyleFactory.ParseHex(_palette.SecondaryTextHex));

        GodotStyleFactory.ApplyWpfButton(_runBtn, WpfButtonKind.Primary, padX: 14, padY: 4, fontSize: BodySize);
        GodotStyleFactory.ApplyWpfButton(_cancelBtn, WpfButtonKind.Secondary, padX: 12, padY: 4, fontSize: BodySize);
        GodotStyleFactory.ApplyWpfButton(_deleteRunBtn, WpfButtonKind.Danger, padX: 10, padY: 3, fontSize: BodySize);
        GodotStyleFactory.ApplyWpfButton(_rejudgeCaseBtn, WpfButtonKind.Secondary, padX: 10, padY: 3, fontSize: BodySize);
        GodotStyleFactory.ApplyWpfButton(_rejudgeFlaggedBtn, WpfButtonKind.Secondary, padX: 10, padY: 3, fontSize: BodySize);
        GodotStyleFactory.ApplyWpfButton(_copyBtn, WpfButtonKind.Secondary, padX: 12, padY: 4, fontSize: BodySize);
        GodotStyleFactory.ApplyWpfButton(_closeBtn, WpfButtonKind.Secondary, padX: 16, padY: 4, fontSize: BodySize);
        GodotStyleFactory.ApplyWpfButton(_boardResetBtn, WpfButtonKind.Secondary, padX: 10, padY: 3, fontSize: BodySize);
        GodotStyleFactory.ApplyWpfButton(_boardCountAllBtn, WpfButtonKind.Secondary, padX: 10, padY: 3, fontSize: BodySize);

        foreach (var opt in _dropdowns)
        {
            GodotStyleFactory.ApplyWpfButton(opt, WpfButtonKind.Overflow, padX: 8, padY: 3, fontSize: BodySize);
            GodotStyleFactory.ApplyPopupMenuStyle(opt.GetPopup());
        }

        _progressStrip.FillColor = WpfColors.AccentPrimary;
        _progressStrip.TrackColor = headerBg.Lightened(0.08f);
        _spinner.ArcColor = WpfColors.AccentPrimary;

        var editorStyle = GodotStyleFactory.CreateBadgeStyle(cardBg, border, cornerRadius: 0, padX: 8, padY: 6);
        foreach (var ed in _editors)
        {
            ed.AddThemeStyleboxOverride("normal", editorStyle);
            ed.AddThemeStyleboxOverride("read_only", editorStyle);
            ed.AddThemeStyleboxOverride("focus", GodotStyleFactory.EmptyStyle);
            ed.AddThemeColorOverride("font_color", textPrimary);
            ed.AddThemeColorOverride("font_readonly_color", textPrimary);
            ed.AddThemeFontOverride("font", GodotFonts.Mono);
            ed.SetAppFontSize(BodySize);
        }

        ApplyTabTheme(_inspectorTabs, cardBg, headerBg, border, accent, textPrimary, textMuted, padX: 12, padY: 5);
        ApplyTabTheme(_pageTabs, cardBg, headerBg, border, accent, textPrimary, textMuted, padX: 18, padY: 6);
        // A gap between the page tabs and the page.
        _pageTabs.AddThemeStyleboxOverride("panel", new StyleBoxEmpty { ContentMarginTop = 10 });
        _pageTabs.AddThemeFontOverride("font", GodotFonts.SemiBold);

        _boardChart.TextColor = textPrimary;
        _boardChart.MutedColor = textMuted;
        _boardChart.GridColor = new Color(border, 0.7f);
        _boardChart.HoverColor = new Color(WpfColors.SecondaryButtonHover, 0.6f);

        foreach (var tree in _trees)
        {
            ApplyTreeTheme(tree, cardBg, headerBg, border, textPrimary, textMuted);
        }
    }

    private static void ApplyTabTheme(TabContainer tabs, Color cardBg, Color headerBg, Color border, Color accent, Color text, Color muted, int padX, int padY)
    {
        var tabSelected = GodotStyleFactory.CreateBadgeStyle(cardBg, border, cornerRadius: 0, padX: padX, padY: padY);
        tabSelected.BorderWidthBottom = 0;
        tabSelected.BorderWidthTop = 2;
        tabSelected.BorderColor = accent;
        var tabIdle = GodotStyleFactory.CreateBadgeStyle(headerBg, headerBg, cornerRadius: 0, padX: padX, padY: padY);
        var tabHover = GodotStyleFactory.CreateBadgeStyle(WpfColors.SecondaryButtonHover, WpfColors.SecondaryButtonHover, cornerRadius: 0, padX: padX, padY: padY);
        tabs.AddThemeStyleboxOverride("tab_selected", tabSelected);
        tabs.AddThemeStyleboxOverride("tab_unselected", tabIdle);
        tabs.AddThemeStyleboxOverride("tab_hovered", tabHover);
        tabs.AddThemeStyleboxOverride("tab_focus", GodotStyleFactory.EmptyStyle);
        tabs.AddThemeStyleboxOverride("panel", GodotStyleFactory.EmptyStyle);
        tabs.AddThemeColorOverride("font_selected_color", text);
        tabs.AddThemeColorOverride("font_unselected_color", muted);
        tabs.AddThemeColorOverride("font_hovered_color", text);
        tabs.SetAppFontSize(BodySize);
    }

    private static void ApplyTreeTheme(Tree tree, Color bg, Color headerBg, Color border, Color text, Color muted)
    {
        Color selectedBg = GodotStyleFactory.ParseHex(WpfColors.IsLightTheme ? "#DBEAFE" : "#1F3556");
        // Content margins keep the header and rows inside the 1px border (with 0 they drew over it).
        tree.AddThemeStyleboxOverride("panel", GodotStyleFactory.CreateBadgeStyle(bg, border, cornerRadius: 0, padX: 2, padY: 2));
        tree.AddThemeStyleboxOverride("focus", GodotStyleFactory.EmptyStyle);
        tree.AddThemeStyleboxOverride("cursor", GodotStyleFactory.EmptyStyle);
        tree.AddThemeStyleboxOverride("cursor_unfocused", GodotStyleFactory.EmptyStyle);
        tree.AddThemeStyleboxOverride("hovered", GodotStyleFactory.CreateBadgeStyle(WpfColors.SecondaryButtonHover, WpfColors.SecondaryButtonHover, 0, 0, 0));
        tree.AddThemeStyleboxOverride("selected", GodotStyleFactory.CreateBadgeStyle(selectedBg, WpfColors.AccentPrimary, 0, 0, 0));
        tree.AddThemeStyleboxOverride("selected_focus", GodotStyleFactory.CreateBadgeStyle(selectedBg, WpfColors.AccentPrimary, 0, 0, 0));

        var header = GodotStyleFactory.CreateBadgeStyle(headerBg, border, cornerRadius: 0, padX: 6, padY: 4);
        header.BorderWidthLeft = 0;
        header.BorderWidthTop = 0;
        tree.AddThemeStyleboxOverride("title_button_normal", header);
        tree.AddThemeStyleboxOverride("title_button_hover", header);
        tree.AddThemeStyleboxOverride("title_button_pressed", header);
        tree.AddThemeColorOverride("title_button_color", muted);
        tree.AddThemeFontOverride("title_button_font", GodotFonts.SemiBold);
        tree.SetAppFontSize("title_button_font_size", CaptionSize);

        tree.SetAppFontSize(BodySize);
        tree.AddThemeColorOverride("font_color", text);
        tree.AddThemeColorOverride("font_selected_color", WpfColors.TextBright);
        tree.AddThemeColorOverride("guide_color", WpfColors.BorderDark);
        tree.AddThemeConstantOverride("v_separation", 6);
        tree.AddThemeConstantOverride("h_separation", 8);
        tree.AddThemeConstantOverride("draw_guides", 0);
    }

    // --- Sync ---

    private void SyncAllFromViewModel()
    {
        if (_viewModel == null) return;
        _suppressCallbacks = true;
        try
        {
            FillOption(_subjectDropdown, _viewModel.AvailableProfileNames, _viewModel.SelectedSubjectProfile);
            FillOption(_thinkingDropdown, _viewModel.AvailableReasoningLevels, _viewModel.SelectedReasoningEffort);
            FillOption(_filterDropdown, _viewModel.AvailableCategoryFilters, _viewModel.SelectedCategoryFilter);
            FillOption(_judgeModeDropdown, _viewModel.AvailableJudgeModes, _viewModel.SelectedJudgeMode);
            FillOption(_judgeProfileDropdown, _viewModel.AvailableProfileNames, _viewModel.SelectedJudgeProfile);
            FillOption(_judgeThinkingDropdown, _viewModel.AvailableJudgeReasoningLevels, _viewModel.SelectedJudgeReasoningEffort);
            FillOption(_boardGroupDropdown, _viewModel.AvailableCategoryFilters, _viewModel.LeaderboardGroup);
            FillOption(_boardLevelDropdown, _viewModel.AvailableLeaderboardLevels, _viewModel.LeaderboardLevel);
            FillOption(_boardMetricDropdown, _viewModel.AvailableLeaderboardMetrics, _viewModel.LeaderboardMetric);
            SyncLeaderboard();
            SyncCasesTree();
            SyncHistoryLists();
            SyncSummary();
            SyncComparison();
            SyncStatus();
        }
        finally
        {
            _suppressCallbacks = false;
        }
    }

    /// <summary>The thinking dropdowns, with the levels the subject and judge profiles take (they follow the profiles).</summary>
    private void SyncThinkingDropdowns()
    {
        if (_viewModel == null) return;
        bool wasSuppressed = _suppressCallbacks;
        _suppressCallbacks = true;
        try
        {
            FillOption(_thinkingDropdown, _viewModel.AvailableReasoningLevels, _viewModel.SelectedReasoningEffort);
            FillOption(_judgeThinkingDropdown, _viewModel.AvailableJudgeReasoningLevels, _viewModel.SelectedJudgeReasoningEffort);
        }
        finally
        {
            _suppressCallbacks = wasSuppressed;
        }
    }

    private void SyncStatus()
    {
        if (_viewModel == null) return;
        _runBtn.Text = _viewModel.RunButtonText;
        _runBtn.Disabled = !_viewModel.CanRun;
        _cancelBtn.Disabled = !_viewModel.CanCancel;
        _deleteRunBtn.Disabled = !_viewModel.CanDeleteSelectedRun;
        _copyBtn.Disabled = !_viewModel.HasResult;
        _rejudgeCaseBtn.Disabled = !_viewModel.CanRejudgeSelectedCase;
        _rejudgeCaseBtn.TooltipText = _viewModel.RejudgeHint;
        _rejudgeFlaggedBtn.Text = _viewModel.RejudgeFlaggedText;
        _rejudgeFlaggedBtn.Disabled = !_viewModel.CanRejudgeFlagged;
        _rejudgeFlaggedBtn.TooltipText = _viewModel.RejudgeHint;
        _judgeProfileDropdown.Disabled = !_viewModel.ShowJudgeProfilePicker || _viewModel.IsRunning;
        _judgeThinkingDropdown.Disabled = !_viewModel.ShowJudgeThinkingPicker || _viewModel.IsRunning;
        // The run already took its setup, and a history pick is ignored while it runs: locked so they never disagree.
        _subjectDropdown.Disabled = _viewModel.IsRunning;
        _thinkingDropdown.Disabled = _viewModel.IsRunning;
        _filterDropdown.Disabled = _viewModel.IsRunning;
        _judgeModeDropdown.Disabled = _viewModel.IsRunning;
        _historyDropdown.Disabled = _viewModel.IsRunning;
        _selfJudgeWarningLabel.Visible = _viewModel.IsSelfJudgeWarningVisible;

        _statusLabel.Text = _viewModel.StatusMessage;
        _statusLabel.TooltipText = _viewModel.StatusMessage;
        bool running = _viewModel.IsRunning;
        _spinner.Visible = running;
        _progressStrip.Visible = running;
        _progressStrip.SetProgress(_viewModel.ProgressCompleted, _viewModel.ProgressTotal, running);
        _progressCountLabel.Visible = running && _viewModel.ProgressTotal > 0;
        _progressCountLabel.Text = $"{Math.Min(_viewModel.ProgressCompleted + 1, _viewModel.ProgressTotal)} / {_viewModel.ProgressTotal}";
        _errorLabel.Text = _viewModel.ErrorMessage;
        _errorLabel.Visible = !string.IsNullOrWhiteSpace(_viewModel.ErrorMessage);
        _issuesLabel.Text = _viewModel.RunIssuesText;
        _issuesLabel.Visible = _viewModel.HasResult && !string.IsNullOrWhiteSpace(_viewModel.RunIssuesText);
        _advisoryLabel.Text = _viewModel.RoleFitAdvisory;
        _advisoryLabel.Visible = _viewModel.HasResult && !string.IsNullOrWhiteSpace(_viewModel.RoleFitAdvisory);
        _tokensLabel.Text = _viewModel.HasResult ? $"Tokens · {_viewModel.TokensSummaryText}" : string.Empty;
        _summarySection.Visible = _viewModel.HasResult;
    }

    private void SyncSummary()
    {
        var run = _viewModel?.CurrentRun;
        if (run == null) return;

        SetStat(_qualityValue, $"{run.OverallQualityScore:0.0} / 10", ScoreColor(run.OverallQualityScore));
        SetStat(_speedValue, $"{run.OverallSpeedScore:0.0} / 10", ScoreColor(run.OverallSpeedScore));
        SetStat(_cleanValue, $"{run.ReliableCount} / {run.TotalCount}", run.ReliableCount == run.TotalCount ? WpfColors.AccentSuccess : WpfColors.AccentWarning);
        SetStat(_medianValue, $"{run.MedianElapsedSeconds:0.0} s", null);
        SetStat(_ttftValue, $"{run.MedianTtftSeconds:0.0} s", null);
        SetStat(_tokPerSecValue, $"{run.MedianTokensPerSec:0} tok/s", null);

        _categoryTree.Clear();
        var root = _categoryTree.CreateItem();
        foreach (var c in run.CategoryScores)
        {
            var item = _categoryTree.CreateItem(root);
            item.SetText(0, c.GroupName);
            SetNumber(item, 1, $"{c.CaseCount}");
            SetNumber(item, 2, $"{c.PassedCleanCount}");
            SetNumber(item, 3, $"{c.QualityScore:0.0}", ScoreColor(c.QualityScore));
            SetNumber(item, 4, $"{c.SpeedScore:0.0}", ScoreColor(c.SpeedScore));
            SetNumber(item, 5, $"{c.MedianElapsedSeconds:0.0} s");
        }
        // Header plus one row per group, no scrolling.
        _categoryTree.CustomMinimumSize = new Vector2(_categoryTree.CustomMinimumSize.X, 30 + run.CategoryScores.Count * 26);
    }

    private void SyncCasesTree()
    {
        if (_viewModel == null) return;
        _casesTree.Clear();
        var root = _casesTree.CreateItem();
        TreeItem? toSelect = null;
        for (int i = 0; i < _viewModel.CaseResults.Count; i++)
        {
            var c = _viewModel.CaseResults[i];
            var r = c.Result;
            var item = _casesTree.CreateItem(root);
            item.SetMetadata(0, i);
            item.SetText(0, c.CategoryGroup);
            item.SetCustomColor(0, GodotStyleFactory.ParseHex(_palette.MutedTextHex));
            item.SetText(1, c.Title);
            item.SetTooltipText(1, $"{c.Title}\n{c.FixtureId} · {c.CategoryDetail} · {c.Language}");

            if (!r.TransportSucceeded)
            {
                // No answer from the provider: the 0 is not the model's score, so the row says why instead.
                string error = string.IsNullOrWhiteSpace(r.TransportError) ? "The provider returned no answer." : r.TransportError!;
                item.SetText(2, "no answer");
                item.SetCustomColor(2, WpfColors.AccentDanger);
                item.SetTextAlignment(2, HorizontalAlignment.Right);
                for (int col = 1; col < CaseColumns.Length; col++) item.SetTooltipText(col, $"Provider error: {error}");
                item.SetCustomColor(1, WpfColors.AccentDanger);
                SetNumber(item, 3, "-");
                SetNumber(item, 4, "-");
                SetNumber(item, 5, "-");
                SetNumber(item, 6, $"{r.ElapsedSeconds:0.0} s");
            }
            else
            {
                if (c.Outlier is { } outlier)
                {
                    // Far from this profile's usual grade on the case: an arrow and the usual grade in the tooltip.
                    SetNumber(item, 2, $"{(outlier.IsLow ? "↓" : "↑")} {c.QualityDisplay}", WpfColors.AccentWarning);
                    item.SetTooltipText(2, $"Outlier: {c.OutlierText}. Rejudge to check the grade.");
                }
                else if (c.WasRejudged)
                {
                    // Graded again after the run: yellow, so it never passes for an original grade.
                    SetNumber(item, 2, c.QualityDisplay, WpfColors.AccentWarning);
                    item.SetTooltipText(2, c.RejudgedText);
                }
                else
                {
                    SetNumber(item, 2, c.QualityDisplay, ScoreColor(r.QualityScore));
                }
                SetNumber(item, 3, c.MechanicalDisplay);
                bool judgeFailed = r.Judge is { Succeeded: false };
                SetNumber(item, 4, judgeFailed ? "failed" : c.WasRejudged ? $"↻ {c.SemanticDisplay}" : c.SemanticDisplay,
                    judgeFailed || c.WasRejudged ? WpfColors.AccentWarning : null);
                if (judgeFailed) item.SetTooltipText(4, $"Judge failed: {r.Judge!.Error}\nRejudge grades the saved answer again.");
                else if (c.WasRejudged) item.SetTooltipText(4, $"{c.RejudgedText}: graded again after the run.");
                SetNumber(item, 5, c.SpeedDisplay, ScoreColor(r.SpeedScore));
                SetNumber(item, 6, $"{r.ElapsedSeconds:0.0} s");
            }

            if (ReferenceEquals(c, _viewModel.SelectedCase)) toSelect = item;
        }

        if (_viewModel.IsRunning && !string.IsNullOrEmpty(_viewModel.CurrentCaseTitle))
        {
            // The case being worked on, so the table shows the run moving, not only the status line.
            var pending = _casesTree.CreateItem(root);
            pending.SetMetadata(0, -1);
            pending.SetSelectable(0, false);
            var muted = GodotStyleFactory.ParseHex(_palette.MutedTextHex);
            pending.SetText(0, _viewModel.CurrentCaseGroup);
            pending.SetCustomColor(0, muted);
            pending.SetText(1, _viewModel.CurrentCaseTitle);
            pending.SetCustomColor(1, muted);
            pending.SetTooltipText(1, _viewModel.CurrentCaseTitle);
            SetNumber(pending, 2, _viewModel.CurrentCaseStage, WpfColors.AccentPrimary);
            for (int col = 1; col < CaseColumns.Length; col++) pending.SetSelectable(col, false);
        }

        if (toSelect != null)
        {
            toSelect.Select(0);
        }
        else if (_viewModel.CaseResults.Count > 0 && _viewModel.SelectedCase == null)
        {
            // Child 0 is a real case here, never the pending row.
            root.GetChild(0).Select(0);
        }
        SyncSelectedCaseEditors();
    }

    /// <summary>
    /// Highlights the row of the selected case without rebuilding the tree. The cases are refilled before the
    /// selection moves (a finished run, a history pick, a rejudge), so the rebuild alone left no row highlighted.
    /// </summary>
    private void SelectCaseRow()
    {
        if (_viewModel?.SelectedCase is not { } selected) return;
        int idx = _viewModel.CaseResults.IndexOf(selected);
        var root = _casesTree.GetRoot();
        if (idx < 0 || root == null) return;
        foreach (var child in root.GetChildren())
        {
            if (child.GetMetadata(0).AsInt32() != idx) continue;
            if (!child.IsSelected(0)) child.Select(0);
            return;
        }
    }

    private void OnCaseTreeItemSelected()
    {
        if (_viewModel == null) return;
        var item = _casesTree.GetSelected();
        if (item == null) return;
        int idx = item.GetMetadata(0).AsInt32();
        if (idx >= 0 && idx < _viewModel.CaseResults.Count && !ReferenceEquals(_viewModel.SelectedCase, _viewModel.CaseResults[idx]))
        {
            _viewModel.SelectedCase = _viewModel.CaseResults[idx];
        }
    }

    private void SyncSelectedCaseEditors()
    {
        var sel = _viewModel?.SelectedCase;
        SetTextIfChanged(_detailsText, sel?.DetailsText);
        SetTextIfChanged(_rawAnswerText, sel?.RawResponse);
        SetTextIfChanged(_goldenAnswerText, sel?.GoldenAnswer);
    }

    // Every stage update of a run rebuilds the cases tree and syncs these again; setting the same text would scroll
    // the box back to the top and drop the reader's selection. Compared as the box keeps it: a TextEdit drops every
    // '\r', and on Windows the texts have "\r\n" (AppendLine, indented JSON), so they never compared equal.
    private static void SetTextIfChanged(TextEdit box, string? text)
    {
        text = (text ?? string.Empty).Replace("\r", string.Empty);
        if (box.Text != text) box.Text = text;
    }

    private void SyncHistoryLists()
    {
        if (_viewModel == null) return;
        bool prev = _suppressCallbacks;
        _suppressCallbacks = true;
        try
        {
            _historyDropdown.Clear();
            _baselineDropdown.Clear();
            for (int i = 0; i < _viewModel.SavedRuns.Count; i++)
            {
                string label = _viewModel.SavedRuns[i].DisplayLabel;
                _historyDropdown.AddItem(label, i);
                _baselineDropdown.AddItem(label, i);
            }
            if (_viewModel.SavedRuns.Count == 0)
            {
                _historyDropdown.Text = "No saved runs yet";
                _baselineDropdown.Text = "-";
            }
            SyncHistorySelection();
        }
        finally
        {
            _suppressCallbacks = prev;
        }
        SyncStatus();
    }

    private void SyncHistorySelection()
    {
        if (_viewModel == null) return;
        bool prev = _suppressCallbacks;
        _suppressCallbacks = true;
        try
        {
            _historyDropdown.Select(-1);
            _baselineDropdown.Select(-1);
            for (int i = 0; i < _viewModel.SavedRuns.Count; i++)
            {
                if (_viewModel.SelectedHistoryRun?.Id == _viewModel.SavedRuns[i].Id) _historyDropdown.Select(i);
                if (_viewModel.BaselineHistoryRun?.Id == _viewModel.SavedRuns[i].Id) _baselineDropdown.Select(i);
            }
            _historyDropdown.TooltipText = _viewModel.SelectedHistoryRun?.DisplayLabel ?? string.Empty;
            _baselineDropdown.TooltipText = _viewModel.BaselineHistoryRun?.DisplayLabel ?? string.Empty;
        }
        finally
        {
            _suppressCallbacks = prev;
        }
    }

    private void SyncComparison()
    {
        var cmp = _viewModel?.Comparison;
        bool has = cmp != null;
        _comparisonTitle.Visible = has;
        _comparisonChips.Visible = has;
        _comparisonDeltas.Visible = has;
        _comparisonTree.Visible = has;
        _comparisonEmptyLabel.Visible = !has;

        foreach (Node child in _comparisonChips.GetChildren())
        {
            child.QueueFree();
        }
        _comparisonTree.Clear();
        if (cmp == null) return;

        _comparisonTitle.Text = $"{cmp.Current.SubjectProfileName} ({cmp.Current.SubjectModelName})  vs  baseline {cmp.Baseline.SubjectProfileName} ({cmp.Baseline.SubjectModelName})";
        _comparisonTitle.TooltipText = _comparisonTitle.Text;
        foreach (string flag in cmp.Flags)
        {
            _comparisonChips.AddChild(CreateChip(flag.Replace('-', ' '), FlagColor(flag)));
        }
        if (cmp.Flags.Count == 0)
        {
            _comparisonChips.AddChild(CreateChip("stable", WpfColors.AccentSuccess));
        }

        string latency = cmp.MedianLatencyDeltaSeconds == 0 ? "0.00 s" : $"{cmp.MedianLatencyDeltaSeconds:+0.00;-0.00} s";
        _comparisonDeltas.Text = $"Quality {Signed(cmp.QualityDelta)}    Speed {Signed(cmp.SpeedDelta)}    Median time {latency}";
        if (cmp.OnlyInBaseline is { Count: > 0 } || cmp.OnlyInCurrent is { Count: > 0 })
        {
            _comparisonDeltas.Text += $"    (different cases: {cmp.OnlyInBaseline?.Count ?? 0} only in baseline, {cmp.OnlyInCurrent?.Count ?? 0} only in this run)";
        }

        var root = _comparisonTree.CreateItem();
        foreach (var d in cmp.CaseDeltas)
        {
            var item = _comparisonTree.CreateItem(root);
            item.SetText(0, d.FixtureTitle);
            item.SetTooltipText(0, $"{d.FixtureTitle}\n{d.FixtureId}");
            SetNumber(item, 1, $"{d.BaselineQuality:0.0}");
            SetNumber(item, 2, $"{d.CurrentQuality:0.0}", ScoreColor(d.CurrentQuality));
            SetNumber(item, 3, Signed(d.QualityDelta), DeltaColor(d.QualityDelta));
            SetNumber(item, 4, $"{d.BaselineElapsedSeconds:0.0} s");
            SetNumber(item, 5, $"{d.CurrentElapsedSeconds:0.0} s", DeltaColor(d.BaselineElapsedSeconds - d.CurrentElapsedSeconds));
            string drift = d.NewDriftFlags.Count > 0 ? string.Join(", ", d.NewDriftFlags) : "-";
            item.SetText(6, drift);
            item.SetTooltipText(6, drift);
            if (d.NewDriftFlags.Count > 0) item.SetCustomColor(6, WpfColors.AccentWarning);
        }
    }

    private void SyncLeaderboard()
    {
        if (_viewModel == null) return;
        _boardTitle.Text = _viewModel.LeaderboardTitle;

        var rows = new List<LeaderboardBarChart.Row>();
        foreach (var r in _viewModel.LeaderboardRows)
        {
            rows.Add(new LeaderboardBarChart.Row(r.Name, r.Detail, r.Value, r.Low, r.Note, r.Tooltip, LevelColor(r.Level)));
        }
        _boardChart.SetRows(rows);
        _boardChart.Visible = rows.Count > 0;
        _boardEmptyLabel.Visible = rows.Count == 0;
        _boardNote.Text = _viewModel.LeaderboardNote;
        _boardCountAllBtn.Visible = _viewModel.HasLeaderboardReset;

        foreach (Node child in _boardLegend.GetChildren())
        {
            child.QueueFree();
        }
        foreach (string level in ModelBenchmarkViewModel.ReasoningLevelChoices)
        {
            _boardLegend.AddChild(CreateChip(level, LevelColor(level)));
        }
    }

    /// <summary>One colour per thinking level, mid-tone so it reads on the light and the dark themes.</summary>
    private static Color LevelColor(string level) => level.ToUpperInvariant() switch
    {
        "MINIMAL" => GodotStyleFactory.ParseHex("#5FA8B8"),
        "LOW" => GodotStyleFactory.ParseHex("#22A699"),
        "MEDIUM" => GodotStyleFactory.ParseHex("#3B82F6"),
        "HIGH" => GodotStyleFactory.ParseHex("#8B5CF6"),
        _ => GodotStyleFactory.ParseHex("#7C8799")
    };

    // --- Helpers ---

    private Control CreateChip(string text, Color color)
    {
        var chip = new PanelContainer { SizeFlagsVertical = SizeFlags.ShrinkCenter };
        chip.AddThemeStyleboxOverride("panel", GodotStyleFactory.CreateBadgeStyle(
            new Color(color, 0.14f), new Color(color, 0.55f), cornerRadius: 9, padX: 8, padY: 1));
        var label = new Label { Text = text };
        label.SetAppFontSize(CaptionSize);
        label.AddThemeColorOverride("font_color", color);
        chip.AddChild(label);
        return chip;
    }

    private static void SetStat(Label label, string text, Color? color)
    {
        label.Text = text;
        if (color is { } c) label.AddThemeColorOverride("font_color", c);
    }

    private static void SetNumber(TreeItem item, int column, string text, Color? color = null)
    {
        item.SetText(column, text);
        item.SetTextAlignment(column, HorizontalAlignment.Right);
        if (color is { } c) item.SetCustomColor(column, c);
    }

    private static string Signed(double value) => value == 0 ? "0.0" : value.ToString("+0.0;-0.0");

    private static Color ScoreColor(double score) =>
        score >= 8.0 ? WpfColors.AccentSuccess : score >= 5.0 ? WpfColors.AccentWarning : WpfColors.AccentDanger;

    private static Color? DeltaColor(double delta) =>
        delta >= 0.5 ? WpfColors.AccentSuccess : delta <= -0.5 ? WpfColors.AccentDanger : null;

    private static Color FlagColor(string flag) => flag switch
    {
        "quality-gain" or "faster" => WpfColors.AccentSuccess,
        "quality-drop" or "slower" or "reliability-drop" => WpfColors.AccentDanger,
        _ => WpfColors.AccentWarning
    };

    private static void FillOption(OptionButton opt, IReadOnlyList<string> items, string selected)
    {
        opt.Clear();
        for (int i = 0; i < items.Count; i++)
        {
            opt.AddItem(items[i], i);
            if (string.Equals(items[i], selected, StringComparison.OrdinalIgnoreCase))
            {
                opt.Select(i);
            }
        }
    }
}
