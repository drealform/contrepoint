using System;
using System.Collections.Generic;
using System.ComponentModel;
using Godot;
using WonderBuild.Brain.Godot.Common;
using WonderBuild.Brain.Godot.Effects;
using WonderBuild.Brain.Godot.Themes;
using WonderBuild.Brain.Godot.Views.Components;
using WonderBuild.Presentation.ViewModels.Components;

namespace WonderBuild.Brain.Godot.Views;

/// <summary>
/// Active Arming HUD Banner for Godot, mirroring the WPF ActiveArmingHudView.
/// Combines the shader wave backing with the WPF outer glow pulse (1.2s auto-reverse) and quick actions
/// (Locate Again, Disarm, Mark Done, Discard).
/// </summary>
public partial class ActiveArmingHudViewNode : PanelContainer
{
    private const double PulseHalfPeriodSeconds = 1.2;
    private const float GlowAlphaMin = 0.30f;
    private const float GlowAlphaMax = 0.85f;
    private const float PanelAlphaMin = 0.85f;
    private const float FilePathMaxWidth = 180.0f;
    private const float TargetSymbolMaxWidth = 260.0f;
    private const float ReadyHeadlineMaxWidth = 420.0f;
    private const float ReadyPathMaxWidth = 260.0f; // WPF's MaxWidth for the same path
    private const float AnchorPreviewMaxWidth = 340.0f;

    private readonly List<Action> _vfxTeardowns = new();
    private ActiveArmingHudViewModel? _viewModel;
    private StyleBoxFlat _panelStyle = null!;
    private Tween? _pulseTween;
    private bool _wasArmed;

    [Export] private ColorRect _shaderBacking = null!;
    [Export] private Label _armedGlyphLabel = null!;
    [Export] private Label _armedLabel = null!;
    [Export] private Label _actionBadgeLabel = null!;
    [Export] private Label _targetSymbolLabel = null!;
    [Export] private Label _filePathLabel = null!;
    [Export] private PanelContainer _anchorPanel = null!;
    [Export] private Label _anchorPreviewLabel = null!;

    [Export] private Button _inspectBtn = null!;
    [Export] private Button _locateAgainBtn = null!;
    [Export] private Button _disarmBtn = null!;
    [Export] private Button _markDoneBtn = null!;
    [Export] private Button _discardBtn = null!;

    private HBoxContainer _readyRow = null!;
    private Label _readyLabel = null!;

    // The active plan waits for this change: its own status line is in a tab that cannot open while a change is armed.
    private Label _planWaitingLabel = null!;
    private Label _readyPathLabel = null!;
    private Button _armNextBtn = null!;
    private Button _dismissNextBtn = null!;

    // The shown plan's next step: Approve and run for a draft, Continue for a stopped plan.
    private HBoxContainer _planStepRow = null!;
    private PanelContainer _planStepBadge = null!;
    private Label _planStepBadgeLabel = null!;
    private Label _planStepSummaryLabel = null!;
    private Label _planStepBlockedLabel = null!;
    private Button _planStepBtn = null!;
    private GodotKeycapButton _planStepKeycap = null!;
    private System.Windows.Input.ICommand? _planStepCommand;
    private System.Windows.Input.ICommand? _armNextCommand;
    private System.Windows.Input.ICommand? _dismissNextCommand;

    public override void _Ready()
    {
        ValidateExportedNodes();
        StyleTelemetry();
        BuildReadyRow();
        BuildPlanStepRow();
        BuildPlanWaitingLabel();
        WireActionButtons();
        ApplyTheme();
    }

    /// <summary>The plan's waiting line, right after the anchor preview in the armed row.</summary>
    private void BuildPlanWaitingLabel()
    {
        _planWaitingLabel = new Label { Visible = false, VerticalAlignment = VerticalAlignment.Center }
            .WithAutomationId("ArmingHud.PlanWaiting");
        _planWaitingLabel.AddThemeFontOverride("font", GodotFonts.Italic);
        _planWaitingLabel.SetAppFontSize(11);
        _planWaitingLabel.AutowrapMode = TextServer.AutowrapMode.WordSmart;
        _planWaitingLabel.CustomMinimumSize = new Vector2(PlanWaitingWidth, 0);
        var parent = _anchorPanel.GetParent();
        parent.AddChild(_planWaitingLabel);
        parent.MoveChild(_planWaitingLabel, _anchorPanel.GetIndex() + 1);
    }

