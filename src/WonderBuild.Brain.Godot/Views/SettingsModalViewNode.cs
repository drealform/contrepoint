using Godot;
using WonderBuild.Brain.Godot.Effects;
using WonderBuild.Brain.Godot.Themes;
using WonderBuild.Core.Configuration;
using WonderBuild.Presentation.Common;
using WonderBuild.Presentation.ViewModels;
using WonderBuild.Presentation.ViewModels.Settings;

namespace WonderBuild.Brain.Godot.Views;

/// <summary>
/// Gamified Multi-Tab Settings Modal Overlay for Godot.
/// Binds to <see cref="SettingsViewModel"/> (General, Agent Profiles, Pipeline &amp; Reasoning, Sounds &amp; Narrator, Workspace, Appearance, About).
/// </summary>
public partial class SettingsModalViewNode : Control
{
    private const string AccentDangerHex = "#E06C75";
    private const int PropertyInputMinWidth = 320;

    private readonly List<Action> _uiTeardowns = new();
    private readonly List<Action> _dynamicSectionTeardowns = new();
    private readonly List<Action> _profileItemTeardowns = new();
    private readonly List<Action> _aboutItemTeardowns = new();
    private readonly List<Action> _workspaceItemTeardowns = new();
    private readonly List<Action> _scopeItemTeardowns = new();
    // Profile number fields built in code (concurrency, stall timeout, latency thresholds), refreshed per selected profile.
    private readonly List<(SpinBox Spin, Func<AgentProfileItemViewModel, double> Read)> _profileNumberRows = new();
    private AgentProfileItemViewModel? _defaultProfileForBlankForm;
    // Built in code below "Keep proxy chats" (BuildCacheChecks).
    private CheckBox _cacheRunContextCheck = null!;
    private CheckBox _cacheDiscoveryOutlineCheck = null!;
    private CheckBox _warmRunContextCacheCheck = null!;
    // Under the cache checks: phase settings that keep the caches from holding (PromptCacheShape.SettingsNotes).
    private Label _cacheShapeNote = null!;
    private FoldableContainer _latencyFold = null!;
    private TextureRect _chatConcurrencyWarningIcon = null!;
    private SettingsViewModel? _viewModel;
    private Action<bool?>? _requestCloseHandler;
    private bool _suppressCallbacks;
    private CelestialThemeDescriptor _palette = CelestialThemePalette.Get(CelestialGraphTheme.CopernicanHeliocentric);

    [Export] private PackedScene _aboutLibraryItemScene = null!;
    [Export] private PackedScene _exclusionPillItemScene = null!;

    [Export] private ColorRect _backdrop = null!;
    [Export] private PanelContainer _modalCard = null!;
    [Export] private TabContainer _tabs = null!;

    // Dynamic Section Stacks
    [Export] private VBoxContainer _generalStack = null!;
    [Export] private VBoxContainer _pipelineStack = null!;
    [Export] private VBoxContainer _audioStack = null!;
    [Export] private VBoxContainer _appearanceStack = null!;

    // Agent Profiles controls
    [Export] private VBoxContainer _profileListStack = null!;
    [Export] private Button _addProfileBtn = null!;
    [Export] private Button _deleteProfileBtn = null!;
    [Export] private Button _setActiveProfileBtn = null!;
    [Export] private LineEdit _profileNameInput = null!;
    [Export] private OptionButton _providerDropdown = null!;
    [Export] private LineEdit _modelNameInput = null!;
    [Export] private LineEdit _apiKeyInput = null!;
    [Export] private LineEdit _baseUrlInput = null!;
    [Export] private SpinBox _contextWindowSpin = null!;
    [Export] private SpinBox _maxOutputTokensSpin = null!;
    [Export] private SpinBox _temperatureSpin = null!;
    [Export] private OptionButton _fallbackProfileDropdown = null!;
    [Export] private OptionButton _hydrationProfileDropdown = null!;
    [Export] private OptionButton _hydrationReasoningDropdown = null!;
    [Export] private OptionButton _codeGenProfileDropdown = null!;
    [Export] private OptionButton _codeGenReasoningDropdown = null!;
    [Export] private OptionButton _planReasoningDropdown = null!;
    [Export] private OptionButton _requestPresetDropdown = null!;
    [Export] private Label _requestPresetHint = null!;
    [Export] private CheckBox _streamingCheck = null!;
    [Export] private CheckBox _passReasoningEffortCheck = null!;
    [Export] private CheckBox _hasNoneCheck = null!;
    [Export] private CheckBox _hasMinimalCheck = null!;
    [Export] private FoldableContainer _advancedRequestFold = null!;
    [Export] private CheckBox _supportsForcedToolChoiceCheck = null!;
    [Export] private CheckBox _toolsOnlyWithoutReasoningCheck = null!;
    [Export] private CheckBox _strictJsonCheck = null!;
    [Export] private CheckBox _sendJsonSchemaInPromptCheck = null!;
    [Export] private CheckBox _keepProxyChatsCheck = null!;

