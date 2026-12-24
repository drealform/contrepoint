using Godot;
using WonderBuild.Brain.Godot.Effects;
using WonderBuild.Brain.Godot.Common;
using WonderBuild.Brain.Godot.Themes;
using WonderBuild.Presentation.ViewModels.Settings;

namespace WonderBuild.Brain.Godot.Views;

/// <summary>Workspace tab, scope and footer wiring plus workspace/scope list population.</summary>
public partial class SettingsModalViewNode : Control
{
    private void WireWorkspaceTabEvents()
    {
        void OnWorkspaceSelected(long idx)
        {
            if (_suppressCallbacks || _viewModel == null) return;
            var list = _viewModel.WorkspaceSection.KnownWorkspaces;
            if (idx >= 0 && idx < list.Count)
            {
                _viewModel.WorkspaceSection.SelectedWorkspace = list[(int)idx];
                PopulateWorkspaceTab();
            }
        }
        _workspaceDropdown.ItemSelected += OnWorkspaceSelected;
        _uiTeardowns.Add(() => { if (GodotObject.IsInstanceValid(_workspaceDropdown)) _workspaceDropdown.ItemSelected -= OnWorkspaceSelected; });

        void OnThresholdChanged(double val)
        {
            if (_suppressCallbacks || _viewModel == null) return;
            _viewModel.WorkspaceSection.LargeAstTokenThreshold = (int)val;
        }
        _largeAstThresholdSpin.ValueChanged += OnThresholdChanged;
        _uiTeardowns.Add(() => { if (GodotObject.IsInstanceValid(_largeAstThresholdSpin)) _largeAstThresholdSpin.ValueChanged -= OnThresholdChanged; });

        void OnAdd()
        {
            if (_viewModel == null || string.IsNullOrWhiteSpace(_newExclusionInput.Text)) return;
            _viewModel.WorkspaceSection.NewExclusionText = _newExclusionInput.Text;
            _viewModel.WorkspaceSection.AddExclusion();
            _newExclusionInput.Text = string.Empty;
            PopulateWorkspaceTab();
        }
        _addExclusionBtn.Pressed += OnAdd;
        _uiTeardowns.Add(() => { if (GodotObject.IsInstanceValid(_addExclusionBtn)) _addExclusionBtn.Pressed -= OnAdd; });

        void OnExclusionSubmitted(string _) => OnAdd();
        _newExclusionInput.TextSubmitted += OnExclusionSubmitted;
        _uiTeardowns.Add(() => { if (GodotObject.IsInstanceValid(_newExclusionInput)) _newExclusionInput.TextSubmitted -= OnExclusionSubmitted; });

        async void OnBrowseFile()
        {
            try
            {
                if (_viewModel == null) return;
                await _viewModel.WorkspaceSection.PickFileAndAddAsync();
                PopulateWorkspaceTab();
            }
            catch (Exception ex)
            {
                GD.PrintErr($"[SettingsModalViewNode] PickFileAndAddAsync failed: {ex.Message}");
            }
        }
        _browseFileBtn.Pressed += OnBrowseFile;
        _uiTeardowns.Add(() => { if (GodotObject.IsInstanceValid(_browseFileBtn)) _browseFileBtn.Pressed -= OnBrowseFile; });

        async void OnBrowseFolder()
        {
            try
            {
                if (_viewModel == null) return;
                await _viewModel.WorkspaceSection.PickFolderAndAddAsync();
                PopulateWorkspaceTab();
            }
            catch (Exception ex)
            {
                GD.PrintErr($"[SettingsModalViewNode] PickFolderAndAddAsync failed: {ex.Message}");
            }
        }
        _browseFolderBtn.Pressed += OnBrowseFolder;
        _uiTeardowns.Add(() => { if (GodotObject.IsInstanceValid(_browseFolderBtn)) _browseFolderBtn.Pressed -= OnBrowseFolder; });

        void OnResetWs()
        {
            if (_viewModel == null) return;
            _viewModel.WorkspaceSection.ResetDefaults();
            PopulateWorkspaceTab();
        }
        _resetWorkspaceDefaultsBtn.Pressed += OnResetWs;
        _uiTeardowns.Add(() => { if (GodotObject.IsInstanceValid(_resetWorkspaceDefaultsBtn)) _resetWorkspaceDefaultsBtn.Pressed -= OnResetWs; });
    }