    private const float PlanWaitingWidth = 240f;

    public void ApplyTheme()
    {
        if (!IsInsideTree()) return;
        bool effects = GodotVfxHelper.AreEffectsEnabled;
        _panelStyle.BgColor = WpfColors.PanelBackground;
        _panelStyle.BorderColor = WpfColors.ArmedGlow;
        _panelStyle.ShadowSize = effects ? 8 : 0;
        _shaderBacking.Visible = effects;
        _shaderBacking.Material = effects ? GodotShaderLibrary.CreateArmedPulseMaterial(WpfColors.ArmedGlow) : null;
        if (!effects) StopGlowPulse();
        else if (_viewModel?.IsArmed == true && _pulseTween == null) StartGlowPulse();
        _targetSymbolLabel.AddThemeColorOverride("font_color", WpfColors.TextBright);
        _filePathLabel.AddThemeColorOverride("font_color", WpfColors.TextMuted);
        _planWaitingLabel?.AddThemeColorOverride("font_color", WpfColors.PlanTaskAccent);
        _anchorPanel.AddThemeStyleboxOverride("panel",
            GodotStyleFactory.CreateBox(WpfColors.ControlDarkBackground, WpfColors.BorderMuted, 3, 6, 2));
        _anchorPreviewLabel.AddThemeColorOverride("font_color", WpfColors.TextPrimary);
        GodotStyleFactory.ApplyWpfButton(_inspectBtn, WpfButtonKind.Secondary, padX: 10, fontSize: 11, font: GodotFonts.Bold);
        GodotStyleFactory.ApplyWpfButton(_locateAgainBtn, WpfButtonKind.Secondary, padX: 10, fontSize: 11, font: GodotFonts.Bold);
        GodotStyleFactory.ApplyWpfButton(_disarmBtn, WpfButtonKind.Secondary, padX: 10, fontSize: 11, font: GodotFonts.Bold);
        GodotStyleFactory.ApplyWpfButton(_markDoneBtn, WpfButtonKind.Primary, padX: 12, fontSize: 11, font: GodotFonts.Bold);
        GodotStyleFactory.ApplyWpfButton(_discardBtn, WpfButtonKind.Danger, padX: 10, fontSize: 11, font: GodotFonts.Bold);
        _readyLabel.AddThemeColorOverride("font_color", WpfColors.TextBright);
        _readyPathLabel.AddThemeColorOverride("font_color", WpfColors.TextMuted);
        GodotStyleFactory.ApplyWpfButton(_armNextBtn, WpfButtonKind.Primary, padX: 12, fontSize: 11, font: GodotFonts.Bold);
        GodotStyleFactory.ApplyWpfButton(_dismissNextBtn, WpfButtonKind.Secondary, padX: 10, fontSize: 11, font: GodotFonts.Bold);
        _planStepBadge.AddThemeStyleboxOverride("panel", GodotStyleFactory.CreateBox(Colors.Transparent, WpfColors.PlanTaskAccent, 3, 6, 2));
        _planStepBadgeLabel.AddThemeColorOverride("font_color", WpfColors.PlanTaskAccent);
        _planStepSummaryLabel.AddThemeColorOverride("font_color", WpfColors.TextBright);
        _planStepBlockedLabel.AddThemeColorOverride("font_color", WpfColors.AccentWarning);
        GodotStyleFactory.ApplyWpfButton(_planStepBtn, WpfButtonKind.Primary, padX: 12, fontSize: 11, font: GodotFonts.Bold);
    }

