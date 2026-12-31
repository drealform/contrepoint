using Godot;
using WonderBuild.Brain.Godot.Common;
using WonderBuild.Brain.Godot.Effects;
using WonderBuild.Brain.Godot.Themes;
using WonderBuild.Brain.Godot.Views.Components;
using WonderBuild.Presentation.Common;

namespace WonderBuild.Brain.Godot.Views;

/// <summary>Header, body and button theming.</summary>
public partial class FocusSpotlightModalViewNode : Control
{
    private void BuildKindBadgePill()
    {
        if (_complexityLevelLabel.GetParent()?.GetParent()?.GetParent() is not global::Godot.Container identityFlow)
        {
            return;
        }

        _kindBadgeStyle = GodotStyleFactory.CreateBadgeStyle(
            WpfColors.ControlDarkBackground,
            WpfColors.BorderMuted,
            cornerRadius: 8,
            padX: 6,
            padY: 1);
        _kindBadgePanel = new PanelContainer
        {
            Name = "KindBadgePanel",
            Visible = false,
            SizeFlagsVertical = SizeFlags.ShrinkCenter,
            MouseFilter = MouseFilterEnum.Pass
        };
        _kindBadgePanel.AddThemeStyleboxOverride("panel", _kindBadgeStyle);

        _kindBadgeLabel = new Label
        {
            Name = "KindBadgeLabel",
            VerticalAlignment = VerticalAlignment.Center
        };
        _kindBadgeLabel.AddThemeFontOverride("font", GodotFonts.Bold);
        _kindBadgeLabel.SetAppFontSize(10);
        _kindBadgePanel.AddChild(_kindBadgeLabel);
        identityFlow.AddChild(_kindBadgePanel);
    }

    /// <summary>"Task 2/5 · Change 3/7" before the symbol (the task only while a plan is shown), as in WPF.</summary>
    private void BuildPositionPill()
    {
        if (_targetSymbolLabel.GetParent() is not global::Godot.Container identityFlow) return;

        // Plain text and a divider, not a pill: the pills after it describe the change, this only counts.
        _positionPanel = new HBoxContainer
        {
            Name = "PositionPanel",
            Visible = false,
            SizeFlagsVertical = SizeFlags.ShrinkCenter,
            MouseFilter = MouseFilterEnum.Pass
        };
        _positionPanel.AddThemeConstantOverride("separation", 10);
        _positionPanel.SetMeta("automation_id", "InspectionFocus.Position");
        _positionLabel = new Label { Name = "PositionLabel", VerticalAlignment = VerticalAlignment.Center, MouseFilter = MouseFilterEnum.Pass };
        _positionLabel.AddThemeFontOverride("font", GodotFonts.MonoSemiBold);
        _positionLabel.SetAppFontSize(12);
        _positionLabel.AddThemeColorOverride("font_color", WpfColors.TextPrimary);
        _positionPanel.AddChild(_positionLabel);
        _positionPanel.AddChild(new ColorRect
        {
            Name = "PositionDivider",
            Color = WpfColors.BorderMuted,
            CustomMinimumSize = new Vector2(1, 14),
            SizeFlagsVertical = SizeFlags.ShrinkCenter,
            MouseFilter = MouseFilterEnum.Ignore
        });
        identityFlow.AddChild(_positionPanel);
        identityFlow.MoveChild(_positionPanel, 0);
    }

