using System;
using System.Linq;
using System.Windows;
using Serilog;
using WonderBuild.Core.Configuration;
using WonderBuild.Presentation.Abstractions;

namespace WonderBuild.Brain.Wpf.Themes;

/// <summary>
/// Manages dynamic visual theme replacement in Application.Current.Resources.MergedDictionaries.
/// Swaps lightweight theme-specific Color dictionaries and refreshes the shared Brushes dictionary,
/// causing WPF DynamicResource bindings to instantly refresh across active windows without restart.
/// </summary>
public sealed class GraphThemeService : IGraphThemeService
{
    private static readonly Uri BrushesUri = new(
        "pack://application:,,,/Contrepoint.Wpf;component/Themes/Brushes.xaml",
        UriKind.Absolute);

    private ResourceDictionary? _activeThemeDictionary;
    private ResourceDictionary? _activeBrushesDictionary;
    private ResourceDictionary? _activeArchColorsDictionary;

    public CelestialGraphTheme CurrentTheme { get; private set; } = CelestialGraphTheme.CopernicanHeliocentric;

    public event Action<CelestialGraphTheme>? ThemeChanged;

    public void ApplyTheme(CelestialGraphTheme theme)
    {
        if (_activeThemeDictionary != null && CurrentTheme == theme)
        {
            return;
        }

        CurrentTheme = theme;
        var relativePath = theme switch
        {
            CelestialGraphTheme.CellariusHarmoniaMacrocosmica =>
                "Themes/Styles/ThemeCellarius.xaml",
            CelestialGraphTheme.BrassAstrolabePlanisphere =>
                "Themes/Styles/ThemeAstrolabe.xaml",
            CelestialGraphTheme.RenaissanceCodexDrafting =>
                "Themes/Styles/ThemeConatus.xaml",
            CelestialGraphTheme.AquinasNaturalLaw =>
                "Themes/Styles/ThemeAquinas.xaml",
            CelestialGraphTheme.TabulaRasa =>
                "Themes/Styles/ThemeTabulaRasa.xaml",
            _ =>
                "Themes/Styles/ThemeCopernicus.xaml"
        };

        var uri = new Uri($"pack://application:,,,/Contrepoint.Wpf;component/{relativePath}", UriKind.Absolute);

        try
        {
            var newThemeDict = new ResourceDictionary { Source = uri };
            var newBrushesDict = new ResourceDictionary { Source = BrushesUri };
            var appMerged = Application.Current.Resources.MergedDictionaries;

            if (_activeThemeDictionary != null)
            {
                appMerged.Remove(_activeThemeDictionary);
            }

            // Remove the previous Brushes.xaml (either tracked or loaded from App.xaml) so re-adding
            // it after the new Theme*.xaml re-evaluates SolidColorBrush.Color and triggers DynamicResource repaints.
            var existingBrushes = _activeBrushesDictionary
                ?? appMerged.FirstOrDefault(d => d.Source != null && d.Source.OriginalString.EndsWith("Brushes.xaml", StringComparison.OrdinalIgnoreCase));
            if (existingBrushes != null)
            {
                appMerged.Remove(existingBrushes);
            }

            appMerged.Add(newThemeDict);
            appMerged.Add(newBrushesDict);
            _activeThemeDictionary = newThemeDict;
            _activeBrushesDictionary = newBrushesDict;

            var newArchColors = ArchColorResources.Build(newThemeDict, WonderBuild.Presentation.Architecture.ArchThemeColors.IsMonochrome(theme));
            if (_activeArchColorsDictionary != null) appMerged.Remove(_activeArchColorsDictionary);
            appMerged.Add(newArchColors);
            _activeArchColorsDictionary = newArchColors;

            ThemeChanged?.Invoke(theme);
            Log.Information("[GraphThemeService] Applied celestial graph theme: {Theme} ({Uri})", theme, uri);
        }
        catch (Exception ex)
        {
            Log.Error(ex, "[GraphThemeService] Failed to load celestial theme dictionary from {Uri}", uri);
            throw;
        }
    }
}