    public void Bind(ActiveArmingHudViewModel viewModel)
    {
        ArgumentNullException.ThrowIfNull(viewModel);
        Unbind();

        _viewModel = viewModel;
        _viewModel.PropertyChanged += OnViewModelPropertyChanged;
        _armNextCommand = _viewModel.ArmNextCommand;
        _dismissNextCommand = _viewModel.DismissNextCommand;
        _armNextCommand.CanExecuteChanged += OnReadyCommandCanExecuteChanged;
        _dismissNextCommand.CanExecuteChanged += OnReadyCommandCanExecuteChanged;
        _planStepCommand = _viewModel.RunPlanStepCommand;
        _planStepCommand.CanExecuteChanged += OnReadyCommandCanExecuteChanged;
        RefreshAll();
    }

    public void Unbind()
    {
        if (_viewModel != null)
        {
            _viewModel.PropertyChanged -= OnViewModelPropertyChanged;
            _viewModel = null;
        }
        if (_armNextCommand != null) _armNextCommand.CanExecuteChanged -= OnReadyCommandCanExecuteChanged;
        if (_dismissNextCommand != null) _dismissNextCommand.CanExecuteChanged -= OnReadyCommandCanExecuteChanged;
        if (_planStepCommand != null) _planStepCommand.CanExecuteChanged -= OnReadyCommandCanExecuteChanged;
        _planStepCommand = null;
        _armNextCommand = null;
        _dismissNextCommand = null;
    }

    public override void _ExitTree()
    {
        Unbind();
        StopGlowPulse();
        for (int i = 0; i < _vfxTeardowns.Count; i++)
        {
            _vfxTeardowns[i].Invoke();
        }
        _vfxTeardowns.Clear();

        if (_inspectBtn != null) _inspectBtn.Pressed -= OnInspectPressed;
        if (_locateAgainBtn != null) _locateAgainBtn.Pressed -= OnLocateAgainPressed;
        if (_disarmBtn != null) _disarmBtn.Pressed -= OnDisarmPressed;
        if (_markDoneBtn != null) _markDoneBtn.Pressed -= OnMarkDonePressed;
        if (_discardBtn != null) _discardBtn.Pressed -= OnDiscardPressed;
        if (_armNextBtn != null) _armNextBtn.Pressed -= OnArmNextPressed;
        if (_dismissNextBtn != null) _dismissNextBtn.Pressed -= OnDismissNextPressed;
        if (_planStepBtn != null) _planStepBtn.Pressed -= OnPlanStepPressed;

        base._ExitTree();
    }

    private void ValidateExportedNodes()
    {
        ArgumentNullException.ThrowIfNull(_shaderBacking);
        ArgumentNullException.ThrowIfNull(_armedGlyphLabel);
        ArgumentNullException.ThrowIfNull(_armedLabel);
        ArgumentNullException.ThrowIfNull(_actionBadgeLabel);
        ArgumentNullException.ThrowIfNull(_targetSymbolLabel);
        ArgumentNullException.ThrowIfNull(_filePathLabel);
        ArgumentNullException.ThrowIfNull(_anchorPanel);
        ArgumentNullException.ThrowIfNull(_anchorPreviewLabel);
        ArgumentNullException.ThrowIfNull(_inspectBtn);
        ArgumentNullException.ThrowIfNull(_locateAgainBtn);
        ArgumentNullException.ThrowIfNull(_disarmBtn);
        ArgumentNullException.ThrowIfNull(_markDoneBtn);
        ArgumentNullException.ThrowIfNull(_discardBtn);

        if (GetThemeStylebox("panel") is not StyleBoxFlat sceneStyle)
        {
            throw new InvalidOperationException("ActiveArmingHudView requires a StyleBoxFlat 'panel' override for the glow pulse.");
        }

        _panelStyle = (StyleBoxFlat)sceneStyle.Duplicate();
        AddThemeStyleboxOverride("panel", _panelStyle);
    }

