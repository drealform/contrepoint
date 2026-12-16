using System;
using System.Collections.Generic;
using System.Collections.Specialized;
using System.ComponentModel;
using Godot;
using WonderBuild.Brain.Godot.Common;
using WonderBuild.Brain.Godot.Effects;
using WonderBuild.Brain.Godot.Themes;
using WonderBuild.Brain.Godot.Views.Components;
using WonderBuild.Core.Llm.PromptCache;
using WonderBuild.Presentation.Common;
using WonderBuild.Presentation.ViewModels.Components;

namespace WonderBuild.Brain.Godot.Views;

/// <summary>
/// Alchemical Prompt Composition &amp; Prefix Parity Inspector for Godot, mirroring the WPF PromptCompositionView:
/// proof card (phase medallions, cache verdict badge, prefix / total / expected / verified metrics), shader-animated
/// glass phial with rounded-bulb clipping and labelled strata, Codex register table, brass splitter and segment inspector.
/// </summary>
public partial class PromptCompositionViewNode : VBoxContainer
{
    private static StagingGraphBrushSet Brushes => StagingGraphBrushSet.Get(WpfColors.CurrentTheme);
    private static Color RootBackground => WpfColors.CanvasBackground;
    private static Color WalnutBg => WpfColors.SurfaceBackground;
    private static Color WalnutSelectedBg => WpfColors.ControlDarkBackground;
    private static Color WalnutHoverBg => WpfColors.SecondaryButtonHover;
    private static Color HeaderBg => WpfColors.PanelBackground;
    private static Color BrassDim => WpfColors.BorderMuted;
    private static Color BrassBright => Brushes.BrassBright;
    private static Color Starlight => Brushes.Starlight;
    private static Color Verdigris => WpfColors.AccentSuccess;
    private static Color MedallionText => WpfColors.TextPrimary;
    private static Color RowDivider => WpfColors.BorderDark;
    private static readonly Color SelectionGold = GodotStyleFactory.ParseHex("#FFD700");
    private static readonly Color PillBg = GodotStyleFactory.WithAlpha("#0A0806", 0.8f);
    private static readonly Color PillBorder = new(1f, 1f, 1f, 0.25f);
    private static readonly Color MeniscusColor = new(1f, 1f, 1f, 0.145f);
    private static Color CopyBtnBg => WpfColors.SecondaryButtonBackground;
    private static readonly Color HoverDim = new(1f, 1f, 1f, 0.9f);

    private readonly List<Action> _dynamicTeardowns = new();
    private PromptCompositionViewModel? _viewModel;
    private Callable _flushRefreshCallable;
    private bool _refreshQueued;
    // INVARIANT: while its workspace tab is hidden the page is not rebuilt, only marked stale; it is rebuilt once when shown.
    private bool _staleWhileHidden;
    private bool _splitDraggedByUser;

    private StyleBoxFlat _medallionStyle = null!;
    private StyleBoxFlat _medallionHoverStyle = null!;
    private StyleBoxFlat _medallionSelectedStyle = null!;
    private StyleBoxFlat _rowStyle = null!;
    private StyleBoxFlat _rowHoverStyle = null!;
    private StyleBoxFlat _rowSelectedStyle = null!;
    private StyleBoxFlat _pillStyle = null!;
    private StyleBoxFlat _stratumSelectionStyle = null!;
    private Action? _copyBtnJuiceTeardown;
    private Button _compactJournalBtn = null!;
    private Label _compactJournalStatus = null!;
    private JournalCompactionViewModel? _journal;

    [Export] private PackedScene _registerRowItemScene = null!;

    [Export] private Label _verdictDetailLabel = null!;
    // An HFlowContainer: the phase medallions wrap instead of widening the window past its size (they cannot shrink).
    [Export] private HFlowContainer _phaseMedallionsRow = null!;
    [Export] private Label _prefixLengthValueLabel = null!;
    [Export] private Label _prefixHashValueLabel = null!;
    [Export] private Label _totalContextSizeValueLabel = null!;
    [Export] private Label _expectedTokensValueLabel = null!;
    [Export] private Label _actualTokensValueLabel = null!;

