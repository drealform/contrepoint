using Godot;
using WonderBuild.Brain.Godot.Effects;
using WonderBuild.Brain.Godot.Themes;
using WonderBuild.Presentation.Common;

namespace WonderBuild.Brain.Godot.Views;

/// <summary>Tab titles, icons and modal chrome/theme styling.</summary>
public partial class SettingsModalViewNode : Control
{
    private void SetTabTitles()
    {
        SetTabTitle("General & UI", "General", "Settings.GeneralTab", SettingsTabIcons.General);
        SetTabTitle("Agent Profiles", "Models", "Settings.ModelsTab", SettingsTabIcons.Models);
        SetTabTitle("Pipeline", "Pipeline", "Settings.PipelineTab", SettingsTabIcons.Pipeline);
        SetTabTitle("Workspace AST", "Workspace", "Settings.WorkspaceTab", SettingsTabIcons.Workspace);
        SetTabTitle("Appearance", "Appearance", "Settings.AppearanceTab", SettingsTabIcons.Appearance);
        SetTabTitle("Audio", "Audio & Notifications", "Settings.AudioTab", SettingsTabIcons.Audio);
        SetTabTitle("Licence", "Licence", "Settings.LicenceTab", SettingsTabIcons.Licence);
        SetTabTitle("WhatsNew", "What's new", "Settings.WhatsNewTab", SettingsTabIcons.WhatsNew);
        SetTabTitle("About", "About", "Settings.AboutTab", SettingsTabIcons.About);
    }

    private void SetTabTitle(string pageName, string title, string automationId, string iconPathData)
    {
        var page = _tabs.GetNode<Control>(pageName);
        int index = _tabs.GetTabIdxFromControl(page);
        _tabs.SetTabTitle(index, title);
        _tabs.SetTabMetadata(index, automationId);
        _tabs.SetTabIcon(index, CreateTabIcon(iconPathData));
    }

    // Rendered white at twice the size, so it stays sharp when scaled; the tab colours it per state (ApplyTabTheme).
    private static Texture2D CreateTabIcon(string pathData)
    {
        var image = new Image();
        var error = image.LoadSvgFromString(SettingsTabIcons.ToSvg(pathData, "#FFFFFF"), 2f);
        return error == Error.Ok ? ImageTexture.CreateFromImage(image) : new PlaceholderTexture2D();
    }

    /// <summary>Puts the tab's line-art icon before a section header label, in the label's own colour.</summary>
    private void AddSectionHeaderIcon(string labelPath, string iconPathData)
    {
        var label = GetNode<Label>(labelPath);
        var parent = label.GetParent();
        int index = label.GetIndex();
        var row = new HBoxContainer { Name = label.Name + "Row" };
        row.AddThemeConstantOverride("separation", 8);
        parent.AddChild(row);
        parent.MoveChild(row, index);
        label.Reparent(row);

        var icon = new TextureRect
        {
            Texture = CreateTabIcon(iconPathData),
            CustomMinimumSize = new Vector2((float)SettingsTabIcons.Size, (float)SettingsTabIcons.Size),
            ExpandMode = TextureRect.ExpandModeEnum.IgnoreSize,
            StretchMode = TextureRect.StretchModeEnum.KeepAspectCentered,
            SizeFlagsVertical = SizeFlags.ShrinkCenter,
            SelfModulate = label.GetThemeColor("font_color")
        };
        row.AddChild(icon);
        row.MoveChild(icon, 0);
    }

