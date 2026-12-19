using System.Collections.Generic;
using System.Collections.Specialized;
using System.ComponentModel;
using System.Windows.Input;
using Godot;
using WonderBuild.Brain.Godot.Common;
using WonderBuild.Brain.Godot.Effects;
using WonderBuild.Brain.Godot.Themes;
using WonderBuild.Brain.Godot.Views.Components;
using WonderBuild.Core.Llm;
using WonderBuild.Presentation.Common;
using WonderBuild.Presentation.Services;
using WonderBuild.Presentation.ViewModels;
using WonderBuild.Presentation.ViewModels.Components;

namespace WonderBuild.Brain.Godot.Views;

/// <summary>
/// Bottom LLM Prompt Composition &amp; Execution Bar for Godot, mirroring the WPF PromptBarView,
/// PromptModeHeaderView and PromptActionBarView: external mode header (Task/Ask segments, Scope dropdown with Quick mode, status),
/// unified prompt container (auto-expanding input, attachment chips, attach/context pill, context-window ring,
/// model &amp; effort popup) and the Dagaz focus (drawn by PromptBarDagazGlyph, as the WPF Path) / Tiwaz `ᛏ` launch actions with particle burst.
/// </summary>
public partial class PromptBarViewNode : PanelContainer
{
    private const int StatusMaxChars = 56;
    private const int ScopeMaxChars = 52;
    private const string QuickChipLead = AgentConfigViewModel.QuickChipLead;
    private const float PromptMinHeight = 28.0f;
    private const float PromptMaxHeight = 180.0f;
    private const int PromptPadding = 4;
    private const int PromptCollapseFromLines = 4;
    private const int PromptCollapsedLines = 2;

    private static readonly Color SendNormal = GodotStyleFactory.ParseHex("#1E88E5");
    private static readonly Color SendHover = GodotStyleFactory.ParseHex("#2196F3");
    private static readonly Color SendPressed = GodotStyleFactory.ParseHex("#1565C0");
    private static readonly Color SendDisabledBg = GodotStyleFactory.ParseHex("#222B3A");
    private static readonly Color SendDisabledFg = GodotStyleFactory.ParseHex("#4F5D73");
    private static readonly Color StopNormal = GodotStyleFactory.ParseHex("#C62828");
    private static readonly Color StopHover = GodotStyleFactory.ParseHex("#E53935");
    private static readonly Color StopPressed = GodotStyleFactory.ParseHex("#B71C1C");
    private static Color BugActiveBg => GodotStyleFactory.ParseHex(WpfColors.IsLightTheme ? "#BE185D" : "#500724");
    private static Color BugActiveBorder => GodotStyleFactory.ParseHex(WpfColors.IsLightTheme ? "#9D174D" : "#F472B6");
    private static Color AskActiveBg => GodotStyleFactory.ParseHex(WpfColors.IsLightTheme ? "#0F766E" : "#174A3D");
    private static Color PlanActiveBg => GodotStyleFactory.ParseHex(WpfColors.IsLightTheme ? "#7E22CE" : "#3B0764");
    private static Color PlanActiveBorder => WpfColors.PlanAccent;
    private static Color PopoverBg => WpfColors.SurfaceBackground;
    private static Color PopoverBorder => WpfColors.BorderMuted;
    private static Color PopoverDivider => WpfColors.BorderDark;
    private static Color PopoverTitle => WpfColors.TextBright;
    private static Color PopoverMuted => WpfColors.TextMuted;
    private static Color PopoverValue => WpfColors.TextPrimary;
    private static Color PopoverEmpty => WpfColors.TextMuted;
    private static Color PopoverTrack => WpfColors.ControlDarkBackground;
    private static readonly Color PopoverFill = GodotStyleFactory.ParseHex("#3B82F6");
    private static Color ChipBg => WpfColors.SecondaryButtonBackground;
    private static Color ChipBorder => WpfColors.BorderMuted;
    private static Color SizeBadgeBg => WpfColors.ControlDarkBackground;
    private static Color SizeBadgeBorder => WpfColors.BorderMuted;

    private readonly List<Action> _vfxTeardowns = new();
    private readonly List<Action> _chipTeardowns = new();

    private MainWindowViewModel? _viewModel;
    private ICommand? _focusFirstCommand;
    private AgentConfigViewModel? _agentConfig;
    private PromptAttachmentTrayViewModel? _attachmentTray;
    private TokenBudgetViewModel? _tokenBudget;
    private bool _suppressTextCallback;
    private PromptType? _appliedPromptType;
    private bool? _appliedStatusError;

