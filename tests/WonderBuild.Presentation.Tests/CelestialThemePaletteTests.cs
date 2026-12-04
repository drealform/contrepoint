using System.Xml.Linq;
using WonderBuild.Core.Configuration;

namespace WonderBuild.Presentation.Tests;

public sealed class CelestialThemePaletteTests
{
    private static readonly XNamespace XamlNs = "http://schemas.microsoft.com/winfx/2006/xaml";

    [Theory]
    [InlineData(CelestialGraphTheme.CopernicanHeliocentric)]
    [InlineData(CelestialGraphTheme.CellariusHarmoniaMacrocosmica)]
    [InlineData(CelestialGraphTheme.BrassAstrolabePlanisphere)]
    [InlineData(CelestialGraphTheme.RenaissanceCodexDrafting)]
    [InlineData(CelestialGraphTheme.AquinasNaturalLaw)]
    [InlineData(CelestialGraphTheme.TabulaRasa)]
    public void Get_ReturnsValidDescriptorForEachTheme(CelestialGraphTheme theme)
    {
        var descriptor = CelestialThemePalette.Get(theme);

        Assert.NotNull(descriptor);
        Assert.Equal(theme, descriptor.Theme);
        Assert.StartsWith("#", descriptor.CanvasBackgroundHex, StringComparison.Ordinal);
        Assert.StartsWith("#", descriptor.PrimaryAccentHex, StringComparison.Ordinal);
        Assert.True(descriptor.BorderWidthPx >= 1);
    }

    [Fact]
    public void GetShellPalette_ReturnsValidHexesForAllThemes()
    {
        foreach (var theme in Enum.GetValues<CelestialGraphTheme>())
        {
            var shell = CelestialThemePalette.GetShellPalette(theme);
            Assert.Equal(theme == CelestialGraphTheme.TabulaRasa, shell.IsLight);
            Assert.StartsWith("#", shell.CanvasBackgroundHex, StringComparison.Ordinal);
            Assert.StartsWith("#", shell.TextPrimaryHex, StringComparison.Ordinal);
        }
    }

    // GetPlanPalette (Godot) must mirror the Plan*Color keys of each WPF theme file.
    [Theory]
    [InlineData(CelestialGraphTheme.CopernicanHeliocentric, "ThemeCopernicus.xaml")]
    [InlineData(CelestialGraphTheme.CellariusHarmoniaMacrocosmica, "ThemeCellarius.xaml")]
    [InlineData(CelestialGraphTheme.BrassAstrolabePlanisphere, "ThemeAstrolabe.xaml")]
    [InlineData(CelestialGraphTheme.RenaissanceCodexDrafting, "ThemeConatus.xaml")]
    [InlineData(CelestialGraphTheme.AquinasNaturalLaw, "ThemeAquinas.xaml")]
    [InlineData(CelestialGraphTheme.TabulaRasa, "ThemeTabulaRasa.xaml")]
    public void GetPlanPalette_MatchesTheWpfThemeFile(CelestialGraphTheme theme, string themeFile)
    {
        string xaml = File.ReadAllText(Path.Combine(FindRepoRoot(), "src", "WonderBuild.Brain.Wpf", "Themes", "Styles", themeFile));
        string Color(string key) => System.Text.RegularExpressions.Regex
            .Match(xaml, $"x:Key=\"{key}\">\\s*(#[0-9A-Fa-f]+)\\s*<").Groups[1].Value.ToUpperInvariant();
        var plan = CelestialThemePalette.GetPlanPalette(theme);

        Assert.Equal(Color("PlanAccentColor"), plan.AccentHex);
        Assert.Equal(Color("PlanAccentSoftColor"), plan.AccentSoftHex);
        Assert.Equal(Color("PlanAccentBackgroundColor"), plan.AccentBackgroundHex);
        Assert.Equal(Color("PlanTaskAccentColor"), plan.TaskAccentHex);
        Assert.Equal(Color("PlanTaskBackgroundColor"), plan.TaskBackgroundHex);
        Assert.Equal(Color("PlanTaskNumberForegroundColor"), plan.TaskNumberTextHex);
    }

