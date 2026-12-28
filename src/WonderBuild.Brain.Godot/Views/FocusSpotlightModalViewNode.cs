using Godot;
using WonderBuild.Brain.Godot.Themes;
using WonderBuild.Brain.Godot.Views.Components;
using WonderBuild.Presentation.Abstractions;
using WonderBuild.Presentation.Staging.ViewModels.Components;
using WonderBuild.Presentation.ViewModels;

namespace WonderBuild.Brain.Godot.Views;

/// <summary>
/// Zoomed Focus Spotlight Modal Overlay for Godot, mirroring the WPF FocusSpotlightModal/Header/CodeDiff/Footer views.
/// Keeps Godot-only juice: shader vignette backdrop, pop-in card tween, particle bursts and card shake.
/// </summary>
public partial class FocusSpotlightModalViewNode : Control
{
    private const long MarkDoneMenuId = 2;
    private const long DiscardMenuId = 3;
    private const long AskMenuId = 4;
    private const long ReArmMenuId = 5;
    private const long ReDirectApplyMenuId = 6;
    private const long ShowLastAppliedMenuId = 7;
    private const long DirectApplyAndShowMenuId = 8;
    private const string NavigationHintText = InspectionFocusViewModel.NavigationHintText;
    private const string DefaultHotkeyHintText = "[Space] Arm & Locate • [L] Peek • [M] Mark Done • [X/S/Del] Reject • [B] Before/After • [Esc] Exit";

    private static readonly Color ContextToggleBackground = GodotStyleFactory.ParseHex("#181C24");

    private readonly List<Action> _vfxTeardowns = new();
    private MainWindowViewModel? _viewModel;
    private IInspectionFocusModal? _subscribedFocusModal;
    private InspectionFocusViewModel? _subscribedMutation;
    private GodotColorCodeHighlighter _codeHighlighter = null!;
    private PopupMenu _moreActionsPopup = null!;
    private GodotKeycapButton _contextToggle = null!;
    private GodotKeycapButton _prev = null!;
    private GodotKeycapButton _next = null!;
    private GodotKeycapButton _peek = null!;
    private GodotKeycapButton _retry = null!;
    private GodotKeycapButton _locate = null!;
    private bool _wasActive;
    private bool _wasAllDone;
    private string? _lastStateBadgeKey;
    private string? _lastHotkeyHint;
    private string? _lastHighlightedPath;
    private string? _lastMoreActionsSignature;
    private bool _refreshQueued;

    [Export] private ColorRect _backdrop = null!;
    [Export] private PanelContainer _modalCard = null!;
    [Export] private PanelContainer _allDoneBanner = null!;

    [Export] private Label _targetSymbolLabel = null!;
    [Export] private PanelContainer _scopeBadgePanel = null!;
    [Export] private Label _scopeBadgeLabel = null!;
    private static StagingGraphBrushSet Brushes => StagingGraphBrushSet.Get(WpfColors.CurrentTheme);
    private StyleBoxFlat _scopeBadgeStyle = null!;
    private Color _scopeBadgeBorderDefault;
    private Color _scopeBadgeTextDefault;
    [Export] private Label _complexityGlyphLabel = null!;
    [Export] private Label _complexityLevelLabel = null!;
    [Export] private Button _contextToggleBtn = null!;
    [Export] private PanelContainer _stateBadgePanel = null!;
    [Export] private Label _stateBadgeLabel = null!;
    [Export] private Button _closeBtn = null!;
    [Export] private CenterContainer _candleSlot = null!;

    [Export] private PanelContainer _contextPanel = null!;
    [Export] private Label _archOverviewLabel = null!;
    [Export] private Label _branchContextLabel = null!;
    [Export] private PanelContainer _intentPanel = null!;
    [Export] private Label _intentLabel = null!;
    [Export] private PanelContainer _prereqLockPanel = null!;
    [Export] private Label _prereqLockLabel = null!;
    [Export] private PanelContainer _refusalPanel = null!;
    [Export] private Label _refusalLabel = null!;
    [Export] private PanelContainer _discardedAlertPanel = null!;
    [Export] private Label _discardedAlertLabel = null!;