    private Control _modeSegments = null!;
    private StyleBoxFlat _containerIdleStyle = null!;
    private StyleBoxFlat _containerFocusStyle = null!;
    private StyleBoxFlat _segmentIdleStyle = null!;
    private StyleBoxFlat _segmentHoverStyle = null!;
    private StyleBoxFlat _segmentTaskStyle = null!;
    private StyleBoxFlat _segmentAskStyle = null!;
    private StyleBoxFlat _segmentPlanStyle = null!;
    private StyleBoxFlat _segmentBugStyle = null!;

    // The model/effort picker, shared with Quick Ask (docs/quick-ask.md, QA-5); the chip comes from the scene.
    private ModelEffortPickerNode _modelEffortPicker = null!;
    private ScopePickerPopup _scopePicker = null!;
    private GodotKeycapButton _scopeButtonContent = null!;

    [Export] private PanelContainer _promptContainer = null!;
    [Export] private TextEdit _promptTextEdit = null!;
    [Export] private Button _promptCollapseBtn = null!;
    private bool _promptCollapsed;
    [Export] private Control _modeHeaderRow = null!;
    [Export] private Control _bottomRow = null!;
    [Export] private Button _taskModeBtn = null!;
    [Export] private Button _bugModeBtn = null!;
    [Export] private Button _askModeBtn = null!;
    [Export] private Button _planModeBtn = null!;
    [Export] private Button _attachBtn = null!;
    [Export] private Control _openFileDivider = null!;
    [Export] private Button _openFileBtn = null!;
    [Export] private PromptBarContextRing _contextRing = null!;
    [Export] private Control _attachmentTrayRow = null!;
    [Export] private Control _attachmentChipsContainer = null!;
    [Export] private CheckBox _phase0CheckBox = null!;
    [Export] private CheckBox _phase2CheckBox = null!;
    [Export] private Button _scopeMenuButton = null!;
    [Export] private Button _modelEffortBtn = null!;
    [Export] private Label _modelEffortProfileLabel = null!;
    [Export] private Label _modelEffortLevelLabel = null!;
    private ProblemsPillNode _problemsPill = null!;

    // What an Ask is given (docs/ask-context-modes.md); shown in Ask only. INVARIANT: view-model events only set
    // _askContextDirty; the control changes in _Process, on the main thread (events can arrive on worker threads).
    private OptionButton _askContextOption = null!;
    private volatile bool _askContextDirty;
    // How the plan writes task prompts ("Tasks: Direction | Exact"); shown in Plan only, updated on the main thread via _planTaskStyleDirty.
    private HBoxContainer _planTaskStyleChip = null!;
    private Label _planTaskStyleLabel = null!;
    private OptionButton _planTaskStyleOption = null!;
    private volatile bool _planTaskStyleDirty;
    // Craftsman's Stub checkbox (Task mode only, when Craft Mode is enabled); updated on the main thread via _craftStubDirty.
    private PanelContainer _craftStubChip = null!;
    private CheckBox _craftStubCheckBox = null!;
    private volatile bool _craftStubDirty;
    [Export] private PromptBarWorkingSpinner _workingSpinner = null!;
    private PromptBarPhaseLabel _phaseLabel = null!;
    [Export] private Label _statusLabel = null!;
    [Export] private Button _hydrationFilesBtn = null!;
    [Export] private Button _focusFirstBtn = null!;
    [Export] private PromptBarDagazGlyph _focusFirstGlyph = null!;
    [Export] private Button _sendBtn = null!;
    [Export] private Button _stopBtn = null!;

