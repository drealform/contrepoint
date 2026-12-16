using System.Collections.Generic;
using Godot;
using WonderBuild.Brain.Godot.Themes;
using WonderBuild.Core.Configuration;

namespace WonderBuild.Brain.Godot.Views.Components;

/// <summary>
/// Godot mirror of the WPF per-theme graph resource dictionaries (Themes/Styles/Theme*.xaml)
/// plus the theme-invariant brushes from Colors.xaml. Values are parsed once per theme and cached.
/// </summary>
public sealed class StagingGraphBrushSet
{
    private static readonly Dictionary<CelestialGraphTheme, StagingGraphBrushSet> Cache = new();

    public required Color CanvasBackground { get; init; }
    public required Color SurfaceBackground { get; init; }
    public required Color PanelBackground { get; init; }
    /// <summary>The top bar with the window buttons: a step off the surface (TitleBarBackgroundColor in the WPF themes).</summary>
    public required Color TitleBarBackground { get; init; }
    /// <summary>The task root card's border and a ready (loaded) mutation card's border (TaskRootBorderColor / MutationReadyBorderColor in WPF).</summary>
    public required Color TaskRootBorder { get; init; }
    public required Color MutationReadyBorder { get; init; }
    /// <summary>An armed change's border, glow and ARMED chip: apart from the ready, read (selected), applied and Next colours (MutationArmedBorderColor in WPF).</summary>
    public required Color MutationArmedBorder { get; init; }
    /// <summary>The READY chip's background: a dark tint of <see cref="MutationReadyBorder"/> (MutationReadyChipBackgroundColor in WPF).</summary>
    public required Color MutationReadyChipBackground { get; init; }
    /// <summary>A file node's border and title (FileNodeBorderColor / FileNodeTitleColor in WPF).</summary>
    public required Color FileNodeBorder { get; init; }
    public required Color FileNodeTitle { get; init; }
    /// <summary>The task timeline: axis, book-spine accent and glow, failed tear, and the title labels (TaskStrip*Color in WPF).</summary>
    public required Color TaskStripAxis { get; init; }
    public required Color TaskStripAccent { get; init; }
    public required Color TaskStripGlow { get; init; }
    public required Color TaskStripFailed { get; init; }
    public required Color TaskStripLabel { get; init; }
    public required Color TaskStripLabelSeparator { get; init; }
    public required Color TaskStripLabelSelected { get; init; }
    public required Color TaskStripLabelHover { get; init; }
    public required Color ControlDarkBackground { get; init; }
    public required Color BrassMuted { get; init; }
    public required Color BrassBright { get; init; }
    public required Color GoldSolar { get; init; }
    public required Color Starlight { get; init; }
    public required Color BorderMuted { get; init; }
    public required Color BorderDark { get; init; }
    public required Color AccentPrimary { get; init; }
    public required Color AccentLight { get; init; }
    public required Color AccentSuccess { get; init; }
    public required Color AccentWarning { get; init; }
    public required Color AccentDanger { get; init; }
    public required Color TextPrimary { get; init; }
    public required Color TextSecondary { get; init; }
    public required Color TextMuted { get; init; }
    public required Color CodeIdentifier { get; init; }
    public required Color CodeString { get; init; }
    public required Color CodeComment { get; init; }
    public required Color CodeFunction { get; init; }
    public required Color DefenseHubBackground { get; init; }
    public required Color DefenseHubBorder { get; init; }
    public required Color DefenseHubHeader { get; init; }
    public required Color SparringNodeBackground { get; init; }
    public required Color SparringNodeBorder { get; init; }
    public required Color AlternativesHubBackground { get; init; }
    public required Color AlternativesHubBorder { get; init; }
    public required Color AlternativesHubHeader { get; init; }
    public required Color PrimaryButtonBackground { get; init; }
    public required Color PrimaryButtonBorder { get; init; }
    public required Color PrimaryButtonHover { get; init; }
    public required Color PrimaryButtonPressed { get; init; }
    public required Color SecondaryButtonBackground { get; init; }
    public required Color SecondaryButtonHover { get; init; }
    public required Color SecondaryButtonPressed { get; init; }
    public required Color DangerButtonBackground { get; init; }
    public required Color DangerButtonBorder { get; init; }
    public required Color DangerButtonHover { get; init; }
    public required Color DangerButtonPressed { get; init; }
    public required Color CodeEditorBackground { get; init; }
    public required Color CodeEditorBorder { get; init; }
    public required Color MutationAnchorBackground { get; init; }
    public required Color ScopeBadgeFullSymbolBorder { get; init; }
    public required Color ScopeBadgeFullSymbolText { get; init; }
    public required Color ScopeBadgeSurgicalBorder { get; init; }
    public required Color OrbitalCoreBackground { get; init; }
    public required Color BadgeTrivial { get; init; }
    public required Color BadgeLow { get; init; }
    public required Color BadgeModerate { get; init; }
    public required Color BadgeComplex { get; init; }
    public required Color BadgeHigh { get; init; }
    public required Color BadgeCategorySecurity { get; init; }
    public required Color BadgeCategoryEdgeCase { get; init; }
    public required Color BadgeCategoryArchitecture { get; init; }
    public required Color BadgeCategoryPerformance { get; init; }
    public required Color BadgeCategoryClarification { get; init; }
    public required Color SextantHudBackground { get; init; }
    public required Color SextantHudBorder { get; init; }
    public required Color SextantButtonBackground { get; init; }
    public required Color CelestialEdge { get; init; }
    public required float[] EdgeDashPattern { get; init; }
    public required int NodeCornerRadius { get; init; }
    public required int NodeInnerCornerRadius { get; init; }
    public required Color NodeHeaderBackground { get; init; }
    public required Color NodePlateInnerBorder { get; init; }
    public required Color NodePlateDivider { get; init; }