    private void WireScopeEvents()
    {
        void OnScopeNameChanged(string val)
        {
            if (!_suppressCallbacks && _viewModel != null) _viewModel.WorkspaceSection.NewScopeName = val;
        }
        _newScopeNameInput.TextChanged += OnScopeNameChanged;
        _uiTeardowns.Add(() => { if (GodotObject.IsInstanceValid(_newScopeNameInput)) _newScopeNameInput.TextChanged -= OnScopeNameChanged; });

        void OnScopePatternsChanged(string val)
        {
            if (!_suppressCallbacks && _viewModel != null) _viewModel.WorkspaceSection.NewScopePatterns = val;
        }
        _newScopePatternsInput.TextChanged += OnScopePatternsChanged;
        _uiTeardowns.Add(() => { if (GodotObject.IsInstanceValid(_newScopePatternsInput)) _newScopePatternsInput.TextChanged -= OnScopePatternsChanged; });

        void OnAddScope()
        {
            if (_viewModel == null) return;
            _viewModel.WorkspaceSection.AddScope();
            PopulateScopeList();
        }
        _addScopeBtn.Pressed += OnAddScope;
        _uiTeardowns.Add(() => { if (GodotObject.IsInstanceValid(_addScopeBtn)) _addScopeBtn.Pressed -= OnAddScope; });

        void OnClearScope() => _viewModel?.WorkspaceSection.ClearScopeEdit();
        _cancelScopeEditBtn.Pressed += OnClearScope;
        _uiTeardowns.Add(() => { if (GodotObject.IsInstanceValid(_cancelScopeEditBtn)) _cancelScopeEditBtn.Pressed -= OnClearScope; });

        void OnAutoDetect()
        {
            if (_viewModel == null) return;
            _viewModel.WorkspaceSection.AutoDetectScopes();
            PopulateScopeList();
        }
        _autoDetectScopesBtn.Pressed += OnAutoDetect;
        _uiTeardowns.Add(() => { if (GodotObject.IsInstanceValid(_autoDetectScopesBtn)) _autoDetectScopesBtn.Pressed -= OnAutoDetect; });

        async void OnPickScopeFolder()
        {
            try
            {
                if (_viewModel == null) return;
                await _viewModel.WorkspaceSection.PickScopeFolderAsync();
                RefreshScopeInputs();
            }
            catch (Exception ex)
            {
                GD.PrintErr($"[SettingsModalViewNode] PickScopeFolderAsync failed: {ex.Message}");
            }
        }
        _browseScopeFolderBtn.Pressed += OnPickScopeFolder;
        _uiTeardowns.Add(() => { if (GodotObject.IsInstanceValid(_browseScopeFolderBtn)) _browseScopeFolderBtn.Pressed -= OnPickScopeFolder; });
    }

    private void WireFooterEvents()
    {
        void OnReset() => _viewModel?.ResetDefaultsCommand.Execute(null);
        _resetDefaultsBtn.Pressed += OnReset;
        _uiTeardowns.Add(() => { if (GodotObject.IsInstanceValid(_resetDefaultsBtn)) _resetDefaultsBtn.Pressed -= OnReset; });

        void OnCancel() => _viewModel?.CancelCommand.Execute(null);
        _cancelBtn.Pressed += OnCancel;
        _uiTeardowns.Add(() => { if (GodotObject.IsInstanceValid(_cancelBtn)) _cancelBtn.Pressed -= OnCancel; });

        void OnSave()
        {
            if (_viewModel != null)
            {
                var edgeVoice = _viewModel.AudioSection.SelectedEdgeVoice?.ShortName;
                if (!string.IsNullOrWhiteSpace(edgeVoice))
                {
                    ProjectSettings.SetSetting("audio/narrator/edge_voice", edgeVoice);
                }
                _viewModel.SaveCommand.Execute(null);
            }
        }
        _saveBtn.Pressed += OnSave;
        _uiTeardowns.Add(() => { if (GodotObject.IsInstanceValid(_saveBtn)) _saveBtn.Pressed -= OnSave; });
    }