    private void StyleTelemetry()
    {
        _shaderBacking.Material = GodotShaderLibrary.CreateArmedPulseMaterial(WpfColors.ArmedGlow);

        _armedLabel.AddThemeFontOverride("font", GodotFonts.Bold);
        _actionBadgeLabel.AddThemeFontOverride("font", GodotFonts.Bold);
        _targetSymbolLabel.AddThemeFontOverride("font", GodotFonts.MonoBold);
        _filePathLabel.AddThemeFontOverride("font", GodotFonts.Mono);
        _anchorPreviewLabel.AddThemeFontOverride("font", GodotFonts.Mono);

        _targetSymbolLabel.EnableTextContextMenu();
        _filePathLabel.EnableTextContextMenu();
        _anchorPreviewLabel.EnableTextContextMenu();

        _targetSymbolLabel.ClipText = true;
        _targetSymbolLabel.TextOverrunBehavior = TextServer.OverrunBehavior.TrimEllipsis;
        if (_inspectBtn.GetParent() is HBoxContainer row)
        {
            int end = _inspectBtn.GetIndex();
            if (end > 0)
            {
                ClipHorizontalContainer.WrapRowSlice(row, 0, end, "TelemetryClip");
            }
        }
    }

    private void BuildReadyRow()
    {
        _readyRow = new HBoxContainer { Visible = false };
        _readyRow.AddThemeConstantOverride("separation", 8);

        _readyLabel = new Label { VerticalAlignment = VerticalAlignment.Center };
        _readyLabel.AddThemeFontOverride("font", GodotFonts.MonoBold);
        _readyLabel.SetAppFontSize(13);
        _readyLabel.ClipText = true;
        _readyLabel.TextOverrunBehavior = TextServer.OverrunBehavior.TrimEllipsis;
        _readyRow.AddChild(_readyLabel);

        _readyPathLabel = new Label { VerticalAlignment = VerticalAlignment.Center };
        _readyPathLabel.AddThemeFontOverride("font", GodotFonts.Mono);
        _readyPathLabel.SetAppFontSize(12);
        _readyPathLabel.ClipText = true;
        _readyPathLabel.TextOverrunBehavior = TextServer.OverrunBehavior.TrimEllipsis;
        _readyRow.AddChild(_readyPathLabel);

        _readyRow.AddChild(new Control { SizeFlagsHorizontal = SizeFlags.ExpandFill, MouseFilter = MouseFilterEnum.Ignore });

        _armNextBtn = CreateReadyButton(string.Empty, "ArmingHud.ArmNext", string.Empty); // its text follows the next change
        _dismissNextBtn = CreateReadyButton("Dismiss", "ArmingHud.DismissNext", "Hide (Esc)");
        _readyRow.AddChild(_armNextBtn);
        _readyRow.AddChild(_dismissNextBtn);
        AddChild(_readyRow);
    }

    /// <summary>The plan step's row (WPF's PLAN STEP ROW): badge, summary, why it is blocked, and the one button.</summary>
    private void BuildPlanStepRow()
    {
        _planStepRow = new HBoxContainer { Visible = false };
        _planStepRow.AddThemeConstantOverride("separation", 10);

        _planStepBadge = new PanelContainer { SizeFlagsVertical = SizeFlags.ShrinkCenter };
        _planStepBadgeLabel = new Label().WithAutomationId("ArmingHud.PlanStep.Badge");
        _planStepBadgeLabel.AddThemeFontOverride("font", GodotFonts.Bold);
        _planStepBadgeLabel.SetAppFontSize(10);
        _planStepBadge.AddChild(_planStepBadgeLabel);
        _planStepRow.AddChild(_planStepBadge);

        _planStepSummaryLabel = new Label { VerticalAlignment = VerticalAlignment.Center }.WithAutomationId("ArmingHud.PlanStep.Summary");
        _planStepSummaryLabel.AddThemeFontOverride("font", GodotFonts.SemiBold);
        _planStepSummaryLabel.SetAppFontSize(13);
        _planStepRow.AddChild(_planStepSummaryLabel);

        // Takes the free width, so it also pushes the button to the right while empty.
        _planStepBlockedLabel = new Label
        {
            VerticalAlignment = VerticalAlignment.Center,
            SizeFlagsHorizontal = SizeFlags.ExpandFill,
            ClipText = true,
            TextOverrunBehavior = TextServer.OverrunBehavior.TrimEllipsis,
            MouseFilter = MouseFilterEnum.Pass
        }.WithAutomationId("ArmingHud.PlanStep.Blocked");
        _planStepBlockedLabel.SetAppFontSize(12);
        _planStepRow.AddChild(_planStepBlockedLabel);

        _planStepBtn = CreateReadyButton(string.Empty, "ArmingHud.PlanStep", string.Empty);
        _planStepRow.AddChild(_planStepBtn);
        AddChild(_planStepRow);
    }