    public override void _Ready()
    {
        ValidateExportedNodes();
        _scopeButtonContent = new GodotKeycapButton(
            _scopeMenuButton, string.Empty, WpfColors.AccentWarning, 11, WpfColors.TextPrimary, 11, 6,
            leadFont: GodotFonts.Bold, mainFont: GodotFonts.Ui);
        _scopeButtonContent.SetText("ALL ▾");
        BuildStyleCache();
        ApplyStaticChrome();
        _phaseLabel = new PromptBarPhaseLabel { Name = "PhaseLabel", Visible = false };
        Node spinnerParent = _workingSpinner.GetParent();
        spinnerParent.AddChild(_phaseLabel);
        spinnerParent.MoveChild(_phaseLabel, _workingSpinner.GetIndex() + 1);
        _modelEffortPicker = new ModelEffortPickerNode { Name = "ModelEffortPicker" };
        AddChild(_modelEffortPicker);
        _modelEffortPicker.Attach(_modelEffortBtn, _modelEffortProfileLabel, _modelEffortLevelLabel);
        _scopePicker = new ScopePickerPopup { Name = "ScopePicker" };
        AddChild(_scopePicker);
        _scopePicker.Attach(_scopeMenuButton);
        // Errors pill: last in the left cluster (as in WPF) so showing it never shifts the other controls
        _problemsPill = new ProblemsPillNode();
        _modelEffortBtn.GetParent().AddChild(_problemsPill);
        _modelEffortBtn.GetParent().MoveChild(_problemsPill, _modelEffortBtn.GetIndex() + 1);
        BuildArchPinSuggestions();
        WireEvents();

        ClipHorizontalContainer.Wrap(_modeHeaderRow, "ModeHeaderClip");
        _dictationStatusLabel.CustomMinimumSize = Vector2.Zero;
        if (_bottomRow is HBoxContainer bottomRow)
        {
            int end = _dictateBtn.GetIndex();
            if (end > 0)
            {
                ClipHorizontalContainer.WrapRowSlice(bottomRow, 0, end, "PromptLeftClip");
            }
        }
    }

    public void Bind(MainWindowViewModel viewModel, Func<PromptDictation> createDictation)
    {
        ArgumentNullException.ThrowIfNull(viewModel);
        ArgumentNullException.ThrowIfNull(createDictation);
        Unbind();

        _viewModel = viewModel;
        _createDictation = createDictation;
        _agentConfig = viewModel.AgentConfig ?? throw new InvalidOperationException("MainWindowViewModel.AgentConfig is required by the prompt bar.");
        _attachmentTray = viewModel.PromptExecution?.AttachmentTray ?? throw new InvalidOperationException("PromptExecution.AttachmentTray is required by the prompt bar.");
        _tokenBudget = viewModel.TokenBudget ?? throw new InvalidOperationException("MainWindowViewModel.TokenBudget is required by the prompt bar.");
        _contextWindow = viewModel.ContextWindow ?? throw new InvalidOperationException("MainWindowViewModel.ContextWindow is required by the prompt bar.");

        _modelEffortPicker.Bind(_agentConfig, () => _viewModel is { CanConfigurePrompt: true });
        _scopePicker.Bind(_agentConfig, () => _viewModel is { CanConfigurePrompt: true });
        _problemsPill.Bind(viewModel.ProblemsPill ?? throw new InvalidOperationException("MainWindowViewModel.ProblemsPill is required by the prompt bar."));

        _viewModel.PropertyChanged += OnViewModelPropertyChanged;
        _viewModel.History.PropertyChanged += OnDictationAvailabilityChanged;
        _viewModel.PromptExecution.PromptFocusRequested += OnPromptFocusRequested;
        _agentConfig.PropertyChanged += OnAgentConfigPropertyChanged;
        _agentConfig.ArchScope.PropertyChanged += OnArchScopePropertyChanged;
        AttachArchPinSuggestions(_agentConfig.ArchScope.ArchPinSuggestions);
        _agentConfig.AvailableScopes.CollectionChanged += OnAvailableScopesChanged;
        _attachmentTray.PropertyChanged += OnAttachmentTrayPropertyChanged;
        _attachmentTray.Items.CollectionChanged += OnAttachmentsCollectionChanged;
        _tokenBudget.PropertyChanged += OnTokenBudgetPropertyChanged;
        _contextWindow.PropertyChanged += OnContextWindowChanged;
        _focusFirstCommand = _viewModel.FocusFirstMutationCommand;
        _focusFirstCommand.CanExecuteChanged += OnFocusFirstCanExecuteChanged;

        _appliedPromptType = null;
        _appliedStatusError = null;
        RefreshAll();
        RefreshFocusFirstButton();
        RefreshDictationControls();
        RebuildAttachmentChips();
        RefreshContextRing();
    }

