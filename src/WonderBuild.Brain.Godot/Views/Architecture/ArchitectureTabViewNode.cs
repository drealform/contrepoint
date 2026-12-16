using System;
using System.Collections.Generic;
using System.Linq;
using System.Collections.Specialized;
using System.ComponentModel;
using System.Threading;
using Godot;
using WonderBuild.Brain.Godot.Common;
using WonderBuild.Brain.Godot.Themes;
using WonderBuild.Presentation.Abstractions;
using WonderBuild.Presentation.Common;
using WonderBuild.Presentation.Architecture;
using WonderBuild.Presentation.Architecture.Graph;
using WonderBuild.Presentation.Staging.ViewModels.Graph;

namespace WonderBuild.Brain.Godot.Views;

/// <summary>
/// Lazy-loaded Architecture DAG workspace tab for Godot, mirroring WPF's <c>ArchitectureTabView</c>: the header
/// (where am I, issues, the one primary action, the "⋯" menu), the canvas (<see cref="StagingGraphViewNode"/> +
/// <see cref="DagEdgeRendererNode"/>) or the reading-order list, the inspector on the right, the empty state and
/// legend over the canvas, and the compact Level 0 foundations / tests strip. LLM calls use the prompt bar's model.
/// </summary>
public partial class ArchitectureTabViewNode : VBoxContainer
{
    [Flags]
    private enum Dirty
    {
        None = 0,
        Graph = 1,
        Chrome = 2,
        Inspector = 4,
        Issues = 8,
        Lists = 16,
        Theme = 32,
        Edges = 64,
        Status = 128,
        All = Graph | Chrome | Inspector | Issues | Lists | Status
    }

    private readonly List<Action> _teardowns = new();
    private readonly List<Action> _listTeardowns = new();
    private int _dirty;
    private int _flushQueued;
    /// <summary>A theme change that arrived while the tab was hidden; it is applied when the tab is shown.</summary>
    private Dirty _deferredWhileHidden;
    private bool _graphBound;

    // The view the bound graph shows (the tab's announcement): a redraw of it keeps the camera, another view fits it.
    private ArchViewIdentity? _boundView;
    private bool _lastBusy;
    private bool _inspectorShown = true;
    private ArchTabViewModel? _viewModel;
    private IGraphThemeService? _themeService;
    private Action<WonderBuild.Core.Configuration.CelestialGraphTheme>? _themeHandler;
    private bool _uiBuilt;

    private ArchHeaderBarNode _header = null!;
    private StagingGraphViewNode _graphView = null!;
    private ScrollContainer _listScroll = null!;
    private VBoxContainer _list = null!;
    private ArchEmptyStateNode _emptyState = null!;
    private ArchLegendNode _legend = null!;
    private ArchInspectorPanelNode _inspector = null!;
    private ArchNodeEditDialog _editDialog = null!;

    private PanelContainer _strip = null!;
    private HFlowContainer _stripFlow = null!;
    private PanelContainer _footer = null!;
    private Label _statusLabel = null!;
    private Label _exactStatusLabel = null!;

    public void Bind(ArchTabViewModel viewModel, IGraphThemeService themeService)
    {
        ArgumentNullException.ThrowIfNull(viewModel);
        ArgumentNullException.ThrowIfNull(themeService);

        Unbind();
        EnsureUiBuilt();

        _viewModel = viewModel;
        _themeService = themeService;
        // Not Dirty.Graph: the graph view restyles and rebuilds itself on a theme change (StagingGraphViewNode
        // .OnThemeChanged); binding it again here rebuilt the same graph a second time (~65 ms with 22 cards).
        _themeHandler = _ => MarkDirty((Dirty.All & ~Dirty.Graph) | Dirty.Theme);
        _themeService.ThemeChanged += _themeHandler;
        _header.Bind(viewModel);

        _viewModel.PropertyChanged += OnViewModelPropertyChanged;
        _viewModel.Issues.CollectionChanged += OnIssuesChanged;
        _viewModel.FoundationSubsystems.CollectionChanged += OnListsChanged;
        _viewModel.TestSuiteSubsystems.CollectionChanged += OnListsChanged;
        _viewModel.LinearSpecItems.CollectionChanged += OnListsChanged;
        _viewModel.EditRequested += OnEditRequested;

        _graphView.ArchEdgeClicked = id => _viewModel?.SelectEdge(id);
        _graphView.ArchEdgeContextRequested = OpenEdgeMenu;
        _graphView.ArchNodeClicked = id => _viewModel?.SelectNode(id);
        _graphView.ArchNodeOpened = id => _viewModel?.OpenNode(id);
        _graphView.ArchNodeHovered = id => _viewModel?.HoverNode(id);
        _graphView.ArchNodeContextRequested = OpenNodeMenu;
        _graphView.ArchCanvasClicked = () => _viewModel?.SelectNode(null);
        _graphView.ArchArrangeRequested = () => _viewModel?.ResetLayout();
        _graphView.ArchCanvasDoubleClicked = () => { if (_viewModel is { CanGoUp: true } vm) vm.GoUp(); };

        _graphBound = false;
        ApplyTheme();
        RefreshAll();
    }