    public Color TextBright => WpfColors.TextBright;

    /// <summary>
    /// Text on a filled primary or danger button. The same as <see cref="TextBright"/> on a dark theme; white on a light
    /// one, whose bright text is near-black and unreadable on the blue or red fill.
    /// </summary>
    public Color PrimaryButtonForeground => WpfColors.PrimaryButtonForeground;
    public Color TextSubtleLabel => WpfColors.TextMuted;
    public Color TextDisabled => WpfColors.TextDisabled;
    public Color ControlDarkDisabled => WpfColors.ControlDarkDisabled;
    public required Color WarningBadgeBackground { get; init; }
    public required Color WarningBadgeBorder { get; init; }
    public required Color WarningBadgeIcon { get; init; }
    public required Color WarningBadgeText { get; init; }
    public Color PrerequisiteLockBackground { get; private init; } = H("#2B2012");
    public Color RecommendedBadgeBackground { get; private init; } = H("#1E4620");
    public Color SelectedBadgeBackground => WpfColors.PrimaryButtonPressed;
    public Color MutationConflictBorder => WpfColors.AccentDanger;
    public required Color ScopeBadgeCreateBorder { get; init; }
    public required Color ScopeBadgeCreateText { get; init; }
    public required Color ScopeBadgeDeleteBorder { get; init; }
    public required Color ScopeBadgeDeleteText { get; init; }
    public Color RejectedBadgeBackground { get; private init; } = H("#331A1A");
    public Color RejectedBadgeBorder => WpfColors.DangerButtonBorder;
    public Color RejectedBadgeText { get; private init; } = H("#F48771");
    public Color RetryButtonBackground => WpfColors.AccentWarning;
    public Color AskAttachmentChipBorder { get; private init; } = H("#1E324A");

    public static StagingGraphBrushSet Get(CelestialGraphTheme theme)
    {
        if (Cache.TryGetValue(theme, out var cached))
        {
            return cached;
        }

        var created = theme switch
        {
            CelestialGraphTheme.BrassAstrolabePlanisphere => CreateAstrolabe(),
            CelestialGraphTheme.CellariusHarmoniaMacrocosmica => CreateCellarius(),
            CelestialGraphTheme.RenaissanceCodexDrafting => CreateConatus(),
            CelestialGraphTheme.AquinasNaturalLaw => CreateAquinas(),
            CelestialGraphTheme.TabulaRasa => CreateTabulaRasa(),
            _ => CreateCopernicus()
        };

        Cache[theme] = created;
        return created;
    }

    public Color ResolveChallengeLevelBorder(string? challengeLevel) => challengeLevel?.ToLowerInvariant() switch
    {
        "trivial" => BadgeTrivial,
        "low" => BadgeLow,
        "moderate" => BadgeModerate,
        "high" => BadgeHigh,
        "complex" => BadgeComplex,
        _ => BorderMuted
    };

    public Color ResolveSparringCategoryBorder(string? category) => category?.ToLowerInvariant() switch
    {
        "security" => BadgeCategorySecurity,
        "edgecase" => BadgeCategoryEdgeCase,
        "architecture" => BadgeCategoryArchitecture,
        "performance" => BadgeCategoryPerformance,
        "clarification" => BadgeCategoryClarification,
        _ => BorderMuted
    };

    private static Color H(string hex) => GodotStyleFactory.ParseHex(hex);

