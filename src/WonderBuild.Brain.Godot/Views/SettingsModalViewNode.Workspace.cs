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
                WatchFramesAfterSave();
                _viewModel.SaveCommand.Execute(null);
            }
        }
        _saveBtn.Pressed += OnSave;
        _uiTeardowns.Add(() => { if (GodotObject.IsInstanceValid(_saveBtn)) _saveBtn.Pressed -= OnSave; });
    }

    // TEMP [SaveTiming]: logs the next frames after Save & Apply, which catches deferred and fire-and-forget work
    // (timeline and tab rebuilds) the stage timings miss. Remove afterwards.
    private void WatchFramesAfterSave()
    {
        var tree = GetTree();
        LogUiCensus(tree.Root);
        var viewport = tree.Root.GetViewportRid();
        RenderingServer.ViewportSetMeasureRenderTime(viewport, true);
        double gcPauseStart = GC.GetTotalPauseDuration().TotalMilliseconds;
        int gen0Start = GC.CollectionCount(0), gen2Start = GC.CollectionCount(2);
        var clock = System.Diagnostics.Stopwatch.StartNew();
        double last = 0;
        int frames = 0;
        Action? onFrame = null;
        onFrame = () =>
        {
            double now = clock.Elapsed.TotalMilliseconds;
            // Process covers the last frame's process step: _Process, queued calls (layout, redraw, our deferred work)
            // and C# _Draw. Render is the renderer's own CPU/GPU time for the window. GC is pauses since the click.
            Serilog.Log.Information(
                "[SaveTiming] frame {Frame}: +{Gap:F1} ms (at {At:F1} ms after click) | process {Process:F1} ms | render cpu {RenderCpu:F1} gpu {RenderGpu:F1} setup {Setup:F1} ms | GC pause {Gc:F1} ms, gen0 {Gen0}, gen2 {Gen2}",
                frames, now - last, now,
                Performance.GetMonitor(Performance.Monitor.TimeProcess) * 1000,
                RenderingServer.ViewportGetMeasuredRenderTimeCpu(viewport),
                RenderingServer.ViewportGetMeasuredRenderTimeGpu(viewport),
                RenderingServer.GetFrameSetupTimeCpu(),
                GC.GetTotalPauseDuration().TotalMilliseconds - gcPauseStart,
                GC.CollectionCount(0) - gen0Start, GC.CollectionCount(2) - gen2Start);
            last = now;
            if (++frames >= 15)
            {
                tree.ProcessFrame -= onFrame;
                RenderingServer.ViewportSetMeasureRenderTime(viewport, false);
            }
        };
        tree.ProcessFrame += onFrame;

        // When each frame's rendering starts and ends: the time before "render start" is processing (layout, queued
        // calls, C# _Draw); between start and end is the renderer itself.
        int drawFrames = 0;
        Action? onPreDraw = null;
        Action? onPostDraw = null;
        onPreDraw = () => Serilog.Log.Information("[SaveTiming] render start {Frame}: at {At:F1} ms", drawFrames, clock.Elapsed.TotalMilliseconds);
        onPostDraw = () =>
        {
            Serilog.Log.Information("[SaveTiming] render end {Frame}: at {At:F1} ms", drawFrames, clock.Elapsed.TotalMilliseconds);
            if (++drawFrames >= 6)
            {
                RenderingServer.FramePreDraw -= onPreDraw;
                RenderingServer.FramePostDraw -= onPostDraw;
            }
        };
        RenderingServer.FramePreDraw += onPreDraw;
        RenderingServer.FramePostDraw += onPostDraw;
    }

    // TEMP [SaveTiming]: how big the UI is that a theme change restyles and lays out again, and which text controls
    // hold a lot of text (Godot re-shapes their text after a theme change).
    private static void LogUiCensus(Node root)
    {
        var clock = System.Diagnostics.Stopwatch.StartNew();
        int controls = 0, visibleControls = 0, labels = 0, richLabels = 0, textEdits = 0;
        var bigText = new System.Collections.Generic.List<(string Path, string Type, int Length, bool Visible)>();
        var stack = new System.Collections.Generic.Stack<Node>();
        stack.Push(root);
        while (stack.Count > 0)
        {
            var node = stack.Pop();
            foreach (var child in node.GetChildren()) stack.Push(child);
            if (node is not Control control) continue;

            controls++;
            bool visible = control.IsVisibleInTree();
            if (visible) visibleControls++;
            int length = 0;
            switch (control)
            {
                case RichTextLabel rich: richLabels++; length = rich.GetParsedText().Length; break;
                case Label label: labels++; length = label.Text.Length; break;
                case TextEdit edit: textEdits++; length = edit.Text.Length; break;
            }
            if (length >= 2000) bigText.Add((control.GetPath().ToString(), control.GetType().Name, length, visible));
        }

        Serilog.Log.Information("[SaveTiming] census: {Controls} controls ({Visible} visible), {Labels} Label, {Rich} RichTextLabel, {Edits} TextEdit, nodes {Nodes}; took {Ms:F1} ms",
            controls, visibleControls, labels, richLabels, textEdits, root.GetTree().GetNodeCount(), clock.Elapsed.TotalMilliseconds);
        foreach (var (path, type, length, visible) in System.Linq.Enumerable.Take(System.Linq.Enumerable.OrderByDescending(bigText, t => t.Length), 15))
        {
            Serilog.Log.Information("[SaveTiming] census big text: {Type} {Length} chars, visible={Visible}: {Path}", type, length, visible, path);
        }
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
            _astTokenEstimateLabel.Text = wsSec.AstTokenEstimateText;
            _largeAstThresholdSpin.Value = wsSec.LargeAstTokenThreshold;
        }
        finally
        {
            _suppressCallbacks = previousSuppress;
        }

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