    public void Unbind()
    {
        if (_viewModel != null)
        {
            _viewModel.PropertyChanged -= OnViewModelPropertyChanged;
            _viewModel.Issues.CollectionChanged -= OnIssuesChanged;
            _viewModel.FoundationSubsystems.CollectionChanged -= OnListsChanged;
            _viewModel.TestSuiteSubsystems.CollectionChanged -= OnListsChanged;
            _viewModel.LinearSpecItems.CollectionChanged -= OnListsChanged;
            _viewModel.EditRequested -= OnEditRequested;
            _viewModel = null;
        }

        if (_themeService != null && _themeHandler != null) _themeService.ThemeChanged -= _themeHandler;
        _themeHandler = null;
        _deferredWhileHidden = Dirty.None; // Bind applies the theme and refreshes everything
        // A dive still playing ends with the view: its timer finds a new generation and does nothing.
        _diving = false;
        _diveGeneration++;
        _boundGraph = null;
        _boundView = null;
        _header?.Bind(null);
        _graphView?.Unbind();
        _themeService = null;
    }

    public override void _EnterTree()
    {
        VisibilityChanged += OnVisibilityChanged;
    }

    /// <summary>The Show effects setting, changed in Settings: the canvas's transitions, wind, pulses and edge effects.</summary>
    internal void ApplyVisualEffects(bool enabled) => _graphView?.ApplyVisualEffects(enabled);

    internal void ApplyEdgeEffects(bool enabled) => _graphView?.ApplyEdgeEffects(enabled);

    /// <summary>The font sizes changed in Settings: the canvas measures its cards again.</summary>
    internal void RefreshFontSizes() => _graphView?.RefreshFontSizes();

    public override void _ExitTree()
    {
        VisibilityChanged -= OnVisibilityChanged;
        Unbind();
        ArchUi.RunTeardowns(_teardowns);
        ArchUi.RunTeardowns(_listTeardowns);
        base._ExitTree();
    }

    // ================================================================== Build

    private void EnsureUiBuilt()
    {
        if (_uiBuilt) return;
        _uiBuilt = true;
        AddThemeConstantOverride("separation", 0);

        _header = new ArchHeaderBarNode { Name = "ArchHeader" };
        _header.InspectorToggled = SetInspectorShown;
        AddChild(_header);

        var split = new HSplitContainer
        {
            SizeFlagsHorizontal = SizeFlags.ExpandFill,
            SizeFlagsVertical = SizeFlags.ExpandFill
        };
        AddChild(split);

        var canvasHost = new Control
        {
            SizeFlagsHorizontal = SizeFlags.ExpandFill,
            SizeFlagsVertical = SizeFlags.ExpandFill,
            ClipContents = true,
            CustomMinimumSize = new Vector2(240, 160)
        };
        split.AddChild(canvasHost);

        var scene = GD.Load<PackedScene>("res://Scenes/StagingGraphView.tscn")
            ?? throw new InvalidOperationException("StagingGraphView.tscn could not be loaded.");
        _graphView = scene.Instantiate<StagingGraphViewNode>();
        canvasHost.AddChild(_graphView);
        _graphView.SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);