    private static StagingGraphBrushSet CreateCopernicus() => new()
    {
        CanvasBackground = H("#090C12"), SurfaceBackground = H("#0E121A"), MutationReadyChipBackground = H("#3A1428"), FileNodeBorder = H("#64748B"), FileNodeTitle = H("#CBD5E1"), WarningBadgeBackground = H("#3A1E0A"), WarningBadgeBorder = H("#FB923C"), WarningBadgeIcon = H("#FDBA74"), WarningBadgeText = H("#FED7AA"), TaskRootBorder = H("#D4AF37"), MutationReadyBorder = H("#F472B6"), MutationArmedBorder = H("#00F0FF"), TaskStripAxis = H("#2E3C56"), TaskStripAccent = H("#4A90D9"), TaskStripGlow = H("#0284C7"), TaskStripFailed = H("#F14C4C"), TaskStripLabel = H("#94A3B8"), TaskStripLabelSeparator = H("#64748B"), TaskStripLabelSelected = H("#F1F5F9"), TaskStripLabelHover = H("#CBD5E1"), ScopeBadgeCreateBorder = H("#2E7D5B"), ScopeBadgeCreateText = H("#5EEAD4"), ScopeBadgeDeleteBorder = H("#8A2525"), ScopeBadgeDeleteText = H("#F87171"), TitleBarBackground = H("#161C28"), PanelBackground = H("#121824"), ControlDarkBackground = H("#1A2232"),
        BrassMuted = H("#8C6D37"), BrassBright = H("#C5A059"), GoldSolar = H("#D4AF37"), Starlight = H("#E5C07B"),
        BorderMuted = H("#353E50"), BorderDark = H("#232B3A"),
        AccentPrimary = H("#007ACC"), AccentLight = H("#A6D1F5"), AccentSuccess = H("#4EC9B0"), AccentWarning = H("#FB923C"), AccentDanger = H("#F14C4C"),
        TextPrimary = H("#D4D4D4"), TextSecondary = H("#B8C4D4"), TextMuted = H("#7D8C9F"),
        CodeIdentifier = H("#9CDCFE"), CodeString = H("#CE9178"), CodeComment = H("#6A9955"), CodeFunction = H("#DCDCAA"),
        DefenseHubBackground = H("#1E1418"), DefenseHubBorder = H("#8C6D37"), DefenseHubHeader = H("#E5C07B"),
        SparringNodeBackground = H("#1D1518"), SparringNodeBorder = H("#8A2E2E"),
        AlternativesHubBackground = H("#0F172A"), AlternativesHubBorder = H("#38BDF8"), AlternativesHubHeader = H("#7DD3FC"),
        PrimaryButtonBackground = H("#0E639C"), PrimaryButtonBorder = H("#1177BB"), PrimaryButtonHover = H("#1177BB"), PrimaryButtonPressed = H("#094771"),
        SecondaryButtonBackground = H("#18202E"), SecondaryButtonHover = H("#222C3F"), SecondaryButtonPressed = H("#111722"),
        DangerButtonBackground = H("#6A1A1A"), DangerButtonBorder = H("#8A2525"), DangerButtonHover = H("#8A2525"), DangerButtonPressed = H("#501212"),
        CodeEditorBackground = H("#0A0E15"), CodeEditorBorder = H("#1E2838"), MutationAnchorBackground = H("#0C1119"),
        ScopeBadgeFullSymbolBorder = H("#389E82"), ScopeBadgeFullSymbolText = H("#4EC9B0"), ScopeBadgeSurgicalBorder = H("#C5A059"),
        OrbitalCoreBackground = H("#121824"),
        BadgeTrivial = H("#1F5C2E"), BadgeLow = H("#286E34"), BadgeModerate = H("#195E9E"), BadgeComplex = H("#B84B14"), BadgeHigh = H("#9E2626"),
        BadgeCategorySecurity = H("#8F1D1D"), BadgeCategoryEdgeCase = H("#9E5E0B"), BadgeCategoryArchitecture = H("#154A8A"),
        BadgeCategoryPerformance = H("#1B5E28"), BadgeCategoryClarification = H("#4A1D7A"),
        SextantHudBackground = H("#12100C"), SextantHudBorder = H("#5A4522"), SextantButtonBackground = H("#1C1710"),
        CelestialEdge = H("#4A5568"), EdgeDashPattern = new[] { 4f, 3f },
        NodeCornerRadius = 4, NodeInnerCornerRadius = 3,
        NodeHeaderBackground = H("#131926"), NodePlateInnerBorder = H("#1F2B3E"), NodePlateDivider = H("#26364D")
    };