    private void ApplyModalChromeTheme()
    {
        bool light = WpfColors.IsLightTheme;
        Color cardBg = GodotStyleFactory.ParseHex(_palette.CardBackgroundHex);
        Color cardBorder = GodotStyleFactory.ParseHex(_palette.CardBorderColorHex);
        Color accent = GodotStyleFactory.ParseHex(_palette.PrimaryAccentHex);

        _modalCard.AddThemeStyleboxOverride("panel", GodotStyleFactory.CreateBox(
            WpfColors.SurfaceBackground,
            WpfColors.BorderMuted,
            8, 20, 16, 2));
        _modalCard.Theme = BuildModalControlsTheme();

        if (GetNodeOrNull<PanelContainer>("OuterMargin/ModalCard/RootVBox/Tabs/Workspace AST/HeaderCard") is { } wsHeaderCard)
        {
            wsHeaderCard.AddThemeStyleboxOverride("panel", GodotStyleFactory.CreateBadgeStyle(cardBg, cardBorder, 4, 14, 12));
        }

        if (GetNodeOrNull<PanelContainer>("OuterMargin/ModalCard/RootVBox/Tabs/Workspace AST/WorkspaceScroll/WorkspaceBody/ScopesHeaderCard") is { } scopesHeaderCard)
        {
            scopesHeaderCard.AddThemeStyleboxOverride("panel", GodotStyleFactory.CreateBadgeStyle(cardBg, cardBorder, 4, 14, 12));
        }

        if (GetNodeOrNull<PanelContainer>("OuterMargin/ModalCard/RootVBox/Tabs/Workspace AST/WorkspaceScroll/WorkspaceBody/LimitsCard") is { } limitsCard)
        {
            limitsCard.AddThemeStyleboxOverride("panel", GodotStyleFactory.CreateBadgeStyle(cardBg, cardBorder, 4, 14, 12));
        }

        if (GetNodeOrNull<PanelContainer>("OuterMargin/ModalCard/RootVBox/Tabs/About/AboutRoot/ManifestoCard") is { } manifestoCard)
        {
            var manifestoStyle = new StyleBoxFlat
            {
                BgColor = cardBg,
                BorderColor = accent,
                BorderWidthLeft = 2,
                CornerRadiusTopRight = 4,
                CornerRadiusBottomRight = 4,
                ContentMarginLeft = 16,
                ContentMarginRight = 16,
                ContentMarginTop = 14,
                ContentMarginBottom = 14
            };
            manifestoCard.AddThemeStyleboxOverride("panel", manifestoStyle);
        }

        SetLabelColor("OuterMargin/ModalCard/RootVBox/TitleLabel", accent);
        SetLabelColor("OuterMargin/ModalCard/RootVBox/Tabs/Audio/AudioRoot/AudioSectionLabelRow/AudioSectionLabel", accent);
        SetLabelColor("OuterMargin/ModalCard/RootVBox/Tabs/About/AboutRoot/TaglineLabel", accent);

        SetLabelColor("OuterMargin/ModalCard/RootVBox/Tabs/About/AboutRoot/BrandTitleLabel", WpfColors.TextBright);
        _whatsNewTitle.AddThemeColorOverride("font_color", WpfColors.TextBright);
        SetLabelColor("OuterMargin/ModalCard/RootVBox/Tabs/About/AboutRoot/ManifestoCard/ManifestoVBox/ManifestoTitleLabel", WpfColors.TextBright);
        SetLabelColor("OuterMargin/ModalCard/RootVBox/Tabs/About/AboutRoot/LibsHeader", WpfColors.TextBright);
        SetLabelColor("OuterMargin/ModalCard/RootVBox/Tabs/Workspace AST/HeaderCard/HeaderBox/TitleRow/TitleLabel", WpfColors.TextBright);
        SetLabelColor("OuterMargin/ModalCard/RootVBox/Tabs/Workspace AST/WorkspaceScroll/WorkspaceBody/ExclusionsTitleLabel", WpfColors.TextBright);
        SetLabelColor("OuterMargin/ModalCard/RootVBox/Tabs/Workspace AST/WorkspaceScroll/WorkspaceBody/ScopesHeaderCard/ScopesHeaderBox/ScopesTopRow/ScopesTitleVBox/ScopesTitleLabel", WpfColors.TextBright);

        SetLabelColor("OuterMargin/ModalCard/RootVBox/Tabs/About/AboutRoot/Body", WpfColors.TextPrimary);
        _whatsNewText.AddThemeColorOverride("font_color", WpfColors.TextPrimary);
        SetLabelColor("OuterMargin/ModalCard/RootVBox/Tabs/About/AboutRoot/ManifestoCard/ManifestoVBox/ManifestoSummaryLabel", WpfColors.TextPrimary);
        SetLabelColor("OuterMargin/ModalCard/RootVBox/Tabs/Workspace AST/HeaderCard/HeaderBox/WorkspaceRow/Label", WpfColors.TextPrimary);
        SetLabelColor("OuterMargin/ModalCard/RootVBox/Tabs/Workspace AST/WorkspaceScroll/WorkspaceBody/LimitsCard/LimitsBox/ThresholdRow/Label", WpfColors.TextPrimary);

        SetLabelColor("OuterMargin/ModalCard/RootVBox/Tabs/About/AboutRoot/DisclaimerLabel", WpfColors.TextMuted);
        SetLabelColor("OuterMargin/ModalCard/RootVBox/Tabs/About/AboutRoot/LicenceLabel", WpfColors.TextMuted);
        SetLabelColor(ApiKeyNotePath, WpfColors.TextMuted);
        SetLabelColor("OuterMargin/ModalCard/RootVBox/Tabs/About/AboutRoot/LibsSubtitle", WpfColors.TextMuted);
        SetLabelColor("OuterMargin/ModalCard/RootVBox/Tabs/Workspace AST/HeaderCard/HeaderBox/DescLabel", WpfColors.TextMuted);
        SetLabelColor("OuterMargin/ModalCard/RootVBox/Tabs/Workspace AST/WorkspaceScroll/WorkspaceBody/LimitsCard/LimitsBox/ThresholdHintLabel", WpfColors.TextMuted);
        SetLabelColor("OuterMargin/ModalCard/RootVBox/Tabs/Workspace AST/WorkspaceScroll/WorkspaceBody/ScopesHeaderCard/ScopesHeaderBox/ScopesTopRow/ScopesTitleVBox/ScopesDescLabel", WpfColors.TextMuted);

        SetLabelColor("OuterMargin/ModalCard/RootVBox/Tabs/Workspace AST/HeaderCard/HeaderBox/TitleRow/AstTokenEstimateLabel", WpfColors.AccentSuccess);
        SetLabelColor("OuterMargin/ModalCard/RootVBox/Tabs/Workspace AST/HeaderCard/HeaderBox/WorkspacePathLabel", WpfColors.AccentSuccess);
        // The Workspace tab's labels built in code (SettingsModalViewNode.Workspace.cs), in the colors they were built with.
        if (_foldFoldersLabel != null && GodotObject.IsInstanceValid(_foldFoldersLabel)) _foldFoldersLabel.AddThemeColorOverride("font_color", WpfColors.TextPrimary);
        if (_foldFoldersHint != null && GodotObject.IsInstanceValid(_foldFoldersHint)) _foldFoldersHint.AddThemeColorOverride("font_color", WpfColors.TextMuted);
        if (_repositoryChoiceLabel != null && GodotObject.IsInstanceValid(_repositoryChoiceLabel)) _repositoryChoiceLabel.AddThemeColorOverride("font_color", WpfColors.TextMuted);
        StyleKnowledgeSection();
        if (_usageGapChoiceLabel != null && GodotObject.IsInstanceValid(_usageGapChoiceLabel)) _usageGapChoiceLabel.AddThemeColorOverride("font_color", WpfColors.TextMuted);

        if (GetNodeOrNull<TextureRect>("OuterMargin/ModalCard/RootVBox/Tabs/Audio/AudioRoot/AudioSectionLabelRow") is null &&
            GetNodeOrNull<HBoxContainer>("OuterMargin/ModalCard/RootVBox/Tabs/Audio/AudioRoot/AudioSectionLabelRow") is { } audioRow)
        {
            foreach (Node child in audioRow.GetChildren())
            {
                if (child is TextureRect icon)
                {
                    icon.SelfModulate = accent;
                }
            }
        }

        if (GetNodeOrNull<VBoxContainer>("OuterMargin/ModalCard/RootVBox/Tabs/Agent Profiles/RightScroll/RightCol") is { } rightCol)
        {
            foreach (Node rowNode in rightCol.GetChildren())
            {
                if (rowNode is HBoxContainer row)
                {
                    foreach (Node cell in row.GetChildren())
                    {
                        if (cell is Label lbl)
                        {
                            lbl.AddThemeColorOverride("font_color", WpfColors.TextPrimary);
                        }
                    }
                }
            }
        }

        ReStyleStaticButton(_setActiveProfileBtn, light ? "#FEF3C7" : "#2D2412", light ? "#D97706" : "#D4AF37", light ? "#92400E" : "#FFE082");
        ReStyleStaticButton(_addProfileBtn, light ? "#E0F2FE" : "#1B2434", light ? "#0284C7" : "#38BDF8", light ? "#0369A1" : "#E6EDF3");
        ReStyleStaticButton(_deleteProfileBtn, light ? "#FEE2E2" : "#331D21", light ? "#DC2626" : "#8A2525", light ? "#991B1B" : "#FFA4A4");
        if (_benchmarkProfileBtn != null && GodotObject.IsInstanceValid(_benchmarkProfileBtn))
        {
            ReStyleStaticButton(_benchmarkProfileBtn, light ? "#F0FDFA" : "#141A24", light ? "#0F766E" : "#4EC9B0", light ? "#0F766E" : "#E6EDF3");
        }
        if (_quickAddProfileBtn != null && GodotObject.IsInstanceValid(_quickAddProfileBtn))
        {
            ReStyleStaticButton(_quickAddProfileBtn, light ? "#E0F2FE" : "#1B2434", light ? "#0284C7" : "#38BDF8", light ? "#0369A1" : "#E6EDF3");
        }
        ReStyleStaticButton(_addExclusionBtn, light ? "#E0F2FE" : "#1B2434", light ? "#0284C7" : "#38BDF8", light ? "#0369A1" : "#E6EDF3");
        ReStyleStaticButton(_browseFileBtn, light ? "#F0FDFA" : "#141A24", light ? "#0F766E" : "#4EC9B0", light ? "#0F766E" : "#E6EDF3");
        ReStyleStaticButton(_browseFolderBtn, light ? "#F0FDFA" : "#141A24", light ? "#0F766E" : "#4EC9B0", light ? "#0F766E" : "#E6EDF3");
        ReStyleStaticButton(_resetWorkspaceDefaultsBtn, light ? "#F1F5F9" : "#252932", light ? "#94A3B8" : "#6E7681", light ? "#334155" : "#CBD5E1");
        if (_resetRepositoryChoiceBtn != null && GodotObject.IsInstanceValid(_resetRepositoryChoiceBtn))
        {
            ReStyleStaticButton(_resetRepositoryChoiceBtn, light ? "#F1F5F9" : "#252932", light ? "#94A3B8" : "#6E7681", light ? "#334155" : "#CBD5E1");
        }
        if (_resetUsageGapChoiceBtn != null && GodotObject.IsInstanceValid(_resetUsageGapChoiceBtn))
        {
            ReStyleStaticButton(_resetUsageGapChoiceBtn, light ? "#F1F5F9" : "#252932", light ? "#94A3B8" : "#6E7681", light ? "#334155" : "#CBD5E1");
        }
        ReStyleStaticButton(_autoDetectScopesBtn, light ? "#F0FDFA" : "#141A24", light ? "#0F766E" : "#4EC9B0", light ? "#0F766E" : "#E6EDF3");
        ReStyleStaticButton(_browseScopeFolderBtn, light ? "#F0FDFA" : "#141A24", light ? "#0F766E" : "#4EC9B0", light ? "#0F766E" : "#E6EDF3");
        ApplyWorkspaceButtonIcons();
        ReStyleStaticButton(_addScopeBtn, light ? "#E0F2FE" : "#1B2434", light ? "#0284C7" : "#38BDF8", light ? "#0369A1" : "#E6EDF3");
        ReStyleStaticButton(_cancelScopeEditBtn, light ? "#F1F5F9" : "#252932", light ? "#94A3B8" : "#6E7681", light ? "#334155" : "#CBD5E1");
        ReStyleStaticButton(_resetDefaultsBtn, light ? "#F1F5F9" : "#252932", light ? "#94A3B8" : "#6E7681", light ? "#334155" : "#CBD5E1");
        ReStyleStaticButton(_cancelBtn, light ? "#FEE2E2" : "#26181A", light ? "#DC2626" : "#E06C75", light ? "#991B1B" : "#FFB4BA");
        ReStyleStaticButton(_saveBtn, light ? "#DCFCE7" : "#1E4620", light ? "#15803D" : "#4EC9B0", light ? "#166534" : "#A5D6A7");
    }