    // The repository choice made in an editor (Neovim, Visual Studio), under the workspace path; built in code once.
    private HBoxContainer? _repositoryChoiceRow;
    private Label? _repositoryChoiceLabel;
    private Button? _resetRepositoryChoiceBtn;

    private void PopulateRepositoryChoice(WorkspaceSettingsSectionViewModel wsSec)
    {
        if (_repositoryChoiceRow == null || !GodotObject.IsInstanceValid(_repositoryChoiceRow))
        {
            if (_workspacePathLabel.GetParent() is not { } parent) return;
            var row = new HBoxContainer { Name = "RepositoryChoiceRow" };
            row.AddThemeConstantOverride("separation", 12);
            var label = new Label { SizeFlagsHorizontal = SizeFlags.ExpandFill, AutowrapMode = TextServer.AutowrapMode.WordSmart, VerticalAlignment = VerticalAlignment.Center };
            label.AddThemeColorOverride("font_color", WpfColors.TextMuted);
            label.SetAppFontSize(11);
            var button = new Button { Text = "Reset Repository Choice", TooltipText = "The root's knowledge files are no longer sent; the editor asks again at its next connection." };
            bool light = WpfColors.IsLightTheme;
            StyleStaticButton(button, light ? "#F1F5F9" : "#252932", light ? "#94A3B8" : "#6E7681", light ? "#334155" : "#CBD5E1");
            async void OnResetRepositoryChoice()
            {
                try
                {
                    if (_viewModel == null) return;
                    await _viewModel.WorkspaceSection.ResetRepositoryChoiceAsync();
                    if (IsInsideTree()) PopulateWorkspaceTab();
                }
                catch (Exception ex)
                {
                    GD.PrintErr($"[SettingsModalViewNode] ResetRepositoryChoiceAsync failed: {ex.Message}");
                }
            }
            button.Pressed += OnResetRepositoryChoice;
            _uiTeardowns.Add(() => { if (GodotObject.IsInstanceValid(button)) button.Pressed -= OnResetRepositoryChoice; });
            row.AddChild(label);
            row.AddChild(button);
            parent.AddChild(row);
            parent.MoveChild(row, _workspacePathLabel.GetIndex() + 1);
            _repositoryChoiceRow = row;
            _repositoryChoiceLabel = label;
            _resetRepositoryChoiceBtn = button;
        }

        _repositoryChoiceRow.Visible = wsSec.HasRepositoryChoice;
        _repositoryChoiceLabel!.Text = wsSec.RepositoryChoiceText ?? string.Empty;
        PopulateUsageGapChoice(wsSec);
    }

    // "Don't ask again" on Usages Unavailable, under the repository choice; built in code once.
    private HBoxContainer? _usageGapChoiceRow;
    private Label? _usageGapChoiceLabel;
    private Button? _resetUsageGapChoiceBtn;