    private static StagingGraphBrushSet CreateAstrolabe() => new()
    {
        CanvasBackground = H("#0A0806"), SurfaceBackground = H("#13100B"), MutationReadyChipBackground = H("#10283A"), FileNodeBorder = H("#5F9E8C"), FileNodeTitle = H("#8FCFBF"), WarningBadgeBackground = H("#3A1E0A"), WarningBadgeBorder = H("#FB923C"), WarningBadgeIcon = H("#FDBA74"), WarningBadgeText = H("#FED7AA"), TaskRootBorder = H("#E3B648"), MutationReadyBorder = H("#7DD3FC"), MutationArmedBorder = H("#E879F9"), TaskStripAxis = H("#4A3A22"), TaskStripAccent = H("#E5B45A"), TaskStripGlow = H("#B45309"), TaskStripFailed = H("#EF4444"), TaskStripLabel = H("#A8A29E"), TaskStripLabelSeparator = H("#78716C"), TaskStripLabelSelected = H("#FAF5EB"), TaskStripLabelHover = H("#D6D3D1"), ScopeBadgeCreateBorder = H("#65A30D"), ScopeBadgeCreateText = H("#A3E635"), ScopeBadgeDeleteBorder = H("#9A4A1C"), ScopeBadgeDeleteText = H("#FB923C"), TitleBarBackground = H("#1D1710"), PanelBackground = H("#1A150E"), ControlDarkBackground = H("#241D14"),
        BrassMuted = H("#8C6A32"), BrassBright = H("#CFA352"), GoldSolar = H("#E3B648"), Starlight = H("#F5DC96"),
        BorderMuted = H("#4F3C22"), BorderDark = H("#332615"),
        AccentPrimary = H("#8C6A32"), AccentLight = H("#F5DC96"), AccentSuccess = H("#56B895"), AccentWarning = H("#FB923C"), AccentDanger = H("#D9534F"),
        TextPrimary = H("#EDE3CE"), TextSecondary = H("#C9B99D"), TextMuted = H("#918065"),
        CodeIdentifier = H("#85C7D9"), CodeString = H("#DDA16E"), CodeComment = H("#84A96C"), CodeFunction = H("#EDD282"),
        DefenseHubBackground = H("#21140E"), DefenseHubBorder = H("#9E683C"), DefenseHubHeader = H("#F5DC96"),
        SparringNodeBackground = H("#1F130E"), SparringNodeBorder = H("#8F462E"),
        AlternativesHubBackground = H("#0E161D"), AlternativesHubBorder = H("#487D9E"), AlternativesHubHeader = H("#9AD0F5"),
        PrimaryButtonBackground = H("#6B4E23"), PrimaryButtonBorder = H("#9E7638"), PrimaryButtonHover = H("#805E2B"), PrimaryButtonPressed = H("#4F3918"),
        SecondaryButtonBackground = H("#221B12"), SecondaryButtonHover = H("#2E2418"), SecondaryButtonPressed = H("#17120C"),
        DangerButtonBackground = H("#66221B"), DangerButtonBorder = H("#94382E"), DangerButtonHover = H("#7D2B22"), DangerButtonPressed = H("#4A1813"),
        CodeEditorBackground = H("#0C0A07"), CodeEditorBorder = H("#332615"), MutationAnchorBackground = H("#110E0A"),
        ScopeBadgeFullSymbolBorder = H("#45997A"), ScopeBadgeFullSymbolText = H("#6CD4AE"), ScopeBadgeSurgicalBorder = H("#CFA352"),
        OrbitalCoreBackground = H("#1A150D"),
        BadgeTrivial = H("#265432"), BadgeLow = H("#33693B"), BadgeModerate = H("#275A75"), BadgeComplex = H("#9E521B"), BadgeHigh = H("#8C2B23"),
        BadgeCategorySecurity = H("#82241E"), BadgeCategoryEdgeCase = H("#8F5814"), BadgeCategoryArchitecture = H("#23506E"),
        BadgeCategoryPerformance = H("#275934"), BadgeCategoryClarification = H("#572A5E"),
        SextantHudBackground = H("#140F0A"), SextantHudBorder = H("#8C6A32"), SextantButtonBackground = H("#201810"),
        CelestialEdge = H("#8C6A32"), EdgeDashPattern = new[] { 5f, 3f },
        NodeCornerRadius = 2, NodeInnerCornerRadius = 1,
        NodeHeaderBackground = H("#1C160E"), NodePlateInnerBorder = H("#423119"), NodePlateDivider = H("#574021")
    };

