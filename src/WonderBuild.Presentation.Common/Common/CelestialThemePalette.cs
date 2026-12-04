using System;
using System.Collections.Generic;
using WonderBuild.Core.Configuration;

namespace WonderBuild.Presentation.Common;

/// <summary>
/// Platform-agnostic color and metric descriptor for a celestial graph theme.
/// </summary>
public sealed record CelestialThemeDescriptor(
    CelestialGraphTheme Theme,
    string DisplayName,
    string CanvasBackgroundHex,
    string GridLineColorHex,
    string CardBackgroundHex,
    string CardHeaderBackgroundHex,
    string CardBorderColorHex,
    string PrimaryAccentHex,
    string SecondaryAccentHex,
    string PrimaryTextHex,
    string SecondaryTextHex,
    string MutedTextHex,
    string EdgeColorHex,
    string EdgeGlowColorHex,
    string SolarCoreGlowHex,
    int CornerRadiusPx,
    int BorderWidthPx);

/// <summary>
/// Central registry of exact color palettes and geometry parameters for the celestial graph themes,
/// shared across WPF and Godot frontends.
/// </summary>
public static class CelestialThemePalette
{
    public static IReadOnlyList<CelestialGraphTheme> DisplayOrder { get; } = Array.AsReadOnly(new[]
    {
        CelestialGraphTheme.CopernicanHeliocentric,
        CelestialGraphTheme.CellariusHarmoniaMacrocosmica,
        CelestialGraphTheme.BrassAstrolabePlanisphere,
        CelestialGraphTheme.RenaissanceCodexDrafting,
        CelestialGraphTheme.AquinasNaturalLaw,
        CelestialGraphTheme.TabulaRasa
    });