        _listScroll = new ScrollContainer { Visible = false, HorizontalScrollMode = ScrollContainer.ScrollMode.Disabled };
        canvasHost.AddChild(_listScroll);
        _listScroll.SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
        var listMargin = new MarginContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill };
        foreach (var side in new[] { "margin_left", "margin_right", "margin_top", "margin_bottom" }) listMargin.AddThemeConstantOverride(side, 14);
        _list = new VBoxContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill };
        _list.AddThemeConstantOverride("separation", 6);
        listMargin.AddChild(_list);
        _listScroll.AddChild(listMargin);

        _emptyState = new ArchEmptyStateNode { Visible = false };
        canvasHost.AddChild(_emptyState);
        _emptyState.SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);

        _legend = new ArchLegendNode { Visible = false };
        canvasHost.AddChild(_legend);
        _legend.SetAnchorsAndOffsetsPreset(LayoutPreset.BottomLeft, LayoutPresetMode.KeepSize, 12);
        _legend.GrowVertical = GrowDirection.Begin;

        _inspector = new ArchInspectorPanelNode { Name = "ArchInspector" };
        split.AddChild(_inspector);

        BuildStrip();
        BuildFooter();

        _editDialog = new ArchNodeEditDialog { Name = "ArchNodeEditDialog" };
        AddChild(_editDialog);
    }

    /// <summary>The foundations and tests strip: the footer row's left part (built here, placed by <see cref="BuildFooter"/>).</summary>
    private void BuildStrip()
    {
        _strip = new PanelContainer { Visible = false, SizeFlagsHorizontal = SizeFlags.ShrinkBegin, SizeFlagsVertical = SizeFlags.ShrinkCenter };
        _stripFlow = new HFlowContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill };
        _stripFlow.AddThemeConstantOverride("h_separation", 4);
        _stripFlow.AddThemeConstantOverride("v_separation", 3);
        _strip.AddChild(_stripFlow);
    }

    /// <summary>One row: the strip on the left, the status line in the rest (it was a row of its own below the strip).</summary>
    private void BuildFooter()
    {
        _footer = new PanelContainer();
        var row = new HBoxContainer();
        row.AddThemeConstantOverride("separation", 14);
        _statusLabel = ArchUi.EllipsisLabel(string.Empty, WpfColors.TextMuted, 12);
        _exactStatusLabel = ArchUi.Label("Verifying L1-Exact call edges…", WpfColors.TextMuted, 12);
        _exactStatusLabel.Visible = false;
        row.AddChild(_strip);
        row.AddChild(_statusLabel);
        row.AddChild(_exactStatusLabel);
        _footer.AddChild(row);
        AddChild(_footer);
        _footer.Resized += ScheduleStripWidth;
    }

    private bool _stripWidthQueued;

    private void ScheduleStripWidth()
    {
        if (_stripWidthQueued) return;
        _stripWidthQueued = true;
        Callable.From(UpdateStripWidth).CallDeferred();
    }

    /// <summary>
    /// A flow container asks only for its widest chip, so the strip is given its chips' width in one line, up to 60% of the
    /// footer; past that it wraps, and the status line keeps the rest.
    /// </summary>
    private void UpdateStripWidth()
    {
        _stripWidthQueued = false;
        if (!GodotObject.IsInstanceValid(_stripFlow) || !_strip.Visible) return;
        float line = 0;
        int shown = 0;
        foreach (var child in _stripFlow.GetChildren())
        {
            if (child is not Control { Visible: true } control) continue;
            line += control.GetCombinedMinimumSize().X;
            shown++;
        }
        line += Math.Max(0, shown - 1) * _stripFlow.GetThemeConstant("h_separation");
        float cap = _footer.Size.X * 0.6f;
        float width = cap > 0 ? Math.Min(line, cap) : line;
        if (!Mathf.IsEqualApprox(_strip.CustomMinimumSize.X, width)) _strip.CustomMinimumSize = new Vector2(width, 0);
    }

    private void ApplyTheme()
    {
        _header.ApplyTheme();
        _inspector.ApplyTheme();
        _strip.AddThemeStyleboxOverride("panel", new StyleBoxEmpty());
        var footerStyle = ArchUi.BarStyle(WpfColors.SurfaceBackground, 10, 2);
        footerStyle.BorderWidthBottom = 0;
        footerStyle.BorderWidthTop = 1;
        _footer.AddThemeStyleboxOverride("panel", footerStyle);
        _statusLabel.AddThemeColorOverride("font_color", WpfColors.TextMuted);
        _exactStatusLabel.AddThemeColorOverride("font_color", WpfColors.TextMuted);
    }

    private void SetInspectorShown(bool shown)
    {
        _inspectorShown = shown;
        _inspector.Visible = shown;
        _header.SetInspectorShown(shown);
    }

    // ================================================================== Change tracking

    private void OnViewModelPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        MarkDirty(e.PropertyName switch
        {
            nameof(ArchTabViewModel.ArchitectureGraph) => Dirty.Graph | Dirty.Chrome,
            nameof(ArchTabViewModel.Inspector) => Dirty.Inspector,
            nameof(ArchTabViewModel.IssueCount) or nameof(ArchTabViewModel.HasIssues) or nameof(ArchTabViewModel.IssuesChipText) => Dirty.Issues,
            nameof(ArchTabViewModel.HasFoundations) or nameof(ArchTabViewModel.HasTestSuites) or nameof(ArchTabViewModel.TestsPillText)
                or nameof(ArchTabViewModel.IsTestsExpanded) => Dirty.Lists,
            nameof(ArchTabViewModel.IsLinearSpecMode) or nameof(ArchTabViewModel.IsGraphMode) => Dirty.Chrome | Dirty.Lists,
            nameof(ArchTabViewModel.StatusMessage) or nameof(ArchTabViewModel.IsRunningExactCheck) => Dirty.Status,
            nameof(ArchTabViewModel.IsStatusError) => Dirty.Status | Dirty.Chrome,
            // Selecting a step shows its unmapped-call edges (the view model flips their IsHidden).
            nameof(ArchTabViewModel.SelectedNodeId) => Dirty.Lists | Dirty.Edges,
            // The selected edge is drawn lit, and a selected hint edge stays shown.
            nameof(ArchTabViewModel.SelectedEdgeId) => Dirty.Edges,
            // Hovering a busy card shows its hidden links (the view model flips their IsHidden).
            nameof(ArchTabViewModel.HoveredNodeId) => Dirty.Edges,
            nameof(ArchTabViewModel.IsBusy) => Dirty.Chrome | Dirty.Inspector,
            null or "" => Dirty.All,
            _ => Dirty.Chrome
        });
    }

    private void OnIssuesChanged(object? sender, NotifyCollectionChangedEventArgs e) => MarkDirty(Dirty.Issues);

    private void OnListsChanged(object? sender, NotifyCollectionChangedEventArgs e) => MarkDirty(Dirty.Lists);

    /// <summary>Collects changes from any thread and applies them once, on the main thread, at the end of the frame.</summary>
    private void MarkDirty(Dirty flags)
    {
        Interlocked.Or(ref _dirty, (int)flags);
        if (Interlocked.Exchange(ref _flushQueued, 1) == 0) Callable.From(Flush).CallDeferred();
    }

    private void Flush()
    {
        Interlocked.Exchange(ref _flushQueued, 0);
        var flags = (Dirty)Interlocked.Exchange(ref _dirty, 0);
        if (_viewModel == null || !IsInsideTree()) return;

        // A theme change restyles and rebuilds the whole tab: while the tab is hidden it waits until it is shown.
        if (flags.HasFlag(Dirty.Theme) && !IsVisibleInTree())
        {
            _deferredWhileHidden |= flags;
            return;
        }

        bool themeChanged = flags.HasFlag(Dirty.Theme);
        if (themeChanged) ApplyTheme();
        if (flags.HasFlag(Dirty.Graph)) RefreshGraph();
        if (flags.HasFlag(Dirty.Chrome)) RefreshChrome();
        else
        {
            if (flags.HasFlag(Dirty.Issues)) _header.RefreshIssues();
            if (flags.HasFlag(Dirty.Status)) RefreshStatus();
        }
        // The inspector model is replaced on every change; a busy flip only changes which of its actions can run.
        if (flags.HasFlag(Dirty.Inspector) || themeChanged) RefreshInspector(force: themeChanged || _lastBusy != _viewModel.IsBusy);
        if (flags.HasFlag(Dirty.Lists)) RefreshLists();
        if (flags.HasFlag(Dirty.Edges) && !flags.HasFlag(Dirty.Graph)) _graphView.RedrawEdges();
    }

    private void OnVisibilityChanged()
    {
        if (_deferredWhileHidden == Dirty.None || !IsVisibleInTree()) return;
        var deferred = _deferredWhileHidden;
        _deferredWhileHidden = Dirty.None;
        MarkDirty(deferred);
    }

    private void RefreshAll()
    {
        RefreshGraph();
        RefreshChrome();
        RefreshInspector(force: true);
        RefreshLists();
    }

    // ================================================================== Refresh

    private void RefreshStatus()
    {
        var vm = _viewModel;
        if (vm == null || !IsInsideTree()) return;
        _statusLabel.Text = vm.StatusMessage;
        _statusLabel.TooltipText = vm.StatusMessage;
        _statusLabel.AddThemeColorOverride("font_color", vm.IsStatusError ? WpfColors.AccentDanger : WpfColors.TextMuted);
        _exactStatusLabel.Visible = vm.IsRunningExactCheck;
    }

    private void RefreshChrome()
    {
        var vm = _viewModel;
        if (vm == null || !IsInsideTree()) return;

        _header.Refresh();
        _graphView.Visible = vm.IsGraphMode;
        _listScroll.Visible = vm.IsLinearSpecMode;
        _emptyState.Render(vm);
        _legend.Render(vm.Legend, vm.IsGraphMode);
        _inspector.Visible = _inspectorShown;
        RefreshStatus();
    }

    private void RefreshInspector(bool force)
    {
        var vm = _viewModel;
        if (vm == null) return;
        _lastBusy = vm.IsBusy;
        _inspector.Render(vm.Inspector, force);
    }

    // Going in: a dive into the opened card on the flow shown now plays first; its end binds the newest graph.
    private bool _diving;
    private int _diveGeneration;
    private StagingGraph? _boundGraph;

    private void RefreshGraph()
    {
        var vm = _viewModel;
        if (vm == null || _themeService == null || !IsInsideTree()) return;
        if (_diving) return;

        // The tab announces each change of view (ArchViewTransition): a redraw of the bound view keeps the user's camera;
        // another view fits it. Going in or out from the bound view zooms (in: a dive at the card opened, then the
        // arrival; out: from the card left); a move sideways or to another workspace just fits.
        var transition = vm.ViewTransition;
        var view = transition?.To ?? vm.ViewIdentity;
        bool resetView = !_graphBound || view != _boundView;
        bool fromBound = _graphBound && transition?.From is { } from && from == _boundView;
        if (resetView && fromBound && transition!.Move is ArchViewMove.In or ArchViewMove.Out)
        {
            bool inward = transition.Move == ArchViewMove.In;
            // Going in: dive at the opened card on the flow shown now (it stays on screen through the dive), then bind.
            if (inward && _graphView.DiveInto(CardOn(_boundGraph, transition.EnteredNodeId)))
            {
                _diving = true;
                int generation = ++_diveGeneration;
                GetTree().CreateTimer(StagingGraphViewNode.DiveSeconds).Timeout += () =>
                {
                    if (!GodotObject.IsInstanceValid(this) || generation != _diveGeneration) return;
                    _diving = false;
                    if (_viewModel is not { } now || _themeService == null) return;
                    if (!IsVisibleInTree() || !now.IsGraphMode)
                    {
                        // Hidden meanwhile (another tab, the list view): the graph is bound on the next refresh, without the arrival.
                        _graphView.CancelCameraTweens();
                        MarkDirty(Dirty.Graph);
                        return;
                    }
                    _graphView.PlayViewTransition(inward: true, focus: null, StagingGraphViewNode.ArriveSeconds, wind: false);
                    Bind(now, resetView: true);
                };
                return;
            }
            _graphView.PlayViewTransition(inward, inward ? null : CardOn(vm.ArchitectureGraph, transition.LeftNodeId));
        }
        Bind(vm, resetView);
    }

    /// <summary>The card <paramref name="nodeId"/> on <paramref name="graph"/>; null when it has none.</summary>
    private static IStagingVertex? CardOn(StagingGraph? graph, string? nodeId) =>
        nodeId == null ? null
        : graph?.Vertices.OfType<IArchPositionedVertex>().FirstOrDefault(v => string.Equals(v.NodeId, nodeId, StringComparison.OrdinalIgnoreCase));

    private void Bind(ArchTabViewModel vm, bool resetView)
    {
        // Set by Initialize and cleared by the teardown: no theme, nothing to draw with.
        if (_themeService == null) return;
        _boundGraph = vm.ArchitectureGraph;
        _graphBound = true;
        _boundView = vm.ViewTransition?.To ?? vm.ViewIdentity;

        _graphView.BindGraph(
            vm.ArchitectureGraph,
            _themeService,
            (nodeId, x, y) => _viewModel?.SaveNodePosition(nodeId, x, y),
            positions => _viewModel?.SaveInitialPositions(positions),
            resetView);
    }

    private void RefreshLists()
    {
        var vm = _viewModel;
        if (vm == null || !IsInsideTree()) return;

        ArchUi.RunTeardowns(_listTeardowns);
        RebuildStrip(vm);
        if (vm.IsLinearSpecMode) RebuildList(vm);
    }

    /// <summary>The compact strip: shared foundations as selectable chips (a group's: the ones it uses), then Level 0's collapsible test suites.</summary>
    private void RebuildStrip(ArchTabViewModel vm)
    {
        ArchUi.ClearChildren(_stripFlow);
        _strip.Visible = vm.HasFoundations || vm.HasTestSuites;
        if (!_strip.Visible) return;

        if (vm.HasFoundations)
        {
            _stripFlow.AddChild(ArchUi.Label($"{SymbolGlyphs.Foundation} Foundations", WpfColors.TextMuted, 12, GodotFonts.Bold));
            foreach (var foundation in vm.FoundationSubsystems) _stripFlow.AddChild(BuildStripChip(foundation, vm));
        }

        if (vm.HasTestSuites)
        {
            if (vm.HasFoundations) _stripFlow.AddChild(ArchUi.Label("·", WpfColors.TextMuted, 12));
            var toggle = ArchUi.PlainButton($"{SymbolGlyphs.Tests} {vm.TestsPillText} {(vm.IsTestsExpanded ? "▾" : "▸")}", WpfButtonKind.PillSegment,
                () => _viewModel?.ToggleTestsExpanded(), _listTeardowns, 11, "Show or hide the test suites");
            toggle.AddThemeColorOverride("font_color", WpfColors.TextMuted);
            _stripFlow.AddChild(toggle);
            if (vm.IsTestsExpanded)
            {
                foreach (var suite in vm.TestSuiteSubsystems) _stripFlow.AddChild(BuildStripChip(suite, vm));
            }
        }
        ScheduleStripWidth();
    }

    private Button BuildStripChip(ArchSubsystemVertex vertex, ArchTabViewModel vm)
    {
        bool selected = string.Equals(vm.SelectedNodeId, vertex.NodeId, StringComparison.OrdinalIgnoreCase);
        var chip = new Button
        {
            Text = string.IsNullOrWhiteSpace(vertex.StatusBadgeText) ? vertex.Title : $"{vertex.Title} · {vertex.StatusBadgeText}",
            FocusMode = FocusModeEnum.None,
            TooltipText = string.IsNullOrWhiteSpace(vertex.CardMetaText) ? vertex.Title : $"{vertex.Title}\n{vertex.CardMetaText}"
        };
        var border = selected ? WpfColors.AccentPrimary : WpfColors.BorderMuted;
        GodotStyleFactory.ApplyButtonStates(
            chip,
            GodotStyleFactory.CreateBox(selected ? new Color(WpfColors.AccentPrimary, 0.18f) : WpfColors.ControlDarkBackground, border, 9, 8, 1, selected ? 2 : 1),
            GodotStyleFactory.CreateBox(WpfColors.SecondaryButtonHover, WpfColors.AccentPrimary, 9, 8, 1),
            GodotStyleFactory.CreateBox(WpfColors.SecondaryButtonPressed, WpfColors.AccentPrimary, 9, 8, 1),
            GodotStyleFactory.CreateBox(Colors.Transparent, WpfColors.BorderMuted, 9, 8, 1),
            selected ? WpfColors.TextBright : WpfColors.TextSecondary,
            WpfColors.TextBright,
            WpfColors.TextDisabled);
        chip.SetAppFontSize(11);
        string id = vertex.NodeId;
        ArchUi.OnPressed(chip, () => _viewModel?.SelectNode(id), _listTeardowns);
        void OnGuiInput(InputEvent e)
        {
            if (e is InputEventMouseButton { ButtonIndex: MouseButton.Right, Pressed: false }) OpenNodeMenu(id);
            else if (e is InputEventMouseButton { ButtonIndex: MouseButton.Left, DoubleClick: true, Pressed: true }) _viewModel?.OpenNode(id);
        }
        chip.GuiInput += OnGuiInput;
        _listTeardowns.Add(() => { if (GodotObject.IsInstanceValid(chip)) chip.GuiInput -= OnGuiInput; });
        return chip;
    }

    /// <summary>The List view: the current level's nodes in reading order. Click selects; double-click opens.</summary>
    private void RebuildList(ArchTabViewModel vm)
    {
        ArchUi.ClearChildren(_list);
        foreach (var item in vm.LinearSpecItems)
        {
            bool selected = string.Equals(vm.SelectedNodeId, item.NodeId, StringComparison.OrdinalIgnoreCase);
            var card = new PanelContainer { MouseFilter = MouseFilterEnum.Stop, MouseDefaultCursorShape = CursorShape.PointingHand };
            card.AddThemeStyleboxOverride("panel", GodotStyleFactory.CreateBox(
                selected ? new Color(WpfColors.AccentPrimary, 0.10f) : WpfColors.PanelBackground,
                selected ? WpfColors.AccentPrimary : WpfColors.BorderMuted, 6, 12, 8, selected ? 2 : 1));
            var box = new VBoxContainer { MouseFilter = MouseFilterEnum.Ignore };
            box.AddThemeConstantOverride("separation", 2);

            var head = new HBoxContainer { MouseFilter = MouseFilterEnum.Ignore };
            head.AddThemeConstantOverride("separation", 8);
            head.AddChild(ArchUi.Label(item.KindLabel.ToUpperInvariant(), WpfColors.TextMuted, 9, GodotFonts.Bold));
            var title = ArchUi.Label(item.Title, WpfColors.TextBright, 13, GodotFonts.Bold);
            title.SizeFlagsHorizontal = SizeFlags.ExpandFill;
            head.AddChild(title);
            if (!string.IsNullOrWhiteSpace(item.StalenessLabel)) head.AddChild(ArchUi.Pill(item.StalenessLabel!, ArchUi.Amber, ArchUi.Amber, 9));
            box.AddChild(head);

            AddListLine(box, item.Summary, WpfColors.TextSecondary, 11);
            AddListLine(box, string.IsNullOrWhiteSpace(item.InvariantNote) ? null : $"Invariant: {item.InvariantNote}", WpfColors.TextSecondary, 10);
            AddListLine(box, item.AnchorsSummary, WpfColors.TextMuted, 10);
            AddListLine(box, item.OutgoingSummary, WpfColors.TextMuted, 10);
            card.AddChild(box);

            string id = item.NodeId;
            var focus = item.FocusCommand;
            void OnGuiInput(InputEvent e)
            {
                if (e is not InputEventMouseButton { Pressed: true } mb) return;
                if (mb.ButtonIndex == MouseButton.Left && mb.DoubleClick) ArchUi.Execute(focus);
                else if (mb.ButtonIndex == MouseButton.Left) _viewModel?.SelectNode(id);
                else if (mb.ButtonIndex == MouseButton.Right) OpenNodeMenu(id);
                else return;
                card.AcceptEvent();
            }
            card.GuiInput += OnGuiInput;
            _listTeardowns.Add(() => { if (GodotObject.IsInstanceValid(card)) card.GuiInput -= OnGuiInput; });
            _list.AddChild(card);
        }
    }

    private static void AddListLine(VBoxContainer box, string? text, Color color, int size)
    {
        if (!string.IsNullOrWhiteSpace(text)) box.AddChild(ArchUi.WrappedLabel(text!, color, size));
    }

    // ================================================================== Interaction

    /// <summary>Right-click on a card, chip or list row: select it, then show its actions at the mouse.</summary>
    private void OpenNodeMenu(string nodeId)
    {
        var vm = _viewModel;
        if (vm == null || vm.IsPickMode || string.IsNullOrWhiteSpace(nodeId)) return;
        vm.SelectNode(nodeId);
        var actions = vm.GetNodeActions(nodeId);
        if (actions.Count == 0) return;
        _header.ShowContextActions(actions, GetViewport().GetMousePosition(), vm.Inspector.NodeId == nodeId ? vm.Inspector.Title : null);
    }

    /// <summary>Right-click on an edge: select it, then show its actions at the mouse.</summary>
    private void OpenEdgeMenu(string edgeId)
    {
        var vm = _viewModel;
        if (vm == null || vm.IsPickMode || string.IsNullOrWhiteSpace(edgeId)) return;
        vm.SelectEdge(edgeId);
        var actions = vm.GetEdgeActions(edgeId);
        if (actions.Count == 0) return;
        _header.ShowContextActions(actions, GetViewport().GetMousePosition(), vm.Inspector.NodeId == edgeId ? vm.Inspector.Title : null);
    }

    private void OnEditRequested(ArchEditRequest request)
    {
        Callable.From(() =>
        {
            if (_viewModel != null && IsInsideTree()) _editDialog.Open(request);
        }).CallDeferred();
    }

    /// <summary>
    /// Esc cancels a pending pick, else clears the selection; Backspace / Alt+Left go one level up. Only while this tab
    /// is shown and no text field has the focus.
    /// </summary>
    /// <summary>The mouse's back button goes one level up, like Backspace.</summary>
    public override void _UnhandledInput(InputEvent @event)
    {
        if (@event is InputEventMouseButton { Pressed: true, ButtonIndex: MouseButton.Xbutton1 } &&
            IsVisibleInTree() && !ShellInputGate.IsBlocked && _viewModel is { CanGoUp: true } vm)
        {
            vm.GoUp();
            GetViewport().SetInputAsHandled();
        }
    }

    public override void _UnhandledKeyInput(InputEvent @event)
    {
        var vm = _viewModel;
        if (vm == null || !IsVisibleInTree() || @event is not InputEventKey { Pressed: true, Echo: false } key) return;
        // A modal's focused button leaves Backspace, F2 and Alt+Left unhandled: they must not reach the map behind it.
        if (ShellInputGate.IsBlocked || GetViewport().GuiGetFocusOwner() is LineEdit or TextEdit) return;

        bool handled = false;
        if (key.Keycode == Key.Escape && !key.AltPressed && !key.CtrlPressed && !key.ShiftPressed)
        {
            if (vm.IsPickMode)
            {
                ArchUi.Execute(vm.CancelPickCommand);
                handled = true;
            }
            else if (vm.SelectedNodeId != null || vm.SelectedEdgeId != null)
            {
                vm.SelectNode(null);   // clears an edge selection too
                handled = true;
            }
        }
        else if ((key.Keycode == Key.Backspace && !key.AltPressed && !key.CtrlPressed && !key.ShiftPressed)
                 || (key.Keycode == Key.Left && key.AltPressed && !key.CtrlPressed))
        {
            if (vm.CanGoUp)
            {
                vm.GoUp();
                handled = true;
            }
        }
        else if (key.Keycode == Key.F2 && !key.AltPressed && !key.CtrlPressed && !key.ShiftPressed &&
                 (vm.EditRequestFor(vm.SelectedNodeId) ?? vm.EdgeLabelEditRequestFor(vm.SelectedEdgeId)) is { } edit)
        {
            _editDialog.Open(edit);
            handled = true;
        }

        if (handled) GetViewport().SetInputAsHandled();
    }
}