    private void StyleHeaderAndBody()
    {
        GodotVfxHelper.ApplySpotlightBackdrop(_backdrop);

        _targetSymbolLabel.AddThemeFontOverride("font", GodotFonts.MonoBold);
        _scopeBadgeLabel.AddThemeFontOverride("font", GodotFonts.Bold);
        // An own copy of the badge's box, so a delete can recolour its border without touching the shared resource.
        _scopeBadgeStyle = (StyleBoxFlat)_scopeBadgePanel.GetThemeStylebox("panel").Duplicate();
        _scopeBadgePanel.AddThemeStyleboxOverride("panel", _scopeBadgeStyle);
        _scopeBadgeBorderDefault = _scopeBadgeStyle.BorderColor;
        _scopeBadgeTextDefault = _scopeBadgeLabel.GetThemeColor("font_color");
        _complexityLevelLabel.AddThemeFontOverride("font", GodotFonts.Bold);
        BuildKindBadgePill();
        BuildPositionPill();
        BuildExtras();
        _stateBadgeLabel.AddThemeFontOverride("font", GodotFonts.Bold);
        _intentLabel.AddThemeFontOverride("font", GodotFonts.Bold);
        _filePrefixLabel.AddThemeFontOverride("font", GodotFonts.Mono);
        _filePathLabel.AddThemeFontOverride("font", GodotFonts.MonoBold);
        _anchorPrefixLabel.AddThemeFontOverride("font", GodotFonts.Mono);
        _anchorLabel.AddThemeFontOverride("font", GodotFonts.Mono);

        _targetSymbolLabel.EnableTextContextMenu();
        _archOverviewLabel.EnableTextContextMenu();
        _branchContextLabel.EnableTextContextMenu();
        _intentLabel.EnableTextContextMenu();
        _prereqLockLabel.EnableTextContextMenu();
        _refusalLabel.EnableTextContextMenu();
        _discardedAlertLabel.EnableTextContextMenu();
        _filePathLabel.EnableTextContextMenu();
        _anchorLabel.EnableTextContextMenu(() => _subscribedMutation?.Anchor);

        _codeHighlighter = new GodotColorCodeHighlighter();
        _codePayloadBox.SyntaxHighlighter = _codeHighlighter;
        GodotStyleFactory.ApplyCodeEditTheme(_codePayloadBox);
        var codeBoxStyle = GodotStyleFactory.CreateBox(
            WpfColors.CanvasBackground, WpfColors.BorderControl, cornerRadius: 3, padX: 6, padY: 6);
        _codePayloadBox.AddThemeStyleboxOverride("normal", codeBoxStyle);
        _codePayloadBox.AddThemeStyleboxOverride("read_only", codeBoxStyle);
        _codePayloadBox.AddThemeColorOverride("background_color", WpfColors.CanvasBackground);
        _codePayloadBox.AddThemeFontOverride("font", GodotFonts.Mono);
        _codePayloadBox.EnableTextContextMenu();

        GodotStyleFactory.ApplyWpfButton(_closeBtn, WpfButtonKind.Ghost, padX: 0, cornerRadius: 4, fontSize: 13, font: GodotFonts.Bold);
        _closeBtn.Pressed += OnClosePressed;

        _candleSlot.AddChild(new FocusCandle());

        StyleContextToggle();
        ApplyTheme();
    }