    public void Unbind()
    {
        CancelDictation();
        _createDictation = null;
        ShowDictationStatus(string.Empty);

        if (_contextPopup is { Visible: true }) _contextPopup.Hide();
        if (_contextWindow != null)
        {
            _contextWindow.PropertyChanged -= OnContextWindowChanged;
            _contextWindow = null;
        }

        if (_tokenBudget != null)
        {
            _tokenBudget.PropertyChanged -= OnTokenBudgetPropertyChanged;
            _tokenBudget = null;
        }

        if (_attachmentTray != null)
        {
            _attachmentTray.PropertyChanged -= OnAttachmentTrayPropertyChanged;
            _attachmentTray.Items.CollectionChanged -= OnAttachmentsCollectionChanged;
            _attachmentTray = null;
        }

        if (_agentConfig != null)
        {
            _agentConfig.PropertyChanged -= OnAgentConfigPropertyChanged;
            _agentConfig.ArchScope.PropertyChanged -= OnArchScopePropertyChanged;
            DetachArchPinSuggestions();
            _agentConfig.AvailableScopes.CollectionChanged -= OnAvailableScopesChanged;
            _agentConfig = null;
        }

        if (_viewModel != null)
        {
            _viewModel.PromptExecution.PromptFocusRequested -= OnPromptFocusRequested;
            _viewModel.History.PropertyChanged -= OnDictationAvailabilityChanged;
            _viewModel.PropertyChanged -= OnViewModelPropertyChanged;
            _viewModel = null;
        }

        if (_focusFirstCommand != null)
        {
            _focusFirstCommand.CanExecuteChanged -= OnFocusFirstCanExecuteChanged;
            _focusFirstCommand = null;
        }

        RunTeardowns(_chipTeardowns);
        _modelEffortPicker.Unbind();
        _scopePicker.Unbind();
        _problemsPill?.Unbind();
        _askContextDirty = true;
        _planTaskStyleDirty = true;
        _craftStubDirty = true;
    }

    // Deferred: the request comes while the tab switch to the staging view is still being applied.
    private void OnPromptFocusRequested() => Callable.From(FocusPromptInput).CallDeferred();

    public void FocusPromptInput()
    {
        if (IsInsideTree() && GodotObject.IsInstanceValid(_promptTextEdit))
        {
            _promptTextEdit.GrabFocus();
            int lineCount = _promptTextEdit.GetLineCount();
            if (lineCount > 0)
            {
                int lastLine = lineCount - 1;
                _promptTextEdit.SetCaretLine(lastLine);
                _promptTextEdit.SetCaretColumn(_promptTextEdit.GetLine(lastLine).Length);
            }
        }
    }

    public override void _ExitTree()
    {
        Unbind();
        RunTeardowns(_vfxTeardowns);
        UnwireEvents();
        base._ExitTree();
    }

    public override void _UnhandledInput(InputEvent @event)
    {
        if (@event is not InputEventKey { Pressed: true, Echo: false } keyEvent)
        {
            return;
        }

        // As in WPF, these keys belong to the prompt bar: they act with the focus in it (the prompt's own input handles
        // them first) or with nothing focused, never from another view or behind a modal, where a stray Esc cancelled a run.
        var focusOwner = GetViewport().GuiGetFocusOwner();
        if (ShellInputGate.IsBlocked || (focusOwner != null && !IsAncestorOf(focusOwner)))
        {
            return;
        }

        if (keyEvent.Keycode == Key.M && keyEvent.CtrlPressed)
        {
            GetViewport().SetInputAsHandled();
            TogglePromptMode();
        }
        else if (keyEvent.Keycode == Key.T && keyEvent.CtrlPressed)
        {
            GetViewport().SetInputAsHandled();
            CycleReasoningLevel();
        }
        else if (keyEvent.Keycode == Key.Escape && _viewModel is { CanCancelGeneration: true })
        {
            GetViewport().SetInputAsHandled();
            _viewModel.CancelGenerationCommand.Execute(null);
        }
    }

