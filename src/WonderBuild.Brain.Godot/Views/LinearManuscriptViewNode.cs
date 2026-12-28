using WonderBuild.Brain.Godot.Views.Components;
using System.Collections.Generic;
using System.ComponentModel;
using System.Windows.Input;
using Godot;
using WonderBuild.Brain.Godot.Common;
using WonderBuild.Brain.Godot.Effects;
using WonderBuild.Brain.Godot.Themes;
using WonderBuild.Core.Configuration;
using WonderBuild.Presentation.Common;
using WonderBuild.Presentation.Staging.ViewModels.Graph;
using WonderBuild.Presentation.Staging.ViewModels.Manuscript;

namespace WonderBuild.Brain.Godot.Views;

/// <summary>
/// Linear Manuscript (Codex) View for Godot.
/// Provides a sticky navigation bar with smooth Tween scrolling to Consultation, Task Design,
/// Defense, Alternatives, and File Mutation sections, plus zoom controls and sequential mutation pills.
/// Chrome colors follow the active <see cref="CelestialThemeDescriptor"/>; hub-specific accents mirror WPF Colors.xaml.
/// </summary>
public partial class LinearManuscriptViewNode : VBoxContainer
{
    private const double MinZoom = 0.70;
    private const double MaxZoom = 2.00;
    private const double ZoomStep = 0.10;
    private const int SectionChildSpacing = 10;
    private const float GridTileSize = 120.0f;
    private const float PillSymbolMaxWidth = 140.0f;

    // From the active theme: the fixed dark-theme blues (#A6D1F5 titles) could not be read on the light theme.
    private static string AccentPrimaryHex => "#" + WpfColors.AccentPrimary.ToHtml(false);
    private static string AccentLightHex => "#" + WpfColors.AccentLight.ToHtml(false);
    private static string AccentDangerHex => "#" + WpfColors.AccentDanger.ToHtml(false);
    private const string DefenseHubBorderHex = "#8C6D37";
    private const string DefenseHubHeaderHex = "#E5C07B";
    private const string AlternativesHubBorderHex = "#38BDF8";
    private const string AlternativesHubHeaderHex = "#7DD3FC";
    private const string CodeCommentHex = "#6A9955";
    private const string PrimaryButtonBgHex = "#0E639C";
    private const string PrimaryButtonBorderHex = "#1177BB";
    private const string DisabledControlBgHex = "#202632";
    private const string DisabledTextHex = "#656565";

    private readonly List<Action> _uiTeardowns = new();
    private readonly List<Action> _contentTeardowns = new();
    private readonly Dictionary<MutationVertex, Control> _mutationCards = new();

    private LinearManuscriptCoordinator? _viewModel;
    private Action<IStagingVertex>? _onFocusRequested;
    private CelestialThemeDescriptor _palette = CelestialThemePalette.Get(CelestialGraphTheme.CopernicanHeliocentric);
    private CelestialGraphTheme _appliedTheme;
    private readonly DebouncedSave _zoomSave = ModalFontZoom.CreateSettingsSave("Linear Codex");
    private MarginContainer _contentMargin = null!;
    private PanelContainer _headerPanel = null!;
    private Label _headerTitleLabel = null!;
    private double _zoomScale = 1.0;
    private bool _rebuildQueued;
    // INVARIANT: while its workspace tab is hidden the page is not rebuilt, only marked stale; it is rebuilt once when shown.
    private bool _staleWhileHidden;
    private bool _settingsSubscribed;

    private Color _gridBackgroundColor;
    private Color _gridLineColor;
    private Color _gridRingColor;
    private Color _gridStarColor;

    [Export] private Button _navConsultationBtn = null!;
    [Export] private Button _navPlanRootBtn = null!;
    [Export] private Button _navDefenseBtn = null!;
    [Export] private Button _navAlternativesBtn = null!;
    [Export] private Button _navMutationsBtn = null!;
    [Export] private Button _zoomOutBtn = null!;
    [Export] private Button _zoomResetBtn = null!;
    [Export] private Button _zoomInBtn = null!;
    [Export] private HBoxContainer _mutationPillsRow = null!;