    // About controls
    [Export] private VBoxContainer _aboutLibrariesStack = null!;
    [Export] private Label _aboutVersionLabel = null!;
    [Export] private Label _aboutManifestoSummaryLabel = null!;
    [Export] private LinkButton _aboutManifestoLink = null!;
    [Export] private LinkButton _aboutManualLink = null!;
    [Export] private LinkButton _aboutReferenceLink = null!;
    [Export] private Control _whatsNewPage = null!;
    [Export] private Label _whatsNewTitle = null!;
    [Export] private Label _whatsNewText = null!;
    [Export] private LinkButton _changelogLink = null!;

    // Workspace AST Exclusions controls
    [Export] private OptionButton _workspaceDropdown = null!;
    [Export] private Label _workspacePathLabel = null!;
    [Export] private Label _astTokenEstimateLabel = null!;
    [Export] private SpinBox _largeAstThresholdSpin = null!;
    [Export] private VBoxContainer _exclusionListStack = null!;
    [Export] private LineEdit _newExclusionInput = null!;
    [Export] private Button _addExclusionBtn = null!;
    [Export] private Button _browseFileBtn = null!;
    [Export] private Button _browseFolderBtn = null!;
    [Export] private Button _resetWorkspaceDefaultsBtn = null!;

    // Workspace folder scopes controls
    [Export] private Button _autoDetectScopesBtn = null!;
    [Export] private VBoxContainer _scopeListStack = null!;
    [Export] private LineEdit _newScopeNameInput = null!;
    [Export] private LineEdit _newScopePatternsInput = null!;
    [Export] private Button _browseScopeFolderBtn = null!;
    [Export] private Button _addScopeBtn = null!;
    [Export] private Button _cancelScopeEditBtn = null!;

    // Footer buttons
    [Export] private Button _resetDefaultsBtn = null!;
    [Export] private Button _cancelBtn = null!;
    [Export] private Button _saveBtn = null!;

    public override void _Ready()
    {
        ValidateAndWireExportedNodes();
    }

    public void OpenModal(SettingsViewModel viewModel)
    {
        ArgumentNullException.ThrowIfNull(viewModel);
        Unbind();

        _viewModel = viewModel;
        _requestCloseHandler = _ => CloseModal();
        _viewModel.RequestClose += _requestCloseHandler;
        _viewModel.ProfilesSection.PropertyChanged += OnProfilesSectionPropertyChanged;
        _viewModel.WorkspaceSection.PropertyChanged += OnWorkspaceSectionPropertyChanged;
        _viewModel.PropertyChanged += OnSettingsPropertyChanged;

        Visible = true;
        MoveToFront(); // above a floating Quick Ask panel opened earlier (it moves itself to the front)
        _palette = CelestialThemePalette.Get(UserSettingsManager.Instance.Current.GraphTheme);
        ApplyModalChromeTheme();
        ApplyTabTheme();
        PopulateFromViewModel();
        ShowSaveError(); // the modal is reused: no error left over from a Cancel after a failed Save
        SelectStartTab(viewModel.StartTab);
        GodotVfxHelper.PlayPopIn(_modalCard, 0.20);
    }

    public void CloseModal()
    {
        Unbind();
        Visible = false;
    }

