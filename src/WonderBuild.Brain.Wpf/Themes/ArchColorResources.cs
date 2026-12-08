using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Effects;
using WonderBuild.Presentation.Architecture;
using WonderBuild.Presentation.Architecture.Graph;

namespace WonderBuild.Brain.Wpf.Themes;

/// <summary>
/// The Architecture canvas's node and legend brushes, built from the shared colour constants (ArchStepKindColors,
/// ArchStatusColors, ArchEdgeColors) for the active theme, so the WPF shell holds no copy of their hex values and a light
/// theme gets them darkened (<see cref="ArchThemeColors.ForTheme"/>). <see cref="GraphThemeService"/> swaps the
/// dictionary on every theme change; XAML reads its keys with DynamicResource.
/// </summary>
internal static class ArchColorResources
{
    // A step kind's card tint: about 7% of the kind colour over the card.
    private const byte KindTintAlpha = 0x12;

    public static ResourceDictionary Build(ResourceDictionary theme, bool monochrome)
    {
        bool light = theme["PanelBackgroundColor"] is Color panel && ArchThemeColors.IsLightPanel(panel.R, panel.G, panel.B);
        // A monochrome theme (Aquinas) greys the colours other cues already separate (ArchThemeColors.ForTheme).
        Color Themed(string hex, bool lightTheme) => ThemedColor(hex, lightTheme, monochrome);
        var dictionary = new ResourceDictionary();

        void AddKind(string key, string hex)
        {
            var color = Themed(hex, light);
            dictionary[key + "Brush"] = Frozen(color);
            dictionary[key + "TintBrush"] = Frozen(Color.FromArgb(KindTintAlpha, color.R, color.G, color.B));
        }
        AddKind("ArchDecision", ArchStepKindColors.Decision);
        AddKind("ArchBoundary", ArchStepKindColors.Boundary);
        AddKind("ArchErrorStep", ArchStepKindColors.ErrorHandler);
        // Whether the active theme is light (status chips switch to their light-theme colours; read through a Tag).
        dictionary["IsLightGraphTheme"] = light;
        dictionary["ArchStaleBrush"] = Frozen(Themed(ArchStatusColors.Stale, light));
        dictionary["ArchInProgressBrush"] = Frozen(Themed(ArchStatusColors.InProgress, light));
        dictionary["ArchStagedBrush"] = Frozen(Themed(ArchStatusColors.Staged, light));
        var (linkFill, linkText) = ArchThemeColors.LinkBadgeColors(light, monochrome);
        dictionary["ArchLinkBadgeBrush"] = Frozen((Color)ColorConverter.ConvertFromString(linkFill));
        dictionary["ArchLinkBadgeTextBrush"] = Frozen((Color)ColorConverter.ConvertFromString(linkText));

        // Edges are drawn in their colours as they are on every theme; the legend's arrows match them.
        dictionary["ArchEdgeNormalBrush"] = Frozen(Themed(ArchEdgeColors.Normal, false));
        dictionary["ArchEdgeErrorBrush"] = Frozen(Themed(ArchEdgeColors.ErrorBranch, false));
        dictionary["ArchEdgeDivergenceBrush"] = Frozen(Themed(ArchEdgeColors.Divergence, false));
        dictionary["ArchEdgeAvoidBrush"] = Frozen(Themed(ArchEdgeColors.Forbidden, false));

        // The glow round a card the model is mapping: the theme's plan accent.
        var glow = new DropShadowEffect
        {
            Color = theme["PlanAccentColor"] is Color plan ? plan : Themed("#A78BFA", light),
            BlurRadius = 18,
            ShadowDepth = 0,
            Opacity = 0.85
        };
        glow.Freeze();
        dictionary["ArchMappingGlowEffect"] = glow;
        return dictionary;
    }

    private static Color ThemedColor(string hex, bool light, bool monochrome) =>
        (Color)ColorConverter.ConvertFromString(ArchThemeColors.ForTheme(hex, light, monochrome));

    private static SolidColorBrush Frozen(Color color)
    {
        var brush = new SolidColorBrush(color);
        brush.Freeze();
        return brush;
    }
}
