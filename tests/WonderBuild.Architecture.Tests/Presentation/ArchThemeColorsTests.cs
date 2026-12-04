using WonderBuild.Presentation.Architecture;

namespace WonderBuild.Architecture.Tests.Presentation;

/// <summary>The Architecture canvas's node colours as drawn on dark and light themes.</summary>
public sealed class ArchThemeColorsTests
{
    // The light theme's (Tabula Rasa) card surface, from StagingGraphBrushSet.CreateTabulaRasa.
    private const string LightSurface = "#F8FAFC";

    [Fact]
    public void A_colour_is_unchanged_on_a_dark_theme_and_darkened_on_a_light_one()
    {
        Assert.Equal("#E5C07B", ArchThemeColors.ForTheme("#E5C07B", lightTheme: false));
        Assert.Equal("#8E774C", ArchThemeColors.ForTheme("#E5C07B", lightTheme: true));
    }

    [Fact]
    public void A_light_theme_keeps_the_alpha_and_darkens_only_the_channels()
    {
        Assert.Equal("#128E774C", ArchThemeColors.ForTheme("#12E5C07B", lightTheme: true));
    }

    [Fact]
    public void A_value_that_is_not_a_colour_is_refused()
    {
        Assert.Throws<FormatException>(() => ArchThemeColors.ForTheme("#ABC", lightTheme: true));
    }

    [Theory]
    [InlineData(ArchStepKindColors.Decision)]
    [InlineData(ArchStepKindColors.Boundary)]
    [InlineData(ArchStepKindColors.ErrorHandler)]
    [InlineData(ArchStatusColors.InProgress)]
    [InlineData(ArchStatusColors.Stale)]
    public void Every_node_colour_reads_on_the_light_theme(string hex)
    {
        // WCAG 1.4.11: borders and symbols need 3:1 against what they are drawn on.
        Assert.True(Contrast(ArchThemeColors.ForTheme(hex, lightTheme: true), LightSurface) >= 3.0, hex);
    }

    private static double Contrast(string a, string b)
    {
        double la = Luminance(a), lb = Luminance(b);
        return (Math.Max(la, lb) + 0.05) / (Math.Min(la, lb) + 0.05);
    }

    private static double Luminance(string hex)
    {
        double Channel(int i)
        {
            double c = Convert.ToByte(hex.Substring(1 + (i * 2), 2), 16) / 255.0;
            return c <= 0.03928 ? c / 12.92 : Math.Pow((c + 0.055) / 1.055, 2.4);
        }
        return (0.2126 * Channel(0)) + (0.7152 * Channel(1)) + (0.0722 * Channel(2));
    }
}