    public void Unbind()
    {
        ClearProfileItemSubscriptions();
        ClearAboutItemSubscriptions();
        ClearWorkspaceItemSubscriptions();
        ClearScopeItemSubscriptions();
        ClearDynamicSectionSubscriptions();
        ClearLicenceSubscription();

        if (_viewModel != null)
        {
            if (_requestCloseHandler != null)
            {
                _viewModel.RequestClose -= _requestCloseHandler;
                _requestCloseHandler = null;
            }

            _viewModel.ProfilesSection.PropertyChanged -= OnProfilesSectionPropertyChanged;
            _viewModel.WorkspaceSection.PropertyChanged -= OnWorkspaceSectionPropertyChanged;
            _viewModel.PropertyChanged -= OnSettingsPropertyChanged;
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
            _viewModel.CancelCommand.Execute(null);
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

    private void ValidateAndWireExportedNodes()
    {
        ArgumentNullException.ThrowIfNull(_aboutLibraryItemScene);
        ArgumentNullException.ThrowIfNull(_exclusionPillItemScene);
        ArgumentNullException.ThrowIfNull(_backdrop);
        ArgumentNullException.ThrowIfNull(_modalCard);
        ArgumentNullException.ThrowIfNull(_tabs);
        ArgumentNullException.ThrowIfNull(_generalStack);
        ArgumentNullException.ThrowIfNull(_pipelineStack);
        ArgumentNullException.ThrowIfNull(_audioStack);
        ArgumentNullException.ThrowIfNull(_appearanceStack);
        ArgumentNullException.ThrowIfNull(_profileListStack);
        ArgumentNullException.ThrowIfNull(_addProfileBtn);
        ArgumentNullException.ThrowIfNull(_deleteProfileBtn);
        ArgumentNullException.ThrowIfNull(_setActiveProfileBtn);
        ArgumentNullException.ThrowIfNull(_profileNameInput);
        ArgumentNullException.ThrowIfNull(_providerDropdown);
        ArgumentNullException.ThrowIfNull(_modelNameInput);
        ArgumentNullException.ThrowIfNull(_apiKeyInput);
        ArgumentNullException.ThrowIfNull(_baseUrlInput);
        ArgumentNullException.ThrowIfNull(_contextWindowSpin);
        ArgumentNullException.ThrowIfNull(_maxOutputTokensSpin);
        ArgumentNullException.ThrowIfNull(_temperatureSpin);
        ArgumentNullException.ThrowIfNull(_fallbackProfileDropdown);
        ArgumentNullException.ThrowIfNull(_hydrationProfileDropdown);
        ArgumentNullException.ThrowIfNull(_hydrationReasoningDropdown);
        ArgumentNullException.ThrowIfNull(_codeGenProfileDropdown);
        ArgumentNullException.ThrowIfNull(_codeGenReasoningDropdown);
        ArgumentNullException.ThrowIfNull(_planReasoningDropdown);
        ArgumentNullException.ThrowIfNull(_requestPresetDropdown);
        ArgumentNullException.ThrowIfNull(_requestPresetHint);
        ArgumentNullException.ThrowIfNull(_streamingCheck);
        ArgumentNullException.ThrowIfNull(_passReasoningEffortCheck);
        ArgumentNullException.ThrowIfNull(_hasNoneCheck);
        ArgumentNullException.ThrowIfNull(_hasMinimalCheck);
        ArgumentNullException.ThrowIfNull(_advancedRequestFold);
        ArgumentNullException.ThrowIfNull(_supportsForcedToolChoiceCheck);
        ArgumentNullException.ThrowIfNull(_toolsOnlyWithoutReasoningCheck);
        ArgumentNullException.ThrowIfNull(_strictJsonCheck);
        ArgumentNullException.ThrowIfNull(_sendJsonSchemaInPromptCheck);
        ArgumentNullException.ThrowIfNull(_keepProxyChatsCheck);
        ArgumentNullException.ThrowIfNull(_aboutLibrariesStack);
        ArgumentNullException.ThrowIfNull(_aboutVersionLabel);
        ArgumentNullException.ThrowIfNull(_aboutManifestoSummaryLabel);
        ArgumentNullException.ThrowIfNull(_aboutManifestoLink);
        ArgumentNullException.ThrowIfNull(_aboutManualLink);
        ArgumentNullException.ThrowIfNull(_aboutReferenceLink);
        ArgumentNullException.ThrowIfNull(_whatsNewPage);
        ArgumentNullException.ThrowIfNull(_whatsNewTitle);
        ArgumentNullException.ThrowIfNull(_whatsNewText);
        ArgumentNullException.ThrowIfNull(_changelogLink);
        ArgumentNullException.ThrowIfNull(_workspaceDropdown);
        ArgumentNullException.ThrowIfNull(_workspacePathLabel);
        ArgumentNullException.ThrowIfNull(_astTokenEstimateLabel);
        ArgumentNullException.ThrowIfNull(_largeAstThresholdSpin);
        ArgumentNullException.ThrowIfNull(_exclusionListStack);
        ArgumentNullException.ThrowIfNull(_newExclusionInput);
        ArgumentNullException.ThrowIfNull(_addExclusionBtn);
        ArgumentNullException.ThrowIfNull(_browseFileBtn);
        ArgumentNullException.ThrowIfNull(_browseFolderBtn);
        ArgumentNullException.ThrowIfNull(_resetWorkspaceDefaultsBtn);
        ArgumentNullException.ThrowIfNull(_autoDetectScopesBtn);
        ArgumentNullException.ThrowIfNull(_scopeListStack);
        ArgumentNullException.ThrowIfNull(_newScopeNameInput);
        ArgumentNullException.ThrowIfNull(_newScopePatternsInput);
        ArgumentNullException.ThrowIfNull(_browseScopeFolderBtn);
        ArgumentNullException.ThrowIfNull(_addScopeBtn);
        ArgumentNullException.ThrowIfNull(_cancelScopeEditBtn);
        ArgumentNullException.ThrowIfNull(_resetDefaultsBtn);
        ArgumentNullException.ThrowIfNull(_cancelBtn);
        ArgumentNullException.ThrowIfNull(_saveBtn);

        GodotVfxHelper.ApplySpotlightBackdrop(_backdrop);

        StyleStaticButton(_setActiveProfileBtn, "#2D2412", "#D4AF37", "#FFE082");
        StyleStaticButton(_addProfileBtn, "#1B2434", "#38BDF8", "#E6EDF3");
        StyleStaticButton(_deleteProfileBtn, "#331D21", "#8A2525", "#FFA4A4");
        StyleStaticButton(_addExclusionBtn, "#1B2434", "#38BDF8", "#E6EDF3");
        StyleStaticButton(_browseFileBtn, "#141A24", "#4EC9B0", "#E6EDF3");
        StyleStaticButton(_browseFolderBtn, "#141A24", "#4EC9B0", "#E6EDF3");
        StyleStaticButton(_resetWorkspaceDefaultsBtn, "#252932", "#6E7681", "#CBD5E1");
        StyleStaticButton(_autoDetectScopesBtn, "#141A24", "#4EC9B0", "#E6EDF3");
        StyleStaticButton(_browseScopeFolderBtn, "#141A24", "#4EC9B0", "#E6EDF3");
        ApplyWorkspaceButtonIcons();
        StyleStaticButton(_addScopeBtn, "#1B2434", "#38BDF8", "#E6EDF3");
        StyleStaticButton(_cancelScopeEditBtn, "#252932", "#6E7681", "#CBD5E1");
        StyleStaticButton(_resetDefaultsBtn, "#252932", "#6E7681", "#CBD5E1");
        StyleStaticButton(_cancelBtn, "#26181A", "#E06C75", "#FFB4BA");
        StyleStaticButton(_saveBtn, "#1E4620", "#4EC9B0", "#A5D6A7");

        _cancelBtn.TooltipText = "Discard changes (Esc)";
        _aboutVersionLabel.AddThemeFontOverride("font", GodotFonts.Mono);

        CreateLicenceTab();
        SetTabTitles();
        AddSectionHeaderIcon("OuterMargin/ModalCard/RootVBox/Tabs/Audio/AudioRoot/AudioSectionLabel", SettingsTabIcons.Audio);
        WireProfilesTabEvents();
        WireWorkspaceTabEvents();
        WireScopeEvents();
        WireFooterEvents();
    }
}