    [Export] private ScrollContainer _scrollContainer = null!;
    [Export] private VBoxContainer _codexBody = null!;
    [Export] private VBoxContainer _secConsultation = null!;
    [Export] private VBoxContainer _secPlanRoot = null!;
    [Export] private VBoxContainer _secDefense = null!;
    [Export] private VBoxContainer _secAlternatives = null!;
    [Export] private VBoxContainer _secMutations = null!;
    [Export] private PanelContainer _emptyStatePanel = null!;

    public override void _Ready()
    {
        _zoomScale = Math.Round(Math.Clamp(UserSettingsManager.Instance.Current.CodexZoomScale, MinZoom, MaxZoom), 2);
        ValidateAndWireExportedNodes();
        ApplyChromeTheme(UserSettingsManager.Instance.Current.GraphTheme);

        UserSettingsManager.Instance.SettingsChanged += OnSettingsChanged;
        _settingsSubscribed = true;
        VisibilityChanged += OnVisibilityChanged;
    }

    private void OnVisibilityChanged()
    {
        if (_staleWhileHidden && IsVisibleInTree()) RebuildCodex();
    }

    public void Bind(LinearManuscriptCoordinator viewModel, Action<IStagingVertex>? onFocusRequested = null)
    {
        ArgumentNullException.ThrowIfNull(viewModel);
        Unbind();

        _viewModel = viewModel;
        _onFocusRequested = onFocusRequested;
        _viewModel.PropertyChanged += OnViewModelPropertyChanged;
        RebuildCodex();
    }

