using WonderBuild.Presentation.Architecture.Graph;
using WonderBuild.Brain.Godot.Views.Components;
using System;
using System.Collections.Generic;
using System.ComponentModel;
using Godot;
using QuikGraph;
using WonderBuild.Brain.Godot.Common;
using WonderBuild.Brain.Godot.Effects;
using WonderBuild.Brain.Godot.Themes;
using WonderBuild.Core.Configuration;
using WonderBuild.Core.Models;
using WonderBuild.Presentation.Abstractions;
using WonderBuild.Presentation.Common;
using WonderBuild.Presentation.Staging.Common;
using WonderBuild.Presentation.Staging.ViewModels.Components;
using WonderBuild.Presentation.Staging.ViewModels.Graph;

namespace WonderBuild.Brain.Godot.Views;

/// <summary>
/// Interactive 2D Celestial Graph &amp; Heliocentric Solar System viewport for Godot.
/// Features a custom shader celestial coordinate grid, smooth Tween camera pan/zoom,
/// dashed Bezier DAG filaments with traveling energy pulses, and vertex plates mirroring the WPF graph templates.
/// </summary>
public partial class StagingGraphViewNode : Control
{
    private const float MinZoom = (float)ViewportGeometryHelper.DefaultMinZoom;
    // Fit zooms out below 25% so a large graph or map fits, but not below 10%: cards are unreadable further out, and
    // content too wide even at that is for the user to rearrange. The wheel then zooms out to where Fit went (never
    // further), and to 25% when the content fits at that.
    private const float MinFitZoom = 0.10f;
    private float _fitZoom = MinZoom;
    private float LowestZoom => Math.Min(MinZoom, _fitZoom);
    // Between the content Fit places and the zoom bar over the bottom of the canvas.
    private const float HudFitGap = 8f;
    private const float MaxZoom = (float)ViewportGeometryHelper.DefaultMaxZoom;
    private const float ZoomStep = (float)ViewportGeometryHelper.DefaultZoomStep;
    private const int FooterButtonHeight = 30;
    private const int HeaderButtonHeight = 22;
    private const int MaxMeasuredLayoutPasses = 3;
    private const float MeasuredSizeTolerance = 2.0f;
    private const double ContentFitMargin = 48.0;
    private const double AskFitMargin = 40.0;
    private const float ContextClickSlop = 4.0f;
    private const int ContextMenuFitId = 1;
    private const int ContextMenuSortId = 2;
    private const int ContextMenuOrientationId = 3;
    private const int ContextMenuEdgeEffectsId = 4;
    private const int ContextMenuCathodeRayId = 5;