    [Export] private Label _filePrefixLabel = null!;
    [Export] private Label _filePathLabel = null!;
    [Export] private PanelContainer _anchorPanel = null!;
    [Export] private Label _anchorPrefixLabel = null!;
    [Export] private Label _anchorLabel = null!;
    [Export] private CodeEdit _codePayloadBox = null!;

    [Export] private PanelContainer _infoBadge = null!;
    [Export] private Button _prevBtn = null!;
    [Export] private Button _nextBtn = null!;
    [Export] private Button _peekBtn = null!;
    [Export] private Button _retryBtn = null!;
    [Export] private Button _disarmBtn = null!;
    [Export] private Button _locateAndCopyBtn = null!;
    [Export] private Button _directApplyBtn = null!;
    [Export] private ColorRect _directApplyProgressFill = null!;
    [Export] private MenuButton _moreActionsBtn = null!;

    private PanelContainer? _kindBadgePanel;
    private Label? _kindBadgeLabel;
    private StyleBoxFlat? _kindBadgeStyle;
    private HBoxContainer? _positionPanel;
    private StyleBoxFlat? _modalStyle;
    private Label? _positionLabel;

    private readonly ModalFontZoom _zoom = new(
        "FocusSpotlight", s => s.FocusSpotlightZoomScale, (s, scale) => s.FocusSpotlightZoomScale = scale);

    public bool IsMoreActionsOpen => _moreActionsPopup != null && IsInstanceValid(_moreActionsPopup) && _moreActionsPopup.Visible;

    public override void _Ready()
    {
        ValidateExportedNodes();
        AddToGroup(Effects.Disintegration.GraphCoverGroup); // shown, it hides the graph's cards
        _modalCard.CustomMinimumSize = new Vector2(200, 180);
        _codePayloadBox.CustomMinimumSize = new Vector2(0, 80);
        StyleHeaderAndBody();
        WireFooter();
        ModalFontZoom.Exclude(_prevBtn.GetParent()); // the footer's buttons keep their size at any zoom
        Callable.From(() => _zoom.Apply(_modalCard)).CallDeferred(); // once every styled size is set
    }

    // Before the controls: Ctrl + wheel over the code zooms instead of scrolling it; the codex behind does not zoom.
    public override void _Input(InputEvent @event)
    {
        if (!Visible) return;
        if (_zoom.TryHandle(@event, GetViewport())) _zoom.Apply(_modalCard);
    }

    public void Bind(MainWindowViewModel viewModel)
    {
        ArgumentNullException.ThrowIfNull(viewModel);
        Unbind();

        _viewModel = viewModel;
        _viewModel.PropertyChanged += OnViewModelPropertyChanged;

        if (_viewModel.FocusModal != null)
        {
            _subscribedFocusModal = _viewModel.FocusModal;
            _subscribedFocusModal.PropertyChanged += OnFocusModalPropertyChanged;
        }

        RebindInspectionFocusMutation();
        RefreshAll();
    }

    public void Unbind()
    {
        _refreshQueued = false;
        if (_subscribedMutation != null)
        {
            CancelHeldApply();
            _subscribedMutation.PropertyChanged -= OnInspectionMutationPropertyChanged;
            _subscribedMutation = null;
        }

        if (_subscribedFocusModal != null)
        {
            _subscribedFocusModal.PropertyChanged -= OnFocusModalPropertyChanged;
            _subscribedFocusModal = null;
        }

        if (_viewModel != null)
        {
            _viewModel.PropertyChanged -= OnViewModelPropertyChanged;
            _viewModel = null;
        }
    }

    public Task FlushZoomAsync() => _zoom.FlushAsync();