    private static readonly Dictionary<CelestialGraphTheme, CelestialThemeDescriptor> Descriptors = new()
    {
        [CelestialGraphTheme.CopernicanHeliocentric] = new CelestialThemeDescriptor(
            Theme: CelestialGraphTheme.CopernicanHeliocentric,
            DisplayName: "Copernican Heliocentric",
            CanvasBackgroundHex: "#0B0E14",
            GridLineColorHex: "#182232",
            CardBackgroundHex: "#111621",
            CardHeaderBackgroundHex: "#161D2B",
            CardBorderColorHex: "#2A384C",
            PrimaryAccentHex: "#D4AF37",
            SecondaryAccentHex: "#4EC9B0",
            PrimaryTextHex: "#E6EDF3",
            SecondaryTextHex: "#9DA7B3",
            MutedTextHex: "#6E7681",
            EdgeColorHex: "#3B506B",
            EdgeGlowColorHex: "#D4AF37",
            SolarCoreGlowHex: "#FFB900",
            CornerRadiusPx: 6,
            BorderWidthPx: 1),

        [CelestialGraphTheme.CellariusHarmoniaMacrocosmica] = new CelestialThemeDescriptor(
            Theme: CelestialGraphTheme.CellariusHarmoniaMacrocosmica,
            DisplayName: "Cellarius Harmonia Macrocosmica",
            CanvasBackgroundHex: "#080D1A",
            GridLineColorHex: "#162447",
            CardBackgroundHex: "#0F172A",
            CardHeaderBackgroundHex: "#172544",
            CardBorderColorHex: "#B8860B",
            PrimaryAccentHex: "#F59E0B",
            SecondaryAccentHex: "#38BDF8",
            PrimaryTextHex: "#F8FAFC",
            SecondaryTextHex: "#CBD5E1",
            MutedTextHex: "#64748B",
            EdgeColorHex: "#2563EB",
            EdgeGlowColorHex: "#F59E0B",
            SolarCoreGlowHex: "#FBBF24",
            CornerRadiusPx: 8,
            BorderWidthPx: 1),

        [CelestialGraphTheme.BrassAstrolabePlanisphere] = new CelestialThemeDescriptor(
            Theme: CelestialGraphTheme.BrassAstrolabePlanisphere,
            DisplayName: "Brass Astrolabe Planisphere",
            CanvasBackgroundHex: "#090B0E",
            GridLineColorHex: "#1F2421",
            CardBackgroundHex: "#12151A",
            CardHeaderBackgroundHex: "#1B2028",
            CardBorderColorHex: "#8B7355",
            PrimaryAccentHex: "#CD950C",
            SecondaryAccentHex: "#20B2AA",
            PrimaryTextHex: "#EAE0C8",
            SecondaryTextHex: "#B8A98A",
            MutedTextHex: "#736B5E",
            EdgeColorHex: "#6E5A3E",
            EdgeGlowColorHex: "#20B2AA",
            SolarCoreGlowHex: "#DAA520",
            CornerRadiusPx: 2,
            BorderWidthPx: 1),

        [CelestialGraphTheme.RenaissanceCodexDrafting] = new CelestialThemeDescriptor(
            Theme: CelestialGraphTheme.RenaissanceCodexDrafting,
            DisplayName: "Spinoza's Conatus",
            CanvasBackgroundHex: "#100D15",
            GridLineColorHex: "#302A39",
            CardBackgroundHex: "#211B29",
            CardHeaderBackgroundHex: "#292231",
            CardBorderColorHex: "#665873",
            PrimaryAccentHex: "#C5DF83",
            SecondaryAccentHex: "#B9AACB",
            PrimaryTextHex: "#E9E4F1",
            SecondaryTextHex: "#C8BFD4",
            MutedTextHex: "#A69AB4",
            EdgeColorHex: "#887995",
            EdgeGlowColorHex: "#D9E8AB",
            SolarCoreGlowHex: "#C5DF83",
            CornerRadiusPx: 5,
            BorderWidthPx: 1),

        [CelestialGraphTheme.AquinasNaturalLaw] = new CelestialThemeDescriptor(
            Theme: CelestialGraphTheme.AquinasNaturalLaw,
            DisplayName: "Aquinas Natural Law",
            CanvasBackgroundHex: "#101010",
            GridLineColorHex: "#292929",
            CardBackgroundHex: "#1E1E1E",
            CardHeaderBackgroundHex: "#272727",
            CardBorderColorHex: "#626262",
            PrimaryAccentHex: "#F2F2F2",
            SecondaryAccentHex: "#C5C5C5",
            PrimaryTextHex: "#EEEEEE",
            SecondaryTextHex: "#C5C5C5",
            MutedTextHex: "#A2A2A2",
            EdgeColorHex: "#858585",
            EdgeGlowColorHex: "#D0D0D0",
            SolarCoreGlowHex: "#F2F2F2",
            CornerRadiusPx: 0,
            BorderWidthPx: 1),

        [CelestialGraphTheme.TabulaRasa] = new CelestialThemeDescriptor(
            Theme: CelestialGraphTheme.TabulaRasa,
            DisplayName: "Tabula Rasa",
            CanvasBackgroundHex: "#F2F4F7",
            GridLineColorHex: "#E2E8F0",
            CardBackgroundHex: "#F8FAFC",
            CardHeaderBackgroundHex: "#F1F5F9",
            CardBorderColorHex: "#CBD5E1",
            PrimaryAccentHex: "#007ACC",
            SecondaryAccentHex: "#0F766E",
            PrimaryTextHex: "#0F172A",
            SecondaryTextHex: "#334155",
            MutedTextHex: "#566479",
            EdgeColorHex: "#94A3B8",
            EdgeGlowColorHex: "#007ACC",
            SolarCoreGlowHex: "#D97706",
            CornerRadiusPx: 4,
            BorderWidthPx: 1)
    };

    public static CelestialThemeDescriptor Get(CelestialGraphTheme theme)
    {
        if (Descriptors.TryGetValue(theme, out var descriptor))
        {
            return descriptor;
        }

        return Descriptors[CelestialGraphTheme.CopernicanHeliocentric];
    }