    private static StagingGraphBrushSet CreateCellarius() => new()
    {
        CanvasBackground = H("#05070B"), SurfaceBackground = H("#0C0F17"), MutationReadyChipBackground = H("#0E2E38"), FileNodeBorder = H("#6B7A99"), FileNodeTitle = H("#B8C4D8"), WarningBadgeBackground = H("#33190A"), WarningBadgeBorder = H("#FB923C"), WarningBadgeIcon = H("#FDBA74"), WarningBadgeText = H("#FED7AA"), TaskRootBorder = H("#E8B948"), MutationReadyBorder = H("#67E8F9"), MutationArmedBorder = H("#E879F9"), TaskStripAxis = H("#3A2A36"), TaskStripAccent = H("#93C5FD"), TaskStripGlow = H("#2C78B8"), TaskStripFailed = H("#F87171"), TaskStripLabel = H("#94A3B8"), TaskStripLabelSeparator = H("#64748B"), TaskStripLabelSelected = H("#F1F5F9"), TaskStripLabelHover = H("#CBD5E1"), ScopeBadgeCreateBorder = H("#2E8B62"), ScopeBadgeCreateText = H("#34D399"), ScopeBadgeDeleteBorder = H("#9B2C2C"), ScopeBadgeDeleteText = H("#F87171"), TitleBarBackground = H("#141927"), PanelBackground = H("#111521"), ControlDarkBackground = H("#181E2D"),
        BrassMuted = H("#A65E46"), BrassBright = H("#DC8E68"), GoldSolar = H("#E8B948"), Starlight = H("#F7DFAC"),
        BorderMuted = H("#4A3432"), BorderDark = H("#2E2022"),
        AccentPrimary = H("#2C78B8"), AccentLight = H("#93C5FD"), AccentSuccess = H("#56C8A8"), AccentWarning = H("#FB923C"), AccentDanger = H("#E05252"),
        TextPrimary = H("#EBE2D5"), TextSecondary = H("#C9BCAC"), TextMuted = H("#918274"),
        CodeIdentifier = H("#8EC8F6"), CodeString = H("#E09676"), CodeComment = H("#7BA876"), CodeFunction = H("#EED494"),
        DefenseHubBackground = H("#241215"), DefenseHubBorder = H("#B85D48"), DefenseHubHeader = H("#F7DFAC"),
        SparringNodeBackground = H("#211316"), SparringNodeBorder = H("#9E3A34"),
        AlternativesHubBackground = H("#0B1726"), AlternativesHubBorder = H("#4D94BE"), AlternativesHubHeader = H("#93C5FD"),
        PrimaryButtonBackground = H("#184E7D"), PrimaryButtonBorder = H("#3478B0"), PrimaryButtonHover = H("#216299"), PrimaryButtonPressed = H("#11395C"),
        SecondaryButtonBackground = H("#1E181E"), SecondaryButtonHover = H("#2B2128"), SecondaryButtonPressed = H("#151015"),
        DangerButtonBackground = H("#6E2020"), DangerButtonBorder = H("#9E3832"), DangerButtonHover = H("#872929"), DangerButtonPressed = H("#521616"),
        CodeEditorBackground = H("#080B12"), CodeEditorBorder = H("#2A2024"), MutationAnchorBackground = H("#0D1018"),
        ScopeBadgeFullSymbolBorder = H("#42A68C"), ScopeBadgeFullSymbolText = H("#6CE0C0"), ScopeBadgeSurgicalBorder = H("#DC8E68"),
        OrbitalCoreBackground = H("#171216"),
        BadgeTrivial = H("#245938"), BadgeLow = H("#2E6B42"), BadgeModerate = H("#1F568A"), BadgeComplex = H("#A84A20"), BadgeHigh = H("#962828"),
        BadgeCategorySecurity = H("#8C2222"), BadgeCategoryEdgeCase = H("#9C541C"), BadgeCategoryArchitecture = H("#1B4D82"),
        BadgeCategoryPerformance = H("#205C36"), BadgeCategoryClarification = H("#54236E"),
        SextantHudBackground = H("#160E08"), SextantHudBorder = H("#A65E46"), SextantButtonBackground = H("#24160E"),
        CelestialEdge = H("#9E5D4E"), EdgeDashPattern = new[] { 6f, 2f, 2f, 2f },
        NodeCornerRadius = 2, NodeInnerCornerRadius = 2,
        NodeHeaderBackground = H("#181217"), NodePlateInnerBorder = H("#3B2428"), NodePlateDivider = H("#4E3035")
    };