    [Theory]
    [InlineData("Keyword")]
    [InlineData("keyword")]
    [InlineData("KEYWORD")]
    public void ResolveSyntaxScopeColorHex_MatchesScopeNamesCaseInsensitively(string scopeName)
    {
        Assert.Equal("#569CD6", CelestialThemePalette.ResolveSyntaxScopeColorHex(scopeName));
        Assert.Equal("#0000FF", CelestialThemePalette.ResolveSyntaxScopeColorHex(scopeName, CelestialGraphTheme.TabulaRasa));
    }

    [Theory]
    [InlineData("ThemeTabulaRasa.xaml")]
    [InlineData("ThemeAquinas.xaml")]
    public void FullThemeDictionaries_OverrideAllKeysInColorsXaml(string themeFile)
    {
        var root = FindRepoRoot();
        var colorsKeys = ReadResourceKeys(Path.Combine(root, "src", "WonderBuild.Brain.Wpf", "Themes", "Colors.xaml"));
        var themeKeys = ReadResourceKeys(Path.Combine(root, "src", "WonderBuild.Brain.Wpf", "Themes", "Styles", themeFile));

        var missing = colorsKeys.Except(themeKeys, StringComparer.Ordinal).ToList();
        Assert.True(missing.Count == 0, $"{themeFile} is missing keys from Colors.xaml: {string.Join(", ", missing)}");
    }

    [Theory]
    [InlineData("ThemeCopernicus.xaml")]
    [InlineData("ThemeCellarius.xaml")]
    [InlineData("ThemeAstrolabe.xaml")]
    [InlineData("ThemeConatus.xaml")]
    [InlineData("ThemeAquinas.xaml")]
    [InlineData("ThemeTabulaRasa.xaml")]
    public void AllThemeDictionaries_HaveNoUnknownKeysOutsideColorsXaml(string themeFile)
    {
        var root = FindRepoRoot();
        var colorsKeys = ReadResourceKeys(Path.Combine(root, "src", "WonderBuild.Brain.Wpf", "Themes", "Colors.xaml"));
        var themeKeys = ReadResourceKeys(Path.Combine(root, "src", "WonderBuild.Brain.Wpf", "Themes", "Styles", themeFile));

        var unknown = themeKeys.Except(colorsKeys, StringComparer.Ordinal).ToList();
        Assert.True(unknown.Count == 0, $"{themeFile} defines unknown keys not in Colors.xaml: {string.Join(", ", unknown)}");
    }

    [Fact]
    public void BrushesXaml_EveryBrushReferencesDefinedColorInColorsXaml()
    {
        var root = FindRepoRoot();
        var colorsKeys = ReadResourceKeys(Path.Combine(root, "src", "WonderBuild.Brain.Wpf", "Themes", "Colors.xaml"));
        var brushesDoc = XDocument.Load(Path.Combine(root, "src", "WonderBuild.Brain.Wpf", "Themes", "Brushes.xaml"));

        var brushColorRefs = brushesDoc.Root!
            .Elements()
            .Select(e => e.Attribute("Color")?.Value)
            .Where(v => !string.IsNullOrWhiteSpace(v))
            .Select(v => v!.Replace("{DynamicResource ", "", StringComparison.Ordinal).TrimEnd('}'))
            .ToList();

        Assert.NotEmpty(brushColorRefs);
        var missingColors = brushColorRefs.Where(c => !colorsKeys.Contains(c)).ToList();
        Assert.True(missingColors.Count == 0, $"Brushes.xaml references missing Color keys in Colors.xaml: {string.Join(", ", missingColors)}");
    }

    private static HashSet<string> ReadResourceKeys(string xamlPath)
    {
        var doc = XDocument.Load(xamlPath);
        return doc.Root!
            .Elements()
            .Select(e => e.Attribute(XamlNs + "Key")?.Value)
            .Where(k => !string.IsNullOrWhiteSpace(k))
            .Select(k => k!)
            .ToHashSet(StringComparer.Ordinal);
    }

    private static string FindRepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null)
        {
            if (File.Exists(Path.Combine(dir.FullName, "src", "WonderBuild.Brain.Wpf", "Themes", "Colors.xaml")))
            {
                return dir.FullName;
            }
            dir = dir.Parent;
        }
        throw new DirectoryNotFoundException("Could not locate repo root above " + AppContext.BaseDirectory);
    }
}