    private static Button CreateReadyButton(string text, string automationId, string tooltip)
    {
        var btn = new Button
        {
            Text = text,
            TooltipText = tooltip,
            CustomMinimumSize = new Vector2(0, 26),
            SizeFlagsVertical = SizeFlags.ShrinkCenter,
        };
        btn.SetMeta("automation_id", automationId);
        return btn;
    }

    private void WireActionButtons()
    {
        WireButton(_armNextBtn, OnArmNextPressed);
        WireButton(_dismissNextBtn, OnDismissNextPressed);

        GodotStyleFactory.ApplyWpfButton(_planStepBtn, WpfButtonKind.Primary, padX: 12, fontSize: 11, font: GodotFonts.Bold);
        _planStepKeycap = new GodotKeycapButton(
            _planStepBtn, $"[{ActiveArmingHudViewModel.ArmNextShortcutText}] ", new Color(WpfColors.PrimaryButtonForeground, 0.85f), 10,
            WpfColors.PrimaryButtonForeground, 11, padX: 12, leadFont: GodotFonts.Mono);
        WireButton(_planStepBtn, OnPlanStepPressed);

        GodotStyleFactory.ApplyWpfButton(_inspectBtn, WpfButtonKind.Secondary, padX: 10, fontSize: 11, font: GodotFonts.Bold);
        WireButton(_inspectBtn, OnInspectPressed);

        GodotStyleFactory.ApplyWpfButton(_locateAgainBtn, WpfButtonKind.Secondary, padX: 10, fontSize: 11, font: GodotFonts.Bold);
        WireButton(_locateAgainBtn, OnLocateAgainPressed);

        GodotStyleFactory.ApplyWpfButton(_disarmBtn, WpfButtonKind.Secondary, padX: 10, fontSize: 11, font: GodotFonts.Bold);
        var disarm = new GodotKeycapButton(
            _disarmBtn, "[Esc] ", WpfColors.TextMuted, 10, WpfColors.AccentDanger, 11,
            padX: 10, leadFont: GodotFonts.Mono);
        disarm.SetText("Disarm");
        WireButton(_disarmBtn, OnDisarmPressed);

        GodotStyleFactory.ApplyWpfButton(_markDoneBtn, WpfButtonKind.Primary, padX: 12, fontSize: 11, font: GodotFonts.Bold);
        var markDone = new GodotKeycapButton(
            _markDoneBtn, "[Ctrl+Enter] ", new Color(WpfColors.PrimaryButtonForeground, 0.85f), 10, WpfColors.PrimaryButtonForeground, 11,
            padX: 12, leadFont: GodotFonts.Mono);
        markDone.SetText("Mark Done");
        _markDoneBtn.TooltipText = WonderBuild.Presentation.Common.MutationHints.MarkDone;
        WireButton(_markDoneBtn, OnMarkDonePressed);

        GodotStyleFactory.ApplyWpfButton(_discardBtn, WpfButtonKind.Danger, padX: 10, fontSize: 11, font: GodotFonts.Bold);
        WireButton(_discardBtn, OnDiscardPressed);
    }

    private void WireButton(Button btn, Action onPressed)
    {
        btn.Pressed += onPressed;
        _vfxTeardowns.Add(GodotVfxHelper.AttachButtonJuice(btn));
    }