    [Export] private Control _ruler = null!;
    [Export] private Control _glassTube = null!;
    [Export] private VBoxContainer _vialStrataStack = null!;
    [Export] private VBoxContainer _registerRowsStack = null!;
    [Export] private SplitContainer _splitter = null!;
    [Export] private Label _drillDownHeaderLabel = null!;
    [Export] private CodeEdit _drillDownContentBox = null!;
    [Export] private Button _copySegmentBtn = null!;

    public override void _Ready()
    {
        ValidateExportedNodes();
        _verdictDetailLabel.EnableTextContextMenu();
        _actualTokensValueLabel.MouseFilter = MouseFilterEnum.Pass; // its tooltip explains where the cached part came from
        _flushRefreshCallable = Callable.From(FlushRefresh);
        _copySegmentBtn.Pressed += OnCopySegmentPressed;
        _copyBtnJuiceTeardown = GodotVfxHelper.AttachButtonJuice(_copySegmentBtn);
        BuildCompactJournalControls();
        ApplyTheme();
        VisibilityChanged += OnVisibilityChanged;
        _splitter.Dragged += OnSplitDragged;
    }

    public void ApplyTheme()
    {
        if (!IsInsideTree()) return;
        BuildStyleCache();
        ApplyStaticChrome();
        if (_viewModel != null)
        {
            ScheduleRefresh();
        }
        QueueRedraw();
    }

    private void OnVisibilityChanged()
    {
        if (_staleWhileHidden && IsVisibleInTree()) RefreshAll();
    }

    /// <summary>Compact Journal sits left of Copy Segment Text, with its status before it (as in WPF).</summary>
    private void BuildCompactJournalControls()
    {
        var row = _copySegmentBtn.GetParent();
        _compactJournalStatus = new Label
        {
            Visible = false,
            CustomMinimumSize = new Vector2(0, 0),
            SizeFlagsVertical = SizeFlags.ShrinkCenter,
            ClipText = true,
            TextOverrunBehavior = TextServer.OverrunBehavior.TrimEllipsis,
            MouseFilter = MouseFilterEnum.Pass
        };
        _compactJournalStatus.SetAppFontSize(10);
        _compactJournalStatus.AddThemeColorOverride("font_color", Starlight.Darkened(0.3f));

        _compactJournalBtn = new Button
        {
            Text = "Compact Journal",
            Visible = false,
            CustomMinimumSize = new Vector2(0, 22),
            SizeFlagsVertical = SizeFlags.ShrinkCenter,
            TooltipText = "Summarise this session's earlier runs into a short journal summary for later prompts (asks first)"
        }.WithAutomationId("PromptComposition.CompactJournal", "Compact Journal");
        _compactJournalBtn.SetAppFontSize(10);
        GodotStyleFactory.ApplyButtonStates(
            _compactJournalBtn,
            GodotStyleFactory.CreateBox(CopyBtnBg, BrassDim, 3, 10, 2),
            GodotStyleFactory.CreateBox(CopyBtnBg.Lightened(0.08f), BrassBright, 3, 10, 2),
            GodotStyleFactory.CreateBox(CopyBtnBg.Darkened(0.2f), BrassBright, 3, 10, 2),
            GodotStyleFactory.CreateBox(CopyBtnBg, BrassDim, 3, 10, 2),
            Starlight,
            Starlight.Lightened(0.15f),
            Starlight.Darkened(0.4f));
        _compactJournalBtn.Pressed += OnCompactJournalPressed;

        int copyIndex = _copySegmentBtn.GetIndex();
        row.AddChild(_compactJournalStatus);
        row.MoveChild(_compactJournalStatus, copyIndex);
        row.AddChild(_compactJournalBtn);
        row.MoveChild(_compactJournalBtn, copyIndex + 1);
    }

    private void OnCompactJournalPressed()
    {
        if (_journal?.CompactJournalCommand.CanExecute(null) == true)
        {
            _journal.CompactJournalCommand.Execute(null);
        }
    }

    private void OnJournalPropertyChanged(object? sender, PropertyChangedEventArgs e) =>
        Callable.From(RefreshCompactJournalControls).CallDeferred();