    // The teardowns of the card being built; MountVertexCard files them under the card's vertex, so one card can be
    // replaced without touching the others' subscriptions.
    private List<Action> _cardTeardowns = new();
    private readonly Dictionary<IStagingVertex, List<Action>> _teardownsByVertex = new();
    private readonly HashSet<MutationVertex> _cardsToRefresh = new();
    private readonly Dictionary<MutationVertex, MutationState> _pendingStateEffects = new();
    // Changes whose code just arrived: their next card flashes (GodotVfxHelper.PlayCodeLoadedFlash).
    private readonly HashSet<MutationVertex> _pendingCodeFlash = new();
    // When each change's code-loaded flash started (ms): a rebuild while it runs carries it on.
    private readonly Dictionary<MutationVertex, ulong> _codeFlashes = new();
    // The cards on screen before the last full rebuild: they stay put instead of popping in again.
    private HashSet<IStagingVertex> _lastMounted = new();
    // Their measured sizes: a rebuild lays them out at those, so they stay where they were instead of jumping from the
    // estimated place to the measured one a frame later.
    private Dictionary<IStagingVertex, Vector2> _lastMeasured = new();
    // The same for Architecture cards, by kind and node id (ArchKey): each redraw of the map builds new vertices for the
    // same cards, so by reference every card was new and the whole map popped in on a model, effort or scope change.
    private HashSet<string> _lastMountedArch = new(StringComparer.OrdinalIgnoreCase);
    private Dictionary<string, Vector2> _lastMeasuredArch = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>When a change was last applied (engine ticks, ms): a task done right after it ends in Cathode Ray Sunshine.</summary>
    private ulong _lastAppliedMs;
    private bool _cardRefreshQueued;
    private readonly List<Action> _hudTeardowns = new();
    private readonly Dictionary<IStagingVertex, Control> _vertexCards = new();
    private readonly Dictionary<IStagingVertex, VertexLayoutSlot> _activeLayoutSlots = new();
    private readonly Dictionary<IStagingVertex, Vector2> _userPinnedPositions = new();
    private readonly Dictionary<IStagingVertex, Vector2> _layoutSizes = new();
    private int _measuredLayoutPasses;
    private bool _autoFitPending;
    // The loading orbit is shown: when the cards replace it, the first fit snaps the camera onto them (out of sight)
    // instead of gliding from where the orbit left it, so the cards appear on a still view.
    private bool _orbitShown;
    // Keeps a card's top edge in place when its height changes (its code arrived): the layout centres the graph on its
    // breadth, so a taller or shorter card would move everything by half the difference. The whole layout is shifted
    // down by this much instead (for this graph, until Sort or another graph), anchored on that card.
    private float _layoutShiftY;
    private (IStagingVertex Vertex, float Top)? _keepTop;
    private ulong _snapFitUntilMs;
    private bool _cameraAdjustedByUser;
    private bool _resizeRelayoutPending;
    private StagingLayoutOrientation _orientation = StagingDagLayoutCalculator.ViewOrientation;

    // The change set's revision note was just opened: its box takes the focus once the card is rebuilt.
    private bool _focusRevisionNote;

    private readonly Dictionary<(string Family, int Weight, bool Italic), Font> _descriptionFonts = new();
    private IStagingVertex? _draggedVertex;
    private Vector2 _vertexDragGrabOffset;

    // A press on a card only becomes a drag once the pointer moves past ContextClickSlop; otherwise it is a click.
    private bool _vertexDragMoved;
    private Vector2 _vertexPressPos;
    private bool _leftClickPending;
    private Vector2 _leftPressPos;

    private StagingAreaCoordinatorViewModel? _viewModel;
    private StagingGraph? _externalGraph;
    private IGraphThemeService? _themeService;
    private Action<CelestialGraphTheme>? _themeChangedHandler;
    private StagingGraph? _subscribedGraph;

    private StagingGraph? ActiveGraph => _externalGraph ?? _viewModel?.StagingGraph;

    /// <summary>Called after first deterministic layout of unpositioned Architecture nodes so top-left coordinates persist.</summary>
    public Action<IReadOnlyDictionary<string, (double X, double Y)>>? ArchInitialPositionsComputed { get; set; }
    private bool _isGenerating;

    // Changes whose card this view has already shown once (held weakly, by reference). Only a change it has never shown,
    // arriving in a visible rebuild while a Design runs, materializes; the cards still materializing are kept so a task
    // switch can finish them at once.
    private readonly System.Runtime.CompilerServices.ConditionalWeakTable<MutationVertex, object> _shownMutations = new();
    private readonly Dictionary<Control, Tween> _materializing = new();
    // When each change's arrival started (ms, with its stagger delay): a rebuild while it runs carries it on, not restarts it.
    private readonly Dictionary<MutationVertex, (ulong StartedMs, double Delay)> _arrivals = new();
    // When generation last ended: a change mounted just after (the run's phases hand over) still counts as arriving.
    private ulong _generationEndedMs;
    private bool _visualEffectsEnabled = true;
    private bool _needsAutoFit = true;
    private bool _edgeAnchorsDirty;
    private bool _rebuildQueued;
    private bool _staleWhileHidden;