    public void ApplyTheme()
    {
        if (!IsInsideTree()) return;
        if (Visible) QueueRefresh(); // a Manual change's steps and the Before/After rows carry the theme's colours in them

        GodotVfxHelper.ApplySpotlightBackdrop(_backdrop);
        var modalStyle = GodotStyleFactory.CreateBox(WpfColors.SurfaceBackground, WpfColors.AccentPrimary, 8, 14, 12, 2);
        modalStyle.ShadowColor = new Color(0f, 0f, 0f, WpfColors.IsLightTheme ? 0.25f : 0.85f);
        modalStyle.ShadowSize = GodotVfxHelper.AreEffectsEnabled ? 14 : 0;
        _modalCard.AddThemeStyleboxOverride("panel", modalStyle);
        _modalStyle = modalStyle;
        if (_subscribedMutation != null) ApplyArmedFrame(_subscribedMutation.IsArmed);

        if (_targetSymbolLabel.GetParent()?.GetNodeOrNull<Label>("SymbolGlyphLabel") is { } symbolGlyph)
        {
            symbolGlyph.AddThemeColorOverride("font_color", WpfColors.AccentPrimary);
        }
        _targetSymbolLabel.AddThemeColorOverride("font_color", WpfColors.TextBright);
        _positionLabel?.AddThemeColorOverride("font_color", WpfColors.TextPrimary);
        RestyleBeforeAfter();
        StyleManual();
        if (_positionPanel?.GetNodeOrNull<ColorRect>("PositionDivider") is { } divider) divider.Color = WpfColors.BorderMuted;

        _scopeBadgeBorderDefault = Brushes.BrassBright;
        _scopeBadgeTextDefault = Brushes.BrassBright;
        _scopeBadgeStyle.BorderColor = _scopeBadgeBorderDefault;
        _scopeBadgeLabel.AddThemeColorOverride("font_color", _scopeBadgeTextDefault);

        if (_complexityLevelLabel.GetParent()?.GetParent() is PanelContainer complexityPanel)
        {
            complexityPanel.AddThemeStyleboxOverride("panel",
                GodotStyleFactory.CreateBox(WpfColors.ControlDarkBackground, WpfColors.BorderMuted, 8, 6, 1));
        }
        _complexityLevelLabel.AddThemeColorOverride("font_color", WpfColors.TextPrimary);

        if (_kindBadgeStyle != null)
        {
            _kindBadgeStyle.BgColor = WpfColors.ControlDarkBackground;
            _kindBadgeStyle.BorderColor = WpfColors.BorderMuted;
        }

        _contextPanel.AddThemeStyleboxOverride("panel",
            GodotStyleFactory.CreateBox(WpfColors.PanelBackground, WpfColors.BorderMuted, 4, 10, 8));
        if (_contextPanel.GetNodeOrNull<Label>("ContextVBox/ContextHeaderLabel") is { } ctxHeader)
        {
            ctxHeader.AddThemeColorOverride("font_color", WpfColors.AccentPrimary);
        }
        _archOverviewLabel.AddThemeColorOverride("font_color", WpfColors.TextPrimary);
        if (_branchContextLabel.GetParent()?.GetParent() is PanelContainer branchPanel)
        {
            branchPanel.AddThemeStyleboxOverride("panel",
                GodotStyleFactory.CreateBox(WpfColors.ControlDarkBackground, WpfColors.BorderMuted, 3, 8, 4));
        }
        if (_branchContextLabel.GetParent()?.GetNodeOrNull<Label>("BranchPrefixLabel") is { } branchPrefix)
        {
            branchPrefix.AddThemeColorOverride("font_color", WpfColors.TextMuted);
        }
        _branchContextLabel.AddThemeColorOverride("font_color", WpfColors.AccentSuccess);

        bool light = WpfColors.IsLightTheme;
        _intentPanel.AddThemeStyleboxOverride("panel",
            GodotStyleFactory.CreateBox(
                GodotStyleFactory.ParseHex(light ? "#ECFDF5" : "#1C2420"),
                GodotStyleFactory.ParseHex(light ? "#A7F3D0" : "#254A36"), 4, 8, 5));
        if (_intentLabel.GetParent()?.GetNodeOrNull<Label>("IntentPrefixLabel") is { } intentPrefix)
        {
            intentPrefix.AddThemeColorOverride("font_color", WpfColors.TextMuted);
        }
        _intentLabel.AddThemeColorOverride("font_color",
            GodotStyleFactory.ParseHex(light ? "#065F46" : "#9CDCFE"));

        foreach (var (panel, label) in new[] { (_prereqLockPanel, _prereqLockLabel), (_refusalPanel, _refusalLabel) })
        {
            panel.AddThemeStyleboxOverride("panel",
                GodotStyleFactory.CreateBox(
                    GodotStyleFactory.ParseHex(light ? "#FFFBEB" : "#2B2012"),
                    WpfColors.AccentWarning, 4, 8, 4));
            label.AddThemeColorOverride("font_color", WpfColors.AccentWarning);
        }

        _discardedAlertPanel.AddThemeStyleboxOverride("panel",
            GodotStyleFactory.CreateBox(
                GodotStyleFactory.ParseHex(light ? "#FEF2F2" : "#331A1A"),
                WpfColors.AccentDanger, 4, 8, 4));
        _discardedAlertLabel.AddThemeColorOverride("font_color", WpfColors.AccentDanger);

        if (_codePayloadBox.GetParent()?.GetParent() is PanelContainer codeDiffPanel)
        {
            codeDiffPanel.AddThemeStyleboxOverride("panel",
                GodotStyleFactory.CreateBox(WpfColors.PanelBackground, WpfColors.BorderMuted, 4, 10, 10));
        }
        _filePrefixLabel.AddThemeColorOverride("font_color", WpfColors.TextMuted);
        _filePathLabel.AddThemeColorOverride("font_color", WpfColors.AccentWarning);
        _anchorPanel.AddThemeStyleboxOverride("panel",
            GodotStyleFactory.CreateBox(Brushes.MutationAnchorBackground, WpfColors.BorderSubtle, 3, 8, 4));
        _anchorPrefixLabel.AddThemeColorOverride("font_color", WpfColors.TextMuted);
        _anchorLabel.AddThemeColorOverride("font_color", WpfColors.TextPrimary);

        GodotStyleFactory.ApplyCodeEditTheme(_codePayloadBox);
        var codeBoxStyle = GodotStyleFactory.CreateBox(
            WpfColors.CanvasBackground, WpfColors.BorderControl, cornerRadius: 3, padX: 6, padY: 6);
        _codePayloadBox.AddThemeStyleboxOverride("normal", codeBoxStyle);
        _codePayloadBox.AddThemeStyleboxOverride("read_only", codeBoxStyle);
        _codePayloadBox.AddThemeColorOverride("background_color", WpfColors.CanvasBackground);
        _lastHighlightedPath = null;
        _nextUpLabel?.AddThemeColorOverride("font_color", WpfColors.TextMuted);
        _planTaskLabel?.AddThemeColorOverride("font_color", WpfColors.TextBright);

        _infoBadge.AddThemeStyleboxOverride("panel",
            GodotStyleFactory.CreateBox(WpfColors.ControlDarkBackground, WpfColors.BorderMuted, 13, 0, 0));
        if (_infoBadge.GetChildCount() > 0 && _infoBadge.GetChild(0) is Label infoLabel)
        {
            infoLabel.AddThemeColorOverride("font_color", WpfColors.TextMuted);
        }
        RestyleCompletionCard();

        GodotStyleFactory.ApplyWpfButton(_closeBtn, WpfButtonKind.Ghost, padX: 0, cornerRadius: 4, fontSize: 13, font: GodotFonts.Bold);
        var ctxNormal = GodotStyleFactory.CreateBox(
            WpfColors.SecondaryButtonBackground, WpfColors.BorderSubtle, cornerRadius: 4, padX: 8, padY: 3);
        var ctxExpanded = GodotStyleFactory.CreateBox(
            WpfColors.SecondaryButtonBackground, WpfColors.AccentPrimary, cornerRadius: 4, padX: 8, padY: 3);
        _contextToggleBtn.AddThemeStyleboxOverride("normal", ctxNormal);
        _contextToggleBtn.AddThemeStyleboxOverride("hover", ctxNormal);
        _contextToggleBtn.AddThemeStyleboxOverride("pressed", ctxExpanded);
        _contextToggleBtn.AddThemeStyleboxOverride("hover_pressed", ctxExpanded);

        if (_moreActionsPopup != null)
        {
            GodotStyleFactory.ApplyWpfButton(_prevBtn, WpfButtonKind.Secondary, padX: 10, fontSize: 12, font: GodotFonts.Bold);
            GodotStyleFactory.ApplyWpfButton(_nextBtn, WpfButtonKind.Secondary, padX: 10, fontSize: 12, font: GodotFonts.Bold);
            GodotStyleFactory.ApplyWpfButton(_peekBtn, WpfButtonKind.Secondary, padX: 10, fontSize: 12, font: GodotFonts.Bold);
            GodotStyleFactory.ApplyWpfButton(_retryBtn, WpfButtonKind.Primary, padX: 18, fontSize: 12, font: GodotFonts.Bold);
            GodotStyleFactory.ApplyWpfButton(_disarmBtn, WpfButtonKind.Secondary, padX: 14, fontSize: 12, font: GodotFonts.Bold);
            ApplyFixedFontColor(_disarmBtn, WpfColors.AccentWarning);
            GodotStyleFactory.ApplyWpfButton(_locateAndCopyBtn, WpfButtonKind.Primary, padX: 16, fontSize: 13, font: GodotFonts.Bold);
            SoftenLocateButton();
            GodotStyleFactory.ApplyWpfButton(_directApplyBtn, WpfButtonKind.Secondary, padX: 12, fontSize: 12, font: GodotFonts.Bold);
            // Clear first so ApplySeal re-adds the seal and its colours follow the new font colours;
            // no mutation yet keeps the seal, a hold or a seal-less action (Delete/Create File) keeps none.
            _directApplyBtn.Icon = null;
            if (_subscribedMutation == null) LineIconTextures.SetButtonIcon(_directApplyBtn, LineIcons.WaxSeal);
            else if (!_subscribedMutation.IsHoldingApply) GodotDirectApplyButton.ApplySeal(_directApplyBtn, _subscribedMutation);
            _directApplyProgressFill.Color = WpfColors.HoldProgressFill;
            GodotStyleFactory.ApplyWpfButton(_moreActionsBtn, WpfButtonKind.Overflow, padX: 0, cornerRadius: 4, fontSize: 16, font: GodotFonts.Bold);
            GodotStyleFactory.ApplyPopupMenuStyle(_moreActionsPopup);
        }
    }