    private void SetLabelColor(string path, Color color)
    {
        if (GetNodeOrNull<Label>(path) is { } label)
        {
            label.AddThemeColorOverride("font_color", color);
        }
    }

    /// <summary>Line icons on the workspace browse and scan buttons, in their current text colours (re-run after styling).</summary>
    private void ApplyWorkspaceButtonIcons()
    {
        LineIconTextures.SetButtonIcon(_browseFileBtn, LineIcons.ScrollCase);
        LineIconTextures.SetButtonIcon(_browseFolderBtn, LineIcons.ScrollCase);
        LineIconTextures.SetButtonIcon(_browseScopeFolderBtn, LineIcons.ScrollCase);
        LineIconTextures.SetButtonIcon(_autoDetectScopesBtn, LineIcons.Telescope);
    }

    private static void ReStyleStaticButton(Button btn, string bgHex, string borderHex, string textHex)
    {
        GodotStyleFactory.ApplyButtonTheme(
            btn,
            GodotStyleFactory.ParseHex(bgHex),
            GodotStyleFactory.ParseHex(borderHex),
            GodotStyleFactory.ParseHex(textHex),
            cornerRadius: 4,
            padX: 10,
            padY: 4);
    }

    private static Theme BuildModalControlsTheme()
    {
        var theme = new Theme();

        var inputNormal = GodotStyleFactory.CreateBox(WpfColors.PanelBackground, WpfColors.BorderMuted, 4, 8, 4, 1);
        var inputFocus = GodotStyleFactory.CreateBox(WpfColors.PanelBackground, WpfColors.AccentPrimary, 4, 8, 4, 1);
        var inputReadOnly = GodotStyleFactory.CreateBox(WpfColors.ControlDarkBackground, WpfColors.BorderSubtle, 4, 8, 4, 1);
        theme.SetStylebox("normal", "LineEdit", inputNormal);
        theme.SetStylebox("focus", "LineEdit", inputFocus);
        theme.SetStylebox("read_only", "LineEdit", inputReadOnly);
        theme.SetColor("font_color", "LineEdit", WpfColors.TextBright);
        theme.SetColor("font_uneditable_color", "LineEdit", WpfColors.TextSecondary);
        theme.SetColor("font_placeholder_color", "LineEdit", WpfColors.TextMuted);
        theme.SetColor("caret_color", "LineEdit", WpfColors.AccentPrimary);
        theme.SetColor("selection_color", "LineEdit", new Color(WpfColors.AccentPrimary, 0.25f));
        theme.SetColor("font_selected_color", "LineEdit", WpfColors.TextBright);

        var optNormal = GodotStyleFactory.CreateBox(WpfColors.SecondaryButtonBackground, WpfColors.BorderMuted, 4, 10, 4, 1);
        var optHover = GodotStyleFactory.CreateBox(WpfColors.SecondaryButtonHover, WpfColors.AccentPrimary, 4, 10, 4, 1);
        var optPressed = GodotStyleFactory.CreateBox(WpfColors.SecondaryButtonPressed, WpfColors.AccentPrimary, 4, 10, 4, 1);
        var optDisabled = GodotStyleFactory.CreateBox(WpfColors.ControlDarkBackground, WpfColors.BorderSubtle, 4, 10, 4, 1);
        theme.SetStylebox("normal", "OptionButton", optNormal);
        theme.SetStylebox("hover", "OptionButton", optHover);
        theme.SetStylebox("pressed", "OptionButton", optPressed);
        theme.SetStylebox("disabled", "OptionButton", optDisabled);
        theme.SetStylebox("focus", "OptionButton", optHover);
        theme.SetColor("font_color", "OptionButton", WpfColors.TextPrimary);
        theme.SetColor("font_hover_color", "OptionButton", WpfColors.TextBright);
        theme.SetColor("font_pressed_color", "OptionButton", WpfColors.TextBright);
        theme.SetColor("font_focus_color", "OptionButton", WpfColors.TextBright);
        theme.SetColor("font_disabled_color", "OptionButton", WpfColors.TextDisabled);

        var popupPanel = GodotStyleFactory.CreateBox(WpfColors.PanelBackground, WpfColors.BorderMuted, 6, 6, 6, 1);
        popupPanel.ShadowColor = new Color(0f, 0f, 0f, WpfColors.IsLightTheme ? 0.16f : 0.45f);
        popupPanel.ShadowSize = 8;
        var popupHover = GodotStyleFactory.CreateBox(WpfColors.SecondaryButtonHover, WpfColors.AccentPrimary, 4, 6, 4, 1);
        theme.SetStylebox("panel", "PopupMenu", popupPanel);
        theme.SetStylebox("hover", "PopupMenu", popupHover);
        theme.SetColor("font_color", "PopupMenu", WpfColors.TextPrimary);
        theme.SetColor("font_hover_color", "PopupMenu", WpfColors.TextBright);
        theme.SetColor("font_disabled_color", "PopupMenu", WpfColors.TextMuted);
        theme.SetColor("font_Accelerator_color", "PopupMenu", WpfColors.TextMuted);

        theme.SetColor("font_color", "CheckBox", WpfColors.TextPrimary);
        theme.SetColor("font_hover_color", "CheckBox", WpfColors.TextBright);
        theme.SetColor("font_pressed_color", "CheckBox", WpfColors.TextBright);
        theme.SetColor("font_hover_pressed_color", "CheckBox", WpfColors.TextBright);
        theme.SetColor("font_focus_color", "CheckBox", WpfColors.TextBright);
        theme.SetColor("font_disabled_color", "CheckBox", WpfColors.TextDisabled);
        GodotCheckBoxIcons.ApplyTo(theme);

        return theme;
    }