    private void RefreshCompactJournalControls()
    {
        if (!IsInstanceValid(_compactJournalBtn)) return;
        _compactJournalBtn.Visible = _journal != null;
        _compactJournalBtn.Disabled = _journal?.CanCompact != true;
        string status = _journal?.StatusText ?? string.Empty;
        _compactJournalStatus.Text = status;
        _compactJournalStatus.TooltipText = status;
        _compactJournalStatus.Visible = status.Length > 0;
        _compactJournalStatus.CustomMinimumSize = new Vector2(status.Length > 0 ? 260 : 0, 0);
    }

    public void Bind(PromptCompositionViewModel viewModel)
    {
        ArgumentNullException.ThrowIfNull(viewModel);
        Unbind();

        _viewModel = viewModel;
        _viewModel.PropertyChanged += OnViewModelPropertyChanged;
        _viewModel.PhaseCompositions.CollectionChanged += OnCollectionChanged;
        _viewModel.Segments.CollectionChanged += OnCollectionChanged;
        _viewModel.VialSegments.CollectionChanged += OnCollectionChanged;
        _journal = viewModel.Journal;
        if (_journal != null) _journal.PropertyChanged += OnJournalPropertyChanged;
        RefreshCompactJournalControls();

        _viewModel.EnsureSelectionAndSegments();
        RefreshAll();
    }

    public void Unbind()
    {
        ClearDynamicSubscriptions();

        if (_viewModel != null)
        {
            _viewModel.PropertyChanged -= OnViewModelPropertyChanged;
            _viewModel.PhaseCompositions.CollectionChanged -= OnCollectionChanged;
            _viewModel.Segments.CollectionChanged -= OnCollectionChanged;
            _viewModel.VialSegments.CollectionChanged -= OnCollectionChanged;
            _viewModel = null;
        }

        if (_journal != null)
        {
            _journal.PropertyChanged -= OnJournalPropertyChanged;
            _journal = null;
        }
    }

    public override void _ExitTree()
    {
        Unbind();
        _copyBtnJuiceTeardown?.Invoke();
        _copyBtnJuiceTeardown = null;
        _copySegmentBtn.Pressed -= OnCopySegmentPressed;
        _splitter.Dragged -= OnSplitDragged;
        if (IsInstanceValid(_compactJournalBtn)) _compactJournalBtn.Pressed -= OnCompactJournalPressed;
        base._ExitTree();
    }

    public override void _Notification(int what)
    {
        if (what == NotificationResized)
        {
            QueueRedraw();
        }
    }

    public override void _Draw()
    {
        DrawRect(new Rect2(Vector2.Zero, Size), RootBackground);
    }

    private void ValidateExportedNodes()
    {
        ArgumentNullException.ThrowIfNull(_registerRowItemScene);
        ArgumentNullException.ThrowIfNull(_verdictDetailLabel);
        ArgumentNullException.ThrowIfNull(_phaseMedallionsRow);
        ArgumentNullException.ThrowIfNull(_prefixLengthValueLabel);
        ArgumentNullException.ThrowIfNull(_prefixHashValueLabel);
        ArgumentNullException.ThrowIfNull(_totalContextSizeValueLabel);
        ArgumentNullException.ThrowIfNull(_expectedTokensValueLabel);
        ArgumentNullException.ThrowIfNull(_actualTokensValueLabel);
        ArgumentNullException.ThrowIfNull(_ruler);
        ArgumentNullException.ThrowIfNull(_glassTube);
        ArgumentNullException.ThrowIfNull(_vialStrataStack);
        ArgumentNullException.ThrowIfNull(_registerRowsStack);
        ArgumentNullException.ThrowIfNull(_splitter);
        ArgumentNullException.ThrowIfNull(_drillDownHeaderLabel);
        ArgumentNullException.ThrowIfNull(_drillDownContentBox);
        ArgumentNullException.ThrowIfNull(_copySegmentBtn);
    }