    /// <summary>
    /// Arm &amp; Locate takes the graph cards' soft primary on a light theme (a pale blue tint, dark blue text); its
    /// "[Space]" and label follow, as they are drawn over the button. A dark theme keeps the solid primary, white text.
    /// </summary>
    private void SoftenLocateButton()
    {
        StagingGraphStyleKit.SoftenPrimaryOnLight(_locateAndCopyBtn);
        if (_locate == null) return;
        var text = WpfColors.IsLightTheme
            ? StagingGraphStyleKit.SoftPrimary(WpfColors.PrimaryButtonBackground, WpfColors.PrimaryButtonPressed).Text
            : WpfColors.PrimaryButtonForeground;
        _locate.Lead.AddThemeColorOverride("font_color", new Color(text, 0.85f));
        _locate.Main.AddThemeColorOverride("font_color", text);
    }

    private void StyleContextToggle()
    {
        var normal = GodotStyleFactory.CreateBox(
            ContextToggleBackground, WpfColors.BorderSubtle, cornerRadius: 4, padX: 8, padY: 3);
        var expanded = GodotStyleFactory.CreateBox(
            ContextToggleBackground, WpfColors.AccentPrimary, cornerRadius: 4, padX: 8, padY: 3);
        _contextToggleBtn.AddThemeStyleboxOverride("normal", normal);
        _contextToggleBtn.AddThemeStyleboxOverride("hover", normal);
        _contextToggleBtn.AddThemeStyleboxOverride("pressed", expanded);
        _contextToggleBtn.AddThemeStyleboxOverride("hover_pressed", expanded);
        _contextToggleBtn.MouseDefaultCursorShape = CursorShape.PointingHand;

        _contextToggle = new GodotKeycapButton(
            _contextToggleBtn,
            "⌖ Context ", // a surveyor's sighting mark: where this change sits in the architecture
            WpfColors.AccentLight,
            leadFontSize: 11,
            WpfColors.TextMuted,
            mainFontSize: 10,
            padX: 8,
            leadFont: GodotFonts.Bold);
        _contextToggle.SetText("▾");
        _contextToggleBtn.Pressed += OnContextTogglePressed;
        _vfxTeardowns.Add(GodotVfxHelper.AttachButtonJuice(_contextToggleBtn));
    }
}