    private void ApplyTabTheme()
    {
        var transparent = new Color(0f, 0f, 0f, 0f);
        var selected = GodotStyleFactory.CreateBadgeStyle(GodotStyleFactory.ParseHex(_palette.CardBackgroundHex), GodotStyleFactory.ParseHex(_palette.PrimaryAccentHex), cornerRadius: 0, padX: 14, padY: 6);
        selected.BorderWidthLeft = 0;
        selected.BorderWidthTop = 0;
        selected.BorderWidthRight = 0;
        selected.BorderWidthBottom = 2;

        var hovered = GodotStyleFactory.CreateBadgeStyle(GodotStyleFactory.ParseHex(_palette.CardHeaderBackgroundHex), transparent, cornerRadius: 0, padX: 14, padY: 6);
        var unselected = GodotStyleFactory.CreateBadgeStyle(transparent, transparent, cornerRadius: 0, padX: 14, padY: 6);
        var panelStyle = new StyleBoxFlat
        {
            BgColor = WpfColors.PanelBackground,
            BorderColor = WpfColors.BorderSubtle,
            BorderWidthLeft = 1,
            BorderWidthTop = 1,
            BorderWidthRight = 1,
            BorderWidthBottom = 1,
            CornerRadiusBottomLeft = 6,
            CornerRadiusBottomRight = 6,
            ContentMarginLeft = 14,
            ContentMarginRight = 14,
            ContentMarginTop = 14,
            ContentMarginBottom = 14
        };

        _tabs.AddThemeStyleboxOverride("panel", panelStyle);
        _tabs.AddThemeStyleboxOverride("tabbar_background", new StyleBoxEmpty());
        _tabs.AddThemeStyleboxOverride("tab_focus", new StyleBoxEmpty());
        _tabs.AddThemeStyleboxOverride("tab_selected", selected);
        _tabs.AddThemeStyleboxOverride("tab_hovered", hovered);
        _tabs.AddThemeStyleboxOverride("tab_unselected", unselected);
        _tabs.AddThemeColorOverride("font_selected_color", GodotStyleFactory.ParseHex(_palette.PrimaryTextHex));
        _tabs.AddThemeColorOverride("font_hovered_color", GodotStyleFactory.ParseHex(_palette.SecondaryTextHex));
        _tabs.AddThemeColorOverride("font_unselected_color", GodotStyleFactory.ParseHex(_palette.MutedTextHex));
        // The icons (white line art) take the same colour as the tab's text in each state.
        _tabs.AddThemeColorOverride("icon_selected_color", GodotStyleFactory.ParseHex(_palette.PrimaryTextHex));
        _tabs.AddThemeColorOverride("icon_hovered_color", GodotStyleFactory.ParseHex(_palette.SecondaryTextHex));
        _tabs.AddThemeColorOverride("icon_unselected_color", GodotStyleFactory.ParseHex(_palette.MutedTextHex));
        _tabs.AddThemeConstantOverride("icon_max_width", (int)SettingsTabIcons.Size);
        _tabs.AddThemeConstantOverride("icon_separation", 8);
        _tabs.SetAppFontSize(13);
    }

    private void StyleStaticButton(Button btn, string bgHex, string borderHex, string textHex)
    {
        GodotStyleFactory.ApplyButtonTheme(
            btn,
            GodotStyleFactory.ParseHex(bgHex),
            GodotStyleFactory.ParseHex(borderHex),
            GodotStyleFactory.ParseHex(textHex),
            cornerRadius: 4,
            padX: 10,
            padY: 4);
        _uiTeardowns.Add(GodotVfxHelper.AttachButtonJuice(btn));
    }
}
