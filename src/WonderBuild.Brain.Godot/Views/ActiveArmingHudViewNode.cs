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
/// Active Arming HUD Banner for Godot 4.7, mirroring the WPF ActiveArmingHudView.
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

    public override void _Ready()
    {
        ValidateExportedNodes();
        StyleTelemetry();
        WireActionButtons();
        ApplyTheme();
    }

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
        _anchorPanel.AddThemeStyleboxOverride("panel",
            GodotStyleFactory.CreateBox(WpfColors.ControlDarkBackground, WpfColors.BorderMuted, 3, 6, 2));
        _anchorPreviewLabel.AddThemeColorOverride("font_color", WpfColors.TextPrimary);
        GodotStyleFactory.ApplyWpfButton(_inspectBtn, WpfButtonKind.Secondary, padX: 10, fontSize: 11, font: GodotFonts.Bold);
        GodotStyleFactory.ApplyWpfButton(_locateAgainBtn, WpfButtonKind.Secondary, padX: 10, fontSize: 11, font: GodotFonts.Bold);
        GodotStyleFactory.ApplyWpfButton(_disarmBtn, WpfButtonKind.Secondary, padX: 10, fontSize: 11, font: GodotFonts.Bold);
        GodotStyleFactory.ApplyWpfButton(_markDoneBtn, WpfButtonKind.Primary, padX: 12, fontSize: 11, font: GodotFonts.Bold);
        GodotStyleFactory.ApplyWpfButton(_discardBtn, WpfButtonKind.Danger, padX: 10, fontSize: 11, font: GodotFonts.Bold);
    }

    public void Bind(ActiveArmingHudViewModel viewModel)
    {
        ArgumentNullException.ThrowIfNull(viewModel);
        Unbind();

        _viewModel = viewModel;
        _viewModel.PropertyChanged += OnViewModelPropertyChanged;
        RefreshAll();
    }

    public void Unbind()
    {
        if (_viewModel != null)
        {
            _viewModel.PropertyChanged -= OnViewModelPropertyChanged;
            _viewModel = null;
        }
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

    private void WireActionButtons()
    {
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

    private void RefreshAll()
    {
        if (_viewModel == null || !IsInsideTree()) return;

        bool isArmed = _viewModel.IsArmed;
        Visible = isArmed;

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

        if (!isArmed) return;

        _inspectBtn.Disabled = _viewModel.InspectCommand.CanExecute(null) != true;
        _actionBadgeLabel.Text = _viewModel.ActionBadgeText ?? string.Empty;
        _targetSymbolLabel.Text = _viewModel.ArmedTargetSymbol ?? string.Empty;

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

    private void OnDiscardPressed()
    {
        if (_viewModel?.DiscardCommand.CanExecute(null) == true)
        {
            _viewModel.DiscardCommand.Execute(null);
        }
    }
}