    /// <summary>
    /// Resolves a ColorCode syntax token scope name (e.g. "Keyword", "ClassName", "String", "Comment")
    /// to its hex color for the specified <see cref="CelestialGraphTheme"/>.
    /// </summary>
    public static string ResolveSyntaxScopeColorHex(
        string? scopeName,
        CelestialGraphTheme theme = CelestialGraphTheme.CopernicanHeliocentric)
    {
        var palette = Get(theme);
        if (string.IsNullOrEmpty(scopeName))
        {
            return palette.PrimaryTextHex;
        }

        var scope = scopeName.ToLowerInvariant();
        if (theme == CelestialGraphTheme.AquinasNaturalLaw)
        {
            return scope switch
            {
                "keyword" or "controlkeyword" or "control keyword" or "sql system function" => "#FFFFFF",
                "comment" or "xmldoccomment" or "xml doc comment" or "xmldoctag" or "xml doc tag" => palette.MutedTextHex,
                "number" or "preprocessorkeyword" or "preprocessor keyword" => "#D6D6D6",
                _ => palette.SecondaryTextHex
            };
        }

        var isLight = theme == CelestialGraphTheme.TabulaRasa;
        return scope switch
        {
            "keyword" or "sql system function" => isLight ? "#0000FF" : "#569CD6",
            "controlkeyword" or "control keyword" => isLight ? "#AF00DB" : "#C586C0",
            "classname" or "class name" or "type" or "xmlelement" or "xml name" or "htmlelementname" or "html element name" => palette.SecondaryAccentHex,
            "string" or "stringverbatim" or "string (c# @ verbatim)" or "xmlattributevalue" or "xml attribute value" or "htmlattributevalue" or "html attribute value" => isLight ? "#A31515" : "#CE9178",
            "comment" or "xmldoccomment" or "xml doc comment" or "xmldoctag" or "xml doc tag" => isLight ? "#008000" : "#6A9955",
            "number" => palette.PrimaryAccentHex,
            "xmlattribute" or "xml attribute" or "htmlattributename" or "html attribute name" => isLight ? "#0451A5" : "#9CDCFE",
            "preprocessorkeyword" or "preprocessor keyword" => isLight ? "#6B21A8" : "#9B9BC8",
            _ => palette.PrimaryTextHex
        };
    }

    /// <summary>
    /// The plan and plan-task colours of <paramref name="theme"/>.
    /// INVARIANT: the values mirror the Plan*Color keys of the WPF Theme*.xaml files.
    /// </summary>
    public static CelestialPlanPalette GetPlanPalette(CelestialGraphTheme theme) => theme switch
    {
        CelestialGraphTheme.CellariusHarmoniaMacrocosmica => new("#C084FC", "#D8B4FE", "#22102E", "#A5B4FC", "#151A33", "#0B0D1F"),
        CelestialGraphTheme.BrassAstrolabePlanisphere => new("#D8B4FE", "#E9D5FF", "#231A2E", "#FBBF24", "#2A2010", "#1A1408"),
        CelestialGraphTheme.RenaissanceCodexDrafting => new("#D4A7EB", "#EDD4FA", "#2B1C36", "#A9B8F5", "#22243B", "#151626"),
        CelestialGraphTheme.AquinasNaturalLaw => new("#F2F2F2", "#FFFFFF", "#303030", "#BDBDBD", "#222222", "#151515"),
        CelestialGraphTheme.TabulaRasa => new("#7E22CE", "#9333EA", "#F3E8FF", "#4F46E5", "#EEF2FF", "#FFFFFF"),
        _ => new(PlanColors.Accent, PlanColors.AccentSoft, PlanColors.AccentBackground, PlanColors.TaskAccent, PlanColors.TaskBackground, PlanColors.TaskNumberText)
    };