    [Export] private ColorRect _shaderBackground = null!;
    [Export] private Node2D _worldCanvas = null!;
    [Export] private GodotOrbitPhysicsNode _orbitPhysicsNode = null!;
    [Export] private DagEdgeRendererNode _edgeLayer = null!;
    [Export] private Control _nodeLayer = null!;

    // Sextant HUD
    [Export] private PanelContainer _sextantHud = null!;
    [Export] private Button _zoomOutButton = null!;
    [Export] private Button _zoomResetButton = null!;
    [Export] private Button _zoomInButton = null!;
    [Export] private ColorRect _hudDivider = null!;
    [Export] private Button _fitViewButton = null!;
    [Export] private Button _arrangeButton = null!;

    private ShaderMaterial _gridShaderMaterial = null!;
    private PopupMenu? _contextMenu;
    private bool _rightClickPending;
    private Vector2 _rightPressPos;

    // Pan / Zoom state
    private Vector2 _panOffset = Vector2.Zero;
    private float _zoom = 1.0f;
    private bool _isPanning;
    private Vector2 _panStartMousePos;
    private Vector2 _panStartOffset;
    private double _totalGraphWidth = 1400.0;
    private double _totalGraphHeight = 900.0;

    public override void _Ready()
    {
        ValidateAndWireExportedNodes();
        // The hovered edge's text, after the cards on the canvas (above them, below the HUD).
        _edgeLayer.AttachHoverPill(_worldCanvas);
        ApplyVisualEffects(GodotVfxHelper.AreEffectsEnabled);
        ApplyEdgeEffects(!UserSettingsManager.Instance.Current.DisableEdgeEffects);
        VisibilityChanged += OnVisibilityChanged;
    }

    private void OnVisibilityChanged()
    {
        if (_staleWhileHidden && IsVisibleInTree()) RebuildGraphScene();
        // A jump made while hidden is tried now that the cards can be seen (a rebuild above also tries it).
        else if (IsVisibleInTree()) ScheduleLocate();
    }

    public void Bind(
        StagingAreaCoordinatorViewModel viewModel,
        IGraphThemeService themeService,
        bool isGenerating)
    {
        ArgumentNullException.ThrowIfNull(viewModel);
        ArgumentNullException.ThrowIfNull(themeService);

        Unbind();

        _viewModel = viewModel;
        _themeService = themeService;
        _isGenerating = isGenerating;
        _needsAutoFit = true;
        _cameraAdjustedByUser = false;
        _orientation = viewModel.PreferredGraphOrientation ?? StagingDagLayoutCalculator.ViewOrientation;

        _viewModel.PropertyChanged += OnViewModelPropertyChanged;
        _viewModel.SelectedSessionChanged += SettleMaterializing;
        _themeChangedHandler = OnThemeChanged;
        _themeService.ThemeChanged += _themeChangedHandler;

        ApplyCurrentTheme();
        RebuildGraphScene();
    }

    /// <summary>
    /// Binds a standalone <see cref="StagingGraph"/> (used by <see cref="ArchitectureTabViewNode"/>) without requiring
    /// a <see cref="StagingAreaCoordinatorViewModel"/>. Seeds pinned positions directly from top-left <c>(SavedX, SavedY)</c>.
    /// </summary>
    public void BindGraph(
        StagingGraph? graph,
        IGraphThemeService themeService,
        Action<string, double, double>? onArchPositionPinned = null,
        Action<IReadOnlyDictionary<string, (double X, double Y)>>? onInitialPositionsComputed = null,
        bool resetView = true)
    {
        ArgumentNullException.ThrowIfNull(themeService);

        if (_themeService == null)
        {
            _themeService = themeService;
            _themeChangedHandler = OnThemeChanged;
            _themeService.ThemeChanged += _themeChangedHandler;
            ApplyCurrentTheme();
        }

        _externalGraph = graph;
        ArchNodePositionPinned = onArchPositionPinned;
        ArchInitialPositionsComputed = onInitialPositionsComputed;
        _orientation = StagingLayoutOrientation.LeftToRight;
        _userPinnedPositions.Clear();
        ResetLayoutShift();
        if (resetView)
        {
            _needsAutoFit = true;
            _cameraAdjustedByUser = false;
        }

        if (graph != null)
        {
            foreach (var v in graph.Vertices)
            {
                if (v is IArchPositionedVertex { SavedX: { } sx, SavedY: { } sy })
                {
                    _userPinnedPositions[v] = new Vector2((float)sx, (float)sy);
                }
            }
        }

        RebuildGraphScene();
    }