    private static StagingGraphBrushSet CreateConatus() => new()
    {
        CanvasBackground = H("#100D15"),
        SurfaceBackground = H("#17131E"),
        MutationReadyChipBackground = H("#1D2A3D"),
        FileNodeBorder = H("#8F819F"),
        FileNodeTitle = H("#C8BFD4"),
        WarningBadgeBackground = H("#382519"),
        WarningBadgeBorder = H("#D78F4D"),
        WarningBadgeIcon = H("#F2B175"),
        WarningBadgeText = H("#FAD6B1"),
        TaskRootBorder = H("#C5DF83"),
        MutationReadyBorder = H("#8FC8F5"),
        MutationArmedBorder = H("#00F0FF"),
        TaskStripAxis = H("#50455D"),
        TaskStripAccent = H("#B5CF75"),
        TaskStripGlow = H("#819853"),
        TaskStripFailed = H("#F28599"),
        TaskStripLabel = H("#C8BFD4"),
        TaskStripLabelSeparator = H("#998CA9"),
        TaskStripLabelSelected = H("#F7F3FA"),
        TaskStripLabelHover = H("#E9E4F1"),
        ScopeBadgeCreateBorder = H("#459B82"),
        ScopeBadgeCreateText = H("#82DFC1"),
        ScopeBadgeDeleteBorder = H("#A45A72"),
        ScopeBadgeDeleteText = H("#F4BDCB"),
        TitleBarBackground = H("#1D1825"),
        PanelBackground = H("#211B29"),
        ControlDarkBackground = H("#2A2234"),
        BrassMuted = H("#786A88"),
        BrassBright = H("#B9AACB"),
        GoldSolar = H("#C5DF83"),
        Starlight = H("#E9E4F1"),
        BorderMuted = H("#665873"),
        BorderDark = H("#342D3D"),
        AccentPrimary = H("#9EB662"),
        AccentLight = H("#D9E8AB"),
        AccentSuccess = H("#69D6B0"),
        AccentWarning = H("#F2B175"),
        AccentDanger = H("#F28599"),
        TextPrimary = H("#E9E4F1"),
        TextSecondary = H("#C8BFD4"),
        TextMuted = H("#A69AB4"),
        CodeIdentifier = H("#B5D4F0"),
        CodeString = H("#ECB69F"),
        CodeComment = H("#97B28F"),
        CodeFunction = H("#DEE8AA"),
        DefenseHubBackground = H("#2B1B28"),
        DefenseHubBorder = H("#A75D78"),
        DefenseHubHeader = H("#F4BDCB"),
        SparringNodeBackground = H("#251820"),
        SparringNodeBorder = H("#A45A72"),
        AlternativesHubBackground = H("#19232D"),
        AlternativesHubBorder = H("#5D8FAA"),
        AlternativesHubHeader = H("#B5D4F0"),
        PrimaryButtonBackground = H("#354522"),
        PrimaryButtonBorder = H("#819853"),
        PrimaryButtonHover = H("#45562D"),
        PrimaryButtonPressed = H("#29371B"),
        SecondaryButtonBackground = H("#282032"),
        SecondaryButtonHover = H("#372C43"),
        SecondaryButtonPressed = H("#21192A"),
        DangerButtonBackground = H("#582738"),
        DangerButtonBorder = H("#A45A72"),
        DangerButtonHover = H("#703449"),
        DangerButtonPressed = H("#421C2B"),
        CodeEditorBackground = H("#100D15"),
        CodeEditorBorder = H("#342D3D"),
        MutationAnchorBackground = H("#1A1522"),
        ScopeBadgeFullSymbolBorder = H("#459B82"),
        ScopeBadgeFullSymbolText = H("#82DFC1"),
        ScopeBadgeSurgicalBorder = H("#B9AACB"),
        OrbitalCoreBackground = H("#211B29"),
        BadgeTrivial = H("#265C45"),
        BadgeLow = H("#316A53"),
        BadgeModerate = H("#345D7A"),
        BadgeComplex = H("#854722"),
        BadgeHigh = H("#813E54"),
        BadgeCategorySecurity = H("#763048"),
        BadgeCategoryEdgeCase = H("#805019"),
        BadgeCategoryArchitecture = H("#345A72"),
        BadgeCategoryPerformance = H("#28634F"),
        BadgeCategoryClarification = H("#673D78"),
        SextantHudBackground = H("#17131E"),
        SextantHudBorder = H("#665873"),
        SextantButtonBackground = H("#282032"),
        CelestialEdge = H("#887995"),
        NodeHeaderBackground = H("#292231"),
        NodePlateInnerBorder = H("#42384C"),
        NodePlateDivider = H("#554860"),
        EdgeDashPattern = new[] { 10f, 4f },
        NodeCornerRadius = 5,
        NodeInnerCornerRadius = 3
    };