    public static CelestialTimelinePalette GetTimelinePalette(CelestialGraphTheme theme) => theme switch
    {
        CelestialGraphTheme.CellariusHarmoniaMacrocosmica => new("#D5DCF2", "#9BCEC2", "#93C5FD", "#F0CA83", "#EEAA9F", "#77D7E9", "#E99F82", "#72D8BF", "#F89292", "#A6ABC2"),
        CelestialGraphTheme.BrassAstrolabePlanisphere => new("#EAE0C8", "#8FCFBF", "#DCB36A", "#F5DC96", "#EBA077", "#9CCAD2", "#E69A83", "#80CCAD", "#F38E82", "#B8A98A"),
        CelestialGraphTheme.RenaissanceCodexDrafting => new("#E9E4F1", "#B5CF75", "#C5DF83", "#D9C290", "#DAA8CB", "#B5D4F0", "#F1A5B8", "#82DFC1", "#F28599", "#A69AB4"),
        CelestialGraphTheme.AquinasNaturalLaw => new("#E0E0E0", "#B4B4B4", "#D8D8D8", "#CBCBCB", "#FFFFFF", "#A8A8A8", "#BDBDBD", "#EAEAEA", "#F5F5F5", "#A2A2A2"),
        CelestialGraphTheme.TabulaRasa => new("#334155", "#0F766E", "#1D4ED8", "#92400E", "#9F1239", "#0369A1", "#9D174D", "#0F766E", "#B91C1C", "#475569"),
        _ => new("#D6DFED", "#4EC9B0", "#69A8E8", "#E5C07B", "#F38A9D", "#7DD3FC", "#F472B6", "#4EC9B0", "#F87171", "#A0AABA")
    };

    /// <summary>
    /// Returns the shared shell/control hex palette for the specified <see cref="CelestialGraphTheme"/>.
    /// </summary>
    public static CelestialShellPalette GetShellPalette(CelestialGraphTheme theme) => theme switch
    {
        CelestialGraphTheme.RenaissanceCodexDrafting => ConatusShellPalette,
        CelestialGraphTheme.AquinasNaturalLaw => AquinasShellPalette,
        CelestialGraphTheme.TabulaRasa => LightShellPalette,
        _ => DarkShellPalette
    };

    private static readonly CelestialShellPalette DarkShellPalette = new(
        IsLight: false,
        CanvasBackgroundHex: "#090C12",
        SurfaceBackgroundHex: "#0E121A",
        PanelBackgroundHex: "#121824",
        ControlDarkBackgroundHex: "#1A2232",
        ControlDarkDisabledHex: "#202632",
        BorderMutedHex: "#353E50",
        BorderDarkHex: "#232B3A",
        BorderSubtleHex: "#2B3446",
        BorderControlHex: "#1C2331",
        TextBrightHex: "#FFFFFF",
        TextPrimaryHex: "#D4D4D4",
        TextSecondaryHex: "#CCCCCC",
        TextMutedHex: "#858585",
        TextDisabledHex: "#656565",
        AccentPrimaryHex: "#007ACC",
        AccentLightHex: "#A6D1F5",
        AccentSuccessHex: "#4EC9B0",
        AccentWarningHex: "#FB923C",
        AccentDangerHex: "#F14C4C",
        PrimaryButtonBackgroundHex: "#0E639C",
        PrimaryButtonForegroundHex: "#FFFFFF",
        PrimaryButtonBorderHex: "#1177BB",
        PrimaryButtonHoverHex: "#1177BB",
        PrimaryButtonPressedHex: "#094771",
        SecondaryButtonBackgroundHex: "#18202E",
        SecondaryButtonBorderHex: "#353E50",
        SecondaryButtonHoverHex: "#222C3F",
        SecondaryButtonPressedHex: "#111722",
        DangerButtonBackgroundHex: "#6A1A1A",
        DangerButtonBorderHex: "#8A2525",
        DangerButtonHoverHex: "#8A2525",
        DangerButtonPressedHex: "#501212",
        ArmedGlowHex: "#00F0FF",
        HoldProgressFillHex: "#554EC9B0");