    public void UpdateGenerationState(bool isGenerating)
    {
        if (_isGenerating == isGenerating) return;
        if (_isGenerating && !isGenerating) _generationEndedMs = Time.GetTicksMsec();
        _isGenerating = isGenerating;
        RebuildGraphScene();
    }

    public void Unbind()
    {
        CancelCameraTweens();
        ClearBlinks();
        CancelLocate();
        _rebuildQueued = false;
        _staleWhileHidden = false;
        UnsubscribeGraphEvents();
        ClearCardSubscriptions();

        _externalGraph = null;
        ArchNodePositionPinned = null;
        ArchInitialPositionsComputed = null;
        ArchNodeClicked = null;
        ArchNodeHovered = null;
        _hoveredArchNodeId = null;
        ArchNodeOpened = null;
        ArchNodeContextRequested = null;
        ArchCanvasClicked = null;
        ArchEdgeClicked = null;
        ArchEdgeContextRequested = null;
        ArchCanvasDoubleClicked = null;
        ArchArrangeRequested = null;
        if (_viewModel != null)
        {
            _viewModel.PropertyChanged -= OnViewModelPropertyChanged;
            _viewModel.SelectedSessionChanged -= SettleMaterializing;
            _viewModel = null;
        }

        if (_themeService != null && _themeChangedHandler != null)
        {
            _themeService.ThemeChanged -= _themeChangedHandler;
            _themeChangedHandler = null;
            _themeService = null;
        }
    }

    internal void RefreshFontSizes()
    {
        _measuredLayoutPasses = 0;
        _edgeAnchorsDirty = true;
        _edgeLayer.QueueRedraw();
    }

    /// <summary>The moving dots and electricity along edges (setting DisableEdgeEffects, the canvas menu's "Edge effects").</summary>
    internal void ApplyEdgeEffects(bool enabled) => _edgeLayer.ApplyEdgeEffects(enabled);

    internal void ApplyVisualEffects(bool enabled)
    {
        if (_visualEffectsEnabled == enabled) return;

        _visualEffectsEnabled = enabled;
        // Effects off: an animation playing now ends where it was going.
        if (!enabled) CancelCameraTweens();
        _edgeLayer.ApplyVisualEffects(enabled);
        _orbitPhysicsNode.ApplyVisualEffects(enabled);
        UpdateHudAndShader();
    }

    public override void _ExitTree()
    {
        VisibilityChanged -= OnVisibilityChanged;
        Unbind();
        for (int i = 0; i < _hudTeardowns.Count; i++)
        {
            _hudTeardowns[i].Invoke();
        }
        _hudTeardowns.Clear();

        if (_zoomOutButton != null) _zoomOutButton.Pressed -= OnZoomOutPressed;
        if (_zoomResetButton != null) _zoomResetButton.Pressed -= OnZoomResetPressed;
        if (_zoomInButton != null) _zoomInButton.Pressed -= OnZoomInPressed;
        if (_fitViewButton != null) _fitViewButton.Pressed -= OnFitViewPressed;
        if (_arrangeButton != null) _arrangeButton.Pressed -= OnArrangePressed;
        if (_contextMenu != null && GodotObject.IsInstanceValid(_contextMenu))
        {
            _contextMenu.IdPressed -= OnContextMenuIdPressed;
            _contextMenu.QueueFree();
        }
        _contextMenu = null;

        base._ExitTree();
    }

