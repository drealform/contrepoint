using WonderBuild.Brain.Godot.Views.Components;
using System.Collections.Generic;
using System.ComponentModel;
using System.Threading.Tasks;
using System.Windows.Input;
using Godot;
using WonderBuild.Brain.Godot.Effects;
using WonderBuild.Brain.Godot.Themes;
using WonderBuild.Core.Configuration;
using WonderBuild.Presentation.Common;
using WonderBuild.Presentation.Staging.ViewModels.Manuscript;

namespace WonderBuild.Brain.Godot.Views;

/// <summary>Chrome of the linear manuscript view: exported-node wiring, theme styling and button styles.</summary>
public partial class LinearManuscriptViewNode
{
    private void ValidateAndWireExportedNodes()
    {
        ArgumentNullException.ThrowIfNull(_navConsultationBtn);
        ArgumentNullException.ThrowIfNull(_navPlanRootBtn);
        ArgumentNullException.ThrowIfNull(_navDefenseBtn);
        ArgumentNullException.ThrowIfNull(_navAlternativesBtn);
        ArgumentNullException.ThrowIfNull(_navMutationsBtn);
        ArgumentNullException.ThrowIfNull(_zoomOutBtn);
        ArgumentNullException.ThrowIfNull(_zoomResetBtn);
        ArgumentNullException.ThrowIfNull(_zoomInBtn);
        ArgumentNullException.ThrowIfNull(_mutationPillsRow);
        ArgumentNullException.ThrowIfNull(_scrollContainer);
        ArgumentNullException.ThrowIfNull(_codexBody);
        ArgumentNullException.ThrowIfNull(_secConsultation);
        ArgumentNullException.ThrowIfNull(_secPlanRoot);
        ArgumentNullException.ThrowIfNull(_secDefense);
        ArgumentNullException.ThrowIfNull(_secAlternatives);
        ArgumentNullException.ThrowIfNull(_secMutations);
        ArgumentNullException.ThrowIfNull(_emptyStatePanel);

        _contentMargin = _codexBody.GetParent() as MarginContainer
            ?? throw new InvalidOperationException("LinearManuscriptView: CodexBody must be parented to a MarginContainer.");
        _headerPanel = GetNode<PanelContainer>("HeaderPanel");
        _headerTitleLabel = GetNode<Label>("HeaderPanel/HeaderRow/TitleLabel");
        _headerTitleLabel.AddThemeFontOverride("font", GodotFonts.Bold);

        _scrollContainer.AddThemeStyleboxOverride("panel", new StyleBoxEmpty());
        _scrollContainer.Resized += OnScrollContainerResized;
        _scrollContainer.GuiInput += OnScrollContainerGuiInput;

        WireButton(_navConsultationBtn, OnNavConsultationPressed);
        WireButton(_navPlanRootBtn, OnNavPlanRootPressed);
        WireButton(_navDefenseBtn, OnNavDefensePressed);
        WireButton(_navAlternativesBtn, OnNavAlternativesPressed);
        WireButton(_navMutationsBtn, OnNavMutationsPressed);

        _zoomResetBtn.Text = FormatZoomPercent(_zoomScale);
        _zoomResetBtn.AddThemeFontOverride("font", GodotFonts.Mono);
        _zoomOutBtn.Pressed += OnZoomOutPressed;
        _zoomResetBtn.Pressed += OnZoomResetPressed;
        _zoomInBtn.Pressed += OnZoomInPressed;

        _headerTitleLabel.CustomMinimumSize = Vector2.Zero;
        if (_mutationPillsRow.GetParent() is Control pillsScroll)
        {
            pillsScroll.CustomMinimumSize = new Vector2(0, 28);
            pillsScroll.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        }
        if (_headerTitleLabel.GetParent() is HBoxContainer headerRow)
        {
            if (headerRow.GetNodeOrNull<Control>("Spacer") is { } headerSpacer)
            {
                headerSpacer.SizeFlagsHorizontal = SizeFlags.ShrinkBegin;
            }
            int start = _navConsultationBtn.GetIndex();
            int end = _zoomOutBtn.GetParent().GetParent().GetIndex();
            if (end > start)
            {
                ClipHorizontalContainer.WrapRowSlice(headerRow, start, end - start, "HeaderNavClip");
            }
        }
        if (_emptyStatePanel.GetNodeOrNull<Label>("VBox/Title") is { } emptyTitle)
        {
            emptyTitle.AutowrapMode = TextServer.AutowrapMode.WordSmart;
        }
        if (_emptyStatePanel.GetNodeOrNull<Label>("VBox/Subtitle") is { } emptySubtitle)
        {
            emptySubtitle.AutowrapMode = TextServer.AutowrapMode.WordSmart;
        }
    }