    private static readonly CelestialShellPalette ConatusShellPalette = DarkShellPalette with
    {
        CanvasBackgroundHex = "#100D15",
        SurfaceBackgroundHex = "#17131E",
        PanelBackgroundHex = "#211B29",
        ControlDarkBackgroundHex = "#2A2234",
        ControlDarkDisabledHex = "#25202E",
        BorderMutedHex = "#665873",
        BorderDarkHex = "#342D3D",
        BorderSubtleHex = "#42384C",
        BorderControlHex = "#30273A",
        TextBrightHex = "#F7F3FA",
        TextPrimaryHex = "#E9E4F1",
        TextSecondaryHex = "#C8BFD4",
        TextMutedHex = "#A69AB4",
        TextDisabledHex = "#80748C",
        AccentPrimaryHex = "#9EB662",
        AccentLightHex = "#D9E8AB",
        AccentSuccessHex = "#69D6B0",
        AccentWarningHex = "#F2B175",
        AccentDangerHex = "#F28599",
        PrimaryButtonBackgroundHex = "#354522",
        PrimaryButtonForegroundHex = "#F7F3FA",
        PrimaryButtonBorderHex = "#819853",
        PrimaryButtonHoverHex = "#45562D",
        PrimaryButtonPressedHex = "#29371B",
        SecondaryButtonBackgroundHex = "#282032",
        SecondaryButtonBorderHex = "#594B68",
        SecondaryButtonHoverHex = "#372C43",
        SecondaryButtonPressedHex = "#21192A",
        DangerButtonBackgroundHex = "#582738",
        DangerButtonBorderHex = "#A45A72",
        DangerButtonHoverHex = "#703449",
        DangerButtonPressedHex = "#421C2B"
    };

    private static readonly CelestialShellPalette AquinasShellPalette = new(
        IsLight: false,
        CanvasBackgroundHex: "#101010",
        SurfaceBackgroundHex: "#171717",
        PanelBackgroundHex: "#1E1E1E",
        ControlDarkBackgroundHex: "#292929",
        ControlDarkDisabledHex: "#212121",
        BorderMutedHex: "#626262",
        BorderDarkHex: "#333333",
        BorderSubtleHex: "#404040",
        BorderControlHex: "#373737",
        TextBrightHex: "#FFFFFF",
        TextPrimaryHex: "#EEEEEE",
        TextSecondaryHex: "#C5C5C5",
        TextMutedHex: "#A2A2A2",
        TextDisabledHex: "#777777",
        AccentPrimaryHex: "#BDBDBD",
        AccentLightHex: "#F2F2F2",
        AccentSuccessHex: "#D4D4D4",
        AccentWarningHex: "#BEBEBE",
        AccentDangerHex: "#F0F0F0",
        PrimaryButtonBackgroundHex: "#383838",
        PrimaryButtonForegroundHex: "#FFFFFF",
        PrimaryButtonBorderHex: "#858585",
        PrimaryButtonHoverHex: "#494949",
        PrimaryButtonPressedHex: "#2E2E2E",
        SecondaryButtonBackgroundHex: "#242424",
        SecondaryButtonBorderHex: "#575757",
        SecondaryButtonHoverHex: "#313131",
        SecondaryButtonPressedHex: "#1B1B1B",
        DangerButtonBackgroundHex: "#333333",
        DangerButtonBorderHex: "#787878",
        DangerButtonHoverHex: "#464646",
        DangerButtonPressedHex: "#252525",
        ArmedGlowHex: "#E8E8E8",
        HoldProgressFillHex: "#55D4D4D4");