    private void BuildStyleCache()
    {
        _medallionStyle = GodotStyleFactory.CreateBox(WalnutBg, BrassDim, 3, 8, 3);
        _medallionHoverStyle = GodotStyleFactory.CreateBox(WalnutBg, Starlight, 3, 8, 3);
        _medallionSelectedStyle = GodotStyleFactory.CreateBox(WalnutSelectedBg, BrassBright, 3, 8, 3, 2);

        _rowStyle = GodotStyleFactory.CreateBox(Colors.Transparent, RowDivider, 0, 8, 3, 0);
        _rowStyle.BorderWidthBottom = 1;
        _rowHoverStyle = GodotStyleFactory.CreateBox(WalnutHoverBg, RowDivider, 0, 8, 3, 0);
        _rowHoverStyle.BorderWidthBottom = 1;
        _rowSelectedStyle = GodotStyleFactory.CreateBox(WalnutSelectedBg, BrassBright, 0, 8, 3);

        _pillStyle = GodotStyleFactory.CreateBox(PillBg, PillBorder, 3, 4, 0);
        _stratumSelectionStyle = GodotStyleFactory.CreateBox(Colors.Transparent, SelectionGold, 0, 0, 0, 2);
        _stratumSelectionStyle.DrawCenter = false;
    }

    private void ApplyStaticChrome()
    {
        if (GetNodeOrNull<PanelContainer>("ProofPanel") is { } proofPanel)
        {
            proofPanel.AddThemeStyleboxOverride("panel", GodotStyleFactory.CreateBox(WalnutBg, BrassDim, 4, 10, 6));
        }
        if (GetNodeOrNull<Label>("ProofPanel/ProofVBox/TopRow/PhaseCaption") is { } phaseCaption)
        {
            phaseCaption.AddThemeColorOverride("font_color", WpfColors.TextMuted);
        }
        _verdictDetailLabel.AddThemeColorOverride("font_color", WpfColors.TextMuted);
        foreach (string boxName in new[] { "PrefixLengthBox", "TotalSizeBox", "ExpectedTokensBox", "ActualTokensBox" })
        {
            if (GetNodeOrNull<Label>($"ProofPanel/ProofVBox/MetricsRow/{boxName}/Caption") is { } cap)
            {
                cap.AddThemeColorOverride("font_color", WpfColors.TextMuted);
            }
        }
        _prefixLengthValueLabel.AddThemeColorOverride("font_color", WpfColors.TextBright);
        _prefixHashValueLabel.AddThemeColorOverride("font_color", WpfColors.TextMuted);
        _totalContextSizeValueLabel.AddThemeColorOverride("font_color", WpfColors.AccentLight);
        _expectedTokensValueLabel.AddThemeColorOverride("font_color", Starlight);
        _actualTokensValueLabel.AddThemeColorOverride("font_color", Verdigris);

        if (GetNodeOrNull<PanelContainer>("Split/MiddleRow/VialCard") is { } vialCard)
        {
            vialCard.AddThemeStyleboxOverride("panel", GodotStyleFactory.CreateBox(WalnutBg, BrassDim, 6, 10, 4));
        }
        foreach (Node tick in _ruler.GetChildren())
        {
            if (tick is Label tickLbl) tickLbl.AddThemeColorOverride("font_color", WpfColors.TextMuted);
        }
        if (_glassTube is PanelContainer glassPanel)
        {
            var tubeStyle = new StyleBoxFlat
            {
                BgColor = WpfColors.ControlDarkBackground,
                CornerRadiusBottomLeft = 34,
                CornerRadiusBottomRight = 34,
                CornerDetail = 12
            };
            glassPanel.AddThemeStyleboxOverride("panel", tubeStyle);
        }

        if (GetNodeOrNull<PanelContainer>("Split/MiddleRow/TablePanel") is { } tablePanel)
        {
            tablePanel.AddThemeStyleboxOverride("panel", GodotStyleFactory.CreateBox(WalnutBg, BrassDim, 6, 2, 2));
        }
        if (GetNodeOrNull<PanelContainer>("Split/MiddleRow/TablePanel/TableVBox/HeaderRow") is { } headerRow)
        {
            var hdrStyle = GodotStyleFactory.CreateBox(HeaderBg, BrassDim, 0, 8, 5, 0);
            hdrStyle.BorderWidthBottom = 1;
            headerRow.AddThemeStyleboxOverride("panel", hdrStyle);
            if (headerRow.GetNodeOrNull<Control>("HeaderCells") is { } headerCells)
            {
                foreach (Node cell in headerCells.GetChildren())
                {
                    if (cell is Label hdrLbl) hdrLbl.AddThemeColorOverride("font_color", BrassBright);
                }
            }
        }

        if (GetNodeOrNull<PanelContainer>("Split/DrillPanel") is { } drillPanel)
        {
            drillPanel.AddThemeStyleboxOverride("panel", GodotStyleFactory.CreateBox(WalnutBg, BrassDim, 4, 0, 0));
        }
        if (GetNodeOrNull<PanelContainer>("Split/DrillPanel/DrillVBox/DrillHeaderBar") is { } drillHeaderBar)
        {
            var drillHdrStyle = GodotStyleFactory.CreateBox(HeaderBg, BrassDim, 0, 8, 4, 0);
            drillHdrStyle.CornerRadiusTopLeft = 4;
            drillHdrStyle.CornerRadiusTopRight = 4;
            drillHeaderBar.AddThemeStyleboxOverride("panel", drillHdrStyle);
        }
        _drillDownHeaderLabel.AddThemeColorOverride("font_color", WpfColors.AccentLight);

        StyleActionButton(_copySegmentBtn);
        if (_compactJournalBtn != null && IsInstanceValid(_compactJournalBtn))
        {
            StyleActionButton(_compactJournalBtn);
            _compactJournalStatus.AddThemeColorOverride("font_color", WpfColors.TextMuted);
        }

        GodotStyleFactory.ApplyCodeEditTheme(_drillDownContentBox);
        _splitter.AddThemeStyleboxOverride("split_bar_background", GodotStyleFactory.CreateBox(BrassDim, BrassDim, 1, 0, 0, 0));
    }