    private void PopulateUsageGapChoice(WorkspaceSettingsSectionViewModel wsSec)
    {
        if (_usageGapChoiceRow == null || !GodotObject.IsInstanceValid(_usageGapChoiceRow))
        {
            if (_repositoryChoiceRow?.GetParent() is not { } parent) return;
            var row = new HBoxContainer { Name = "UsageGapChoiceRow" };
            row.AddThemeConstantOverride("separation", 12);
            var label = new Label { SizeFlagsHorizontal = SizeFlags.ExpandFill, AutowrapMode = TextServer.AutowrapMode.WordSmart, VerticalAlignment = VerticalAlignment.Center };
            label.AddThemeColorOverride("font_color", WpfColors.TextMuted);
            label.SetAppFontSize(11);
            var button = new Button { Text = "Ask Again", TooltipText = "Usages Unavailable is asked again when a task's usages cannot be looked up." }
                .WithAutomationId("Settings.ResetUsageGapChoice");
            bool light = WpfColors.IsLightTheme;
            StyleStaticButton(button, light ? "#F1F5F9" : "#252932", light ? "#94A3B8" : "#6E7681", light ? "#334155" : "#CBD5E1");
            async void OnResetUsageGapChoice()
            {
                try
                {
                    if (_viewModel == null) return;
                    await _viewModel.WorkspaceSection.ResetUsageGapChoiceAsync();
                    if (IsInsideTree()) PopulateUsageGapChoice(_viewModel.WorkspaceSection);
                }
                catch (Exception ex)
                {
                    GD.PrintErr($"[SettingsModalViewNode] ResetUsageGapChoiceAsync failed: {ex.Message}");
                }
            }
            button.Pressed += OnResetUsageGapChoice;
            _uiTeardowns.Add(() => { if (GodotObject.IsInstanceValid(button)) button.Pressed -= OnResetUsageGapChoice; });
            row.AddChild(label);
            row.AddChild(button);
            parent.AddChild(row);
            parent.MoveChild(row, _repositoryChoiceRow!.GetIndex() + 1);
            _usageGapChoiceRow = row;
            _usageGapChoiceLabel = label;
            _resetUsageGapChoiceBtn = button;
        }

        _usageGapChoiceRow.Visible = wsSec.HasUsageGapChoice;
        _usageGapChoiceLabel!.Text = wsSec.UsageGapChoiceText ?? string.Empty;
    }

    // "Fold folders over N path-only files" (1.0.3 item 17), under the warning threshold; built in code once.
    private SpinBox? _foldFoldersSpin;
    private Label? _foldFoldersLabel;
    private Label? _foldFoldersHint;

    private SpinBox? EnsureFoldFoldersRow()
    {
        if (_foldFoldersSpin != null && GodotObject.IsInstanceValid(_foldFoldersSpin)) return _foldFoldersSpin;
        if (_largeAstThresholdSpin.GetParent() is not Control thresholdRow || thresholdRow.GetParent() is not Control box) return null;

        const string Hint = "A folder with more files that are neither code nor markup (data, documents, images) shows as one line in the outline. 50 to 100,000; each listed path costs about 10-20 tokens.";
        var row = new HBoxContainer { Name = "FoldFoldersRow" };
        var label = new Label { Text = "Fold Folders Over N Path-Only Files:", CustomMinimumSize = new Vector2(240, 0), VerticalAlignment = VerticalAlignment.Center };
        var thresholdLabel = thresholdRow.GetNodeOrNull<Label>("Label");
        label.AddThemeColorOverride("font_color", thresholdLabel?.GetThemeColor("font_color") ?? WpfColors.TextMuted);
        label.SetAppFontSize(12);
        var spin = new SpinBox
        {
            Name = "FoldFoldersSpin",
            CustomMinimumSize = new Vector2(140, 28),
            MinValue = WonderBuild.Core.Models.WorkspaceExclusionRecord.MinMaxListedFilesPerFolder,
            MaxValue = WonderBuild.Core.Models.WorkspaceExclusionRecord.MaxMaxListedFilesPerFolder,
            Step = 1,
            CustomArrowStep = 50,
            Value = WonderBuild.Core.Models.WorkspaceExclusionRecord.DefaultMaxListedFilesPerFolder,
            Alignment = HorizontalAlignment.Right,
            TooltipText = Hint,
            AccessibilityName = "Fold folders over N path-only files",
        };
        spin.SetMeta("automation_id", "Settings.FoldFoldersOver");
        var hint = new Label { Text = Hint, AutowrapMode = TextServer.AutowrapMode.WordSmart };
        hint.AddThemeColorOverride("font_color", WpfColors.TextMuted);
        hint.SetAppFontSize(11);

        void OnFoldChanged(double val)
        {
            if (_suppressCallbacks || _viewModel == null) return;
            _viewModel.WorkspaceSection.MaxListedFilesPerFolder = (int)val;
        }
        spin.ValueChanged += OnFoldChanged;
        _uiTeardowns.Add(() => { if (GodotObject.IsInstanceValid(spin)) spin.ValueChanged -= OnFoldChanged; });

        row.AddChild(label);
        row.AddChild(spin);
        // After the threshold's hint line when the scene has one, else right after the threshold row.
        var anchor = box.GetNodeOrNull<Control>("ThresholdHintLabel") ?? thresholdRow;
        box.AddChild(row);
        box.MoveChild(row, anchor.GetIndex() + 1);
        box.AddChild(hint);
        box.MoveChild(hint, row.GetIndex() + 1);
        _foldFoldersSpin = spin;
        _foldFoldersLabel = label;
        _foldFoldersHint = hint;
        return spin;
    }