    public override void _ExitTree()
    {
        _zoom.Dispose();
        Unbind();
        for (int i = 0; i < _vfxTeardowns.Count; i++)
        {
            _vfxTeardowns[i].Invoke();
        }
        _vfxTeardowns.Clear();

        if (_closeBtn != null) _closeBtn.Pressed -= OnClosePressed;
        if (_contextToggleBtn != null) _contextToggleBtn.Pressed -= OnContextTogglePressed;
        if (_prevBtn != null) _prevBtn.Pressed -= OnPrevPressed;
        if (_nextBtn != null) _nextBtn.Pressed -= OnNextPressed;
        if (_peekBtn != null) _peekBtn.Pressed -= OnPeekPressed;
        if (_retryBtn != null) _retryBtn.Pressed -= OnRetryPressed;
        if (_disarmBtn != null) _disarmBtn.Pressed -= OnDisarmPressed;
        if (_locateAndCopyBtn != null) _locateAndCopyBtn.Pressed -= OnLocateAndCopyPressed;
        if (_directApplyBtn != null)
        {
            _directApplyBtn.ButtonDown -= OnDirectApplyButtonDown;
            _directApplyBtn.ButtonUp -= OnDirectApplyButtonUp;
            _directApplyBtn.MouseExited -= OnDirectApplyMouseExited;
        }
        if (_moreActionsPopup != null) _moreActionsPopup.IdPressed -= OnMoreActionsMenuIdPressed;

        base._ExitTree();
    }

    private void ValidateExportedNodes()
    {
        ArgumentNullException.ThrowIfNull(_backdrop);
        ArgumentNullException.ThrowIfNull(_modalCard);
        ArgumentNullException.ThrowIfNull(_allDoneBanner);
        ArgumentNullException.ThrowIfNull(_targetSymbolLabel);
        ArgumentNullException.ThrowIfNull(_scopeBadgePanel);
        ArgumentNullException.ThrowIfNull(_scopeBadgeLabel);
        ArgumentNullException.ThrowIfNull(_complexityGlyphLabel);
        ArgumentNullException.ThrowIfNull(_complexityLevelLabel);
        ArgumentNullException.ThrowIfNull(_contextToggleBtn);
        ArgumentNullException.ThrowIfNull(_stateBadgePanel);
        ArgumentNullException.ThrowIfNull(_stateBadgeLabel);
        ArgumentNullException.ThrowIfNull(_closeBtn);
        ArgumentNullException.ThrowIfNull(_candleSlot);
        ArgumentNullException.ThrowIfNull(_contextPanel);
        ArgumentNullException.ThrowIfNull(_archOverviewLabel);
        ArgumentNullException.ThrowIfNull(_branchContextLabel);
        ArgumentNullException.ThrowIfNull(_intentPanel);
        ArgumentNullException.ThrowIfNull(_intentLabel);
        ArgumentNullException.ThrowIfNull(_prereqLockPanel);
        ArgumentNullException.ThrowIfNull(_prereqLockLabel);
        ArgumentNullException.ThrowIfNull(_refusalPanel);
        ArgumentNullException.ThrowIfNull(_refusalLabel);
        ArgumentNullException.ThrowIfNull(_discardedAlertPanel);
        ArgumentNullException.ThrowIfNull(_discardedAlertLabel);
        ArgumentNullException.ThrowIfNull(_filePrefixLabel);
        ArgumentNullException.ThrowIfNull(_filePathLabel);
        ArgumentNullException.ThrowIfNull(_anchorPanel);
        ArgumentNullException.ThrowIfNull(_anchorPrefixLabel);
        ArgumentNullException.ThrowIfNull(_anchorLabel);
        ArgumentNullException.ThrowIfNull(_codePayloadBox);
        ArgumentNullException.ThrowIfNull(_infoBadge);
        ArgumentNullException.ThrowIfNull(_prevBtn);
        ArgumentNullException.ThrowIfNull(_nextBtn);
        ArgumentNullException.ThrowIfNull(_peekBtn);
        ArgumentNullException.ThrowIfNull(_retryBtn);
        ArgumentNullException.ThrowIfNull(_disarmBtn);
        ArgumentNullException.ThrowIfNull(_locateAndCopyBtn);
        ArgumentNullException.ThrowIfNull(_directApplyBtn);
        ArgumentNullException.ThrowIfNull(_directApplyProgressFill);
        ArgumentNullException.ThrowIfNull(_moreActionsBtn);
    }
}