    private static void StyleActionButton(Button btn)
    {
        GodotStyleFactory.ApplyButtonStates(
            btn,
            GodotStyleFactory.CreateBox(CopyBtnBg, BrassDim, 3, 10, 2),
            GodotStyleFactory.CreateBox(WalnutHoverBg, BrassBright, 3, 10, 2),
            GodotStyleFactory.CreateBox(WalnutSelectedBg, BrassBright, 3, 10, 2),
            GodotStyleFactory.CreateBox(CopyBtnBg, BrassDim, 3, 10, 2),
            WpfColors.TextPrimary,
            WpfColors.TextBright,
            WpfColors.TextDisabled);
    }

    private void OnViewModelPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        ScheduleRefresh();
    }

    private void OnCollectionChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        ScheduleRefresh();
    }

    private void ScheduleRefresh()
    {
        if (_refreshQueued) return;

        _refreshQueued = true;
        _flushRefreshCallable.CallDeferred();
    }

    private void FlushRefresh()
    {
        _refreshQueued = false;
        RefreshAll();
    }

    private void RefreshAll()
    {
        if (_viewModel == null || !IsInsideTree()) return;
        _staleWhileHidden = !IsVisibleInTree();
        if (_staleWhileHidden) return;

        ClearDynamicSubscriptions();
        RefreshProofCard();
        RefreshInspector();
        RebuildPhaseMedallions();
        RebuildVialStrata();
        RebuildRegisterRows();
    }

    private void RefreshProofCard()
    {
        if (_viewModel == null) return;

        _verdictDetailLabel.Text = $"{_viewModel.CacheVerdict} · {_viewModel.CacheVerdictDetail}";
        _verdictDetailLabel.TooltipText = _viewModel.CacheVerdictDetail;

        _prefixLengthValueLabel.Text = _viewModel.SessionPrefixLength;
        _prefixHashValueLabel.Text = $"Hash:{_viewModel.SessionPrefixHash}";
        _prefixHashValueLabel.TooltipText = _viewModel.SessionPrefixHash;
        _totalContextSizeValueLabel.Text = _viewModel.TotalContextSizeDisplay;
        _expectedTokensValueLabel.Text = _viewModel.ExpectedCacheableTokens;
        _actualTokensValueLabel.Text = _viewModel.ActualCachedTokens;
        _actualTokensValueLabel.TooltipText = _viewModel.CacheVerdictDetail;
    }

    private void RefreshInspector()
    {
        if (_viewModel == null) return;

        _drillDownHeaderLabel.Text = _viewModel.SelectedSegmentHeader;
        _drillDownHeaderLabel.TooltipText = _viewModel.SelectedSegmentHeader;
        string content = _viewModel.SelectedSegmentContent;
        if (!string.Equals(_drillDownContentBox.Text, content, StringComparison.Ordinal))
        {
            _drillDownContentBox.Text = content;
        }

        _copySegmentBtn.Disabled = string.IsNullOrEmpty(_viewModel.SelectedSegment?.Content);
    }

    private void RebuildPhaseMedallions()
    {
        ClearChildren(_phaseMedallionsRow);
        if (_viewModel == null) return;

        var phases = _viewModel.PhaseCompositions;
        for (int i = 0; i < phases.Count; i++)
        {
            var phase = phases[i];
            bool isSelected = ReferenceEquals(phase, _viewModel.SelectedPhaseComposition);
            _phaseMedallionsRow.AddChild(CreatePhaseMedallion(phase, isSelected));
        }
    }

    private Control CreatePhaseMedallion(PromptCompositionRecord phase, bool isSelected)
    {
        var medallion = new PanelContainer { MouseDefaultCursorShape = CursorShape.PointingHand, MouseFilter = MouseFilterEnum.Stop };
        StyleBoxFlat restStyle = isSelected ? _medallionSelectedStyle : _medallionStyle;
        medallion.AddThemeStyleboxOverride("panel", restStyle);

        var content = new HBoxContainer { MouseFilter = MouseFilterEnum.Ignore };
        content.AddThemeConstantOverride("separation", 6);
        content.AddChild(GodotStyleFactory.CreateLabel(phase.PhaseName, MedallionText, 10, GodotFonts.SemiBold));
        if (phase.ActualCachedTokens > 0)
            content.AddChild(GodotStyleFactory.CreateLabel($"(Cached: {phase.ActualCachedTokens:N0}t)", Verdigris, 9));
        medallion.AddChild(content);

        void OnInput(InputEvent @event)
        {
            if (@event is InputEventMouseButton { Pressed: true, ButtonIndex: MouseButton.Left } && _viewModel != null)
            {
                _viewModel.SelectedPhaseComposition = phase;
            }
        }

        void OnEntered() => medallion.AddThemeStyleboxOverride("panel", isSelected ? _medallionSelectedStyle : _medallionHoverStyle);
        void OnExited() => medallion.AddThemeStyleboxOverride("panel", restStyle);

        medallion.GuiInput += OnInput;
        medallion.MouseEntered += OnEntered;
        medallion.MouseExited += OnExited;
        _dynamicTeardowns.Add(() =>
        {
            if (!GodotObject.IsInstanceValid(medallion)) return;
            medallion.GuiInput -= OnInput;
            medallion.MouseEntered -= OnEntered;
            medallion.MouseExited -= OnExited;
        });
        return medallion;
    }

    private void RebuildVialStrata()
    {
        ClearChildren(_vialStrataStack);
        if (_viewModel == null) return;

        float targetHeight = (float)_viewModel.VialTargetHeight;
        _ruler.CustomMinimumSize = new Vector2(_ruler.CustomMinimumSize.X, targetHeight);
        _glassTube.CustomMinimumSize = new Vector2(_glassTube.CustomMinimumSize.X, targetHeight);

        var vialSegments = _viewModel.VialSegments;
        double totalPercentSum = 0.0;
        for (int i = 0; i < vialSegments.Count; i++)
        {
            totalPercentSum += vialSegments[i].PercentOfTotal;
        }

        for (int i = 0; i < vialSegments.Count; i++)
        {
            var segment = vialSegments[i];
            float height = segment.FluidHeight > 0.0
                ? (float)segment.FluidHeight
                : (float)VialFluidLayoutCalculator.CalculateTierHeight(segment.PercentOfTotal, _viewModel.VialTargetHeight, vialSegments.Count, totalPercentSum);
            bool isSelected = _viewModel.SelectedSegment != null && string.Equals(segment.Id, _viewModel.SelectedSegment.Id, StringComparison.Ordinal);
            _vialStrataStack.AddChild(CreateStratum(segment, height, isSelected, i));
        }
    }

    private Control CreateStratum(PromptSegmentItem segment, float height, bool isSelected, int index)
    {
        var tierColor = GodotStyleFactory.ParseHex(segment.TierColorHex);
        var stratum = new ColorRect
        {
            CustomMinimumSize = new Vector2(0, height),
            Color = tierColor,
            Material = GodotVfxHelper.AreEffectsEnabled ? GodotShaderLibrary.CreateAlchemicalFluidMaterial(tierColor, 1.8f + (index * 0.25f)) : null,
            TooltipText = $"{segment.AlchemicalName}\nTier: {segment.Name}\nVolume: {segment.PercentOfTotal:F1}%\nWeight: {segment.Bytes:N0} Bytes\nTokens: ~{segment.EstimatedTokens:N0}",
            MouseDefaultCursorShape = CursorShape.PointingHand
        };

        var meniscus = new ColorRect { Color = MeniscusColor, MouseFilter = MouseFilterEnum.Ignore };
        meniscus.SetAnchorsPreset(LayoutPreset.BottomWide);
        meniscus.OffsetTop = -1;
        stratum.AddChild(meniscus);

        if (segment.HasVisibleLabel)
        {
            stratum.AddChild(CreateStratumPill(segment));
        }

        if (isSelected)
        {
            var selection = new Panel { MouseFilter = MouseFilterEnum.Ignore };
            selection.AddThemeStyleboxOverride("panel", _stratumSelectionStyle);
            selection.SetAnchorsPreset(LayoutPreset.FullRect);
            stratum.AddChild(selection);
        }

        WireStratumInput(stratum, segment);
        return stratum;
    }

    private Control CreateStratumPill(PromptSegmentItem segment)
    {
        var pill = new PanelContainer { MouseFilter = MouseFilterEnum.Ignore };
        pill.AddThemeStyleboxOverride("panel", _pillStyle);
        var row = new HBoxContainer { MouseFilter = MouseFilterEnum.Ignore };
        row.AddThemeConstantOverride("separation", 3);
        row.AddChild(GodotStyleFactory.CreateLabel(segment.Id, Colors.White, 10, GodotFonts.MonoBold));
        row.AddChild(GodotStyleFactory.CreateLabel($"{segment.PercentOfTotal:F0}%", MedallionText, 9, GodotFonts.Mono));
        pill.AddChild(row);
        pill.SetAnchorsPreset(LayoutPreset.Center);
        pill.GrowHorizontal = GrowDirection.Both;
        pill.GrowVertical = GrowDirection.Both;
        return pill;
    }

    private void WireStratumInput(ColorRect stratum, PromptSegmentItem segment)
    {
        void OnInput(InputEvent @event)
        {
            if (@event is InputEventMouseButton { Pressed: true, ButtonIndex: MouseButton.Left } && _viewModel != null)
            {
                _viewModel.SelectedSegment = segment;
            }
        }

        void OnEntered() => stratum.Modulate = HoverDim;
        void OnExited() => stratum.Modulate = Colors.White;

        stratum.GuiInput += OnInput;
        stratum.MouseEntered += OnEntered;
        stratum.MouseExited += OnExited;
        _dynamicTeardowns.Add(() =>
        {
            if (!GodotObject.IsInstanceValid(stratum)) return;
            stratum.GuiInput -= OnInput;
            stratum.MouseEntered -= OnEntered;
            stratum.MouseExited -= OnExited;
        });
    }

    private void RebuildRegisterRows()
    {
        ClearChildren(_registerRowsStack);
        if (_viewModel == null) return;

        var segments = _viewModel.Segments;
        for (int i = 0; i < segments.Count; i++)
        {
            var segment = segments[i];
            bool isSelected = ReferenceEquals(segment, _viewModel.SelectedSegment);
            _registerRowsStack.AddChild(CreateRegisterRow(segment, isSelected));
        }

        Callable.From(FitSplitToTable).CallDeferred();
    }

    private void OnSplitDragged(long offset) => _splitDraggedByUser = true;

    /// <summary>
    /// Until the user drags the splitter, opens it so the table shows every row without a scrollbar
    /// (the row stack follows the font size, so it is measured, not fixed).
    /// </summary>
    private void FitSplitToTable()
    {
        if (_splitDraggedByUser || !IsInstanceValid(_splitter)) return;
        var middleRow = _splitter.GetNode<Control>("MiddleRow");
        var tableVBox = _registerRowsStack.GetParent().GetParent<Control>();
        var tablePanel = tableVBox.GetParent<Control>();
        float chrome = tablePanel.GetCombinedMinimumSize().Y - tableVBox.GetCombinedMinimumSize().Y;
        float needed = tableVBox.GetCombinedMinimumSize().Y + _registerRowsStack.GetCombinedMinimumSize().Y + chrome;
        // INVARIANT: MiddleRow does not expand, so the offset is the bar's distance from the top (Godot 4.7), not a delta.
        _splitter.SplitOffsets = [(int)Math.Ceiling(Math.Max(needed, middleRow.GetCombinedMinimumSize().Y))];
    }

    private Button CreateRegisterRow(PromptSegmentItem segment, bool isSelected)
    {
        var row = _registerRowItemScene.Instantiate<Button>();
        var tierColor = GodotStyleFactory.ParseHex(segment.TierColorHex);
        row.GetNode<Control>("Row/TierCell/Dot").SelfModulate = tierColor;
        var sigil = row.GetNode<Label>("Row/TierCell/SigilLabel");
        sigil.Text = segment.AlchemicalSigil;
        sigil.AddThemeColorOverride("font_color", tierColor);
        var badgeLbl = row.GetNode<Label>("Row/TierCell/BadgeLabel");
        badgeLbl.Text = segment.Id;
        badgeLbl.AddThemeColorOverride("font_color", WpfColors.TextBright);

        var nameLbl = row.GetNode<Label>("Row/NameLabel");
        nameLbl.Text = segment.Name;
        nameLbl.AddThemeColorOverride("font_color", WpfColors.TextPrimary);

        var bytesLbl = row.GetNode<Label>("Row/BytesLabel");
        bytesLbl.Text = $"{segment.Bytes:N0} B";
        bytesLbl.AddThemeColorOverride("font_color", WpfColors.TextSecondary);

        var tokensLbl = row.GetNode<Label>("Row/TokensLabel");
        tokensLbl.Text = $"~{segment.EstimatedTokens:N0}";
        tokensLbl.AddThemeColorOverride("font_color", Brushes.GoldSolar);

        var pctLbl = row.GetNode<Label>("Row/PctLabel");
        pctLbl.Text = $"{segment.PercentOfTotal:F1}%";
        pctLbl.AddThemeColorOverride("font_color", Verdigris);

        var statusLbl = row.GetNode<Label>("Row/StatusLabel");
        statusLbl.Text = segment.CacheStatus;
        statusLbl.AddThemeColorOverride("font_color", WpfColors.TextMuted);
        row.TooltipText = $"Essence: {segment.AlchemicalName}";

        StyleBoxFlat rest = isSelected ? _rowSelectedStyle : _rowStyle;
        GodotStyleFactory.ApplyButtonStates(row, rest, isSelected ? _rowSelectedStyle : _rowHoverStyle, _rowSelectedStyle, rest, WpfColors.TextPrimary, WpfColors.TextBright, WpfColors.TextDisabled);

        void OnRowPressed()
        {
            if (_viewModel != null)
            {
                _viewModel.SelectedSegment = segment;
            }
        }

        row.Pressed += OnRowPressed;
        _dynamicTeardowns.Add(() =>
        {
            if (GodotObject.IsInstanceValid(row))
            {
                row.Pressed -= OnRowPressed;
            }
        });
        return row;
    }

    private void OnCopySegmentPressed()
    {
        if (_viewModel?.CopySegmentContentCommand.CanExecute(null) == true)
        {
            _viewModel.CopySegmentContentCommand.Execute(null);
        }
    }

    private void ClearDynamicSubscriptions()
    {
        for (int i = 0; i < _dynamicTeardowns.Count; i++)
        {
            _dynamicTeardowns[i].Invoke();
        }
        _dynamicTeardowns.Clear();
    }

    private static void ClearChildren(Node parent)
    {
        foreach (Node child in parent.GetChildren())
        {
            parent.RemoveChild(child);
            child.QueueFree();
        }
    }
}