    private const string SaveErrorPath ="OuterMargin/ModalCard/RootVBox/FooterRow/SaveErrorLabel";

    private void PopulateWorkspaceTab()
    {
        if (_viewModel == null || !IsInsideTree()) return;

        var wsSec = _viewModel.WorkspaceSection;
        bool previousSuppress = _suppressCallbacks;
        _suppressCallbacks = true;
        try
        {
            _workspaceDropdown.Clear();
            int selectedIdx = -1;
            for (int i = 0; i < wsSec.KnownWorkspaces.Count; i++)
            {
                var item = wsSec.KnownWorkspaces[i];
                _workspaceDropdown.AddItem(item.DisplayName, i);
                if (ReferenceEquals(item, wsSec.SelectedWorkspace) ||
                    string.Equals(item.Key, wsSec.CurrentWorkspaceKey, StringComparison.OrdinalIgnoreCase))
                {
                    selectedIdx = i;
                }
            }
            if (selectedIdx >= 0)
            {
                _workspaceDropdown.Select(selectedIdx);
            }

            _workspacePathLabel.Text = $"Path: {wsSec.CurrentWorkspacePath ?? "Unknown"}";
            PopulateRepositoryChoice(wsSec);
            _astTokenEstimateLabel.Text = wsSec.AstTokenEstimateText;
            _largeAstThresholdSpin.Value = wsSec.LargeAstTokenThreshold;
            if (EnsureFoldFoldersRow() is { } foldSpin) foldSpin.Value = wsSec.MaxListedFilesPerFolder;
        }
        finally
        {
            _suppressCallbacks = previousSuppress;
        }

        PopulateKnowledgeFiles(wsSec);
        PopulateExclusionList(wsSec);
        PopulateScopeList();
        RefreshScopeInputs();
    }

    private void PopulateExclusionList(WorkspaceSettingsSectionViewModel wsSec)
    {
        ClearWorkspaceItemSubscriptions();
        foreach (Node child in _exclusionListStack.GetChildren())
        {
            child.QueueFree();
        }

        for (int i = 0; i < wsSec.Exclusions.Count; i++)
        {
            _exclusionListStack.AddChild(CreateExclusionRow(wsSec, wsSec.Exclusions[i]));
        }
    }