    private void WireButton(Button btn, Action onPressed)
    {
        btn.Pressed += onPressed;
        _uiTeardowns.Add(GodotVfxHelper.AttachButtonJuice(btn));
    }

    private void ApplyChromeTheme(CelestialGraphTheme theme)
    {
        _appliedTheme = theme;
        _palette = CelestialThemePalette.Get(theme);

        var accent = GodotStyleFactory.ParseHex(_palette.PrimaryAccentHex);
        _gridBackgroundColor = GodotStyleFactory.ParseHex(_palette.CanvasBackgroundHex);
        _gridLineColor = new Color(accent.R, accent.G, accent.B, 0.10f);
        _gridRingColor = new Color(accent.R, accent.G, accent.B, 0.063f);
        _gridStarColor = new Color(accent.R, accent.G, accent.B, 0.145f);
        QueueRedraw();

        var headerStyle = new StyleBoxFlat
        {
            BgColor = GodotStyleFactory.ParseHex(_palette.CardBackgroundHex),
            BorderColor = BrassDark(),
            BorderWidthBottom = 1,
            ContentMarginLeft = 16,
            ContentMarginRight = 16,
            ContentMarginTop = 6,
            ContentMarginBottom = 6
        };
        _headerPanel.AddThemeStyleboxOverride("panel", headerStyle);
        _headerTitleLabel.AddThemeColorOverride("font_color", accent);

        var brushes = StagingGraphBrushSet.Get(theme);
        if (_zoomOutBtn.GetParent()?.GetParent() is PanelContainer zoomCluster)
        {
            zoomCluster.AddThemeStyleboxOverride("panel",
                GodotStyleFactory.CreateBox(brushes.SextantHudBackground, brushes.SextantHudBorder, 4, 4, 2));
        }
        foreach (var zoomBtn in new[] { _zoomOutBtn, _zoomResetBtn, _zoomInBtn })
        {
            zoomBtn.AddThemeColorOverride("font_color", brushes.BrassBright);
            zoomBtn.AddThemeColorOverride("font_hover_color", brushes.Starlight);
            zoomBtn.AddThemeColorOverride("font_pressed_color", brushes.Starlight);
        }

        ApplySecondaryDarkButton(_navConsultationBtn, 12);
        ApplySecondaryDarkButton(_navPlanRootBtn, 12);
        ApplySecondaryDarkButton(_navDefenseBtn, 12);
        ApplySecondaryDarkButton(_navAlternativesBtn, 12);
        ApplySecondaryDarkButton(_navMutationsBtn, 12);
        if (_navShownPlanBtn != null)
        {
            ApplyPlanNavButton(_navShownPlanBtn);
        }
    }

    private Color BrassDark() => GodotStyleFactory.WithAlpha(_palette.PrimaryAccentHex, 0.42f);

    private Color BrassMuted() => GodotStyleFactory.WithAlpha(_palette.PrimaryAccentHex, 0.66f);

    private Color MutedText() => GodotStyleFactory.ParseHex(_palette.MutedTextHex);