    public void Unbind()
    {
        ClearContentSubscriptions();
        _onFocusRequested = null;

        if (_viewModel != null)
        {
            _viewModel.PropertyChanged -= OnViewModelPropertyChanged;
            _viewModel = null;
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

        if (_settingsSubscribed)
        {
            UserSettingsManager.Instance.SettingsChanged -= OnSettingsChanged;
            _settingsSubscribed = false;
        }

        if (_navConsultationBtn != null) _navConsultationBtn.Pressed -= OnNavConsultationPressed;
        if (_navPlanRootBtn != null) _navPlanRootBtn.Pressed -= OnNavPlanRootPressed;
        if (_navDefenseBtn != null) _navDefenseBtn.Pressed -= OnNavDefensePressed;
        if (_navAlternativesBtn != null) _navAlternativesBtn.Pressed -= OnNavAlternativesPressed;
        if (_navMutationsBtn != null) _navMutationsBtn.Pressed -= OnNavMutationsPressed;
        if (_zoomOutBtn != null) _zoomOutBtn.Pressed -= OnZoomOutPressed;
        if (_zoomResetBtn != null) _zoomResetBtn.Pressed -= OnZoomResetPressed;
        if (_zoomInBtn != null) _zoomInBtn.Pressed -= OnZoomInPressed;
        if (_scrollContainer != null)
        {
            _scrollContainer.Resized -= OnScrollContainerResized;
            _scrollContainer.GuiInput -= OnScrollContainerGuiInput;
        }

        _zoomSave.Dispose();
        base._ExitTree();
    }

    public override void _Notification(int what)
    {
        base._Notification(what);
        if (what == NotificationResized)
        {
            QueueRedraw();
        }
    }

    public override void _Draw()
    {
        var size = Size;
        DrawRect(new Rect2(Vector2.Zero, size), _gridBackgroundColor);

        for (float x = 0f; x < size.X; x += GridTileSize)
        {
            DrawLine(new Vector2(x, 0f), new Vector2(x, size.Y), _gridLineColor, 0.6f);
        }

        for (float y = 0f; y < size.Y; y += GridTileSize)
        {
            DrawLine(new Vector2(0f, y), new Vector2(size.X, y), _gridLineColor, 0.6f);
        }

        const float half = GridTileSize * 0.5f;
        for (float y = half; y < size.Y + half; y += GridTileSize)
        {
            for (float x = half; x < size.X + half; x += GridTileSize)
            {
                var center = new Vector2(x, y);
                DrawArc(center, 30.0f, 0f, Mathf.Tau, 32, _gridRingColor, 0.5f, true);
                DrawLine(center + new Vector2(-2f, 0f), center + new Vector2(2f, 0f), _gridStarColor, 1.0f);
                DrawLine(center + new Vector2(0f, -2f), center + new Vector2(0f, 2f), _gridStarColor, 1.0f);
            }
        }
    }

    public override void _Input(InputEvent @event)
    {
        // _Input, not _UnhandledInput: the scroll container would take Ctrl+wheel first. So the modal check is here:
        // a key or wheel meant for a modal must not zoom the Codex behind it.
        if (!IsVisibleInTree() || ShellInputGate.IsBlocked) return;

        switch (@event)
        {
            case InputEventKey { Pressed: true, CtrlPressed: true } key:
                HandleZoomKey(key);
                break;

            case InputEventMouseButton { Pressed: true, CtrlPressed: true } mb
                when _scrollContainer.GetGlobalRect().HasPoint(mb.GlobalPosition):
                HandleCtrlMouse(mb);
                break;
        }
    }

    private void HandleZoomKey(InputEventKey key)
    {
        switch (ModalFontZoom.ReadZoomKey(key))
        {
            case ModalFontZoom.ZoomKey.Out:
                ApplyZoom(_zoomScale - ZoomStep);
                break;
            case ModalFontZoom.ZoomKey.In:
                ApplyZoom(_zoomScale + ZoomStep);
                break;
            case ModalFontZoom.ZoomKey.Reset:
                ApplyZoom(1.0);
                break;
            default:
                return;
        }

        GetViewport().SetInputAsHandled();
    }

    private void HandleCtrlMouse(InputEventMouseButton mb)
    {
        switch (mb.ButtonIndex)
        {
            case MouseButton.WheelUp:
                ApplyZoom(_zoomScale + ZoomStep);
                break;
            case MouseButton.WheelDown:
                ApplyZoom(_zoomScale - ZoomStep);
                break;
            case MouseButton.Left when mb.DoubleClick:
                ApplyZoom(1.0);
                break;
            default:
                return;
        }

        GetViewport().SetInputAsHandled();
    }

    private void OnScrollContainerGuiInput(InputEvent @event)
    {
        if (@event is InputEventMouseButton { Pressed: true, DoubleClick: true, ButtonIndex: MouseButton.Left })
        {
            ApplyZoom(1.0);
            _scrollContainer.AcceptEvent();
        }
    }

    private void OnSettingsChanged(UserSettings settings)
    {
        double zoom = settings.CodexZoomScale;
        var theme = settings.GraphTheme;
        Callable.From(() => OnSettingsChangedDeferred(zoom, theme)).CallDeferred();
    }

    private void OnSettingsChangedDeferred(double zoom, CelestialGraphTheme theme)
    {
        if (!GodotObject.IsInstanceValid(this) || !IsInsideTree()) return;
        bool themeChanged = theme != _appliedTheme;
        if (themeChanged)
        {
            ApplyChromeTheme(theme);
        }

        if (Math.Abs(_zoomScale - zoom) > 0.001)
        {
            SetZoom(zoom, persist: false);
        }
        else if (themeChanged)
        {
            QueueRebuild();
        }
    }

    private void OnScrollContainerResized()
    {
        if (_scrollContainer == null || _contentMargin == null) return;
        // INVARIANT: the container scrolls sideways (LinearManuscriptView.tscn). Without that its content's width, these
        // margins included, is the view's minimum: content wider than the column widened the view on every layout, endlessly.
        float width = _scrollContainer.Size.X;
        // The view less its side margins, up to LinearCodexWidth.MaxWidth (as in the WPF app), centred beyond that.
        int side = (int)Math.Max(LinearCodexWidth.MinSideMargin, (width - LinearCodexWidth.Content(width)) * 0.5f);
        _contentMargin.AddThemeConstantOverride("margin_left", side);
        _contentMargin.AddThemeConstantOverride("margin_right", side);
    }

    private void OnViewModelPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        QueueRebuild();
    }

    private void QueueRebuild()
    {
        if (_rebuildQueued) return;
        _rebuildQueued = true;
        Callable.From(RebuildCodexDeferred).CallDeferred();
    }

    private void RebuildCodexDeferred()
    {
        _rebuildQueued = false;
        RebuildCodex();
    }