    private HBoxContainer CreateExclusionRow(WorkspaceSettingsSectionViewModel wsSec, string pattern)
    {
        var row = _exclusionPillItemScene.Instantiate<HBoxContainer>();
        var pill = row.GetNode<PanelContainer>("Pill");
        var lbl = row.GetNode<Label>("Pill/PatternLabel");
        var removeBtn = row.GetNode<Button>("RemoveButton");

        pill.AddThemeStyleboxOverride("panel", GodotStyleFactory.CreateBadgeStyle(
            GodotStyleFactory.ParseHex(_palette.CanvasBackgroundHex),
            GodotStyleFactory.ParseHex(_palette.CardBorderColorHex),
            cornerRadius: 4,
            padX: 8,
            padY: 3));
        lbl.Text = pattern;
        lbl.AddThemeFontOverride("font", GodotFonts.Mono);
        lbl.SetAppFontSize(12);
        lbl.AddThemeColorOverride("font_color", GodotStyleFactory.ParseHex(_palette.PrimaryTextHex));

        removeBtn.TooltipText = "Remove pattern";
        bool light = WpfColors.IsLightTheme;
        GodotStyleFactory.ApplyButtonTheme(
            removeBtn,
            GodotStyleFactory.ParseHex(light ? "#FEE2E2" : "#26181A"),
            GodotStyleFactory.ParseHex(light ? "#DC2626" : AccentDangerHex),
            GodotStyleFactory.ParseHex(light ? "#991B1B" : "#FFB4BA"),
            cornerRadius: 4,
            padX: 6,
            padY: 2);

        void OnRemove()
        {
            wsSec.RemoveExclusion(pattern);
            PopulateWorkspaceTab();
        }
        removeBtn.Pressed += OnRemove;
        var juice = GodotVfxHelper.AttachButtonJuice(removeBtn);
        _workspaceItemTeardowns.Add(() =>
        {
            juice.Invoke();
            if (GodotObject.IsInstanceValid(removeBtn)) removeBtn.Pressed -= OnRemove;
        });

        return row;
    }

    private void PopulateScopeList()
    {
        if (_viewModel == null || !IsInsideTree()) return;

        ClearScopeItemSubscriptions();
        foreach (Node child in _scopeListStack.GetChildren())
        {
            child.QueueFree();
        }

        var wsSec = _viewModel.WorkspaceSection;
        for (int i = 0; i < wsSec.Scopes.Count; i++)
        {
            var scope = wsSec.Scopes[i];
            _scopeListStack.AddChild(CreateScopeRow(wsSec, scope, ReferenceEquals(scope, wsSec.SelectedScope)));
        }
    }

    private HBoxContainer CreateScopeRow(WorkspaceSettingsSectionViewModel wsSec, ScopeItemViewModel scope, bool isSelected)
    {
        var row = new HBoxContainer();
        row.AddThemeConstantOverride("separation", 6);

        var selectBtn = new Button
        {
            CustomMinimumSize = new Vector2(0, 26),
            SizeFlagsHorizontal = SizeFlags.ExpandFill,
            TooltipText = scope.FolderPatternsText
        };
        var bg = GodotStyleFactory.ParseHex(isSelected ? _palette.CardHeaderBackgroundHex : _palette.CanvasBackgroundHex);
        var border = GodotStyleFactory.ParseHex(isSelected ? _palette.PrimaryAccentHex : _palette.CardBorderColorHex);
        GodotStyleFactory.ApplyButtonTheme(selectBtn, bg, border, GodotStyleFactory.ParseHex(_palette.PrimaryTextHex), cornerRadius: 4, padX: 8, padY: 3);
        selectBtn.AddChild(CreateScopeRowContent(scope));
        row.AddChild(selectBtn);

        bool light = WpfColors.IsLightTheme;
        var removeBtn = CreateDynamicBtn(
            "✕",
            light ? "#FEE2E2" : "#26181A",
            light ? "#DC2626" : AccentDangerHex,
            light ? "#991B1B" : "#FFB4BA",
            _scopeItemTeardowns);
        removeBtn.CustomMinimumSize = new Vector2(24, 26);
        removeBtn.TooltipText = "Remove scope";
        row.AddChild(removeBtn);

        void OnSelect()
        {
            if (ReferenceEquals(wsSec.SelectedScope, scope)) wsSec.ClearScopeEdit();
            else wsSec.SelectedScope = scope;
        }
        void OnRemove()
        {
            wsSec.RemoveScope(scope);
            PopulateScopeList();
        }
        selectBtn.Pressed += OnSelect;
        removeBtn.Pressed += OnRemove;
        var juice = GodotVfxHelper.AttachButtonJuice(selectBtn);
        _scopeItemTeardowns.Add(() =>
        {
            juice.Invoke();
            if (GodotObject.IsInstanceValid(selectBtn)) selectBtn.Pressed -= OnSelect;
            if (GodotObject.IsInstanceValid(removeBtn)) removeBtn.Pressed -= OnRemove;
        });

        return row;
    }