    private static readonly CelestialShellPalette LightShellPalette = new(
        IsLight: true,
        CanvasBackgroundHex: "#F2F4F7",
        SurfaceBackgroundHex: "#F8FAFC",
        PanelBackgroundHex: "#F1F5F9",
        ControlDarkBackgroundHex: "#E2E8F0",
        ControlDarkDisabledHex: "#F1F5F9",
        BorderMutedHex: "#CBD5E1",
        BorderDarkHex: "#E2E8F0",
        BorderSubtleHex: "#E2E8F0",
        BorderControlHex: "#CBD5E1",
        TextBrightHex: "#0F172A",
        TextPrimaryHex: "#1E293B",
        TextSecondaryHex: "#475569",
        TextMutedHex: "#566479",
        TextDisabledHex: "#94A3B8",
        AccentPrimaryHex: "#007ACC",
        AccentLightHex: "#0369A1",
        AccentSuccessHex: "#0F766E",
        AccentWarningHex: "#EA580C",
        AccentDangerHex: "#DC2626",
        PrimaryButtonBackgroundHex: "#007ACC",
        PrimaryButtonForegroundHex: "#FFFFFF",
        PrimaryButtonBorderHex: "#005A9E",
        PrimaryButtonHoverHex: "#006BB3",
        PrimaryButtonPressedHex: "#004E8A",
        SecondaryButtonBackgroundHex: "#F1F5F9",
        SecondaryButtonBorderHex: "#CBD5E1",
        SecondaryButtonHoverHex: "#E2E8F0",
        SecondaryButtonPressedHex: "#CBD5E1",
        DangerButtonBackgroundHex: "#DC2626",
        DangerButtonBorderHex: "#B91C1C",
        DangerButtonHoverHex: "#B91C1C",
        DangerButtonPressedHex: "#991B1B",
        ArmedGlowHex: "#0284C7",
        HoldProgressFillHex: "#550F766E");
}

/// <summary>Plan and plan-task colour hex tokens of one theme (see <see cref="CelestialThemePalette.GetPlanPalette"/>).</summary>
public sealed record CelestialPlanPalette(
    string AccentHex,
    string AccentSoftHex,
    string AccentBackgroundHex,
    string TaskAccentHex,
    string TaskBackgroundHex,
    string TaskNumberTextHex);

/// <summary>Prompt mode, challenge level and status colors shared by the timeline renderers.</summary>
public readonly record struct CelestialTimelinePalette(
    string TaskHex,
    string LowHex,
    string ModerateHex,
    string HighHex,
    string ComplexHex,
    string AskHex,
    string BugHex,
    string AppliedHex,
    string FailedHex,
    string MutedHex);

/// <summary>
/// Platform-agnostic shell and control color hex tokens for dark and light themes.
/// </summary>
public sealed record CelestialShellPalette(
    bool IsLight,
    string CanvasBackgroundHex,
    string SurfaceBackgroundHex,
    string PanelBackgroundHex,
    string ControlDarkBackgroundHex,
    string ControlDarkDisabledHex,
    string BorderMutedHex,
    string BorderDarkHex,
    string BorderSubtleHex,
    string BorderControlHex,
    string TextBrightHex,
    string TextPrimaryHex,
    string TextSecondaryHex,
    string TextMutedHex,
    string TextDisabledHex,
    string AccentPrimaryHex,
    string AccentLightHex,
    string AccentSuccessHex,
    string AccentWarningHex,
    string AccentDangerHex,
    string PrimaryButtonBackgroundHex,
    string PrimaryButtonForegroundHex,
    string PrimaryButtonBorderHex,
    string PrimaryButtonHoverHex,
    string PrimaryButtonPressedHex,
    string SecondaryButtonBackgroundHex,
    string SecondaryButtonBorderHex,
    string SecondaryButtonHoverHex,
    string SecondaryButtonPressedHex,
    string DangerButtonBackgroundHex,
    string DangerButtonBorderHex,
    string DangerButtonHoverHex,
    string DangerButtonPressedHex,
    string ArmedGlowHex,
    string HoldProgressFillHex);