    private void OnViewModelPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        RefreshAll();
    }

    private void OnReadyCommandCanExecuteChanged(object? sender, EventArgs e) => RefreshAll();

    private void RefreshAll()
    {
        if (_viewModel == null || !IsInsideTree()) return;

        bool isArmed = _viewModel.IsArmed;
        bool isReady = _viewModel.IsNextReady && !isArmed;
        Visible = _viewModel.IsShown;
        GetNode<HBoxContainer>("Row").Visible = isArmed;
        _readyRow.Visible = isReady;
        _planStepRow.Visible = _viewModel.HasPlanStep;

        if (isArmed && !_wasArmed)
        {
            GodotVfxHelper.PlayPopIn(this, 0.18);
            StartGlowPulse();
        }
        else if (!isArmed && _wasArmed)
        {
            StopGlowPulse();
        }
        _wasArmed = isArmed;

        if (isReady)
        {
            // A clipped label asks its row for no width: sized to its text here, or it shows as a 1 px sliver.
            _readyLabel.Text = $"✓ Applied · Next: {_viewModel.NextTargetSymbol}";
            GodotStyleFactory.FitLabelWidth(_readyLabel, ReadyHeadlineMaxWidth);
            _readyPathLabel.Text = _viewModel.NextFilePath ?? string.Empty;
            _readyPathLabel.TooltipText = _viewModel.NextFilePath ?? string.Empty;
            _readyPathLabel.Visible = !string.IsNullOrWhiteSpace(_viewModel.NextFilePath);
            GodotStyleFactory.FitLabelWidth(_readyPathLabel, ReadyPathMaxWidth);
            _armNextBtn.Text = _viewModel.NextActionText;
            _armNextBtn.TooltipText = _viewModel.NextActionToolTip;
            _armNextBtn.Disabled = _viewModel.ArmNextCommand.CanExecute(null) != true;
            _dismissNextBtn.Disabled = _viewModel.DismissNextCommand.CanExecute(null) != true;
        }

        if (_viewModel.HasPlanStep)
        {
            _planStepBadgeLabel.Text = _viewModel.PlanStepBadge;
            _planStepSummaryLabel.Text = _viewModel.PlanStepSummary;
            _planStepBlockedLabel.Text = _viewModel.PlanStepBlockedReason;
            _planStepBlockedLabel.TooltipText = _viewModel.PlanStepBlockedReason;
            _planStepKeycap.SetText(_viewModel.PlanStepAction);
            _planStepBtn.TooltipText = _viewModel.PlanStepToolTip;
            _planStepKeycap.SetDisabled(!_viewModel.RunPlanStepCommand.CanExecute(null));
        }

        if (!isArmed) return;

        _inspectBtn.Disabled = _viewModel.InspectCommand.CanExecute(null) != true;
        _actionBadgeLabel.Text = _viewModel.ActionBadgeText ?? string.Empty;
        _targetSymbolLabel.Text = _viewModel.ArmedTargetSymbol ?? string.Empty;
        _targetSymbolLabel.TooltipText = _viewModel.ArmedTargetSymbol ?? string.Empty;
        GodotStyleFactory.FitLabelWidth(_targetSymbolLabel, TargetSymbolMaxWidth); // clipped: without a width it is a 1 px sliver

        bool hasFile = !string.IsNullOrWhiteSpace(_viewModel.ArmedFilePath);
        _filePathLabel.Visible = hasFile;
        _filePathLabel.Text = hasFile ? $"in {_viewModel.ArmedFilePath}" : string.Empty;
        _filePathLabel.TooltipText = _viewModel.ArmedFilePath ?? string.Empty;
        GodotStyleFactory.FitLabelWidth(_filePathLabel, FilePathMaxWidth);

        bool hasAnchor = !string.IsNullOrWhiteSpace(_viewModel.AnchorPreviewLine);
        _anchorPanel.Visible = hasAnchor;
        _anchorPreviewLabel.Text = _viewModel.AnchorPreviewLine ?? string.Empty;
        _anchorPreviewLabel.TooltipText = _anchorPreviewLabel.Text;
        GodotStyleFactory.FitLabelWidth(_anchorPreviewLabel, AnchorPreviewMaxWidth);

        _planWaitingLabel.Visible = _viewModel.HasPlanWaiting;
        _planWaitingLabel.Text = _viewModel.PlanWaitingText ?? string.Empty;
    }

    private void StartGlowPulse()
    {
        StopGlowPulse();
        if (!GodotVfxHelper.AreEffectsEnabled) return;

        Color glowMin = new(WpfColors.ArmedGlow, GlowAlphaMin);
        Color glowMax = new(WpfColors.ArmedGlow, GlowAlphaMax);
        _panelStyle.ShadowColor = glowMin;
        SelfModulate = new Color(1f, 1f, 1f, PanelAlphaMin);

        _pulseTween = CreateTween().SetLoops();
        _pulseTween.TweenProperty(_panelStyle, "shadow_color", glowMax, PulseHalfPeriodSeconds)
            .SetTrans(Tween.TransitionType.Sine).SetEase(Tween.EaseType.InOut);
        _pulseTween.Parallel().TweenProperty(this, "self_modulate:a", 1.0f, PulseHalfPeriodSeconds)
            .SetTrans(Tween.TransitionType.Sine).SetEase(Tween.EaseType.InOut);
        _pulseTween.TweenProperty(_panelStyle, "shadow_color", glowMin, PulseHalfPeriodSeconds)
            .SetTrans(Tween.TransitionType.Sine).SetEase(Tween.EaseType.InOut);
        _pulseTween.Parallel().TweenProperty(this, "self_modulate:a", PanelAlphaMin, PulseHalfPeriodSeconds)
            .SetTrans(Tween.TransitionType.Sine).SetEase(Tween.EaseType.InOut);
    }

    private void StopGlowPulse()
    {
        if (_pulseTween != null)
        {
            if (_pulseTween.IsValid())
            {
                _pulseTween.Kill();
            }
            _pulseTween = null;
        }

        if (IsInstanceValid(this))
        {
            SelfModulate = Colors.White;
        }
    }

    private void OnInspectPressed()
    {
        if (_viewModel?.InspectCommand.CanExecute(null) == true)
        {
            _viewModel.InspectCommand.Execute(null);
        }
    }

    private void OnLocateAgainPressed()
    {
        if (_viewModel?.LocateAgainCommand.CanExecute(null) == true)
        {
            _viewModel.LocateAgainCommand.Execute(null);
        }
    }

    private void OnDisarmPressed()
    {
        if (_viewModel?.DisarmCommand.CanExecute(null) == true)
        {
            _viewModel.DisarmCommand.Execute(null);
        }
    }

    private void OnMarkDonePressed()
    {
        if (_viewModel?.MarkDoneCommand.CanExecute(null) == true)
        {
            GodotVfxHelper.SpawnParticleBurst(
                this,
                _markDoneBtn.GlobalPosition - GlobalPosition + (_markDoneBtn.Size / 2.0f),
                WpfColors.AccentSuccess,
                GodotStyleFactory.ParseHex("#D4AF37"),
                26,
                0.75f);
            _viewModel.MarkDoneCommand.Execute(null);
        }
    }

    private void OnArmNextPressed()
    {
        if (_viewModel?.ArmNextCommand.CanExecute(null) == true)
        {
            _viewModel.ArmNextCommand.Execute(null);
        }
    }

    private void OnDismissNextPressed()
    {
        if (_viewModel?.DismissNextCommand.CanExecute(null) == true)
        {
            _viewModel.DismissNextCommand.Execute(null);
        }
    }

    private void OnPlanStepPressed()
    {
        if (_viewModel?.RunPlanStepCommand.CanExecute(null) == true)
        {
            _viewModel.RunPlanStepCommand.Execute(null);
        }
    }

    private void OnDiscardPressed()
    {
        if (_viewModel?.DiscardCommand.CanExecute(null) == true)
        {
            _viewModel.DiscardCommand.Execute(null);
        }
    }
}
