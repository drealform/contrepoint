using System.Globalization;
using System.Windows;
using System.Windows.Documents;
using WonderBuild.Core.Configuration;
using WonderBuild.Presentation.Architecture.Graph;

namespace WonderBuild.Brain.Wpf.Common;

internal sealed class AppFontSizes
{
    private static readonly double[] BaseSizes =
    [
        8, 8.5, 9, 9.5, 10, 10.5, 11, 11.5, 12, 12.5, 13, 13.5, 14, 15, 16, 17, 18, 21, 28, 32
    ];

    private ResourceDictionary? _activeResources;
    private (int Offset, double DefaultSize, string DescriptionFamily) _activeSizes;

    /// <summary>The font size setting's offset last applied (0 before the first).</summary>
    private static int _currentOffset;

    /// <summary>Raised on the UI thread after the app's font sizes changed (the font size setting).</summary>
    public static event Action? Applied;

    /// <summary>
    /// Writes every AppFontSize.* key into <paramref name="target"/>, <paramref name="step"/> larger than the app's: a
    /// part of the window that reads larger than the rest (the Architecture inspector) keeps its own copy, which its
    /// DynamicResource lookups find first, styles shared with the rest of the window included. Called again on
    /// <see cref="Applied"/>.
    /// </summary>
    public static void ApplyStepped(ResourceDictionary target, double step)
    {
        target["AppFontSize.Default"] = SystemFonts.MessageFontSize + _currentOffset + step;
        foreach (double baseSize in BaseSizes)
        {
            target[SizeKey(baseSize)] = baseSize + _currentOffset + step;
        }
    }

    public void Apply(ResourceDictionary applicationResources, UserSettings settings)
    {
        var offset = settings.GetGlobalFontSizeOffset();
        var defaultSize = SystemFonts.MessageFontSize;
        var descriptionFamily = string.IsNullOrWhiteSpace(settings.GraphDescriptionFontFamily) ? "Segoe UI" : settings.GraphDescriptionFontFamily;
        var sizes = (offset, defaultSize, descriptionFamily);
        if (_activeResources != null && _activeSizes == sizes)
        {
            return;
        }

        var resources = new ResourceDictionary
        {
            ["AppFontSize.Default"] = defaultSize + offset,
            // INVARIANT: FontSize resources are double; a boxed int crashes TextBlock measure (InvalidCastException).
            ["AppFontSize.GraphDescription"] = (double)(UserSettings.DefaultGraphDescriptionFontSize + offset),
            // The graph cards' description text: the "Graph description font" setting.
            ["GraphDescriptionFontFamily"] = new System.Windows.Media.FontFamily(descriptionFamily),
            // A room card's, ghost's or jump's title: two lines at any font size, as the map's layout reserves.
            ["ArchCardTitleMaxHeight"] = ArchCardHeights.TitleMaxHeightAt(offset)
        };
        foreach (double baseSize in BaseSizes)
        {
            resources[SizeKey(baseSize)] = baseSize + offset;
        }

        var merged = applicationResources.MergedDictionaries;
        int index = _activeResources == null ? -1 : merged.IndexOf(_activeResources);
        if (index >= 0)
        {
            merged[index] = resources;
        }
        else
        {
            merged.Add(resources);
        }

        _activeResources = resources;
        _activeSizes = sizes;
        _currentOffset = offset;
        Applied?.Invoke();
    }

    public static T Set<T>(T element, double baseSize) where T : FrameworkElement
    {
        element.SetResourceReference(TextElement.FontSizeProperty, SizeKey(baseSize));
        return element;
    }

    private static string SizeKey(double baseSize) => "AppFontSize." + baseSize.ToString(CultureInfo.InvariantCulture);
}