    private HBoxContainer CreateScopeRowContent(ScopeItemViewModel scope)
    {
        var content = new HBoxContainer { MouseFilter = MouseFilterEnum.Ignore };
        content.SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
        content.OffsetLeft = 8;
        content.OffsetRight = -8;
        content.AddThemeConstantOverride("separation", 8);

        var nameLbl = new Label
        {
            Text = scope.Name,
            CustomMinimumSize = new Vector2(120, 0),
            VerticalAlignment = VerticalAlignment.Center
        };
        nameLbl.SetAppFontSize(12);
        nameLbl.AddThemeColorOverride("font_color", GodotStyleFactory.ParseHex(_palette.PrimaryTextHex));
        content.AddChild(nameLbl);

        var patternsLbl = new Label
        {
            Text = scope.FolderPatternsText,
            SizeFlagsHorizontal = SizeFlags.ExpandFill,
            VerticalAlignment = VerticalAlignment.Center,
            ClipText = true,
            TextOverrunBehavior = TextServer.OverrunBehavior.TrimEllipsis
        };
        patternsLbl.AddThemeFontOverride("font", GodotFonts.Mono);
        patternsLbl.SetAppFontSize(11);
        patternsLbl.AddThemeColorOverride("font_color", GodotStyleFactory.ParseHex(_palette.SecondaryTextHex));
        content.AddChild(patternsLbl);

        return content;
    }

    private void RefreshScopeInputs()
    {
        if (_viewModel == null || !IsInsideTree()) return;

        var wsSec = _viewModel.WorkspaceSection;
        bool previousSuppress = _suppressCallbacks;
        _suppressCallbacks = true;
        try
        {
            SetTextIfChanged(_newScopeNameInput, wsSec.NewScopeName);
            SetTextIfChanged(_newScopePatternsInput, wsSec.NewScopePatterns);
            _addScopeBtn.Text = wsSec.ScopeActionText;
            _addScopeBtn.TooltipText = "Add new scope or save updates to the selected scope";
        }
        finally
        {
            _suppressCallbacks = previousSuppress;
        }
    }

    private static void SetTextIfChanged(LineEdit edit, string? value)
    {
        string text = value ?? string.Empty;
        if (string.Equals(edit.Text, text, StringComparison.Ordinal)) return;
        edit.Text = text;
        edit.CaretColumn = text.Length;
    }

    private void ClearWorkspaceItemSubscriptions()
    {
        for (int i = 0; i < _workspaceItemTeardowns.Count; i++)
        {
            _workspaceItemTeardowns[i].Invoke();
        }
        _workspaceItemTeardowns.Clear();
    }

    private void ClearScopeItemSubscriptions()
    {
        for (int i = 0; i < _scopeItemTeardowns.Count; i++)
        {
            _scopeItemTeardowns[i].Invoke();
        }
        _scopeItemTeardowns.Clear();
    }

    private void ClearProfileItemSubscriptions()
    {
        for (int i = 0; i < _profileItemTeardowns.Count; i++)
        {
            _profileItemTeardowns[i].Invoke();
        }
        _profileItemTeardowns.Clear();
    }

    private void ClearAboutItemSubscriptions()
    {
        for (int i = 0; i < _aboutItemTeardowns.Count; i++)
        {
            _aboutItemTeardowns[i].Invoke();
        }
        _aboutItemTeardowns.Clear();
    }
}