    private void ValidateAndWireExportedNodes()
    {
        ArgumentNullException.ThrowIfNull(_shaderBackground);
        ArgumentNullException.ThrowIfNull(_worldCanvas);
        GodotFontSizes.MarkGraphCanvas(_worldCanvas);
        ArgumentNullException.ThrowIfNull(_orbitPhysicsNode);
        ArgumentNullException.ThrowIfNull(_edgeLayer);
        ArgumentNullException.ThrowIfNull(_nodeLayer);
        _nodeLayer.Theme = new Theme { DefaultFont = GodotFonts.GraphUi };
        ArgumentNullException.ThrowIfNull(_sextantHud);
        ArgumentNullException.ThrowIfNull(_zoomOutButton);
        ArgumentNullException.ThrowIfNull(_zoomResetButton);
        ArgumentNullException.ThrowIfNull(_zoomInButton);
        ArgumentNullException.ThrowIfNull(_hudDivider);
        ArgumentNullException.ThrowIfNull(_fitViewButton);
        ArgumentNullException.ThrowIfNull(_arrangeButton);

        var palette = GetActivePalette();
        _gridShaderMaterial = GodotShaderLibrary.CreateCelestialGridMaterial(palette);
        ApplyGridBackdropMode(palette);

        _hudTeardowns.Add(GodotVfxHelper.AttachButtonJuice(_zoomOutButton));
        _hudTeardowns.Add(GodotVfxHelper.AttachButtonJuice(_zoomResetButton));
        _hudTeardowns.Add(GodotVfxHelper.AttachButtonJuice(_zoomInButton));
        _hudTeardowns.Add(GodotVfxHelper.AttachButtonJuice(_fitViewButton));
        _hudTeardowns.Add(GodotVfxHelper.AttachButtonJuice(_arrangeButton));

        _zoomOutButton.Pressed += OnZoomOutPressed;
        _zoomResetButton.Pressed += OnZoomResetPressed;
        _zoomInButton.Pressed += OnZoomInPressed;
        _fitViewButton.Pressed += OnFitViewPressed;
        _arrangeButton.Pressed += OnArrangePressed;

        _contextMenu = new PopupMenu { Name = "GraphContextMenu" };
        _contextMenu.AddIconItem(LineIconTextures.Get(LineIcons.DurerFrame), "Fit", ContextMenuFitId);
        int fitIndex = _contextMenu.GetItemIndex(ContextMenuFitId);
        _contextMenu.SetItemIconMaxWidth(fitIndex, 14);
        _contextMenu.AddItem("Sort", ContextMenuSortId);
        _contextMenu.AddSeparator();
        _contextMenu.AddItem("Vertical layout", ContextMenuOrientationId);
        _contextMenu.AddCheckItem("Edge effects", ContextMenuEdgeEffectsId);
        _contextMenu.AddCheckItem("Cathode Ray Sunshine", ContextMenuCathodeRayId);
        _contextMenu.IdPressed += OnContextMenuIdPressed;
        AddChild(_contextMenu);

        ApplyCurrentTheme();
    }

    public override void _Process(double delta)
    {
        if (_edgeAnchorsDirty)
        {
            _edgeAnchorsDirty = false;
            SyncEdgeAnchorsToCardSizes();
        }

        // The pulse is decoration: it pauses while another app has focus, so an idle window draws nothing.
        if (_edgeLayer != null && GodotFrameBudget.IsAppFocused && _edgeLayer.Visible && _edgeLayer.IsVisibleInTree())
        {
            _edgeLayer.AdvancePulse((float)delta);
        }
    }

    public override void _Notification(int what)
    {
        base._Notification(what);
        if (what == NotificationMouseExit && _edgeLayer != null)
        {
            _edgeLayer.ClearHover();
            _edgeLayer.SetHoveredVertex(null);
        }
        else if (what == NotificationResized)
        {
            QueueRefitAfterResize();
        }
    }

}