    private static StagingGraphBrushSet CreateAquinas() => new()
    {
        AccentDanger = H("#F0F0F0"),
        AccentLight = H("#F2F2F2"),
        AccentPrimary = H("#BDBDBD"),
        AccentSuccess = H("#D4D4D4"),
        AccentWarning = H("#BEBEBE"),
        AlternativesHubBackground = H("#1C1C1C"),
        AlternativesHubBorder = H("#686868"),
        AlternativesHubHeader = H("#D6D6D6"),
        BadgeCategoryArchitecture = H("#4B4B4B"),
        BadgeCategoryClarification = H("#555555"),
        BadgeCategoryEdgeCase = H("#444444"),
        BadgeCategoryPerformance = H("#3D3D3D"),
        BadgeCategorySecurity = H("#515151"),
        BadgeComplex = H("#515151"),
        BadgeHigh = H("#606060"),
        BadgeLow = H("#3D3D3D"),
        BadgeModerate = H("#484848"),
        BadgeTrivial = H("#323232"),
        BorderDark = H("#333333"),
        BorderMuted = H("#626262"),
        BrassBright = H("#C5C5C5"),
        BrassMuted = H("#787878"),
        CanvasBackground = H("#101010"),
        CelestialEdge = H("#858585"),
        CodeComment = H("#A2A2A2"),
        CodeEditorBackground = H("#101010"),
        CodeEditorBorder = H("#333333"),
        CodeFunction = H("#D6D6D6"),
        CodeIdentifier = H("#C5C5C5"),
        CodeString = H("#C5C5C5"),
        ControlDarkBackground = H("#292929"),
        DangerButtonBackground = H("#333333"),
        DangerButtonBorder = H("#787878"),
        DangerButtonHover = H("#464646"),
        DangerButtonPressed = H("#252525"),
        DefenseHubBackground = H("#252525"),
        DefenseHubBorder = H("#929292"),
        DefenseHubHeader = H("#EEEEEE"),
        FileNodeBorder = H("#777777"),
        FileNodeTitle = H("#C5C5C5"),
        GoldSolar = H("#F2F2F2"),
        MutationAnchorBackground = H("#171717"),
        MutationReadyBorder = H("#BDBDBD"),
        MutationArmedBorder = H("#FFFFFF"),
        MutationReadyChipBackground = H("#303030"),
        NodeHeaderBackground = H("#272727"),
        NodePlateDivider = H("#515151"),
        NodePlateInnerBorder = H("#404040"),
        OrbitalCoreBackground = H("#1E1E1E"),
        PanelBackground = H("#1E1E1E"),
        PrimaryButtonBackground = H("#383838"),
        PrimaryButtonBorder = H("#858585"),
        PrimaryButtonHover = H("#494949"),
        PrimaryButtonPressed = H("#2E2E2E"),
        ScopeBadgeCreateBorder = H("#858585"),
        ScopeBadgeCreateText = H("#D4D4D4"),
        ScopeBadgeDeleteBorder = H("#7A7A7A"),
        ScopeBadgeDeleteText = H("#F0F0F0"),
        ScopeBadgeFullSymbolBorder = H("#888888"),
        ScopeBadgeFullSymbolText = H("#DFDFDF"),
        ScopeBadgeSurgicalBorder = H("#717171"),
        SecondaryButtonBackground = H("#242424"),
        SecondaryButtonHover = H("#313131"),
        SecondaryButtonPressed = H("#1B1B1B"),
        SextantButtonBackground = H("#242424"),
        SextantHudBackground = H("#171717"),
        SextantHudBorder = H("#626262"),
        SparringNodeBackground = H("#222222"),
        SparringNodeBorder = H("#7F7F7F"),
        Starlight = H("#EEEEEE"),
        SurfaceBackground = H("#171717"),
        TaskRootBorder = H("#F2F2F2"),
        TaskStripAccent = H("#D8D8D8"),
        TaskStripAxis = H("#4D4D4D"),
        TaskStripFailed = H("#F0F0F0"),
        TaskStripGlow = H("#ADADAD"),
        TaskStripLabel = H("#C5C5C5"),
        TaskStripLabelHover = H("#EEEEEE"),
        TaskStripLabelSelected = H("#FFFFFF"),
        TaskStripLabelSeparator = H("#929292"),
        TextMuted = H("#A2A2A2"),
        TextPrimary = H("#EEEEEE"),
        TextSecondary = H("#C5C5C5"),
        TitleBarBackground = H("#232323"),
        WarningBadgeBackground = H("#2A2A2A"),
        WarningBadgeBorder = H("#858585"),
        WarningBadgeIcon = H("#D0D0D0"),
        WarningBadgeText = H("#E2E2E2"),
        PrerequisiteLockBackground = H("#2A2A2A"),
        RecommendedBadgeBackground = H("#353535"),
        RejectedBadgeBackground = H("#2D2D2D"),
        RejectedBadgeText = H("#E2E2E2"),
        AskAttachmentChipBorder = H("#575757"),
        EdgeDashPattern = new[] { 3f, 3f },
        NodeCornerRadius = 0,
        NodeInnerCornerRadius = 0
    };