    private void WireEvents()
    {
        _promptTextEdit.TextChanged += OnPromptTextChanged;
        _promptTextEdit.GuiInput += OnPromptGuiInput;
        _promptTextEdit.FocusEntered += OnPromptFocusEntered;
        _promptTextEdit.FocusExited += OnPromptFocusExited;
        _promptTextEdit.Resized += OnPromptResized;
        _promptCollapseBtn.Pressed += OnPromptCollapsePressed;
        _modeHeaderRow.GuiInput += OnRowGuiInput;
        _bottomRow.GuiInput += OnRowGuiInput;
        _promptContainer.GuiInput += OnRowGuiInput;

        _taskModeBtn.Pressed += OnTaskModePressed;
        _bugModeBtn.Pressed += OnBugModePressed;
        _askModeBtn.Pressed += OnAskModePressed;
        _planModeBtn.Pressed += OnPlanModePressed;
        _scopeButtonContent.Lead.MinimumSizeChanged += _scopeButtonContent.RecalculateMinimumWidth;
        _scopeButtonContent.Main.MinimumSizeChanged += _scopeButtonContent.RecalculateMinimumWidth;
        _attachBtn.Pressed += OnAttachPressed;
        _openFileBtn.Pressed += OnOpenFilePressed;
        _phase0CheckBox.Toggled += OnPhase0Toggled;
        _phase2CheckBox.Toggled += OnPhase2Toggled;
        _askContextOption.ItemSelected += OnAskContextItemSelected;
        _planTaskStyleOption.ItemSelected += OnPlanTaskStyleItemSelected;
        _craftStubCheckBox.Toggled += OnCraftStubToggled;
        _hydrationFilesBtn.Pressed += OnHydrationFilesPressed;
        _focusFirstBtn.Pressed += OnFocusFirstPressed;
        _dictateBtn.Pressed += OnDictatePressed;
        _sendBtn.Pressed += OnSendPressed;
        _stopBtn.Pressed += OnStopPressed;

        _contextRing.TooltipFactory = BuildContextWindowPopover;
        _contextRing.Pressed += OnContextRingPressed;

        AttachJuice(_taskModeBtn, _bugModeBtn, _askModeBtn, _planModeBtn, _attachBtn, _openFileBtn, _scopeMenuButton, _hydrationFilesBtn, _focusFirstBtn, _dictateBtn);
        _vfxTeardowns.Add(GodotVfxHelper.AttachButtonJuice(_sendBtn, 0.94f));
        _vfxTeardowns.Add(GodotVfxHelper.AttachButtonJuice(_stopBtn, 0.94f));
    }

    private void UnwireEvents()
    {
        _promptTextEdit.TextChanged -= OnPromptTextChanged;
        _promptTextEdit.GuiInput -= OnPromptGuiInput;
        _promptTextEdit.FocusEntered -= OnPromptFocusEntered;
        _promptTextEdit.FocusExited -= OnPromptFocusExited;
        _promptTextEdit.Resized -= OnPromptResized;
        _promptCollapseBtn.Pressed -= OnPromptCollapsePressed;
        _modeHeaderRow.GuiInput -= OnRowGuiInput;
        _bottomRow.GuiInput -= OnRowGuiInput;
        _promptContainer.GuiInput -= OnRowGuiInput;

        _taskModeBtn.Pressed -= OnTaskModePressed;
        _bugModeBtn.Pressed -= OnBugModePressed;
        _askModeBtn.Pressed -= OnAskModePressed;
        _planModeBtn.Pressed -= OnPlanModePressed;
        _scopeButtonContent.Lead.MinimumSizeChanged -= _scopeButtonContent.RecalculateMinimumWidth;
        _scopeButtonContent.Main.MinimumSizeChanged -= _scopeButtonContent.RecalculateMinimumWidth;
        _attachBtn.Pressed -= OnAttachPressed;
        _openFileBtn.Pressed -= OnOpenFilePressed;
        _phase0CheckBox.Toggled -= OnPhase0Toggled;
        _phase2CheckBox.Toggled -= OnPhase2Toggled;
        _askContextOption.ItemSelected -= OnAskContextItemSelected;
        _planTaskStyleOption.ItemSelected -= OnPlanTaskStyleItemSelected;
        _craftStubCheckBox.Toggled -= OnCraftStubToggled;
        _hydrationFilesBtn.Pressed -= OnHydrationFilesPressed;
        _focusFirstBtn.Pressed -= OnFocusFirstPressed;
        _dictateBtn.Pressed -= OnDictatePressed;
        _sendBtn.Pressed -= OnSendPressed;
        _stopBtn.Pressed -= OnStopPressed;

        _contextRing.TooltipFactory = null;
        _contextRing.Pressed -= OnContextRingPressed;
        DisposeContextPopup();
    }

    private void AttachJuice(params Button[] buttons)
    {
        for (int i = 0; i < buttons.Length; i++)
        {
            _vfxTeardowns.Add(GodotVfxHelper.AttachButtonJuice(buttons[i]));
        }
    }

    private static void RunTeardowns(List<Action> teardowns)
    {
        for (int i = 0; i < teardowns.Count; i++)
        {
            teardowns[i].Invoke();
        }
        teardowns.Clear();
    }

    private static void DetachAndFreeChildren(Node parent)
    {
        foreach (Node child in parent.GetChildren())
        {
            parent.RemoveChild(child);
            child.QueueFree();
        }
    }

    private static string Truncate(string text, int maxChars)
    {
        return text.Length <= maxChars ? text : string.Concat(text.AsSpan(0, maxChars - 1), "…");
    }

    private void OnViewModelPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        OnDictationAvailabilityChanged(sender, e);
        RefreshAll();
    }
}