    private static void ApplyPlanNavButton(Button btn)
    {
        Color bg = WpfColors.PlanAccentBackground;
        Color hoverBg = WpfColors.IsLightTheme ? bg.Darkened(0.06f) : bg.Lightened(0.12f);
        Color pressedBg = bg.Darkened(0.15f);
        Color border = WpfColors.PlanAccent;

        btn.AddThemeStyleboxOverride("normal", GodotStyleFactory.CreateBadgeStyle(bg, border, 3, 8, 4));
        btn.AddThemeStyleboxOverride("hover", GodotStyleFactory.CreateBadgeStyle(hoverBg, border, 3, 8, 4));
        btn.AddThemeStyleboxOverride("pressed", GodotStyleFactory.CreateBadgeStyle(pressedBg, border, 3, 8, 4));
        btn.AddThemeStyleboxOverride("focus", new StyleBoxEmpty());
        btn.AddThemeColorOverride("font_color", border);
        btn.AddThemeColorOverride("font_hover_color", border);
        btn.AddThemeColorOverride("font_pressed_color", border);
        btn.AddThemeFontOverride("font", GodotFonts.SemiBold);
        btn.SetAppFontSize(12);
        btn.MouseDefaultCursorShape = CursorShape.PointingHand;
    }

    private void ApplySecondaryDarkButton(Button btn, int baseFontSize)
    {
        btn.AddThemeStyleboxOverride("normal", GodotStyleFactory.CreateBadgeStyle(
            WpfColors.SecondaryButtonBackground, WpfColors.SecondaryButtonBorder, 3, 8, 4));
        btn.AddThemeStyleboxOverride("hover", GodotStyleFactory.CreateBadgeStyle(
            WpfColors.SecondaryButtonHover, WpfColors.AccentPrimary, 3, 8, 4));
        btn.AddThemeStyleboxOverride("pressed", GodotStyleFactory.CreateBadgeStyle(
            WpfColors.SecondaryButtonPressed, WpfColors.AccentPrimary, 3, 8, 4));
        btn.AddThemeStyleboxOverride("disabled", GodotStyleFactory.CreateBadgeStyle(
            WpfColors.ControlDarkDisabled, WpfColors.BorderDark, 3, 8, 4));
        btn.AddThemeStyleboxOverride("focus", new StyleBoxEmpty());
        btn.AddThemeColorOverride("font_color", WpfColors.TextPrimary);
        btn.AddThemeColorOverride("font_hover_color", WpfColors.TextBright);
        btn.AddThemeColorOverride("font_pressed_color", WpfColors.TextBright);
        // Without these Godot's default near-white text shows on a focused button, unreadable on the light theme.
        btn.AddThemeColorOverride("font_focus_color", WpfColors.TextPrimary);
        btn.AddThemeColorOverride("font_hover_pressed_color", WpfColors.TextBright);
        btn.AddThemeColorOverride("font_disabled_color", WpfColors.TextDisabled);
        btn.AddThemeFontOverride("font", GodotFonts.SemiBold);
        btn.SetAppFontSize(baseFontSize);
        btn.MouseDefaultCursorShape = CursorShape.PointingHand;
    }

    private void ApplyPrimaryDarkButton(Button btn, int fontSize)
    {
        btn.AddThemeStyleboxOverride("normal", GodotStyleFactory.CreateBadgeStyle(
            WpfColors.PrimaryButtonBackground, WpfColors.PrimaryButtonBorder, 3, 14, 2));
        btn.AddThemeStyleboxOverride("hover", GodotStyleFactory.CreateBadgeStyle(
            WpfColors.PrimaryButtonHover, WpfColors.PrimaryButtonBorder, 3, 14, 2));
        btn.AddThemeStyleboxOverride("pressed", GodotStyleFactory.CreateBadgeStyle(
            WpfColors.PrimaryButtonPressed, WpfColors.PrimaryButtonBorder, 3, 14, 2));
        btn.AddThemeStyleboxOverride("focus", new StyleBoxEmpty());
        btn.AddThemeColorOverride("font_color", WpfColors.PrimaryButtonForeground);
        btn.AddThemeColorOverride("font_hover_color", WpfColors.PrimaryButtonForeground);
        btn.AddThemeFontOverride("font", GodotFonts.SemiBold);
        btn.SetAppFontSize(fontSize);
        btn.MouseDefaultCursorShape = CursorShape.PointingHand;
    }
}