    private static StagingGraphBrushSet CreateTabulaRasa() => new()
    {
        // The success chips and the "design completed" banner: a pale green, as WPF's Tabula Rasa (not the dark default).
        RecommendedBadgeBackground = H("#DCFCE7"),
        CanvasBackground = H("#F2F4F7"), SurfaceBackground = H("#F8FAFC"), MutationReadyChipBackground = H("#FCE7F3"), FileNodeBorder = H("#475569"), FileNodeTitle = H("#334155"), WarningBadgeBackground = H("#FFEDD5"), WarningBadgeBorder = H("#EA580C"), WarningBadgeIcon = H("#C2410C"), WarningBadgeText = H("#9A3412"), TaskRootBorder = H("#A16207"), MutationReadyBorder = H("#BE185D"), MutationArmedBorder = H("#0284C7"), TaskStripAxis = H("#94A3B8"), TaskStripAccent = H("#0284C7"), TaskStripGlow = H("#0284C7"), TaskStripFailed = H("#DC2626"), TaskStripLabel = H("#64748B"), TaskStripLabelSeparator = H("#94A3B8"), TaskStripLabelSelected = H("#0F172A"), TaskStripLabelHover = H("#334155"), ScopeBadgeCreateBorder = H("#16A34A"), ScopeBadgeCreateText = H("#15803D"), ScopeBadgeDeleteBorder = H("#DC2626"), ScopeBadgeDeleteText = H("#B91C1C"), TitleBarBackground = H("#E5E7EB"), PanelBackground = H("#F1F5F9"), ControlDarkBackground = H("#E2E8F0"),
        BrassMuted = H("#8C6D37"), BrassBright = H("#A17A34"), GoldSolar = H("#B45309"), Starlight = H("#92400E"),
        BorderMuted = H("#CBD5E1"), BorderDark = H("#E2E8F0"),
        AccentPrimary = H("#007ACC"), AccentLight = H("#0369A1"), AccentSuccess = H("#0F766E"), AccentWarning = H("#EA580C"), AccentDanger = H("#DC2626"),
        TextPrimary = H("#1E293B"), TextSecondary = H("#475569"), TextMuted = H("#566479"),
        CodeIdentifier = H("#0451A5"), CodeString = H("#A31515"), CodeComment = H("#008000"), CodeFunction = H("#795E26"),
        DefenseHubBackground = H("#FEF2F2"), DefenseHubBorder = H("#DC2626"), DefenseHubHeader = H("#991B1B"),
        SparringNodeBackground = H("#FFF1F2"), SparringNodeBorder = H("#E11D48"),
        AlternativesHubBackground = H("#F0F9FF"), AlternativesHubBorder = H("#0284C7"), AlternativesHubHeader = H("#0369A1"),
        PrimaryButtonBackground = H("#007ACC"), PrimaryButtonBorder = H("#005A9E"), PrimaryButtonHover = H("#006BB3"), PrimaryButtonPressed = H("#004E8A"),
        SecondaryButtonBackground = H("#F1F5F9"), SecondaryButtonHover = H("#E2E8F0"), SecondaryButtonPressed = H("#CBD5E1"),
        DangerButtonBackground = H("#DC2626"), DangerButtonBorder = H("#B91C1C"), DangerButtonHover = H("#B91C1C"), DangerButtonPressed = H("#991B1B"),
        CodeEditorBackground = H("#F8FAFC"), CodeEditorBorder = H("#CBD5E1"), MutationAnchorBackground = H("#F1F5F9"),
        ScopeBadgeFullSymbolBorder = H("#0D9488"), ScopeBadgeFullSymbolText = H("#0F766E"), ScopeBadgeSurgicalBorder = H("#D97706"),
        OrbitalCoreBackground = H("#F8FAFC"),
        BadgeTrivial = H("#DCFCE7"), BadgeLow = H("#D1FAE5"), BadgeModerate = H("#DBEAFE"), BadgeComplex = H("#FFEDD5"), BadgeHigh = H("#FEE2E2"),
        BadgeCategorySecurity = H("#FEE2E2"), BadgeCategoryEdgeCase = H("#FEF3C7"), BadgeCategoryArchitecture = H("#DBEAFE"),
        BadgeCategoryPerformance = H("#DCFCE7"), BadgeCategoryClarification = H("#F3E8FF"),
        SextantHudBackground = H("#F8FAFC"), SextantHudBorder = H("#CBD5E1"), SextantButtonBackground = H("#E2E8F0"),
        CelestialEdge = H("#94A3B8"), EdgeDashPattern = new[] { 6f, 2f, 1.5f, 2f },
        NodeCornerRadius = 2, NodeInnerCornerRadius = 2,
        NodeHeaderBackground = H("#F1F5F9"), NodePlateInnerBorder = H("#E2E8F0"), NodePlateDivider = H("#CBD5E1")
    };
}