    private void RebuildCodex()
    {
        if (!IsInsideTree()) return;
        if (!_staleWhileHidden) ClearManuscriptContent();
        _staleWhileHidden = !IsVisibleInTree();
        if (_staleWhileHidden) return;

        if (_viewModel == null)
        {
            _emptyStatePanel.Visible = true;
            return;
        }

        RefreshNavigation(_viewModel);
        _emptyStatePanel.Visible = !_viewModel.HasPlan && !_viewModel.IsConsultation && !_viewModel.HasShownPlan;

        foreach (var mut in _viewModel.AllOrderedMutations)
        {
            _mutationPillsRow.AddChild(CreateMutationPill(mut));
        }

        BuildConsultationSection(_viewModel);
        BuildShownPlanSection(_viewModel);
        BuildPlanRootSection(_viewModel);
        BuildDefenseSection(_viewModel);
        BuildAlternativesSection(_viewModel);
        BuildMutationsSection(_viewModel);
        GodotFontSizes.ApplyZoom(_codexBody, _zoomScale);
    }

    private void ClearManuscriptContent()
    {
        ClearContentSubscriptions();
        _mutationCards.Clear();
        ClearChildren(_mutationPillsRow);
        ClearChildren(_secConsultation);
        ClearChildren(_secPlanRoot);
        ClearChildren(_secDefense);
        ClearChildren(_secAlternatives);
        ClearChildren(_secMutations);
        if (_secShownPlan != null) ClearChildren(_secShownPlan);
        if (_secShownPlanTail != null) ClearChildren(_secShownPlanTail);
    }


    private static string FormatZoomPercent(double scale) => $"{(int)Math.Round(scale * 100)}%";

    private void ApplyZoom(double newScale) => SetZoom(newScale, persist: true);

    private void SetZoom(double newScale, bool persist)
    {
        // INVARIANT: rounded like ModalFontZoom, so ±0.10 steps do not build up float error in the saved setting.
        double clamped = Math.Round(Math.Clamp(newScale, MinZoom, MaxZoom), 2);
        if (Math.Abs(clamped - _zoomScale) < 0.001) return;

        _zoomScale = clamped;
        _zoomResetBtn.Text = FormatZoomPercent(_zoomScale);

        if (persist)
        {
            UserSettingsManager.Instance.Current.CodexZoomScale = _zoomScale;
            _zoomSave.Schedule();
        }

        QueueRebuild();
    }

    public Task FlushZoomAsync() => _zoomSave.FlushAsync();

    private void SmoothScrollToControl(Control target)
    {
        if (!GodotObject.IsInstanceValid(target) || !target.IsVisibleInTree()) return;
        int targetScrollY = (int)Math.Max(0, target.GlobalPosition.Y - _scrollContainer.GlobalPosition.Y + _scrollContainer.ScrollVertical - 16);
        if (!GodotVfxHelper.AreEffectsEnabled)
        {
            _scrollContainer.ScrollVertical = targetScrollY;
            return;
        }
        var tween = CreateTween();
        tween.TweenProperty(_scrollContainer, "scroll_vertical", targetScrollY, 0.24)
            .SetTrans(Tween.TransitionType.Cubic)
            .SetEase(Tween.EaseType.Out);
    }

    private void OnNavConsultationPressed() => SmoothScrollToControl(_secConsultation);
    private void OnNavPlanRootPressed() => SmoothScrollToControl(_secPlanRoot);
    private void OnNavDefensePressed() => SmoothScrollToControl(_secDefense);
    private void OnNavAlternativesPressed() => SmoothScrollToControl(_secAlternatives);
    private void OnNavMutationsPressed() => SmoothScrollToControl(_secMutations);

    private void OnZoomOutPressed() => ApplyZoom(_zoomScale - ZoomStep);
    private void OnZoomResetPressed() => ApplyZoom(1.0);
    private void OnZoomInPressed() => ApplyZoom(_zoomScale + ZoomStep);

    private void ClearContentSubscriptions()
    {
        for (int i = 0; i < _contentTeardowns.Count; i++)
        {
            _contentTeardowns[i].Invoke();
        }
        _contentTeardowns.Clear();
    }

    private static void ClearChildren(Node parent)
    {
        foreach (Node child in parent.GetChildren())
        {
            child.QueueFree();
        }
    }
}
